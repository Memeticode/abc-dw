using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>Reading what was changed, by whom, and why, through the API.</summary>
public sealed class ReferenceChangesApiTests(ApiFixture api) : ApiTests(api)
{
    /// <summary>
    /// Creates a reference of countries and changes Norway four times and Sweden once, each
    /// through a different endpoint.
    /// </summary>
    private async Task<string> CreateCountriesWithChangesAsync()
    {
        var id = await CreateCountriesAsync();
        var path = $"/api/references/{id}/rows";
        await ReadAsync(
            await Client.PostAsJsonAsync(path, new
            {
                rows = new[] { new { code = "NO", label = "Norge" }, new { code = "SE", label = "Sweden" } },
                comment = "Initial load",
            }),
            HttpStatusCode.OK);
        await ReadAsync(
            await Client.PatchAsJsonAsync(path, new
            {
                key = new { code = "NO" },
                values = new { label = "Norway" },
                comment = "Use the English name",
            }),
            HttpStatusCode.OK);
        await ReadAsync(
            await Client.PostAsJsonAsync($"{path}/delete", new { key = new { code = "NO" }, comment = "Added by mistake" }),
            HttpStatusCode.OK);
        await ReadAsync(
            await Client.PutAsJsonAsync(path, new { rows = new[] { new { code = "NO", label = "Norway again" } } }),
            HttpStatusCode.OK);
        return id;
    }

    [Fact]
    public async Task HistoryOfARowIsNewestFirstAndSaysWhoMadeEachChangeAndWhy()
    {
        var id = await CreateCountriesWithChangesAsync();
        var before = DateTimeOffset.UtcNow.AddMinutes(-5);

        var history = await GetAsync($"/api/references/{id}/rows/history?key=code:NO");

        Assert.Equal(
            new[]
            {
                "__audit_event_id", "__audit_event", "__audit_event_at", "__audit_event_by", "__audit_event_comment",
                "code", "label", "rank",
            },
            history["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>()).ToArray());
        Assert.Equal(new[] { "undeleted", "deleted", "updated", "created" }, Column(history, "__audit_event"));
        Assert.Equal(new[] { "Norway again", "Norway", "Norway", "Norge" }, Column(history, "label"));
        Assert.Equal(
            new[] { null, "Added by mistake", "Use the English name", "Initial load" },
            Column(history, "__audit_event_comment"));
        Assert.All(Column(history, "__audit_event_by"), user => Assert.Equal(ApiFixture.UserName, user));
        Assert.All(
            Column(history, "__audit_event_at"),
            at => Assert.InRange(DateTimeOffset.Parse(at!), before, DateTimeOffset.UtcNow.AddMinutes(5)));
        Assert.Equal(4, history["totalRowCount"]!.GetValue<long>());

        var ids = Column(history, "__audit_event_id").Select(text => long.Parse(text!)).ToArray();
        Assert.Equal(ids.OrderDescending(), ids);
    }

    [Fact]
    public async Task HistoryIsPagedFromTheNewestChange()
    {
        var id = await CreateCountriesWithChangesAsync();

        var latest = await GetAsync($"/api/references/{id}/rows/history?key=code:NO&limit=1");
        var next = await GetAsync($"/api/references/{id}/rows/history?key=code:NO&limit=2&offset=1");

        Assert.Equal(new[] { "undeleted" }, Column(latest, "__audit_event"));
        Assert.Equal(4, latest["totalRowCount"]!.GetValue<long>());
        Assert.Equal(new[] { "deleted", "updated" }, Column(next, "__audit_event"));
    }

    [Fact]
    public async Task HistoryOfARowThatWasNeverThereIsEmpty()
    {
        var id = await CreateCountriesWithChangesAsync();

        var history = await GetAsync($"/api/references/{id}/rows/history?key=code:XX");

        Assert.Empty(history["rows"]!.AsArray());
        Assert.Equal(0, history["totalRowCount"]!.GetValue<long>());
    }

    [Theory]
    [InlineData("", "key column")]
    [InlineData("key=label:Norway", "key column")]
    [InlineData("key=code:NO&key=rank:1", "key column")]
    [InlineData("key=code", "column:value")]
    [InlineData("key=missing:1", "missing")]
    [InlineData("key=code:NO&limit=0", "limit")]
    public async Task HistoryThatIsNotAskedForByKeyIsABadRequest(string query, string detailContains)
    {
        var id = await CreateCountriesAsync();

        var response = await Client.GetAsync($"/api/references/{id}/rows/history?{query}");

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, detailContains);
    }

    [Fact]
    public async Task ChangesOfAReferenceAreReadNewestFirstAcrossItsRows()
    {
        var id = await CreateCountriesWithChangesAsync();

        var changes = await GetAsync($"/api/references/{id}/changes");
        var page = await GetAsync($"/api/references/{id}/changes?limit=2&offset=1");

        Assert.Equal(5, changes["totalRowCount"]!.GetValue<long>());
        Assert.Equal(
            new[] { "undeleted:NO", "deleted:NO", "updated:NO" },
            Column(changes, "__audit_event").Zip(Column(changes, "code"), (change, code) => $"{change}:{code}").Take(3).ToArray());
        // The first two rows were added by one statement, so they can be numbered either way round.
        Assert.Equal(
            new[] { "created:NO", "created:SE" },
            Column(changes, "__audit_event").Zip(Column(changes, "code"), (change, code) => $"{change}:{code}").Skip(3).Order().ToArray());
        Assert.Equal(new[] { "deleted", "updated" }, Column(page, "__audit_event"));
        await AssertProblemAsync(await Client.GetAsync($"/api/references/{id}/changes?limit=0"), HttpStatusCode.BadRequest, "limit");
    }

    [Fact]
    public async Task ColumnAddedLaterAppearsInTheHistoryFromThenOn()
    {
        var id = await CreateCountriesWithChangesAsync();
        await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/columns", new
            {
                add = new[] { new { name = "continent", dataKind = "String" } },
            }),
            HttpStatusCode.OK);
        await ReadAsync(
            await Client.PatchAsJsonAsync($"/api/references/{id}/rows", new
            {
                key = new { code = "NO" },
                values = new { continent = "Europe" },
            }),
            HttpStatusCode.OK);

        var history = await GetAsync($"/api/references/{id}/rows/history?key=code:NO&limit=2");

        Assert.Equal(new[] { "updated", "undeleted" }, Column(history, "__audit_event"));
        Assert.Equal(new[] { "Europe", null }, Column(history, "continent"));
    }
}
