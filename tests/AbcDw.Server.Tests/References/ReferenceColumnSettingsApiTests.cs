using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Identity columns, max lengths, and precisions and scales through the API, and the plain
/// words a change is refused in when it breaks a rule of the reference.
/// </summary>
public sealed class ReferenceColumnSettingsApiTests(ApiFixture api) : ApiTests(api)
{
    /// <summary>The request that creates a reference of products keyed on an identity column.</summary>
    private static object Products(string id) => new
    {
        id,
        columns = new object[]
        {
            new { name = "id", dataKind = "Int64", isIdentity = true },
            new { name = "sku", dataKind = "String", maxLength = 8, isNullable = false },
            new { name = "price", dataKind = "Decimal", precision = 8, scale = 2 },
            new { name = "rate", dataKind = "Decimal" },
            new { name = "note", dataKind = "String" },
        },
        keyColumns = new[] { "id" },
    };

    private async Task<string> CreateProductsAsync()
    {
        var id = Unique();
        await ReadAsync(await Client.PostAsJsonAsync("/api/references", Products(id)), HttpStatusCode.Created);
        return id;
    }

    private static string Describe(JsonNode column) =>
        $"{column["name"]}:{column["dataKind"]}:identity={column["isIdentity"]}:null={column["isNullable"]}:" +
        $"{column["maxLength"]?.ToString() ?? "-"}:{column["precision"]?.ToString() ?? "-"}:{column["scale"]?.ToString() ?? "-"}";

    [Fact]
    public async Task IdentityAndSizesAreCreatedAndReadBack()
    {
        var id = Unique();

        var created = await ReadAsync(
            await Client.PostAsJsonAsync("/api/references", Products(id)), HttpStatusCode.Created);

        Assert.Equal(
            new[]
            {
                "id:Int64:identity=true:null=false:-:-:-",
                "sku:String:identity=false:null=false:8:-:-",
                "price:Decimal:identity=false:null=true:-:8:2",
                // A decimal that asks for nothing gets the default precision and scale.
                "rate:Decimal:identity=false:null=true:-:38:10",
                "note:String:identity=false:null=true:-:-:-",
            },
            created["columns"]!.AsArray().Select(column => Describe(column!)).ToArray());
        Assert.Equal(created.ToJsonString(), (await GetAsync($"/api/references/{id}")).ToJsonString());
    }

    [Fact]
    public async Task RowsOfAnIdentityKeyedReferenceAreNumberedAndChangedByTheirNumber()
    {
        var id = await CreateProductsAsync();
        var path = $"/api/references/{id}/rows";

        await ReadAsync(
            await Client.PostAsJsonAsync(path, new { rows = new[] { new { sku = "BOLT", price = "1.50" } } }),
            HttpStatusCode.OK);
        await ReadAsync(
            await Client.PostAsJsonAsync(path, new { rows = new[] { new { sku = "NUT", price = "0.25" } } }),
            HttpStatusCode.OK);
        var ids = Column(await GetAsync(path), "id");
        Assert.Equal(2, ids.Length);
        Assert.True(long.Parse(ids[1]!) > long.Parse(ids[0]!));

        await ReadAsync(
            await Client.PatchAsJsonAsync(path, new { key = new { id = ids[0] }, values = new { price = "1.75" } }),
            HttpStatusCode.OK);
        await ReadAsync(
            await Client.PostAsJsonAsync($"{path}/delete", new { key = new { id = ids[1] } }), HttpStatusCode.OK);

        var rows = await GetAsync(path);
        Assert.Equal(new[] { "BOLT" }, Column(rows, "sku"));
        Assert.Equal(new[] { "1.75" }, Column(rows, "price"));
        var history = await GetAsync($"/api/references/{id}/rows/history?key=id:{ids[0]}");
        Assert.Equal(new[] { "updated", "created" }, Column(history, "__audit_event"));
        Assert.Equal(new[] { ids[0], ids[0] }, Column(history, "id"));
    }

    [Fact]
    public async Task IdentityColumnCannotBeGivenAValue()
    {
        var id = await CreateProductsAsync();
        var path = $"/api/references/{id}/rows";
        await ReadAsync(
            await Client.PostAsJsonAsync(path, new { rows = new[] { new { sku = "BOLT" } } }), HttpStatusCode.OK);
        var key = Column(await GetAsync(path), "id")[0];

        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { rows = new[] { new { id = 100, sku = "NUT" } } }),
            HttpStatusCode.BadRequest,
            "identity column");
        await AssertProblemAsync(
            await Client.PutAsJsonAsync(path, new { rows = new[] { new { id = 100, sku = "NUT" } } }),
            HttpStatusCode.BadRequest,
            "identity column");
        await AssertProblemAsync(
            await Client.PatchAsJsonAsync(path, new { key = new { id = key }, values = new { id = 100 } }),
            HttpStatusCode.BadRequest,
            "identity column");

        Assert.Equal(new[] { key }, Column(await GetAsync(path), "id"));
    }

    [Theory]
    [InlineData("""{ "sku": "NINE CHAR" }""", "at most 8")]
    [InlineData("""{ "sku": "BOLT", "price": "1.005" }""", "3 decimal places")]
    [InlineData("""{ "sku": "BOLT", "price": 1234567 }""", "7 digits before the decimal point")]
    [InlineData("""{ "sku": "BOLT", "rate": "0.12345678901" }""", "11 decimal places")]
    public async Task ValueThatDoesNotFitItsColumnIsABadRequestThatSaysWhy(string row, string detailContains)
    {
        var id = await CreateProductsAsync();
        var path = $"/api/references/{id}/rows";

        var response = await Client.PostAsync(path, JsonContent.Create(JsonNode.Parse($$"""{ "rows": [{{row}}] }""")));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, detailContains);
        Assert.Empty((await GetAsync(path))["rows"]!.AsArray());
    }

    [Fact]
    public async Task ValueThatFitsExactlyIsKept()
    {
        var id = await CreateProductsAsync();
        var path = $"/api/references/{id}/rows";

        await ReadAsync(
            await Client.PostAsJsonAsync(path, new
            {
                rows = new[] { new { sku = "EIGHTCHR", price = "999999.99", rate = "0.1234567891" } },
            }),
            HttpStatusCode.OK);

        var rows = await GetAsync(path);
        Assert.Equal(new[] { "EIGHTCHR" }, Column(rows, "sku"));
        Assert.Equal(new[] { "999999.99" }, Column(rows, "price"));
        Assert.Equal(new[] { "0.1234567891" }, Column(rows, "rate"));
    }

    [Theory]
    [InlineData("""{ "name": "c", "dataKind": "String", "isIdentity": true }""", "identity column")]
    [InlineData("""{ "name": "c", "dataKind": "Int32", "maxLength": 10 }""", "max length")]
    [InlineData("""{ "name": "c", "dataKind": "String", "maxLength": 0 }""", "max length")]
    [InlineData("""{ "name": "c", "dataKind": "String", "maxLength": 4001 }""", "max length")]
    [InlineData("""{ "name": "c", "dataKind": "Decimal", "precision": 10 }""", "precision and a scale")]
    [InlineData("""{ "name": "c", "dataKind": "Decimal", "precision": 39, "scale": 0 }""", "precision")]
    [InlineData("""{ "name": "c", "dataKind": "Decimal", "precision": 4, "scale": 5 }""", "scale")]
    [InlineData("""{ "name": "c", "dataKind": "Int64", "precision": 4, "scale": 0 }""", "precision")]
    public async Task ColumnSettingThatBreaksARuleIsABadRequestAndNothingIsCreated(string column, string detailContains)
    {
        var id = Unique();
        var body = JsonNode.Parse(
            $$"""
            { "id": "{{id}}", "columns": [{ "name": "code", "dataKind": "String" }, {{column}}], "keyColumns": ["code"] }
            """);

        var response = await Client.PostAsync("/api/references", JsonContent.Create(body));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, detailContains);
        await AssertProblemAsync(await Client.GetAsync($"/api/references/{id}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TextKeyThatIsTooLongToIndexAndASecondIdentityColumnAreBadRequests()
    {
        var id = Unique();

        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/references", new
            {
                id,
                columns = new[] { new { name = "code", dataKind = "String", maxLength = 451 } },
                keyColumns = new[] { "code" },
            }),
            HttpStatusCode.BadRequest,
            "at most 450");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/references", new
            {
                id,
                columns = new[]
                {
                    new { name = "id", dataKind = "Int64", isIdentity = true },
                    new { name = "serial", dataKind = "Int32", isIdentity = true },
                },
                keyColumns = new[] { "id" },
            }),
            HttpStatusCode.BadRequest,
            "identity columns");

        await AssertProblemAsync(await Client.GetAsync($"/api/references/{id}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AddedColumnCanHaveASizeButCannotBeAnIdentityColumn()
    {
        var id = await CreateProductsAsync();
        var path = $"/api/references/{id}/columns";

        var altered = await ReadAsync(
            await Client.PostAsJsonAsync(path, new
            {
                add = new object[]
                {
                    new { name = "colour", dataKind = "String", maxLength = 10 },
                    new { name = "weight", dataKind = "Decimal", precision = 9, scale = 3 },
                },
            }),
            HttpStatusCode.OK);
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { add = new[] { new { name = "serial", dataKind = "Int64", isIdentity = true } } }),
            HttpStatusCode.BadRequest,
            "identity column");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(path, new { add = new[] { new { name = "stock", dataKind = "Int32", maxLength = 5 } } }),
            HttpStatusCode.BadRequest,
            "max length");

        var columns = altered["columns"]!.AsArray().Select(column => Describe(column!)).ToArray();
        Assert.Contains("colour:String:identity=false:null=true:10:-:-", columns);
        Assert.Contains("weight:Decimal:identity=false:null=true:-:9:3", columns);
        Assert.Equal(7, (await GetAsync($"/api/references/{id}"))["columns"]!.AsArray().Count);
    }

    // Refusals in plain words

    [Fact]
    public async Task RowThatRepeatsAKeyIsAConflictThatNamesTheKey()
    {
        var id = await CreateCountriesAsync();
        await AddCountriesAsync(id, ("NO", "Norway", 1));
        var path = $"/api/references/{id}/rows";

        var added = await Client.PostAsJsonAsync(path, new { rows = new[] { new { code = "NO", label = "Again" } } });
        var changed = await Client.PatchAsJsonAsync(path, new { key = new { code = "NO" }, values = new { code = "NO" } });

        var problem = await ReadAsync(added, HttpStatusCode.Conflict);
        Assert.Equal(
            $"Cannot add rows to reference.{id} because a row would have the same key (code) as another row.",
            problem["detail"]!.GetValue<string>());
        // Setting a key to what it is already repeats nothing.
        await ReadAsync(changed, HttpStatusCode.OK);
    }

    [Fact]
    public async Task ChangingAKeyToOneThatIsTakenIsAConflictThatNamesTheKey()
    {
        var id = await CreateCountriesAsync();
        await AddCountriesAsync(id, ("NO", "Norway", 1), ("SE", "Sweden", 2));

        var response = await Client.PatchAsJsonAsync(
            $"/api/references/{id}/rows", new { key = new { code = "NO" }, values = new { code = "SE" } });

        await AssertProblemAsync(response, HttpStatusCode.Conflict, $"Cannot change rows of reference.{id} because");
        await AssertProblemAsync(response, HttpStatusCode.Conflict, "the same key (code)");
    }

    [Fact]
    public async Task RemovingARowThatAnotherTableRefersToIsAConflictThatNamesThatTable()
    {
        var id = await CreateCountriesAsync();
        await AddCountriesAsync(id, ("NO", "Norway", 1), ("SE", "Sweden", 2));
        var cities = new SqlObjectName("warehouse", Unique("cities"));
        var foreignKey = Unique("fk");
        await Api.Sql.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = cities,
            Columns = [new SqlColumn { Name = new("country"), DataKind = SqlDataKind.String }],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = foreignKey,
                    Columns = [new("country")],
                    ReferencedTable = ReferenceData.TableOf(id),
                    ReferencedColumns = [new("code")],
                },
            ],
        }));
        await Api.Sql.ExecuteAsync(new InsertRowsCommand(cities, [new("country")], [["NO"]]));
        var path = $"/api/references/{id}/rows";

        var removed = await Client.PostAsJsonAsync($"{path}/delete", new { key = new { code = "NO" } });
        var renamed = await Client.PatchAsJsonAsync(path, new { key = new { code = "NO" }, values = new { code = "NOR" } });

        var problem = await ReadAsync(removed, HttpStatusCode.Conflict);
        Assert.Equal(
            $"Cannot remove rows of reference.{id} because rows of {cities.Schema}.{cities.Name} " +
            $"refer to them (foreign key '{foreignKey}').",
            problem["detail"]!.GetValue<string>());
        await AssertProblemAsync(renamed, HttpStatusCode.Conflict, "refer to them");
        Assert.Equal(new[] { "NO", "SE" }, Column(await GetAsync(path), "code"));

        // A row that nothing refers to can still go.
        await ReadAsync(
            await Client.PostAsJsonAsync($"{path}/delete", new { key = new { code = "SE" } }), HttpStatusCode.OK);
    }
}
