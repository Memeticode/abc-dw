using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Reading and changing what a deployment calls itself through the API. A deployment has one
/// environment, so each test runs an API over a database of its own.
/// </summary>
public sealed class EnvironmentApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Path = "/api/administration/environment";

    private static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");

    /// <summary>An API over a database of its own that has been set up.</summary>
    private async Task<TestApi> StartApiOverSetUpDatabaseAsync()
    {
        var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync());
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        return own;
    }

    /// <summary>What an answer says the deployment calls itself: its name, its tag, its colour, and whether the tag is shown.</summary>
    private static (string? Name, string? Tag, string? Color, bool ShowsTag) Says(JsonNode environment) => (
        environment["name"]?.GetValue<string>(),
        environment["tag"]?.GetValue<string>(),
        environment["color"]?.GetValue<string>(),
        environment["showsTag"]!.GetValue<bool>());

    [Fact]
    public async Task ADeploymentThatWasGivenNothingSaysNothingOfItself()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();

        var environment = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);

        Assert.Equal((null, null, null, true), Says(environment));
        Assert.Null(environment["changedAt"]);
        Assert.Null(environment["changedBy"]);
    }

    [Fact]
    public async Task TheEnvironmentIsGivenAllAtOnceAndReadBackWithWhoChangedItAndWhen()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);

        // The spaces around what was typed are not part of it.
        var set = await ReadAsync(
            await own.Client.PutAsJsonAsync(
                Path, new { name = "  Marketing DW ", tag = "staging", color = "Orange", comment = "So the tabs can be told apart" }),
            HttpStatusCode.OK);

        Assert.Equal(("Marketing DW", "staging", "Orange", true), Says(set));
        var read = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);
        Assert.Equal(("Marketing DW", "staging", "Orange", true), Says(read));
        Assert.False(string.IsNullOrEmpty(read["changedBy"]!.GetValue<string>()));
        Assert.InRange(read["changedAt"]!.GetValue<DateTimeOffset>(), before, DateTimeOffset.UtcNow.AddSeconds(5));

        // What a request leaves out, or leaves empty, is taken away: here the name and the colour.
        var hidden = await ReadAsync(
            await own.Client.PutAsJsonAsync(Path, new { name = " ", tag = "staging", showsTag = false }), HttpStatusCode.OK);
        Assert.Equal((null, "staging", null, false), Says(hidden));

        var cleared = await ReadAsync(await own.Client.PutAsync(Path, Json("{}")), HttpStatusCode.OK);
        Assert.Equal((null, null, null, true), Says(cleared));

        // Each of the three was a revision, with why the first was made.
        var revisions = await new DeploymentEnvironmentController(own.Sql).GetRevisionsAsync();
        Assert.Equal([3, 2, 1], revisions.Select(revision => revision.Revision));
        Assert.Equal("So the tabs can be told apart", revisions[2].Comment);
    }

    [Fact]
    public async Task ThePreviewShowsTheOneStepAndChangesNothingAndTheSameAgainIsNoStep()
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        var staging = new { name = "Marketing DW", tag = "staging", color = "Orange" };

        var preview = await ReadAsync(await own.Client.PutAsJsonAsync($"{Path}?preview=true", staging), HttpStatusCode.OK);

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            ["Insert 1 row into table deployment_registry.environment"],
            preview["steps"]!.AsArray().Select(step => step!["description"]!.GetValue<string>()));
        Assert.Equal((null, null, null, true), Says(await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK)));

        await ReadAsync(await own.Client.PutAsJsonAsync(Path, staging), HttpStatusCode.OK);
        var again = await ReadAsync(await own.Client.PutAsJsonAsync($"{Path}?preview=true", staging), HttpStatusCode.OK);
        Assert.Empty(again["steps"]!.AsArray());
        await ReadAsync(await own.Client.PutAsJsonAsync(Path, staging), HttpStatusCode.OK);
        Assert.Single(await new DeploymentEnvironmentController(own.Sql).GetRevisionsAsync());
    }

    [Theory]
    [InlineData("""{ "name": "0123456789012345678901234567890123456789012345678901234567890" }""", "The name of the deployment has 61 characters. The most allowed is 60.")]
    [InlineData("""{ "tag": "a-tag-that-is-too-long" }""", "The environment tag has 22 characters. The most allowed is 20.")]
    [InlineData("""{ "name": "Marketing\nDW" }""", "The name of the deployment holds a line break")]
    [InlineData("""{ "color": "Magenta" }""", null)]
    [InlineData("""{ "color": 99 }""", null)]
    public async Task AnEnvironmentThatBreaksARuleIsABadRequestAndIsNotKept(string body, string? detailContains)
    {
        await using var own = await StartApiOverSetUpDatabaseAsync();
        await ReadAsync(await own.Client.PutAsJsonAsync(Path, new { name = "Marketing DW" }), HttpStatusCode.OK);

        foreach (var path in new[] { $"{Path}?preview=true", Path })
        {
            await AssertProblemAsync(await own.Client.PutAsync(path, Json(body)), HttpStatusCode.BadRequest, detailContains);
        }

        Assert.Equal(("Marketing DW", null, null, true), Says(await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK)));
    }

    [Fact]
    public async Task ADatabaseThatIsNotSetUpSaysSoWhenItsEnvironmentIsReadOrChanged()
    {
        await using var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync());

        foreach (var response in new[]
                 {
                     await own.Client.GetAsync(Path),
                     await own.Client.PutAsJsonAsync(Path, new { name = "Marketing DW" }),
                     await own.Client.PutAsJsonAsync($"{Path}?preview=true", new { name = "Marketing DW" }),
                 })
        {
            var problem = await ReadAsync(response, HttpStatusCode.Conflict);
            Assert.Equal("database-not-set-up", problem["code"]!.GetValue<string>());
            Assert.Contains("deployment_registry.environment", problem["detail"]!.GetValue<string>());
        }
    }
}
