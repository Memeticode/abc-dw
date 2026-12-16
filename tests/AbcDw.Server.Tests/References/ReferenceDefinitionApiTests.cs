using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Comments on the columns of a reference, and the history of its definition, with who
/// changed it and why, through the API.
/// </summary>
public sealed class ReferenceDefinitionApiTests(ApiFixture api) : ApiTests(api)
{
    private async Task<JsonNode[]> DefinitionAsync(string id) =>
        (await GetAsync($"/api/references/{id}/definition-changes")).AsArray().Select(entry => entry!).ToArray();

    /// <summary>The columns of an entry in short: name, with the name it had before when that differs, and its comment.</summary>
    private static string[] Columns(JsonNode entry) => entry["columns"]!.AsArray()
        .Select(column =>
        {
            var name = column!["column"]!["name"]!.GetValue<string>();
            var before = column["previousName"]?.GetValue<string>();
            var comment = column["column"]!["comment"]?.GetValue<string>();
            var allowsNull = column["column"]!["isNullable"]!.GetValue<bool>();
            return (before is null ? "+" : before != name ? $"{before}->" : "") + name + (allowsNull ? "" : "!") +
                (comment is null ? "" : $" \"{comment}\"");
        })
        .ToArray();

    private static string Text(JsonNode? node) => node!.GetValue<string>();

    [Fact]
    public async Task ReferenceIsCreatedWithCommentsOnItsColumnsAndTheReasonStartsItsHistory()
    {
        var id = Unique();

        var created = await ReadAsync(
            await Client.PostAsJsonAsync("/api/references", new
            {
                id,
                columns = new object[]
                {
                    new { name = "code", dataKind = "String", maxLength = 2, isNullable = false, comment = "ISO 3166, two letters" },
                    new { name = "label", dataKind = "String", comment = "  " },
                },
                keyColumns = new[] { "code" },
                comment = "Countries we ship to",
            }),
            HttpStatusCode.Created);

        // The comments are the database's, and come back with the columns. One that says nothing is none.
        Assert.Equal("ISO 3166, two letters", Text(created["columns"]![0]!["comment"]));
        Assert.Null(created["columns"]![1]!["comment"]);
        Assert.Null(created["comment"]);
        Assert.Equal("ISO 3166, two letters", Text((await GetAsync($"/api/references/{id}"))["columns"]![0]!["comment"]));

        var entry = Assert.Single(await DefinitionAsync(id));
        Assert.Equal(("Created", 1), (Text(entry["kind"]), entry["sequence"]!.GetValue<int>()));
        Assert.Equal((ApiFixture.UserName, "Countries we ship to"), (Text(entry["changedBy"]), Text(entry["comment"])));
        Assert.NotNull(entry["changedAt"]);
        Assert.Null(entry["detail"]);
        Assert.Equal(["+code! \"ISO 3166, two letters\"", "+label"], Columns(entry));
        Assert.Equal(0, entry["columns"]![0]!["keyPosition"]!.GetValue<int>());
        Assert.Null(entry["columns"]![1]!["keyPosition"]);
    }

    [Fact]
    public async Task ColumnThatIsAddedFilledAndThenRequiredIsToldStepByStepWithTheReasonForEach()
    {
        var id = await CreateCountriesAsync();
        await AddCountriesAsync(id, ("NO", "Norway", 1), ("SE", "Sweden", 2));
        var columns = $"/api/references/{id}/columns";

        await ReadAsync(
            await Client.PostAsJsonAsync(columns, new
            {
                add = new[] { new { name = "currency", dataKind = "String", maxLength = 3, comment = "ISO 4217" } },
                comment = "Prices are to be shown in it",
            }),
            HttpStatusCode.OK);
        foreach (var (code, currency) in new[] { ("NO", "NOK"), ("SE", "SEK") })
        {
            await ReadAsync(
                await Client.PatchAsJsonAsync($"/api/references/{id}/rows", new { key = new { code }, values = new { currency } }),
                HttpStatusCode.OK);
        }

        await ReadAsync(
            await Client.PostAsJsonAsync(columns, new
            {
                change = new[]
                {
                    new
                    {
                        column = "currency",
                        to = new { name = "currency", dataKind = "String", maxLength = 3, isNullable = false, comment = "ISO 4217" },
                    },
                },
                comment = "Every country has one now",
            }),
            HttpStatusCode.OK);

        var entries = await DefinitionAsync(id);
        Assert.Equal(
            ["ColumnsChanged", "ColumnsChanged", "Created"], entries.Select(entry => Text(entry["kind"])));
        Assert.Equal(
            ["Every country has one now", "Prices are to be shown in it", null],
            entries.Select(entry => entry["comment"]?.GetValue<string>()));
        Assert.Equal(["code!", "label", "rank", "currency! \"ISO 4217\""], Columns(entries[0]));
        Assert.Equal(["code!", "label", "rank", "+currency \"ISO 4217\""], Columns(entries[1]));
    }

    [Fact]
    public async Task CommentIsChangedOrTakenAwayLikeAnythingElseAboutAColumnAndARenameSaysTheNameBefore()
    {
        var id = await CreateCountriesAsync();
        var columns = $"/api/references/{id}/columns";

        await ReadAsync(
            await Client.PostAsJsonAsync(columns, new
            {
                change = new[]
                {
                    new { column = "label", to = new { name = "name", dataKind = "String", comment = (string?)"In English" } },
                },
            }),
            HttpStatusCode.OK);
        var renamed = await GetAsync($"/api/references/{id}");
        await ReadAsync(
            await Client.PostAsJsonAsync(columns, new
            {
                change = new[] { new { column = "name", to = new { name = "name", dataKind = "String", comment = (string?)null } } },
            }),
            HttpStatusCode.OK);

        Assert.Equal("In English", Text(renamed["columns"]![1]!["comment"]));
        Assert.Null((await GetAsync($"/api/references/{id}"))["columns"]![1]!["comment"]);
        var entries = await DefinitionAsync(id);
        Assert.Equal(["code!", "name", "rank"], Columns(entries[0]));
        Assert.Equal(["code!", "label->name \"In English\"", "rank"], Columns(entries[1]));
    }

    [Fact]
    public async Task IndexesAndForeignKeysThatComeAndGoAreInTheHistoryWithTheReasonsGivenForThem()
    {
        var countries = await CreateCountriesAsync();
        var cities = Unique();
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/references", new
            {
                id = cities,
                columns = new object[]
                {
                    new { name = "city", dataKind = "String", maxLength = 40, isNullable = false },
                    new { name = "country", dataKind = "String", maxLength = 450 },
                },
                keyColumns = new[] { "city" },
            }),
            HttpStatusCode.Created);

        var indexed = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{cities}/indexes", new
            {
                columns = new[] { new { name = "country" } },
                comment = "Cities are looked up by country",
            }),
            HttpStatusCode.OK);
        var referring = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{cities}/foreign-keys", new
            {
                columns = new[] { "country" },
                referencedReference = countries,
                comment = "Every city is in a country",
            }),
            HttpStatusCode.OK);
        var foreignKey = Text(referring["foreignKeys"]![0]!["name"]);
        var index = Text(indexed["indexes"]![0]!["name"]);
        await ReadAsync(
            await Client.DeleteAsync($"/api/references/{cities}/foreign-keys/{foreignKey}?comment=No%20longer%20needed"),
            HttpStatusCode.OK);
        await ReadAsync(await Client.DeleteAsync($"/api/references/{cities}/indexes/{index}"), HttpStatusCode.OK);

        var entries = await DefinitionAsync(cities);
        Assert.Equal(
            [
                ("IndexDropped", "ordered by country", null),
                ("ForeignKeyDropped", $"country to reference '{countries}' (code)", "No longer needed"),
                ("ForeignKeyAdded", $"country to reference '{countries}' (code)", "Every city is in a country"),
                ("IndexAdded", "ordered by country", "Cities are looked up by country"),
                ("Created", null, null),
            ],
            entries.Select(entry => (
                Text(entry["kind"]), entry["detail"]?.GetValue<string>(), entry["comment"]?.GetValue<string>())));
    }

    [Fact]
    public async Task CommentThatIsTooLongIsRefusedAndAReferenceThatIsNotThereHasNoHistory()
    {
        var id = Unique();
        var request = new
        {
            id,
            columns = new object[]
            {
                new { name = "code", dataKind = "String", isNullable = false, comment = new string('x', 2001) },
            },
            keyColumns = new[] { "code" },
        };

        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/references", request), HttpStatusCode.BadRequest, "at most 2000");
        await AssertProblemAsync(
            await Client.GetAsync($"/api/references/{id}/definition-changes"), HttpStatusCode.NotFound, "does not exist");
    }
}
