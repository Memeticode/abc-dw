using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>Describing a reference through the API: what it holds and what it is for.</summary>
public sealed class ReferenceDescriptionApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Described = "The countries we ship to.\nBy their ISO 3166 code.";

    private Task<HttpResponseMessage> DescribeAsync(string id, string? description, bool preview = false, string? comment = null) =>
        Client.PutAsJsonAsync(
            $"/api/references/{id}/description{(preview ? "?preview=true" : "")}", new { description, comment });

    private static string? DescriptionOf(JsonNode reference) => reference["description"]?.GetValue<string>();

    /// <summary>The request that creates a reference of countries with a description.</summary>
    private static JsonNode CountriesDescribedAs(string id, string description)
    {
        var request = JsonSerializer.SerializeToNode(Countries(id))!;
        request["description"] = description;
        return request;
    }

    /// <summary>The entry of the list of references that has the ID.</summary>
    private async Task<JsonNode> ListedAsync(string id) =>
        (await GetAsync("/api/references")).AsArray().Single(entry => entry!["id"]!.GetValue<string>() == id)!;

    [Fact]
    public async Task AReferenceIsCreatedWithADescriptionWhichItIsReadAndListedWith()
    {
        var id = Unique();
        var request = CountriesDescribedAs(id, Described);

        var created = await ReadAsync(await Client.PostAsJsonAsync("/api/references", request), HttpStatusCode.Created);

        Assert.Equal(Described, DescriptionOf(created));
        Assert.Equal(created.ToJsonString(), (await GetAsync($"/api/references/{id}")).ToJsonString());
        Assert.Equal(Described, DescriptionOf(await ListedAsync(id)));
        var history = Assert.Single((await GetAsync($"/api/references/{id}/definition-changes")).AsArray());
        Assert.Equal(("Created", Described), (history!["kind"]!.GetValue<string>(), DescriptionOf(history)));
    }

    [Fact]
    public async Task AReferenceWithoutADescriptionSaysNoneAndSpacesAreNone()
    {
        var plain = await CreateCountriesAsync();
        var spaces = Unique();
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/references", CountriesDescribedAs(spaces, "  ")),
            HttpStatusCode.Created);

        Assert.Null(DescriptionOf(await GetAsync($"/api/references/{plain}")));
        Assert.Null(DescriptionOf(await GetAsync($"/api/references/{spaces}")));
        Assert.Null(DescriptionOf(await ListedAsync(plain)));
    }

    [Fact]
    public async Task ADescriptionIsGivenChangedAndTakenAwayEachKeptInTheHistoryWithWhy()
    {
        var id = await CreateCountriesAsync();

        var given = await ReadAsync(await DescribeAsync(id, "Countries.", comment: "Say what it is"), HttpStatusCode.OK);
        var changed = await ReadAsync(await DescribeAsync(id, Described), HttpStatusCode.OK);
        var takenAway = await ReadAsync(await DescribeAsync(id, null, comment: "Said elsewhere"), HttpStatusCode.OK);

        Assert.Equal("Countries.", DescriptionOf(given));
        Assert.Equal(Described, DescriptionOf(changed));
        Assert.Null(DescriptionOf(takenAway));
        Assert.Equal(takenAway.ToJsonString(), (await GetAsync($"/api/references/{id}")).ToJsonString());

        var history = (await GetAsync($"/api/references/{id}/definition-changes")).AsArray();
        Assert.Equal(
            [
                ("DescriptionChanged", null, "Said elsewhere"),
                ("DescriptionChanged", Described, null),
                ("DescriptionChanged", "Countries.", "Say what it is"),
                ("Created", null, null),
            ],
            history.Select(entry => (
                entry!["kind"]!.GetValue<string>(), DescriptionOf(entry), entry["comment"]?.GetValue<string>())));
    }

    [Fact]
    public async Task GivingADescriptionCanBePreviewedAndTheOneItHasAlreadyChangesNothing()
    {
        var id = await CreateCountriesAsync();

        var preview = await ReadAsync(await DescribeAsync(id, "Countries.", preview: true), HttpStatusCode.OK);

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            [
                $"Give table reference.{id} the comment \"Countries.\"",
                "Insert 1 row into table reference_registry.reference_change",
                "Insert 3 rows into table reference_registry.reference_change_column",
                "Insert 1 row into table reference_registry.reference_change_description",
            ],
            preview["steps"]!.AsArray().Select(step => step!["description"]!.GetValue<string>()));
        Assert.Null(DescriptionOf(await GetAsync($"/api/references/{id}")));

        await ReadAsync(await DescribeAsync(id, "Countries."), HttpStatusCode.OK);
        var same = await ReadAsync(await DescribeAsync(id, "Countries.", preview: true), HttpStatusCode.OK);
        Assert.True(same["wouldSucceed"]!.GetValue<bool>());
        Assert.Empty(same["steps"]!.AsArray());
        await ReadAsync(await DescribeAsync(id, "Countries."), HttpStatusCode.OK);
        Assert.Equal(2, (await GetAsync($"/api/references/{id}/definition-changes")).AsArray().Count);
    }

    [Fact]
    public async Task ADescriptionThatIsTooLongIsRefusedAndAMissingReferenceIsNotFound()
    {
        var id = await CreateCountriesAsync();

        await AssertProblemAsync(
            await DescribeAsync(id, new string('x', 2001)), HttpStatusCode.BadRequest, "has 2001 characters. The most allowed is 2000");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(
                "/api/references", CountriesDescribedAs(Unique(), new string('x', 2001))),
            HttpStatusCode.BadRequest,
            "The most allowed is 2000");
        await AssertProblemAsync(await DescribeAsync(Unique(), "Nothing to say."), HttpStatusCode.NotFound);

        Assert.Null(DescriptionOf(await GetAsync($"/api/references/{id}")));
    }
}
