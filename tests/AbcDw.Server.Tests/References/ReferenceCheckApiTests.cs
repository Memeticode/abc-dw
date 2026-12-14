using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>Giving a reference checks and taking them away through the API.</summary>
public sealed class ReferenceCheckApiTests(ApiFixture api) : ApiTests(api)
{
    private static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");

    /// <summary>A reference of products keyed on <c>code</c>, with a price, a status, and the dates it is sold between.</summary>
    private async Task<string> CreateProductsAsync(params (string Code, decimal? Price, string? Status)[] products)
    {
        var id = Unique("prod");
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/references", new
            {
                id,
                columns = new object[]
                {
                    new { name = "code", dataKind = "String", isNullable = false, maxLength = 10 },
                    new { name = "price", dataKind = "Decimal", precision = 10, scale = 2 },
                    new { name = "status", dataKind = "String", maxLength = 20 },
                    new { name = "sold_from", dataKind = "Date" },
                    new { name = "sold_to", dataKind = "Date" },
                },
                keyColumns = new[] { "code" },
            }),
            HttpStatusCode.Created);
        if (products.Length > 0)
        {
            var rows = products.Select(product => new { code = product.Code, price = product.Price, status = product.Status });
            await ReadAsync(await Client.PostAsJsonAsync($"/api/references/{id}/rows", new { rows }), HttpStatusCode.OK);
        }

        return id;
    }

    private Task<HttpResponseMessage> AddAsync(string id, object condition, bool preview = false, string? comment = null) =>
        Client.PostAsJsonAsync($"/api/references/{id}/checks{(preview ? "?preview=true" : "")}", new { condition, comment });

    private static readonly object PriceAtLeastZero =
        new { kind = "Compare", column = "price", comparison = "GreaterThanOrEqual", values = new[] { "0" } };

    private static readonly object ActiveOrRetired = new { kind = "OneOf", column = "status", values = new[] { "active", "retired" } };

    /// <summary>A check of a reference on one line: its name, then what it asks in words.</summary>
    private static string[] Checks(JsonNode reference) => reference["checks"]!.AsArray()
        .Select(check => $"{check!["name"]!.GetValue<string>()}: {check["description"]!.GetValue<string>()}")
        .ToArray();

    [Fact]
    public async Task ACheckIsAddedReturnedWithTheReferenceAndDroppedByTheNameItWasGiven()
    {
        var id = await CreateProductsAsync();
        Assert.Empty(Checks(await GetAsync($"/api/references/{id}")));

        var added = await ReadAsync(await AddAsync(id, PriceAtLeastZero, comment: "Prices are never negative"), HttpStatusCode.OK);
        var second = await ReadAsync(await AddAsync(id, ActiveOrRetired), HttpStatusCode.OK);

        Assert.Equal([$"{id}__ck_1: price is at least 0"], Checks(added));
        Assert.Equal(
            [$"{id}__ck_1: price is at least 0", $"{id}__ck_2: status is one of \"active\", \"retired\""], Checks(second));
        var check = second["checks"]![0]!;
        Assert.Equal(["price"], check["columns"]!.AsArray().Select(column => column!.GetValue<string>()));
        Assert.Contains("price", check["definition"]!.GetValue<string>());
        var condition = check["condition"]!;
        Assert.Equal(
            ("Compare", "price", "GreaterThanOrEqual", "0"),
            (condition["kind"]!.GetValue<string>(), condition["column"]!.GetValue<string>(),
                condition["comparison"]!.GetValue<string>(), condition["values"]![0]!.GetValue<string>()));
        Assert.Equal(second.ToJsonString(), (await GetAsync($"/api/references/{id}")).ToJsonString());

        var history = (await GetAsync($"/api/references/{id}/definition-changes")).AsArray();
        Assert.Equal("CheckAdded", history[1]!["kind"]!.GetValue<string>());
        Assert.Equal("price is at least 0", history[1]!["detail"]!.GetValue<string>());
        Assert.Equal("Prices are never negative", history[1]!["comment"]!.GetValue<string>());

        var dropped = await ReadAsync(
            await Client.DeleteAsync($"/api/references/{id}/checks/{id}__ck_1?comment=Credits"), HttpStatusCode.OK);

        Assert.Equal([$"{id}__ck_2: status is one of \"active\", \"retired\""], Checks(dropped));
        var latest = (await GetAsync($"/api/references/{id}/definition-changes"))[0]!;
        Assert.Equal(("CheckDropped", "price is at least 0", "Credits"), (
            latest["kind"]!.GetValue<string>(), latest["detail"]!.GetValue<string>(), latest["comment"]!.GetValue<string>()));
        await AssertProblemAsync(
            await Client.DeleteAsync($"/api/references/{id}/checks/{id}__ck_1"),
            HttpStatusCode.NotFound,
            $"Reference '{id}' has no check named '{id}__ck_1'.");
    }

    [Fact]
    public async Task AddingAndDroppingCanBePreviewedByWhatTheCheckAsksAndChangeNothing()
    {
        var id = await CreateProductsAsync();
        await ReadAsync(await AddAsync(id, PriceAtLeastZero), HttpStatusCode.OK);

        var adding = await ReadAsync(await AddAsync(id, ActiveOrRetired, preview: true), HttpStatusCode.OK);
        var dropping = await ReadAsync(
            await Client.DeleteAsync($"/api/references/{id}/checks/{id}__ck_1?preview=true"), HttpStatusCode.OK);

        Assert.True(adding["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            $"Create a check on table reference.{id} that status is one of active, retired",
            adding["steps"]![0]!["description"]!.GetValue<string>());
        Assert.Equal(4, adding["steps"]!.AsArray().Count);
        Assert.True(dropping["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            $"Drop a check from table reference.{id} if it exists", dropping["steps"]![0]!["description"]!.GetValue<string>());
        Assert.Equal(4, dropping["steps"]!.AsArray().Count);
        Assert.Equal([$"{id}__ck_1: price is at least 0"], Checks(await GetAsync($"/api/references/{id}")));
    }

    [Theory]
    [InlineData("""{ }""", HttpStatusCode.BadRequest, null)]
    [InlineData("""{ "condition": { "kind": "Compare", "column": "price", "values": ["0"] } }""", HttpStatusCode.BadRequest, "needs to say how the values compare")]
    [InlineData("""{ "condition": { "kind": "Sometimes", "column": "price" } }""", HttpStatusCode.BadRequest, null)]
    [InlineData("""{ "condition": { "kind": "NotBlank" } }""", HttpStatusCode.BadRequest, "A check needs the column it is about.")]
    [InlineData("""{ "condition": { "kind": "NotBlank", "column": "colour" } }""", HttpStatusCode.BadRequest, "has no column named 'colour' for a check to be about")]
    [InlineData("""{ "condition": { "kind": "NotBlank", "column": "price" } }""", HttpStatusCode.BadRequest, "because it holds Decimal values, not text")]
    [InlineData("""{ "condition": { "kind": "Compare", "column": "price", "comparison": "LessThan", "values": ["cheap"] } }""", HttpStatusCode.BadRequest, "'cheap' is not a valid value for column 'price'")]
    [InlineData("""{ "condition": { "kind": "Between", "column": "sold_from", "values": ["2026-12-31", "2026-01-01"] } }""", HttpStatusCode.BadRequest, "needs the smaller one first")]
    [InlineData("""{ "condition": { "kind": "Compare", "column": "price", "comparison": "GreaterThanOrEqual", "values": ["0"] } }""", HttpStatusCode.Conflict, "already has the check that price is at least 0")]
    public async Task ACheckThatCannotBeIsRefusedWithTheReasonInThePreviewAndWhenAdded(
        string body, HttpStatusCode status, string? detailContains)
    {
        var id = await CreateProductsAsync();
        await ReadAsync(await AddAsync(id, PriceAtLeastZero), HttpStatusCode.OK);

        foreach (var path in new[] { $"/api/references/{id}/checks?preview=true", $"/api/references/{id}/checks" })
        {
            await AssertProblemAsync(await Client.PostAsync(path, Json(body)), status, detailContains);
        }

        Assert.Equal([$"{id}__ck_1: price is at least 0"], Checks(await GetAsync($"/api/references/{id}")));
    }

    [Fact]
    public async Task ACheckIsRefusedOverRowsThatDoNotMeetItAndKeepsSuchRowsOutInItsOwnWordsOnceItIsThere()
    {
        var id = await CreateProductsAsync(("A1", 1m, "active"), ("A2", -1m, "active"), ("A3", null, null));
        var reason =
            $"Cannot add the check that price is at least 0 to reference.{id} because 1 row does not meet it: " +
            "the row with the key \"A2\".";

        var preview = await ReadAsync(await AddAsync(id, PriceAtLeastZero, preview: true), HttpStatusCode.OK);
        Assert.False(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(reason, preview["failureReason"]!.GetValue<string>());
        await AssertProblemAsync(await AddAsync(id, PriceAtLeastZero), HttpStatusCode.Conflict, reason);
        Assert.Empty(Checks(await GetAsync($"/api/references/{id}")));

        await ReadAsync(
            await Client.PatchAsJsonAsync($"/api/references/{id}/rows", new { key = new { code = "A2" }, values = new { price = 2 } }),
            HttpStatusCode.OK);
        await ReadAsync(await AddAsync(id, PriceAtLeastZero), HttpStatusCode.OK);
        await ReadAsync(await AddAsync(id, ActiveOrRetired), HttpStatusCode.OK);

        // A row is then refused by what the check asks, and the check is not named.
        var added = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/rows", new { rows = new[] { new { code = "A4", price = -3m } } }),
            HttpStatusCode.Conflict);
        var changed = await ReadAsync(
            await Client.PatchAsJsonAsync($"/api/references/{id}/rows", new { key = new { code = "A1" }, values = new { status = "sold out" } }),
            HttpStatusCode.Conflict);
        var imported = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/rows/import", new
            {
                mode = "AddOrChange",
                csv = new { text = "code,price\nA5,4\nA6,-6\n" },
            }),
            HttpStatusCode.Conflict);

        Assert.Equal(
            $"Cannot add rows to reference.{id} because a row would not meet the check that price is at least 0.",
            added["detail"]!.GetValue<string>());
        Assert.Equal(
            $"Cannot change rows of reference.{id} because a row would not meet the check that status is one of " +
            "\"active\", \"retired\".",
            changed["detail"]!.GetValue<string>());
        Assert.Contains("would not meet the check that price is at least 0.", imported["detail"]!.GetValue<string>());
        Assert.DoesNotContain("__ck_", added["detail"]!.GetValue<string>() + imported["detail"]!.GetValue<string>());
        Assert.Equal(new[] { "A1", "A2", "A3" }, Column(await GetAsync($"/api/references/{id}/rows?sort=code"), "code"));
    }

    [Fact]
    public async Task AColumnACheckReadsIsRenamedWithItButNotDropped()
    {
        var id = await CreateProductsAsync(("A1", 1m, "active"));
        await ReadAsync(await AddAsync(id, PriceAtLeastZero), HttpStatusCode.OK);

        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/columns", new { drop = new[] { "price" } }),
            HttpStatusCode.Conflict,
            $"Column 'price' of reference '{id}' cannot be dropped because the check that price is at least 0 reads it. " +
            "Drop the check first.");

        var renamed = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/columns", new
            {
                change = new[]
                {
                    new { column = "price", to = new { name = "amount", dataKind = "Decimal", precision = 10, scale = 2 } },
                },
            }),
            HttpStatusCode.OK);

        Assert.Equal([$"{id}__ck_1: amount is at least 0"], Checks(renamed));
    }
}
