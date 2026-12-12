using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>Giving a reference foreign keys to other references and taking them away through the API.</summary>
public sealed class ReferenceForeignKeyApiTests(ApiFixture api) : ApiTests(api)
{
    private static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");

    /// <summary>A reference of regions keyed on a <c>code</c> of at most 10 characters.</summary>
    private async Task<string> CreateRegionsAsync(params string[] codes)
    {
        var id = Unique("reg");
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/references", new
            {
                id,
                columns = new object[]
                {
                    new { name = "code", dataKind = "String", isNullable = false, maxLength = 10 },
                    new { name = "label", dataKind = "String", maxLength = 60 },
                },
                keyColumns = new[] { "code" },
            }),
            HttpStatusCode.Created);
        if (codes.Length > 0)
        {
            var rows = codes.Select(code => new { code });
            await ReadAsync(await Client.PostAsJsonAsync($"/api/references/{id}/rows", new { rows }), HttpStatusCode.OK);
        }

        return id;
    }

    /// <summary>
    /// A reference of products keyed on <c>code</c>, with two columns that can refer to a
    /// region, and a label, notes, and a rank that cannot.
    /// </summary>
    private async Task<string> CreateProductsAsync(params (string Code, string? Region)[] products)
    {
        var id = Unique("prod");
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/references", new
            {
                id,
                columns = new object[]
                {
                    new { name = "code", dataKind = "String", isNullable = false, maxLength = 10 },
                    new { name = "region", dataKind = "String", maxLength = 10 },
                    new { name = "made_in", dataKind = "String", maxLength = 10 },
                    new { name = "label", dataKind = "String", maxLength = 60 },
                    new { name = "notes", dataKind = "String" },
                    new { name = "rank", dataKind = "Int32" },
                },
                keyColumns = new[] { "code" },
            }),
            HttpStatusCode.Created);
        if (products.Length > 0)
        {
            var rows = products.Select(product => new { code = product.Code, region = product.Region });
            await ReadAsync(await Client.PostAsJsonAsync($"/api/references/{id}/rows", new { rows }), HttpStatusCode.OK);
        }

        return id;
    }

    private Task<HttpResponseMessage> AddAsync(string id, string column, string referenced, bool preview = false) =>
        Client.PostAsJsonAsync(
            $"/api/references/{id}/foreign-keys{(preview ? "?preview=true" : "")}",
            new { columns = new[] { column }, referencedReference = referenced });

    /// <summary>A foreign key of a reference on one line: its name, its columns, and what they refer to.</summary>
    private static string[] ForeignKeys(JsonNode reference) => reference["foreignKeys"]!.AsArray()
        .Select(foreignKey =>
            $"{foreignKey!["name"]!.GetValue<string>()}: " +
            string.Join(", ", foreignKey["columns"]!.AsArray().Select(column => column!.GetValue<string>())) +
            $" -> {foreignKey["referencedReference"]?.GetValue<string>() ?? "no reference"} (" +
            string.Join(", ", foreignKey["referencedColumns"]!.AsArray().Select(column => column!.GetValue<string>())) +
            ")")
        .ToArray();

    [Fact]
    public async Task AForeignKeyIsAddedReturnedWithTheReferenceAndDroppedByTheNameItWasGiven()
    {
        var regions = await CreateRegionsAsync();
        var id = await CreateProductsAsync();
        Assert.Empty(ForeignKeys(await GetAsync($"/api/references/{id}")));

        // The request names no foreign key: the answer says what the reference called it.
        var added = await ReadAsync(await AddAsync(id, "region", regions), HttpStatusCode.OK);
        var second = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/foreign-keys", new
            {
                columns = new[] { "made_in" },
                referencedReference = regions,
                referencedColumns = new[] { "code" },
            }),
            HttpStatusCode.OK);

        Assert.Equal([$"{id}__fk_1: region -> {regions} (code)"], ForeignKeys(added));
        Assert.Equal(
            [$"{id}__fk_1: region -> {regions} (code)", $"{id}__fk_2: made_in -> {regions} (code)"], ForeignKeys(second));
        Assert.Equal($"reference.{regions}", second["foreignKeys"]![0]!["referencedTable"]!.GetValue<string>());
        Assert.False(second["foreignKeys"]![0]!["cascadesDeletes"]!.GetValue<bool>());
        Assert.Equal(6, second["columns"]!.AsArray().Count);
        Assert.Empty(second["indexes"]!.AsArray());
        Assert.Equal(second.ToJsonString(), (await GetAsync($"/api/references/{id}")).ToJsonString());
        Assert.Empty(ForeignKeys(await GetAsync($"/api/references/{regions}")));

        var dropped = await ReadAsync(
            await Client.DeleteAsync($"/api/references/{id}/foreign-keys/{id}__fk_1"), HttpStatusCode.OK);

        Assert.Equal([$"{id}__fk_2: made_in -> {regions} (code)"], ForeignKeys(dropped));
        await AssertProblemAsync(
            await Client.DeleteAsync($"/api/references/{id}/foreign-keys/{id}__fk_1"),
            HttpStatusCode.NotFound,
            $"Reference '{id}' has no foreign key named '{id}__fk_1'.");
    }

    [Fact]
    public async Task AddingAndDroppingCanBePreviewedByWhatTheForeignKeyRunsBetweenAndChangeNothing()
    {
        var regions = await CreateRegionsAsync();
        var id = await CreateProductsAsync();
        await ReadAsync(await AddAsync(id, "region", regions), HttpStatusCode.OK);

        var adding = await ReadAsync(await AddAsync(id, "made_in", regions, preview: true), HttpStatusCode.OK);
        var dropping = await ReadAsync(
            await Client.DeleteAsync($"/api/references/{id}/foreign-keys/{id}__fk_1?preview=true"), HttpStatusCode.OK);

        // The steps tell a foreign key by its columns. Its name is in the SQL, where the database
        // needs it. The two steps after it record the change in the history of the reference's definition.
        Assert.True(adding["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            $"Create a foreign key from made_in of table reference.{id} to code of table reference.{regions}",
            adding["steps"]![0]!["description"]!.GetValue<string>());
        Assert.Equal(3, adding["steps"]!.AsArray().Count);
        Assert.Contains(
            adding["steps"]![0]!["statements"]!.AsArray(), statement => statement!.GetValue<string>().Contains($"{id}__fk_2"));
        Assert.True(dropping["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            $"Drop a foreign key from table reference.{id} if it exists",
            dropping["steps"]![0]!["description"]!.GetValue<string>());
        Assert.Equal(3, dropping["steps"]!.AsArray().Count);
        Assert.Equal([$"{id}__fk_1: region -> {regions} (code)"], ForeignKeys(await GetAsync($"/api/references/{id}")));
    }

    [Theory]
    [InlineData("""{ }""", HttpStatusCode.BadRequest, "needs a reference to refer to")]
    [InlineData("""{ "columns": ["made_in"] }""", HttpStatusCode.BadRequest, "needs a reference to refer to")]
    [InlineData("""{ "referencedReference": "REGIONS" }""", HttpStatusCode.BadRequest, "needs one column for each column of its key (code), not 0 columns")]
    [InlineData("""{ "columns": ["made_in", "label"], "referencedReference": "REGIONS" }""", HttpStatusCode.BadRequest, "needs one column for each column of its key (code), not 2 columns")]
    [InlineData("""{ "columns": ["colour"], "referencedReference": "REGIONS" }""", HttpStatusCode.BadRequest, "has no column named 'colour' to refer to reference")]
    [InlineData("""{ "columns": ["notes"], "referencedReference": "REGIONS" }""", HttpStatusCode.BadRequest, "it holds text of any length and 'code' holds at most 10 characters. Give the column a max length of 10 first.")]
    [InlineData("""{ "columns": ["label"], "referencedReference": "REGIONS" }""", HttpStatusCode.BadRequest, "it holds at most 60 characters and 'code' holds at most 10. Both must hold text of the same length.")]
    [InlineData("""{ "columns": ["rank"], "referencedReference": "REGIONS" }""", HttpStatusCode.BadRequest, "it holds Int32 values and 'code' holds String values. Both must hold the same kind of value.")]
    [InlineData("""{ "columns": ["made_in"], "referencedReference": "REGIONS", "referencedColumns": ["label"] }""", HttpStatusCode.BadRequest, "refers to its key, which is code, and not to label")]
    [InlineData("""{ "columns": ["made_in"], "referencedReference": "PRODUCTS" }""", HttpStatusCode.BadRequest, "cannot refer to itself. A foreign key refers to the key of another reference.")]
    [InlineData("""{ "columns": ["made_in"], "referencedReference": "not a name" }""", HttpStatusCode.BadRequest, "The reference ID 'not a name' must be")]
    [InlineData("""{ "columns": ["made_in"], "referencedReference": "nowhere" }""", HttpStatusCode.Conflict, "Reference 'nowhere', which reference")]
    [InlineData("""{ "columns": ["region"], "referencedReference": "REGIONS" }""", HttpStatusCode.Conflict, "already has a foreign key from region to reference")]
    public async Task AForeignKeyThatCannotBeIsRefusedWithTheReasonInThePreviewAndWhenAdded(
        string body, HttpStatusCode status, string? detailContains)
    {
        var regions = await CreateRegionsAsync();
        var id = await CreateProductsAsync();
        await ReadAsync(await AddAsync(id, "region", regions), HttpStatusCode.OK);
        body = body.Replace("REGIONS", regions).Replace("PRODUCTS", id);

        foreach (var path in new[] { $"/api/references/{id}/foreign-keys?preview=true", $"/api/references/{id}/foreign-keys" })
        {
            await AssertProblemAsync(await Client.PostAsync(path, Json(body)), status, detailContains);
        }

        Assert.Equal([$"{id}__fk_1: region -> {regions} (code)"], ForeignKeys(await GetAsync($"/api/references/{id}")));
    }

    [Fact]
    public async Task AForeignKeyIsRefusedOverRowsThatReferToNothingAndKeepsSuchRowsOutOnceItIsThere()
    {
        var regions = await CreateRegionsAsync("north", "south");
        var id = await CreateProductsAsync(("A1", "north"), ("A2", "east"), ("A3", null));
        var reason =
            $"Cannot create a foreign key from region of table reference.{id} to code of table reference.{regions} " +
            $"because rows of reference.{id} refer to rows of reference.{regions} that do not exist.";

        // The preview says so before anything is tried, in the same words as the refusal.
        var preview = await ReadAsync(await AddAsync(id, "region", regions, preview: true), HttpStatusCode.OK);
        Assert.False(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(reason, preview["failureReason"]!.GetValue<string>());
        await AssertProblemAsync(await AddAsync(id, "region", regions), HttpStatusCode.Conflict, reason);
        Assert.Empty(ForeignKeys(await GetAsync($"/api/references/{id}")));

        // Once every row refers to a region that is there, or to none, the foreign key is made.
        await ReadAsync(
            await Client.PatchAsJsonAsync($"/api/references/{id}/rows", new
            {
                key = new { code = "A2" },
                values = new { region = "south" },
            }),
            HttpStatusCode.OK);
        await ReadAsync(await AddAsync(id, "region", regions), HttpStatusCode.OK);

        // A row is then refused on either side by the columns, and the foreign key is not named.
        var added = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/rows", new { rows = new[] { new { code = "A4", region = "east" } } }),
            HttpStatusCode.Conflict);
        var changed = await ReadAsync(
            await Client.PatchAsJsonAsync($"/api/references/{id}/rows", new
            {
                key = new { code = "A3" },
                values = new { region = "west" },
            }),
            HttpStatusCode.Conflict);
        var removed = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{regions}/rows/delete", new { key = new { code = "north" } }),
            HttpStatusCode.Conflict);

        Assert.Equal(
            $"Cannot add rows to reference.{id} because a row would refer, through region, to a row of " +
            $"reference.{regions} that does not exist.",
            added["detail"]!.GetValue<string>());
        Assert.Equal(
            $"Cannot change rows of reference.{id} because a row would refer, through region, to a row of " +
            $"reference.{regions} that does not exist.",
            changed["detail"]!.GetValue<string>());
        Assert.Equal(
            $"Cannot remove rows of reference.{regions} because rows of reference.{id} refer to them through region.",
            removed["detail"]!.GetValue<string>());
        Assert.Equal(new[] { "A1", "A2", "A3" }, Column(await GetAsync($"/api/references/{id}/rows?sort=code"), "code"));
        Assert.Equal(new[] { "north", "south" }, Column(await GetAsync($"/api/references/{regions}/rows?sort=code"), "code"));

        // A row that refers to nothing, and a region that nothing refers to, are as free as before.
        await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/rows", new { rows = new[] { new { code = "A5", region = (string?)null } } }),
            HttpStatusCode.OK);
        await ReadAsync(
            await Client.PatchAsJsonAsync($"/api/references/{id}/rows", new
            {
                key = new { code = "A2" },
                values = new { region = "north" },
            }),
            HttpStatusCode.OK);
        await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{regions}/rows/delete", new { key = new { code = "south" } }),
            HttpStatusCode.OK);
    }

    [Fact]
    public async Task AnImportIsRefusedAsAWholeWhenARowWouldReferToNothingOrARowThatIsReferredToWouldGo()
    {
        var regions = await CreateRegionsAsync("north", "south");
        var id = await CreateProductsAsync(("A1", "north"));
        await ReadAsync(await AddAsync(id, "region", regions), HttpStatusCode.OK);

        var referring = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/rows/import", new
            {
                mode = "Add",
                csv = new { text = "code,region\nA2,south\nA3,east\n" },
            }),
            HttpStatusCode.Conflict);
        var replacing = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{regions}/rows/import", new
            {
                mode = "Replace",
                csv = new { text = "code,label\nsouth,South\nwest,West\n" },
            }),
            HttpStatusCode.Conflict);

        Assert.Contains(
            $"a row would refer, through region, to a row of reference.{regions} that does not exist.",
            referring["detail"]!.GetValue<string>());
        Assert.Contains(
            $"because rows of reference.{id} refer to them through region.", replacing["detail"]!.GetValue<string>());
        Assert.DoesNotContain("__fk_", referring["detail"]!.GetValue<string>() + replacing["detail"]!.GetValue<string>());
        Assert.Equal(new[] { "A1" }, Column(await GetAsync($"/api/references/{id}/rows"), "code"));
        Assert.Equal(new[] { "north", "south" }, Column(await GetAsync($"/api/references/{regions}/rows?sort=code"), "code"));
    }

    [Fact]
    public async Task AReferenceThatAnotherRefersToIsNotDroppedUntilTheForeignKeyIs()
    {
        var regions = await CreateRegionsAsync();
        var id = await CreateProductsAsync();
        await ReadAsync(await AddAsync(id, "region", regions), HttpStatusCode.OK);
        var reason =
            $"Reference '{regions}' cannot be dropped because reference '{id}' (through region) refers to it. " +
            "Drop that foreign key first.";

        await AssertProblemAsync(
            await Client.DeleteAsync($"/api/references/{regions}?preview=true"), HttpStatusCode.Conflict, reason);
        await AssertProblemAsync(await Client.DeleteAsync($"/api/references/{regions}"), HttpStatusCode.Conflict, reason);
        await GetAsync($"/api/references/{regions}");

        await ReadAsync(await Client.DeleteAsync($"/api/references/{id}/foreign-keys/{id}__fk_1"), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/references/{regions}")).StatusCode);
    }

    [Fact]
    public async Task TheColumnsOfAForeignKeyAreNotDroppedOrResizedOnEitherSideUntilItIsDropped()
    {
        var regions = await CreateRegionsAsync();
        var id = await CreateProductsAsync();
        await ReadAsync(await AddAsync(id, "region", regions), HttpStatusCode.OK);
        object Resized(string name, bool isNullable) => new
        {
            change = new[] { new { column = name, to = new { name, dataKind = "String", isNullable, maxLength = 20 } } },
        };

        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/columns", new { drop = new[] { "region" } }),
            HttpStatusCode.Conflict,
            $"Cannot drop columns of reference.{id} that an index or foreign key uses: region.");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/columns", Resized("region", isNullable: true)),
            HttpStatusCode.Conflict,
            $"Column 'region' of reference.{id} cannot change its kind or size because it is part of a foreign key " +
            $"that refers to reference.{regions}.");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"/api/references/{regions}/columns", Resized("code", isNullable: false)),
            HttpStatusCode.Conflict,
            $"Column 'code' of reference.{regions} cannot change its kind or size because a foreign key of " +
            $"reference.{id} refers to it.");

        await ReadAsync(await Client.DeleteAsync($"/api/references/{id}/foreign-keys/{id}__fk_1"), HttpStatusCode.OK);
        var altered = await ReadAsync(
            await Client.PostAsJsonAsync($"/api/references/{id}/columns", new { drop = new[] { "region" } }), HttpStatusCode.OK);
        Assert.Equal(5, altered["columns"]!.AsArray().Count);
    }

    [Fact]
    public async Task AReferenceIsCreatedWithoutForeignKeysAndAMissingOneHasNoneToChange()
    {
        var regions = await CreateRegionsAsync();
        var id = Unique();
        var withForeignKeys = $$"""
            {
              "id": "{{id}}",
              "columns": [
                { "name": "code", "dataKind": "String", "isNullable": false, "maxLength": 10 },
                { "name": "region", "dataKind": "String", "maxLength": 10 }
              ],
              "keyColumns": ["code"],
              "foreignKeys": [{ "columns": ["region"], "referencedReference": "{{regions}}" }]
            }
            """;

        await AssertProblemAsync(
            await Client.PostAsync("/api/references", Json(withForeignKeys)),
            HttpStatusCode.BadRequest,
            $"Reference '{id}' is created without foreign keys. They are added to it once it exists.");
        await AssertProblemAsync(await Client.GetAsync($"/api/references/{id}"), HttpStatusCode.NotFound);

        await AssertProblemAsync(await AddAsync(id, "region", regions), HttpStatusCode.NotFound, $"Reference '{id}' does not exist.");
        await AssertProblemAsync(
            await AddAsync(id, "region", regions, preview: true), HttpStatusCode.NotFound, $"Reference '{id}' does not exist.");
        await AssertProblemAsync(
            await Client.DeleteAsync($"/api/references/{id}/foreign-keys/{id}__fk_1"),
            HttpStatusCode.NotFound,
            $"Reference '{id}' does not exist.");
    }
}
