using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Changing the columns of a reference through the API, what a preview says a change would
/// cost the history, and where an identity column starts and how it goes on.
/// </summary>
public sealed class ReferenceColumnChangeApiTests(ApiFixture api) : ApiTests(api)
{
    /// <summary>The request that changes one column to what is given.</summary>
    private static object Change(string column, object to, bool loseHistory = false) =>
        new { change = new[] { new { column, to } }, loseHistory };

    private async Task<HttpResponseMessage> PostColumnsAsync(string id, object request, bool preview = false) =>
        await Client.PostAsJsonAsync($"/api/references/{id}/columns{(preview ? "?preview=true" : "")}", request);

    private static JsonNode ColumnOf(JsonNode reference, string name) =>
        reference["columns"]!.AsArray().Single(column => column!["name"]!.GetValue<string>() == name)!;

    private static string[] Warnings(JsonNode preview) =>
        preview["warnings"]!.AsArray().Select(warning => warning!.GetValue<string>()).ToArray();

    /// <summary>Creates countries whose one row has a short label now, but had a long one when it was added.</summary>
    private async Task<string> CreateCountriesWithALongLabelInTheirHistoryAsync()
    {
        var id = await CreateCountriesAsync();
        await AddCountriesAsync(id, ("NO", "Kingdom of Norway", 1));
        await ReadAsync(
            await Client.PatchAsJsonAsync(
                $"/api/references/{id}/rows", new { key = new { code = "NO" }, values = new { label = "Norge" } }),
            HttpStatusCode.OK);
        return id;
    }

    // Changing columns

    [Fact]
    public async Task ColumnIsRenamedResizedAndMadeToStopAllowingNullInOneRequest()
    {
        var id = await CreateCountriesAsync();
        await AddCountriesAsync(id, ("NO", "Norway", 1));

        var altered = await ReadAsync(
            await PostColumnsAsync(id, Change("label", new { name = "name", dataKind = "String", maxLength = 40, isNullable = false })),
            HttpStatusCode.OK);

        Assert.Equal(
            new[] { "code", "name", "rank" },
            altered["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>()).ToArray());
        var name = ColumnOf(altered, "name");
        Assert.Equal(40, name["maxLength"]!.GetValue<int>());
        Assert.False(name["isNullable"]!.GetValue<bool>());
        Assert.Equal(new[] { "Norway" }, Column(await GetAsync($"/api/references/{id}/rows"), "name"));
        // The history of the row is kept under the column's new name.
        Assert.Equal(new[] { "Norway" }, Column(await GetAsync($"/api/references/{id}/rows/history?key=code:NO"), "name"));
    }

    [Fact]
    public async Task ColumnIsGivenAnotherKindThatHoldsEveryValue()
    {
        var id = await CreateCountriesAsync();
        await AddCountriesAsync(id, ("NO", "Norway", 1));

        var altered = await ReadAsync(
            await PostColumnsAsync(id, Change("rank", new { name = "rank", dataKind = "Decimal", precision = 6, scale = 2 })),
            HttpStatusCode.OK);

        var rank = ColumnOf(altered, "rank");
        Assert.Equal("Decimal", rank["dataKind"]!.GetValue<string>());
        Assert.Equal((6, 2), (rank["precision"]!.GetValue<int>(), rank["scale"]!.GetValue<int>()));
        Assert.Equal(new[] { "1" }, Column(await GetAsync($"/api/references/{id}/rows"), "rank"));
    }

    [Fact]
    public async Task PreviewOfAChangeShowsItsStepsWarnsOfNothingAndChangesNothing()
    {
        var id = await CreateCountriesAsync();
        await AddCountriesAsync(id, ("NO", "Norway", 1));

        var preview = await ReadAsync(
            await PostColumnsAsync(id, Change("label", new { name = "name", dataKind = "String", maxLength = 40 }), preview: true),
            HttpStatusCode.OK);

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Empty(Warnings(preview));
        Assert.Contains(
            preview["steps"]!.AsArray(),
            step => step!["description"]!.GetValue<string>().Contains("change label to name String(40)"));
        Assert.NotNull(ColumnOf(await GetAsync($"/api/references/{id}"), "label"));
    }

    // What the rows and the history have to say

    [Fact]
    public async Task ChangeThatTheRowsDoNotAllowIsAConflictThatSaysHowManyRowsAreInTheWay()
    {
        var id = await CreateCountriesAsync();
        await AddCountriesAsync(id, ("NO", "Norway", 1), ("SE", null, 2));
        var tighter = Change("label", new { name = "label", dataKind = "String", isNullable = false }, loseHistory: true);
        var shorter = Change("label", new { name = "label", dataKind = "String", maxLength = 3 }, loseHistory: true);

        await AssertProblemAsync(
            await PostColumnsAsync(id, tighter),
            HttpStatusCode.Conflict,
            "cannot stop allowing null because 1 row holds no value in it");
        await AssertProblemAsync(
            await PostColumnsAsync(id, shorter),
            HttpStatusCode.Conflict,
            "cannot become String(3) because 1 row holds a value that does not fit");

        // A preview says the same without being an error.
        var preview = await ReadAsync(await PostColumnsAsync(id, shorter, preview: true), HttpStatusCode.OK);
        Assert.False(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Contains("cannot become String(3)", preview["failureReason"]!.GetValue<string>());
        Assert.True(ColumnOf(await GetAsync($"/api/references/{id}"), "label")["isNullable"]!.GetValue<bool>());
    }

    [Fact]
    public async Task PreviewWarnsOfHistoryThatAChangeWouldLose()
    {
        var id = await CreateCountriesWithALongLabelInTheirHistoryAsync();

        var preview = await ReadAsync(
            await PostColumnsAsync(id, Change("label", new { name = "label", dataKind = "String", maxLength = 5 }), preview: true),
            HttpStatusCode.OK);

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            new[] { "1 recorded value of 'label' does not fit String(5) and will be cleared from the history." },
            Warnings(preview));
        Assert.Contains(
            preview["steps"]!.AsArray(),
            step => step!["description"]!.GetValue<string>().EndsWith("clearing the values that do not fit"));
        Assert.Equal(
            new[] { "Norge", "Kingdom of Norway" },
            Column(await GetAsync($"/api/references/{id}/rows/history?key=code:NO"), "label"));
    }

    [Fact]
    public async Task ChangeThatWouldLoseHistoryIsRefusedUntilTheLossIsAccepted()
    {
        var id = await CreateCountriesWithALongLabelInTheirHistoryAsync();
        var to = new { name = "label", dataKind = "String", maxLength = 5 };

        await AssertProblemAsync(
            await PostColumnsAsync(id, Change("label", to)),
            HttpStatusCode.Conflict,
            "would lose history: 1 recorded value of 'label' does not fit String(5)");
        Assert.Null(ColumnOf(await GetAsync($"/api/references/{id}"), "label")["maxLength"]);

        var altered = await ReadAsync(await PostColumnsAsync(id, Change("label", to, loseHistory: true)), HttpStatusCode.OK);

        Assert.Equal(5, ColumnOf(altered, "label")["maxLength"]!.GetValue<int>());
        // Both changes to the row are still recorded. The value that did not fit is gone.
        var history = await GetAsync($"/api/references/{id}/rows/history?key=code:NO");
        Assert.Equal(new[] { "updated", "created" }, Column(history, "__audit_event"));
        Assert.Equal(new[] { "Norge", null }, Column(history, "label"));
    }

    // What cannot be asked for

    [Fact]
    public async Task ChangeThatCannotBeAskedForIsRefusedAndChangesNothing()
    {
        var id = await CreateCountriesAsync();

        await AssertProblemAsync(
            await PostColumnsAsync(id, Change("label", new { name = "label", dataKind = "Int32" })),
            HttpStatusCode.Conflict,
            "cannot change from String to Int32");
        await AssertProblemAsync(
            await PostColumnsAsync(id, Change("label", new { name = "label", dataKind = "Int32" }), preview: true),
            HttpStatusCode.Conflict,
            "cannot change from String to Int32");
        await AssertProblemAsync(
            await PostColumnsAsync(id, Change("colour", new { name = "colour", dataKind = "String" })),
            HttpStatusCode.Conflict,
            "has no column named 'colour'");
        await AssertProblemAsync(
            await PostColumnsAsync(id, Change("label", new { name = "__audit_label", dataKind = "String" })),
            HttpStatusCode.BadRequest,
            "kept for the audit table");
        await AssertProblemAsync(
            await PostColumnsAsync(id, Change("label", new { name = "label", dataKind = "String", maxLength = 0 })),
            HttpStatusCode.BadRequest,
            "max length");
        await AssertProblemAsync(
            await PostColumnsAsync(id, new { change = new[] { new { column = "label" } } }),
            HttpStatusCode.BadRequest);
        await AssertProblemAsync(
            await PostColumnsAsync(id, new { change = Array.Empty<object>() }),
            HttpStatusCode.BadRequest,
            "No columns to add, to drop, or to change were given");
        await AssertProblemAsync(
            await PostColumnsAsync(Unique(), Change("label", new { name = "label", dataKind = "String" })),
            HttpStatusCode.NotFound);

        var unchanged = await GetAsync($"/api/references/{id}");
        Assert.Equal("String", ColumnOf(unchanged, "label")["dataKind"]!.GetValue<string>());
        Assert.Equal(3, unchanged["columns"]!.AsArray().Count);
    }

    // Identity columns

    [Fact]
    public async Task IdentityColumnStartsAndGoesOnAsAskedAndSaysSoInDigits()
    {
        var id = Unique();
        var created = await ReadAsync(
            await Client.PostAsJsonAsync("/api/references", new
            {
                id,
                columns = new object[]
                {
                    // The seed is given as a string of digits, the increment as a number: both are read.
                    new { name = "id", dataKind = "Int64", isIdentity = true, identitySeed = "9007199254740993", identityIncrement = 10 },
                    new { name = "sku", dataKind = "String", maxLength = 8 },
                },
                keyColumns = new[] { "id" },
            }),
            HttpStatusCode.Created);
        var path = $"/api/references/{id}/rows";

        await ReadAsync(await Client.PostAsJsonAsync(path, new { rows = new[] { new { sku = "BOLT" } } }), HttpStatusCode.OK);
        await ReadAsync(await Client.PostAsJsonAsync(path, new { rows = new[] { new { sku = "NUT" } } }), HttpStatusCode.OK);

        // A browser could not hold this seed as a number, so it is written as a string.
        var column = ColumnOf(created, "id");
        Assert.Equal("\"9007199254740993\"", column["identitySeed"]!.ToJsonString());
        Assert.Equal("\"10\"", column["identityIncrement"]!.ToJsonString());
        Assert.Null(ColumnOf(created, "sku")["identitySeed"]);
        Assert.Null(ColumnOf(created, "sku")["identityIncrement"]);
        Assert.Equal(new[] { "9007199254740993", "9007199254741003" }, Column(await GetAsync(path), "id"));
    }

    [Fact]
    public async Task IdentityColumnThatAsksForNothingStartsAtOneAndGoesUpByOne()
    {
        var id = Unique();

        var created = await ReadAsync(
            await Client.PostAsJsonAsync("/api/references", new
            {
                id,
                columns = new object[] { new { name = "id", dataKind = "Int32", isIdentity = true } },
                keyColumns = new[] { "id" },
            }),
            HttpStatusCode.Created);

        var column = ColumnOf(created, "id");
        Assert.Equal(("1", "1"), (column["identitySeed"]!.GetValue<string>(), column["identityIncrement"]!.GetValue<string>()));
    }

    [Fact]
    public async Task IdentitySettingsThatBreakARuleAreBadRequests()
    {
        object Reference(object column) => new { id = Unique(), columns = new[] { column }, keyColumns = new[] { "id" } };

        await AssertProblemAsync(
            await Client.PostAsJsonAsync(
                "/api/references", Reference(new { name = "id", dataKind = "Int16", isIdentity = true, identitySeed = "40000" })),
            HttpStatusCode.BadRequest,
            "identity seed");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(
                "/api/references", Reference(new { name = "id", dataKind = "Int32", isIdentity = true, identityIncrement = 0 })),
            HttpStatusCode.BadRequest,
            "identity increment");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(
                "/api/references", Reference(new { name = "id", dataKind = "Int32", isNullable = false, identitySeed = 5 })),
            HttpStatusCode.BadRequest,
            "not an identity column");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(
                "/api/references", Reference(new { name = "id", dataKind = "Int32", isIdentity = true, identitySeed = "many" })),
            HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task IdentityColumnCanBeRenamedButNotGivenAnotherSeed()
    {
        var id = Unique();
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/references", new
            {
                id,
                columns = new object[]
                {
                    new { name = "id", dataKind = "Int32", isIdentity = true, identitySeed = 100, identityIncrement = 5 },
                    new { name = "sku", dataKind = "String", maxLength = 8 },
                },
                keyColumns = new[] { "id" },
            }),
            HttpStatusCode.Created);

        await AssertProblemAsync(
            await PostColumnsAsync(id, Change("id", new { name = "id", dataKind = "Int32", isIdentity = true, identitySeed = 1 })),
            HttpStatusCode.Conflict,
            "is an identity column, so it can only be renamed");
        // Sent back as it was read, with its seed and increment, under another name.
        var altered = await ReadAsync(
            await PostColumnsAsync(id, Change("id", new
            {
                name = "number",
                dataKind = "Int32",
                isNullable = false,
                isIdentity = true,
                identitySeed = "100",
                identityIncrement = "5",
            })),
            HttpStatusCode.OK);

        var number = ColumnOf(altered, "number");
        Assert.True(number["isIdentity"]!.GetValue<bool>());
        Assert.Equal(("100", "5"), (number["identitySeed"]!.GetValue<string>(), number["identityIncrement"]!.GetValue<string>()));
        Assert.Equal(new[] { "number" }, altered["keyColumns"]!.AsArray().Select(key => key!.GetValue<string>()).ToArray());
    }
}
