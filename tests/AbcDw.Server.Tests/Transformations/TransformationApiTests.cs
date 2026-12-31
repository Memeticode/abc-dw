using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using AbcDw.Engine.Postgres;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Transformations and refresh runs through the API, and what the host does with runs by
/// itself. One run runs at a time in a database, so every test that refreshes in the shared
/// database is in this one class, whose tests run one after another.
/// </summary>
public sealed class TransformationApiTests(ApiFixture api) : ApiTests(api)
{
    private const string NoUser = ApiFixture.UserName;

    private static readonly SqlColumnName[] OrderColumns = [new("order_id"), new("customer"), new("amount")];

    /// <summary>A data source with a dataset <c>orders</c> of three orders, and the name of the dataset's view as SQL writes it.</summary>
    private async Task<string> CreateOrdersAsync()
    {
        var source = new DataSource { Id = Unique("erp") };
        var databases = new DatabaseSourceController(Api.Sql);
        await databases.CreateAsync(source);
        var table = new SqlObjectName(Unique("landed"), "orders");
        await Api.Sql.ExecuteAsync(new CreateSchemaCommand(table.Schema));
        await Api.Sql.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("customer"), DataKind = SqlDataKind.String, MaxLength = 40, IsNullable = false },
                new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 },
            ],
            KeyColumns = [new("order_id")],
        }));
        await Api.Sql.ExecuteAsync(new InsertRowsCommand(
            table, OrderColumns, [[1L, "acme", 10.5m], [2L, "globex", 20m], [3L, "acme", null]]));
        await databases.RegisterAsync(source.Id, "orders", table, OrderColumns);
        return $"source_{source.Id}.orders";
    }

    private static object Sales(string id, string dataset, string? name = null, string? where = null) => new
    {
        id,
        name,
        sql = $"SELECT order_id, customer, amount FROM {dataset}{where}",
        columns = new object[]
        {
            new { name = "order_id", dataKind = "Int64" },
            new { name = "customer", dataKind = "String", isNullable = false, maxLength = 40 },
            new { name = "amount", dataKind = "Decimal", precision = 12, scale = 2 },
        },
        mergeKeyColumns = new[] { "order_id" },
    };

    private async Task<(string Id, string Dataset)> RegisterSalesAsync()
    {
        var dataset = await CreateOrdersAsync();
        var id = Unique("sales");
        await ReadAsync(await Client.PostAsJsonAsync("/api/transformations", Sales(id, dataset)), HttpStatusCode.Created);
        return (id, dataset);
    }

    /// <summary>Reads a run until it is no longer running, which the host sees to after it has answered.</summary>
    private async Task<JsonNode> ReadOnceEndedAsync(HttpClient client, string runId)
    {
        for (var attempt = 0; attempt < 300; attempt++)
        {
            var run = await ReadAsync(await client.GetAsync($"/api/refreshes/{runId}"), HttpStatusCode.OK);
            if (run["status"]!.GetValue<string>() != "Running")
            {
                return run;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"Run {runId} is still running.");
    }

    private static string StatusOf(JsonNode node) => node["status"]!.GetValue<string>();

    [Fact]
    public async Task ATransformationIsLookedAtPreviewedRegisteredAndRead()
    {
        var dataset = await CreateOrdersAsync();
        var id = Unique("sales");

        var inspection = await ReadAsync(
            await Client.PostAsJsonAsync("/api/transformations/inspect", new { sql = $"SELECT order_id, amount FROM {dataset}" }),
            HttpStatusCode.OK);
        var preview = await ReadAsync(
            await Client.PostAsJsonAsync("/api/transformations?preview=true", Sales(id, dataset)), HttpStatusCode.OK);
        var missing = await Client.GetAsync($"/api/transformations/{id}");
        var faultySql = $"SELECT order_id, no_such_column FROM {dataset}";
        var faulty = await ReadAsync(
            await Client.PostAsJsonAsync("/api/transformations/inspect", new { sql = faultySql }), HttpStatusCode.Conflict);
        var created = await ReadAsync(
            await Client.PostAsJsonAsync("/api/transformations", Sales(id, dataset, name: "Sales")), HttpStatusCode.Created);
        var read = await ReadAsync(await Client.GetAsync($"/api/transformations/{id}"), HttpStatusCode.OK);
        var list = await ReadAsync(await Client.GetAsync("/api/transformations"), HttpStatusCode.OK);
        var twice = await Client.PostAsJsonAsync("/api/transformations", Sales(id, dataset));

        // SQL the database cannot read is answered with the place of the fault, to mark it where it was written.
        Assert.Equal(
            "no_such_column",
            faultySql.Substring(faulty["position"]!.GetValue<int>(), faulty["length"]!.GetValue<int>()));
        Assert.StartsWith("The query is not valid: ", faulty["detail"]!.GetValue<string>());

        Assert.Equal(["order_id", "amount"], inspection["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>()));
        var reads = Assert.Single(inspection["reads"]!.AsArray())!;
        Assert.Equal(("SourceDataset", "orders"), (reads["kind"]!.GetValue<string>(), reads["id"]!.GetValue<string>()));

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal("Share lock abcdw_refresh until the batch ends", preview["steps"]![0]!["description"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        Assert.Equal((id, "Sales", 1), (created["id"]!.GetValue<string>(), created["name"]!.GetValue<string>(), created["revision"]!.GetValue<int>()));
        Assert.Equal(created.ToJsonString(), read.ToJsonString());
        Assert.Equal("warehouse", read["table"]!["schema"]!.GetValue<string>());
        Assert.Empty(read["problems"]!.AsArray());
        Assert.Empty(read["readBy"]!.AsArray());
        Assert.Null(read["publication"]);
        Assert.Contains(list.AsArray(), each => each!["id"]!.GetValue<string>() == id);
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
    }

    [Fact]
    public async Task ATransformationIsRegisteredReadAndChangedWithIncrementalSql()
    {
        var dataset = await CreateOrdersAsync();
        var id = Unique("sales");
        var path = $"/api/transformations/{id}";
        var tagged = $"SELECT order_id, customer, amount FROM {dataset} {{incremental}}";
        string Piece(string comparison) =>
            $"WHERE order_id {comparison} (SELECT COALESCE(MAX(held.order_id), 0) FROM warehouse.{id} held)";
        object Incremental(params object[] incremental) => new
        {
            id,
            sql = tagged,
            columns = new object[]
            {
                new { name = "order_id", dataKind = "Int64" },
                new { name = "customer", dataKind = "String", isNullable = false, maxLength = 40 },
                new { name = "amount", dataKind = "Decimal", precision = 12, scale = 2 },
            },
            mergeKeyColumns = new[] { "order_id" },
            incremental,
        };

        // SQL with a tag is looked at as its full query, and a tag needs its piece.
        var inspection = await ReadAsync(
            await Client.PostAsJsonAsync("/api/transformations/inspect", new { sql = tagged }), HttpStatusCode.OK);
        var unreadable = await ReadAsync(
            await Client.PostAsJsonAsync("/api/transformations/inspect", new { sql = $"SELECT 1 AS one {{incremental[x]}}" }),
            HttpStatusCode.BadRequest);
        var untold = await ReadAsync(await Client.PostAsJsonAsync("/api/transformations", Incremental()), HttpStatusCode.BadRequest);

        var created = await ReadAsync(
            await Client.PostAsJsonAsync("/api/transformations", Incremental(new { sql = Piece(">=") })), HttpStatusCode.Created);
        var read = await ReadAsync(await Client.GetAsync(path), HttpStatusCode.OK);
        var changed = await ReadAsync(
            await Client.PutAsJsonAsync(path, Incremental(new { name = (string?)null, sql = Piece(">") })), HttpStatusCode.OK);
        var revisions = await ReadAsync(await Client.GetAsync($"{path}/revisions"), HttpStatusCode.OK);

        // A caller that knows nothing of incremental SQL sends the SQL without its pieces, and is told so.
        var halfway = await ReadAsync(
            await Client.PutAsJsonAsync(path, Sales(id, dataset, where: " {incremental}")), HttpStatusCode.BadRequest);
        var plain = await ReadAsync(await Client.PutAsJsonAsync(path, Sales(id, dataset)), HttpStatusCode.OK);

        Assert.Equal(["order_id", "customer", "amount"], inspection["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>()));
        Assert.StartsWith("'{incremental[x]}' is not a tag that can be read. ", unreadable["detail"]!.GetValue<string>());
        Assert.StartsWith($"The SQL of transformation '{id}' has the tag {{incremental}}, ", untold["detail"]!.GetValue<string>());

        Assert.Equal(tagged, created["sql"]!.GetValue<string>());
        var piece = Assert.Single(created["incremental"]!.AsArray())!;
        Assert.Null(piece["name"]);
        Assert.Equal(Piece(">="), piece["sql"]!.GetValue<string>());
        Assert.Equal(
            $"SELECT order_id, customer, amount FROM {dataset} \n{Piece(">=")}", created["incrementalSql"]!.GetValue<string>());
        Assert.Equal(created.ToJsonString(), read.ToJsonString());
        Assert.Empty(read["problems"]!.AsArray());

        // Its own table is nothing it reads, as far as what it depends on goes.
        Assert.Equal("SourceDataset", Assert.Single(read["reads"]!.AsArray())!["kind"]!.GetValue<string>());

        Assert.Equal(2, changed["revision"]!.GetValue<int>());
        Assert.Equal(Piece(">"), changed["incremental"]![0]!["sql"]!.GetValue<string>());
        Assert.Equal(
            [Piece(">"), Piece(">=")],
            revisions.AsArray().Select(revision => revision!["incremental"]![0]!["sql"]!.GetValue<string>()));

        Assert.StartsWith($"The SQL of transformation '{id}' has the tag {{incremental}}, ", halfway["detail"]!.GetValue<string>());
        Assert.Equal(3, plain["revision"]!.GetValue<int>());
        Assert.Empty(plain["incremental"]!.AsArray());
        Assert.Null(plain["incrementalSql"]);
        Assert.Empty(plain["problems"]!.AsArray());
    }

    [Fact]
    public async Task TheTwoQueriesOfSqlWithTagsAreGivenBeforeItIsRegisteredAndTheIncrementalOneIsRunOnceItIs()
    {
        var dataset = await CreateOrdersAsync();
        var id = Unique("sales");
        var tagged = $"SELECT order_id, customer, amount FROM {dataset} {{incremental}}";
        var incremental = new object[] { new { sql = $"WHERE order_id > (SELECT COALESCE(MAX(held.order_id), 1) FROM warehouse.{id} held)" } };
        var columns = new object[]
        {
            new { name = "order_id", dataKind = "Int64" },
            new { name = "customer", dataKind = "String", isNullable = false, maxLength = 40 },
            new { name = "amount", dataKind = "Decimal", precision = 12, scale = 2 },
        };

        var inspection = await ReadAsync(
            await Client.PostAsJsonAsync("/api/transformations/inspect", new { sql = tagged, incremental }), HttpStatusCode.OK);
        var unplaced = await ReadAsync(
            await Client.PostAsJsonAsync(
                "/api/transformations/inspect", new { sql = $"SELECT order_id FROM {dataset}", incremental }),
            HttpStatusCode.BadRequest);
        var early = await ReadAsync(
            await Client.PostAsJsonAsync(
                "/api/transformations/inspect/rows", new { id, sql = tagged, incremental, incrementalQuery = true }),
            HttpStatusCode.Conflict);
        await ReadAsync(
            await Client.PostAsJsonAsync(
                "/api/transformations", new { id, sql = tagged, incremental, columns, mergeKeyColumns = new[] { "order_id" } }),
            HttpStatusCode.Created);
        var read = await ReadAsync(await Client.GetAsync($"/api/transformations/{id}"), HttpStatusCode.OK);
        var rows = await ReadAsync(
            await Client.PostAsJsonAsync(
                "/api/transformations/inspect/rows", new { id, sql = tagged, incremental, incrementalQuery = true }),
            HttpStatusCode.OK);
        var fullRows = await ReadAsync(
            await Client.PostAsJsonAsync("/api/transformations/inspect/rows", new { sql = tagged }), HttpStatusCode.OK);

        // The full query has blanks where the tag was, and the incremental query has the piece there.
        Assert.Equal(tagged.Replace("{incremental}", new string(' ', 13)), inspection["fullSql"]!.GetValue<string>());
        Assert.EndsWith($"FROM {dataset} \nWHERE order_id > (SELECT COALESCE(MAX(held.order_id), 1) FROM warehouse.{id} held)", inspection["incrementalSql"]!.GetValue<string>());
        Assert.Equal(3, inspection["columns"]!.AsArray().Count);
        Assert.StartsWith(
            "The transformation has incremental SQL for the tag {incremental}, which its SQL does not have. ",
            unplaced["detail"]!.GetValue<string>());
        Assert.Contains("which is there once the transformation is registered", early["detail"]!.GetValue<string>());
        Assert.Equal(inspection["fullSql"]!.GetValue<string>(), read["fullSql"]!.GetValue<string>());
        Assert.Equal(inspection["incrementalSql"]!.GetValue<string>(), read["incrementalSql"]!.GetValue<string>());

        // Its table holds nothing yet, so the piece compares with 1: two of the three orders come after it.
        Assert.Equal(2, rows["totalRowCount"]!.GetValue<long>());
        Assert.Equal(3, fullRows["totalRowCount"]!.GetValue<long>());
    }

    /// <summary>The sales of a dataset with an identity key of the name given, or without one.</summary>
    private static object KeyedSales(string id, string dataset, string? identityColumn) => new
    {
        id,
        sql = $"SELECT order_id, customer, amount FROM {dataset}",
        columns = new object[]
        {
            new { name = "order_id", dataKind = "Int64" },
            new { name = "customer", dataKind = "String", isNullable = false, maxLength = 40 },
            new { name = "amount", dataKind = "Decimal", precision = 12, scale = 2 },
        },
        mergeKeyColumns = new[] { "order_id" },
        identityColumn,
    };

    [Fact]
    public async Task ATransformationIsGivenAnIdentityKeyWhenItIsRegisteredOrLaterAndKeepsIt()
    {
        var dataset = await CreateOrdersAsync();
        var id = Unique("sales");
        var key = $"{id}_id";
        var path = $"/api/transformations/{id}";

        // Registered with one: it is told apart from the columns the SQL returns, and is the first column of the rows.
        var created = await ReadAsync(
            await Client.PostAsJsonAsync("/api/transformations", KeyedSales(id, dataset, key)), HttpStatusCode.Created);
        var started = await ReadAsync(
            await Client.PostAsJsonAsync("/api/refreshes", new { transformationIds = new[] { id } }), HttpStatusCode.Accepted);
        await ReadOnceEndedAsync(Client, started["id"]!.GetValue<string>());
        var rows = await ReadAsync(await Client.GetAsync($"{path}/rows?sort=-{key}"), HttpStatusCode.OK);
        var one = await ReadAsync(await Client.GetAsync($"{path}/rows?filter={key}:Equal:2"), HttpStatusCode.OK);
        var revisions = await ReadAsync(await Client.GetAsync($"{path}/revisions"), HttpStatusCode.OK);

        Assert.Equal(key, created["identityColumn"]!.GetValue<string>());
        Assert.Equal(["order_id", "customer", "amount"], created["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>()));
        Assert.Empty(created["problems"]!.AsArray());
        Assert.Equal([key, "order_id", "customer", "amount"], rows["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>()));
        Assert.Equal(["3", "2", "1"], rows["rows"]!.AsArray().Select(row => row![0]!.ToString()));
        Assert.Equal("2", Assert.Single(one["rows"]!.AsArray())![0]!.ToString());
        Assert.Equal(key, revisions[0]!["identityColumn"]!.GetValue<string>());

        // It is taken away only by clearing the table, and cannot be the name of a column.
        await AssertProblemAsync(
            await Client.PutAsJsonAsync(path, KeyedSales(id, dataset, null)),
            HttpStatusCode.Conflict,
            $"Transformation '{id}' can only be changed this way by clearing its table, because its identity key, {key}, is taken away.");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/transformations", KeyedSales(Unique("sales"), dataset, "customer")),
            HttpStatusCode.BadRequest,
            "cannot be named 'customer', because its SQL returns a column of that name.");

        // Given one later: the change says what it does to the table, and makes a revision.
        var (plain, plainDataset) = await RegisterSalesAsync();
        var plainPath = $"/api/transformations/{plain}";
        var before = await ReadAsync(await Client.GetAsync(plainPath), HttpStatusCode.OK);
        var preview = await ReadAsync(
            await Client.PutAsJsonAsync($"{plainPath}?preview=true", KeyedSales(plain, plainDataset, "sales_key")), HttpStatusCode.OK);
        var changed = await ReadAsync(
            await Client.PutAsJsonAsync(plainPath, KeyedSales(plain, plainDataset, "sales_key")), HttpStatusCode.OK);

        Assert.Null(before["identityColumn"]);
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Contains(
            $"Add identity column sales_key to table warehouse.{plain} and make it the key in place of order_id, which stays unique",
            preview["steps"]!.AsArray().Select(step => step!["description"]!.GetValue<string>()));
        Assert.Equal(("sales_key", 2), (changed["identityColumn"]!.GetValue<string>(), changed["revision"]!.GetValue<int>()));
        Assert.Empty(changed["problems"]!.AsArray());
    }

    [Fact]
    public async Task AnIndexIsAddedToATransformationAndDroppedAndBothAreInItsHistory()
    {
        var (id, _) = await RegisterSalesAsync();
        var path = $"/api/transformations/{id}";
        var byCustomer = new { columns = new object[] { new { name = "customer" }, new { name = "amount", isDescending = true } }, comment = "Reports look it up" };

        var preview = await ReadAsync(await Client.PostAsJsonAsync($"{path}/indexes?preview=true", byCustomer), HttpStatusCode.OK);
        var added = await ReadAsync(await Client.PostAsJsonAsync($"{path}/indexes", byCustomer), HttpStatusCode.OK);
        var index = Assert.Single(added["indexes"]!.AsArray())!;
        var name = index["name"]!.GetValue<string>();

        // It is shown as what it would do before it is done, and the transformation then reports it.
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            $"Create an index on table warehouse.{id}, ordered by customer, amount descending",
            preview["steps"]!.AsArray()[^1]!["description"]!.GetValue<string>());
        Assert.Equal(
            """[{"name":"customer","isDescending":false},{"name":"amount","isDescending":true}]""", index["columns"]!.ToJsonString());
        Assert.Equal(1, added["revision"]!.GetValue<int>());
        Assert.Empty(added["problems"]!.AsArray());

        // What cannot be an index is refused, and one that is not there is not found.
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"{path}/indexes", new { columns = new object[] { new { name = "nothing" } } }),
            HttpStatusCode.BadRequest,
            $"The table of transformation '{id}' has no column named 'nothing' to order an index by.");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"{path}/indexes", byCustomer),
            HttpStatusCode.Conflict,
            "already has an index ordered by customer, amount descending.");
        await AssertProblemAsync(await Client.DeleteAsync($"{path}/indexes/ix_nothing"), HttpStatusCode.NotFound, "has no index named 'ix_nothing'");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"/api/transformations/{Unique("missing")}/indexes", byCustomer), HttpStatusCode.NotFound);

        var dropPreview = await ReadAsync(await Client.DeleteAsync($"{path}/indexes/{name}?preview=true"), HttpStatusCode.OK);
        var dropped = await ReadAsync(await Client.DeleteAsync($"{path}/indexes/{name}?comment=Nothing%20reads%20it"), HttpStatusCode.OK);
        var changes = (await ReadAsync(await Client.GetAsync($"{path}/changes"), HttpStatusCode.OK)).AsArray();

        Assert.True(dropPreview["wouldSucceed"]!.GetValue<bool>());
        Assert.Empty(dropped["indexes"]!.AsArray());

        // The history has an entry for each, which says what the index was, who did it, and why.
        Assert.Equal(["IndexDropped", "IndexAdded", "Registered"], changes.Select(change => change!["kind"]!.GetValue<string>()));
        Assert.Equal(["Nothing reads it", "Reports look it up"], changes.Take(2).Select(change => change!["comment"]!.GetValue<string>()));
        Assert.All(changes.Take(2), change => Assert.Equal(index.ToJsonString(), change!["index"]!.ToJsonString()));
        Assert.Null(changes[2]!["index"]);
        Assert.All(changes, change => Assert.Equal(1, change!["revision"]!.GetValue<int>()));
    }

    [Fact]
    public async Task ConstraintsAreAddedToATransformationAndDroppedAndBothAreInItsHistory()
    {
        var (id, _) = await RegisterSalesAsync();
        var path = $"/api/transformations/{id}";
        var unique = new { kind = "Unique", columns = new[] { "customer", "amount" }, comment = "One sale of an amount per customer" };
        var check = new
        {
            kind = "Check",
            condition = new { kind = "Compare", column = "amount", comparison = "GreaterThanOrEqual", values = new[] { "0" } },
        };

        var preview = await ReadAsync(await Client.PostAsJsonAsync($"{path}/constraints?preview=true", unique), HttpStatusCode.OK);
        await ReadAsync(await Client.PostAsJsonAsync($"{path}/constraints", unique), HttpStatusCode.OK);
        var added = await ReadAsync(await Client.PostAsJsonAsync($"{path}/constraints", check), HttpStatusCode.OK);
        var constraints = added["constraints"]!.AsArray();
        var name = constraints[0]!["name"]!.GetValue<string>();

        // Each is shown as what it would do before it is done, without the name nobody chose, and the transformation then reports it.
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            $"Keep customer, amount unique in table warehouse.{id}",
            preview["steps"]!.AsArray()[^1]!["description"]!.GetValue<string>());
        Assert.DoesNotContain(
            preview["steps"]!.AsArray(), step => step!["description"]!.GetValue<string>().Contains("uq_", StringComparison.Ordinal));
        Assert.Equal(
            [("Unique", "customer, amount", "customer, amount are unique together"), ("Check", "amount", "amount is at least 0")],
            constraints.Select(constraint => (
                constraint!["kind"]!.GetValue<string>(),
                string.Join(", ", constraint["columns"]!.AsArray().Select(column => column!.GetValue<string>())),
                constraint["description"]!.GetValue<string>())));
        Assert.Null(constraints[0]!["condition"]);
        Assert.Equal(
            ("Compare", "GreaterThanOrEqual", "0"),
            (
                constraints[1]!["condition"]!["kind"]!.GetValue<string>(),
                constraints[1]!["condition"]!["comparison"]!.GetValue<string>(),
                constraints[1]!["condition"]!["values"]![0]!.GetValue<string>()));
        Assert.Equal(1, added["revision"]!.GetValue<int>());
        Assert.Empty(added["problems"]!.AsArray());

        // What cannot be a constraint is refused, and one that is not there is not found.
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"{path}/constraints", new { kind = "Unique", columns = new[] { "nothing" } }),
            HttpStatusCode.BadRequest,
            $"The table of transformation '{id}' has no column named 'nothing' to keep unique.");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"{path}/constraints", unique),
            HttpStatusCode.Conflict,
            "already has the constraint that customer, amount are unique together.");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"{path}/constraints", new { kind = "Unique", columns = new[] { "order_id" } }),
            HttpStatusCode.Conflict,
            "order_id is unique already: it is its merge key.");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"{path}/constraints", new { kind = "Check" }),
            HttpStatusCode.BadRequest,
            "A check needs its condition");
        await AssertProblemAsync(
            await Client.DeleteAsync($"{path}/constraints/uq_nothing"), HttpStatusCode.NotFound, "has no constraint named 'uq_nothing'");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"/api/transformations/{Unique("missing")}/constraints", unique), HttpStatusCode.NotFound);

        var dropPreview = await ReadAsync(await Client.DeleteAsync($"{path}/constraints/{name}?preview=true"), HttpStatusCode.OK);
        var dropped = await ReadAsync(
            await Client.DeleteAsync($"{path}/constraints/{name}?comment=Customers%20order%20the%20same%20twice"), HttpStatusCode.OK);
        var changes = (await ReadAsync(await Client.GetAsync($"{path}/changes"), HttpStatusCode.OK)).AsArray();

        Assert.True(dropPreview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            $"Drop a unique constraint from table warehouse.{id} if it exists",
            dropPreview["steps"]!.AsArray()[^1]!["description"]!.GetValue<string>());
        Assert.Equal(["amount is at least 0"], dropped["constraints"]!.AsArray().Select(each => each!["description"]!.GetValue<string>()));

        // The history has an entry for each, which says what the constraint asked, who did it, and why.
        Assert.Equal(
            ["ConstraintDropped", "ConstraintAdded", "ConstraintAdded", "Registered"],
            changes.Select(change => change!["kind"]!.GetValue<string>()));
        Assert.Equal(
            ["customer, amount are unique together", "amount is at least 0", "customer, amount are unique together"],
            changes.Take(3).Select(change => change!["constraint"]!["description"]!.GetValue<string>()));
        Assert.Equal("Customers order the same twice", changes[0]!["comment"]!.GetValue<string>());
        Assert.Equal("One sale of an amount per customer", changes[2]!["comment"]!.GetValue<string>());
        Assert.Null(changes[3]!["constraint"]);
        Assert.All(changes, change => Assert.Equal(1, change!["revision"]!.GetValue<int>()));
    }

    [Fact]
    public async Task AConstraintThatRowsBreakIsRefusedAndARefreshThatWouldBreakOneFailsInPlainWords()
    {
        var (id, dataset) = await RegisterSalesAsync();
        var path = $"/api/transformations/{id}";
        var refresh = new { transformationIds = new[] { id } };
        var first = await ReadAsync(await Client.PostAsJsonAsync("/api/refreshes", refresh), HttpStatusCode.Accepted);
        await ReadOnceEndedAsync(Client, first["id"]!.GetValue<string>());

        // Two of the orders are of acme, so customer cannot be kept unique. That is said before it is tried, too.
        var customer = new { kind = "Unique", columns = new[] { "customer" } };
        var preview = await ReadAsync(await Client.PostAsJsonAsync($"{path}/constraints?preview=true", customer), HttpStatusCode.OK);
        var refused = await ReadAsync(await Client.PostAsJsonAsync($"{path}/constraints", customer), HttpStatusCode.Conflict);
        const string duplicates = "because some of its rows have the same customer as another row.";

        Assert.False(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Contains(duplicates, preview.ToJsonString());
        Assert.EndsWith(duplicates, refused["detail"]!.GetValue<string>());
        Assert.DoesNotContain("uq_", refused.ToJsonString());

        // A check they all meet is added. The input is then changed to return a row that does not.
        var atMost = new
        {
            kind = "Check",
            condition = new { kind = "Compare", column = "amount", comparison = "LessThanOrEqual", values = new[] { "20" } },
        };
        await ReadAsync(await Client.PostAsJsonAsync($"{path}/constraints", atMost), HttpStatusCode.OK);
        var before = await ReadAsync(await Client.GetAsync($"{path}/rows?sort=order_id"), HttpStatusCode.OK);
        var doubled = new
        {
            id,
            sql = $"SELECT order_id, customer, CAST(amount * 2 AS decimal(12, 2)) AS amount FROM {dataset}",
            columns = new object[]
            {
                new { name = "order_id", dataKind = "Int64" },
                new { name = "customer", dataKind = "String", isNullable = false, maxLength = 40 },
                new { name = "amount", dataKind = "Decimal", precision = 12, scale = 2 },
            },
            mergeKeyColumns = new[] { "order_id" },
        };
        await ReadAsync(await Client.PutAsJsonAsync(path, doubled), HttpStatusCode.OK);
        var second = await ReadAsync(await Client.PostAsJsonAsync("/api/refreshes", refresh), HttpStatusCode.Accepted);
        var ended = await ReadOnceEndedAsync(Client, second["id"]!.GetValue<string>());
        var rows = await ReadAsync(await Client.GetAsync($"{path}/rows?sort=order_id"), HttpStatusCode.OK);

        Assert.Equal("Failed", ended["status"]!.GetValue<string>());
        Assert.Equal(
            "Its input was refused. It returns a row that does not meet the check that amount is at most 20.",
            ended["executions"]![0]!["reason"]!.GetValue<string>());
        Assert.Equal(3, Column(rows, "amount").Length);
        Assert.Equal(Column(before, "amount"), Column(rows, "amount"));
    }

    [Fact]
    public async Task AForeignKeyToAnotherTransformationIsAddedAndARefreshThatWouldLeaveOutWhatItRefersToFailsInPlainWords()
    {
        var (sales, dataset) = await RegisterSalesAsync();
        var customers = Unique("customers");
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/transformations", new
            {
                id = customers,
                sql = $"SELECT DISTINCT customer FROM {dataset}",
                columns = new object[] { new { name = "customer", dataKind = "String", isNullable = false, maxLength = 40 } },
                mergeKeyColumns = new[] { "customer" },
            }),
            HttpStatusCode.Created);
        var both = new { transformationIds = new[] { sales, customers } };
        await ReadOnceEndedAsync(
            Client, (await ReadAsync(await Client.PostAsJsonAsync("/api/refreshes", both), HttpStatusCode.Accepted))["id"]!.GetValue<string>());
        var path = $"/api/transformations/{sales}";
        var foreignKey = new
        {
            kind = "ForeignKey",
            columns = new[] { "customer" },
            target = new { kind = "Transformation", id = customers },
            comment = "Every sale is of a customer",
        };

        var preview = await ReadAsync(await Client.PostAsJsonAsync($"{path}/constraints?preview=true", foreignKey), HttpStatusCode.OK);
        var added = await ReadAsync(await Client.PostAsJsonAsync($"{path}/constraints", foreignKey), HttpStatusCode.OK);
        var constraint = added["constraints"]!.AsArray().Single()!;
        var referred = await ReadAsync(await Client.GetAsync($"/api/transformations/{customers}"), HttpStatusCode.OK);

        Assert.Equal(
            $"Create a foreign key from customer of table warehouse.{sales} to customer of table warehouse.{customers}",
            preview["steps"]!.AsArray()[^1]!["description"]!.GetValue<string>());
        Assert.DoesNotContain(
            preview["steps"]!.AsArray(), step => step!["description"]!.GetValue<string>().Contains("fk_", StringComparison.Ordinal));
        Assert.Equal(
            ("ForeignKey", $"customer refers to customer of transformation '{customers}'"),
            (constraint["kind"]!.GetValue<string>(), constraint["description"]!.GetValue<string>()));
        Assert.Equal(
            ("Transformation", customers, "customer", "warehouse", customers),
            (
                constraint["target"]!["kind"]!.GetValue<string>(),
                constraint["target"]!["id"]!.GetValue<string>(),
                constraint["target"]!["columns"]![0]!.GetValue<string>(),
                constraint["target"]!["table"]!["schema"]!.GetValue<string>(),
                constraint["target"]!["table"]!["name"]!.GetValue<string>()));
        Assert.Null(constraint["condition"]);

        // The customers are depended on by the sales, which still read only the dataset.
        Assert.Equal([sales], referred["readBy"]!.AsArray().Select(each => each!.GetValue<string>()));
        Assert.Equal(["SourceDataset"], added["reads"]!.AsArray().Select(read => read!["kind"]!.GetValue<string>()));

        // One that cannot be is refused in words.
        await AssertProblemAsync(
            await Client.PostAsJsonAsync(
                $"{path}/constraints", new { kind = "ForeignKey", columns = new[] { "customer" }, target = new { kind = "Transformation", id = sales } }),
            HttpStatusCode.BadRequest,
            $"Transformation '{sales}' cannot refer to its own table.");
        await AssertProblemAsync(
            await Client.PostAsJsonAsync($"{path}/constraints", new { kind = "ForeignKey", columns = new[] { "customer" } }),
            HttpStatusCode.BadRequest,
            "A foreign key needs what it refers to");

        // The customers leave globex out, and cannot let it go while a sale refers to it.
        await ReadAsync(
            await Client.PutAsJsonAsync($"/api/transformations/{customers}", new
            {
                id = customers,
                sql = $"SELECT DISTINCT customer FROM {dataset} WHERE customer <> 'globex'",
                columns = new object[] { new { name = "customer", dataKind = "String", isNullable = false, maxLength = 40 } },
                mergeKeyColumns = new[] { "customer" },
            }),
            HttpStatusCode.OK);
        var refresh = new { transformationIds = new[] { customers } };
        var ended = await ReadOnceEndedAsync(
            Client, (await ReadAsync(await Client.PostAsJsonAsync("/api/refreshes", refresh), HttpStatusCode.Accepted))["id"]!.GetValue<string>());

        Assert.Equal("Failed", ended["status"]!.GetValue<string>());
        Assert.Equal(
            $"Its input was refused. It leaves out rows that rows of transformation '{sales}' still refer to, and that table has " +
            $"the constraint that customer refers to customer of transformation '{customers}'.",
            ended["executions"]![0]!["reason"]!.GetValue<string>());

        var changes = (await ReadAsync(await Client.GetAsync($"{path}/changes"), HttpStatusCode.OK)).AsArray();
        Assert.Equal("ConstraintAdded", changes[0]!["kind"]!.GetValue<string>());
        Assert.Equal(customers, changes[0]!["constraint"]!["target"]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task AChangeTheTableCannotTakeWithItsRowsIsPreviewedWithWhatItClearsAndMadeOnlyWhenClearingIsAllowed()
    {
        var (id, dataset) = await RegisterSalesAsync();
        var path = $"/api/transformations/{id}";
        var started = await ReadAsync(
            await Client.PostAsJsonAsync("/api/refreshes", new { transformationIds = new[] { id } }), HttpStatusCode.Accepted);
        await ReadOnceEndedAsync(Client, started["id"]!.GetValue<string>());

        // The amount is taken away.
        var narrowed = new
        {
            id,
            sql = $"SELECT order_id, customer FROM {dataset}",
            columns = new object[]
            {
                new { name = "order_id", dataKind = "Int64" },
                new { name = "customer", dataKind = "String", isNullable = false, maxLength = 40 },
            },
            mergeKeyColumns = new[] { "order_id" },
            comment = "The amount is in another transformation now",
        };

        var preview = await ReadAsync(await Client.PutAsJsonAsync($"{path}?preview=true", narrowed), HttpStatusCode.OK);
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            [
                "Its table is cleared, because column 'amount' is taken away: the 3 rows it holds are deleted. It stays empty " +
                "until it is refreshed.",
            ],
            preview["warnings"]!.AsArray().Select(warning => warning!.GetValue<string>()));
        Assert.Contains(
            preview["steps"]!.AsArray(),
            step => step!["description"]!.GetValue<string>() == $"Run procedure transform.up_delete_{id}");

        // Not without leave to clear the table, and then it is cleared.
        await AssertProblemAsync(
            await Client.PutAsJsonAsync(path, narrowed),
            HttpStatusCode.Conflict,
            $"Transformation '{id}' can only be changed this way by clearing its table, because column 'amount' is taken away.");
        var changed = await ReadAsync(
            await Client.PutAsJsonAsync(path, new { narrowed.id, narrowed.sql, narrowed.columns, narrowed.mergeKeyColumns, narrowed.comment, clearTable = true }),
            HttpStatusCode.OK);
        var rows = await ReadAsync(await Client.GetAsync($"{path}/rows"), HttpStatusCode.OK);
        var changes = (await ReadAsync(await Client.GetAsync($"{path}/changes"), HttpStatusCode.OK)).AsArray();

        Assert.Equal(["order_id", "customer"], changed["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>()));
        Assert.Equal(2, changed["revision"]!.GetValue<int>());
        Assert.Null(changed["publication"]);
        Assert.Empty(rows["rows"]!.AsArray());
        Assert.Equal([id], changes[0]!["clearedTables"]!.AsArray().Select(each => each!.GetValue<string>()));
        Assert.Empty(changes[1]!["clearedTables"]!.AsArray());

        // It stands as cleared, in the list too, and its validation has yet to be checked again.
        var listed = (await ReadAsync(await Client.GetAsync("/api/transformations"), HttpStatusCode.OK)).AsArray()
            .Single(each => each!["id"]!.GetValue<string>() == id)!;
        Assert.Equal(id, changed["cleared"]!["byTransformationId"]!.GetValue<string>());
        Assert.Equal(id, listed["cleared"]!["byTransformationId"]!.GetValue<string>());
        Assert.Equal(1, changed["validations"]!["notChecked"]!.GetValue<int>());
        Assert.Equal("Succeeded", changed["latestExecution"]!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task TheChainsATransformationIsPartOfAreReadAsAGraph()
    {
        // The dataset is read by sales, sales by middle, and middle by top. Aside reads sales too.
        var (sales, dataset) = await RegisterSalesAsync();
        var (middle, top, aside) = (Unique("middle"), Unique("top"), Unique("aside"));
        foreach (var (id, reads) in new[] { (middle, sales), (aside, sales), (top, middle) })
        {
            await ReadAsync(
                await Client.PostAsJsonAsync("/api/transformations", Sales(id, $"warehouse.{reads}")), HttpStatusCode.Created);
        }

        var graph = await ReadAsync(await Client.GetAsync($"/api/transformations/{middle}/graph"), HttpStatusCode.OK);
        var ofSales = await ReadAsync(await Client.GetAsync($"/api/transformations/{sales}/graph"), HttpStatusCode.OK);
        var unknown = await Client.GetAsync($"/api/transformations/{Unique("missing")}/graph");
        var whole = await ReadAsync(await Client.GetAsync("/api/transformation-graph"), HttpStatusCode.OK);

        static string Name(JsonNode relation) => $"{relation["schema"]!.GetValue<string>()}.{relation["name"]!.GetValue<string>()}";
        static string[] Nodes(JsonNode graph) => graph["nodes"]!.AsArray().Select(node => Name(node!["relation"]!)).ToArray();
        static string[] Edges(JsonNode graph) => graph["edges"]!.AsArray()
            .Select(edge => $"{Name(edge!["read"]!)} > {Name(edge["reader"]!)}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        // Itself, what it is built on with the nearest first, then what is built on it. Aside is on no chain of middle.
        Assert.Equal([$"warehouse.{middle}", $"warehouse.{sales}", dataset, $"warehouse.{top}"], Nodes(graph));
        Assert.Equal(
            new[] { $"{dataset} > warehouse.{sales}", $"warehouse.{middle} > warehouse.{top}", $"warehouse.{sales} > warehouse.{middle}" }
                .Order(StringComparer.Ordinal),
            Edges(graph));
        Assert.Equal("SourceDataset", graph["nodes"]![2]!["kind"]!.GetValue<string>());

        // The whole graph has all of them, aside too, and whatever other tests registered.
        Assert.Superset(
            new[] { $"warehouse.{sales}", $"warehouse.{middle}", $"warehouse.{top}", $"warehouse.{aside}", dataset }.ToHashSet(),
            Nodes(whole).ToHashSet());
        Assert.Contains($"warehouse.{sales} > warehouse.{aside}", Edges(whole));
        Assert.Contains($"{dataset} > warehouse.{sales}", Edges(whole));
        Assert.Equal(Nodes(whole).Length, Nodes(whole).Distinct().Count());

        // Of sales, everything is on a chain.
        Assert.Equal(5, Nodes(ofSales).Length);
        Assert.Equal(4, Edges(ofSales).Length);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task WhatIsBuiltOnADatasetIsReadAsAGraphFromTheDataset()
    {
        // The dataset is read by sales, sales by middle and by aside, and middle by top. Lone reads another dataset.
        var (sales, dataset) = await RegisterSalesAsync();
        var (lone, unread) = await RegisterSalesAsync();
        var (middle, top, aside) = (Unique("middle"), Unique("top"), Unique("aside"));
        foreach (var (id, reads) in new[] { (middle, sales), (aside, sales), (top, middle) })
        {
            await ReadAsync(
                await Client.PostAsJsonAsync("/api/transformations", Sales(id, $"warehouse.{reads}")), HttpStatusCode.Created);
        }

        static string Path(string relation) =>
            $"/api/transformation-graph/datasets/{relation.Split('.')[0][DataSource.SchemaPrefix.Length..]}/{relation.Split('.')[1]}";
        static string Name(JsonNode relation) => $"{relation["schema"]!.GetValue<string>()}.{relation["name"]!.GetValue<string>()}";

        var graph = await ReadAsync(await Client.GetAsync(Path(dataset)), HttpStatusCode.OK);
        var nodes = graph["nodes"]!.AsArray().Select(node => Name(node!["relation"]!)).ToArray();
        var edges = graph["edges"]!.AsArray().Select(edge => $"{Name(edge!["read"]!)} > {Name(edge["reader"]!)}").ToArray();

        // The dataset first, as what it is, then what reads it, and what is built on that, the nearest first.
        Assert.Equal("SourceDataset", graph["nodes"]![0]!["kind"]!.GetValue<string>());
        Assert.Equal(dataset, nodes[0]);
        Assert.Equal($"warehouse.{sales}", nodes[1]);
        Assert.Equal(new[] { $"warehouse.{aside}", $"warehouse.{middle}" }, nodes[2..4].Order(StringComparer.Ordinal));
        Assert.Equal([$"warehouse.{top}"], nodes[4..]);
        Assert.Equal(
            new[]
            {
                $"{dataset} > warehouse.{sales}",
                $"warehouse.{middle} > warehouse.{top}",
                $"warehouse.{sales} > warehouse.{aside}",
                $"warehouse.{sales} > warehouse.{middle}",
            }.Order(StringComparer.Ordinal),
            edges.Order(StringComparer.Ordinal));

        // What reads another dataset is no part of it, and a dataset nothing reads stands alone.
        Assert.DoesNotContain($"warehouse.{lone}", nodes);
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/transformations/{lone}")).StatusCode);
        var alone = await ReadAsync(await Client.GetAsync(Path(unread)), HttpStatusCode.OK);
        Assert.Equal([unread], alone["nodes"]!.AsArray().Select(node => Name(node!["relation"]!)));
        Assert.Empty(alone["edges"]!.AsArray());

        // A dataset that is not registered is not found, and neither is one of a source that is not.
        var source = dataset.Split('.')[0][DataSource.SchemaPrefix.Length..];
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await Client.GetAsync($"/api/transformation-graph/datasets/{source}/not_registered")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await Client.GetAsync("/api/transformation-graph/datasets/no_such_source/orders")).StatusCode);
    }

    [Fact]
    public async Task WhatIsBuiltOnADataSourceIsReadAsAGraphOfItsDatasetsThatAreRead()
    {
        // A source with three datasets: sales reads the orders, refunds the returns, and nothing the spares.
        // Net reads sales and refunds, and outside reads the dataset of another source and sales.
        var source = new DataSource { Id = Unique("erp") };
        var sources = new DataSourceController(Api.Sql);
        var databases = new DatabaseSourceController(Api.Sql);
        await databases.CreateAsync(source);
        var schema = Unique("landed");
        await Api.Sql.ExecuteAsync(new CreateSchemaCommand(schema));
        foreach (var name in new[] { "orders", "returns", "spares" })
        {
            var table = new SqlObjectName(schema, name);
            await Api.Sql.ExecuteAsync(new CreateTableCommand(new SqlTable
            {
                Name = table,
                Columns =
                [
                    new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                    new SqlColumn { Name = new("customer"), DataKind = SqlDataKind.String, MaxLength = 40, IsNullable = false },
                    new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 },
                ],
                KeyColumns = [new("order_id")],
            }));
            await databases.RegisterAsync(source.Id, name, table, OrderColumns);
        }

        var (other, elsewhere) = await RegisterSalesAsync();
        var (sales, refunds, net, outside) = (Unique("sales"), Unique("refunds"), Unique("net"), Unique("outside"));
        var orders = $"source_{source.Id}.orders";
        var returns = $"source_{source.Id}.returns";
        foreach (var (id, from) in new[]
        {
            (sales, orders),
            (refunds, returns),
            (net, $"warehouse.{sales} WHERE order_id IN (SELECT order_id FROM warehouse.{refunds})"),
            (outside, $"{elsewhere} WHERE order_id IN (SELECT order_id FROM warehouse.{sales})"),
        })
        {
            await ReadAsync(await Client.PostAsJsonAsync("/api/transformations", Sales(id, from)), HttpStatusCode.Created);
        }

        static string Name(JsonNode relation) => $"{relation["schema"]!.GetValue<string>()}.{relation["name"]!.GetValue<string>()}";

        var graph = await ReadAsync(await Client.GetAsync($"/api/transformation-graph/sources/{source.Id}"), HttpStatusCode.OK);
        var nodes = graph["nodes"]!.AsArray().Select(node => Name(node!["relation"]!)).ToArray();
        var edges = graph["edges"]!.AsArray().Select(edge => $"{Name(edge!["read"]!)} > {Name(edge["reader"]!)}").ToArray();

        // The datasets that are read, in name order, and not the one nothing reads. Then the transformations
        // that read one of them, in order of their IDs, then those built on these.
        Assert.Equal([orders, returns], nodes[..2]);
        Assert.Equal(new[] { refunds, sales }.Order(StringComparer.Ordinal).Select(id => $"warehouse.{id}"), nodes[2..4]);
        Assert.Equal(new[] { $"warehouse.{net}", $"warehouse.{outside}" }, nodes[4..].Order(StringComparer.Ordinal));
        Assert.Equal(["SourceDataset", "SourceDataset", "Transformation"], graph["nodes"]!.AsArray().Take(3).Select(node => node!["kind"]!.GetValue<string>()));

        // What a transformation built on the source reads elsewhere is left out, and so is what only reads elsewhere.
        Assert.Equal(
            new[]
            {
                $"{orders} > warehouse.{sales}",
                $"{returns} > warehouse.{refunds}",
                $"warehouse.{refunds} > warehouse.{net}",
                $"warehouse.{sales} > warehouse.{net}",
                $"warehouse.{sales} > warehouse.{outside}",
            }.Order(StringComparer.Ordinal),
            edges.Order(StringComparer.Ordinal));
        Assert.DoesNotContain($"warehouse.{other}", nodes);
        Assert.DoesNotContain(elsewhere, nodes);

        // A source nothing reads has nothing, and one that does not exist is not found.
        var unread = new DataSource { Id = Unique("idle") };
        await databases.CreateAsync(unread);
        var nothing = await ReadAsync(await Client.GetAsync($"/api/transformation-graph/sources/{unread.Id}"), HttpStatusCode.OK);
        Assert.Empty(nothing["nodes"]!.AsArray());
        Assert.Empty(nothing["edges"]!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync("/api/transformation-graph/sources/no_such_source")).StatusCode);
    }

    [Fact]
    public async Task WhatIsBuiltOnAReferenceIsReadAsAGraphFromTheReference()
    {
        // Ranked reads the reference and top reads ranked. Elsewhere reads another reference.
        var countries = await CreateCountriesAsync();
        var others = await CreateCountriesAsync();
        var (ranked, top, logged, elsewhere) = (Unique("ranked"), Unique("top"), Unique("logged"), Unique("elsewhere"));
        object Ranks(string id, string sql) => new
        {
            id,
            sql,
            columns = new object[] { new { name = "rank", dataKind = "Int32" } },
            mergeKeyColumns = new[] { "rank" },
        };
        foreach (var (id, sql) in new[]
        {
            (ranked, $"SELECT rank FROM reference.{countries}"),
            (top, $"SELECT rank FROM warehouse.{ranked}"),
            (elsewhere, $"SELECT rank FROM reference.{others}"),
        })
        {
            await ReadAsync(await Client.PostAsJsonAsync("/api/transformations", Ranks(id, sql)), HttpStatusCode.Created);
        }

        static string Name(JsonNode relation) => $"{relation["schema"]!.GetValue<string>()}.{relation["name"]!.GetValue<string>()}";
        static string[] Nodes(JsonNode graph) => graph["nodes"]!.AsArray().Select(node => Name(node!["relation"]!)).ToArray();
        static string[] Edges(JsonNode graph) => graph["edges"]!.AsArray()
            .Select(edge => $"{Name(edge!["read"]!)} > {Name(edge["reader"]!)}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        // The table of the reference first, as what it is, then what reads it and what is built on that.
        var graph = await ReadAsync(await Client.GetAsync($"/api/transformation-graph/references/{countries}"), HttpStatusCode.OK);
        Assert.Equal([$"reference.{countries}", $"warehouse.{ranked}", $"warehouse.{top}"], Nodes(graph));
        Assert.Equal(("Reference", countries), (graph["nodes"]![0]!["kind"]!.GetValue<string>(), graph["nodes"]![0]!["id"]!.GetValue<string>()));
        Assert.Equal(
            new[] { $"reference.{countries} > warehouse.{ranked}", $"warehouse.{ranked} > warehouse.{top}" }.Order(StringComparer.Ordinal),
            Edges(graph));

        // The table that records its changes is part of it once a transformation reads that, as the reference too.
        await ReadAsync(
            await Client.PostAsJsonAsync(
                "/api/transformations",
                Ranks(logged, $"SELECT CAST(count(*) AS integer) AS rank FROM reference.{countries}__audit")),
            HttpStatusCode.Created);
        var withChanges = await ReadAsync(await Client.GetAsync($"/api/transformation-graph/references/{countries}"), HttpStatusCode.OK);
        Assert.Equal([$"reference.{countries}", $"reference.{countries}__audit"], Nodes(withChanges)[..2]);
        Assert.Equal(countries, withChanges["nodes"]![1]!["id"]!.GetValue<string>());
        Assert.Contains($"reference.{countries}__audit > warehouse.{logged}", Edges(withChanges));
        Assert.Equal(5, Nodes(withChanges).Length);

        // A reference nothing reads stands alone, and one that does not exist is not found.
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/api/transformations/{elsewhere}")).StatusCode);
        var alone = await ReadAsync(await Client.GetAsync($"/api/transformation-graph/references/{others}"), HttpStatusCode.OK);
        Assert.Equal([$"reference.{others}"], Nodes(alone));
        Assert.Empty(alone["edges"]!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync("/api/transformation-graph/references/no_such_reference")).StatusCode);
    }

    [Fact]
    public async Task ARefreshIsStartedAnsweredAtOnceAndBroughtToItsEndByTheHost()
    {
        var (id, _) = await RegisterSalesAsync();

        var response = await Client.PostAsJsonAsync("/api/refreshes", new { transformationIds = new[] { id }, comment = "First load" });
        var started = await ReadAsync(response, HttpStatusCode.Accepted);
        var runId = started["id"]!.GetValue<string>();
        var ended = await ReadOnceEndedAsync(Client, runId);
        var read = await ReadAsync(await Client.GetAsync($"/api/transformations/{id}"), HttpStatusCode.OK);
        var history = await ReadAsync(await Client.GetAsync($"/api/transformations/{id}/executions"), HttpStatusCode.OK);
        var runs = await ReadAsync(await Client.GetAsync("/api/refreshes?limit=1"), HttpStatusCode.OK);

        // The answer is the run as it was recorded, before anything was loaded. Who asked is who the server says.
        Assert.EndsWith($"/api/refreshes/{runId}", response.Headers.Location!.ToString());
        Assert.Equal(("Running", "Selected", NoUser, "First load"), (
            StatusOf(started), started["scope"]!.GetValue<string>(), started["requestedBy"]!.GetValue<string>(),
            started["comment"]!.GetValue<string>()));
        Assert.Equal("Pending", StatusOf(Assert.Single(started["executions"]!.AsArray())!));
        Assert.Equal("Single", started["coverage"]!.GetValue<string>());

        Assert.Equal("Succeeded", StatusOf(ended));
        var execution = Assert.Single(ended["executions"]!.AsArray())!;
        Assert.Equal(("Succeeded", 3L), (StatusOf(execution), execution["rowsAdded"]!.GetValue<long>()));

        // What its table held before and after, and that nothing was deleted on the way.
        Assert.Equal(
            (0L, 3L, 0L),
            (execution["rowsBefore"]!.GetValue<long>(), execution["rowsAfter"]!.GetValue<long>(), execution["rowsDeleted"]!.GetValue<long>()));
        Assert.Null(execution["reloaded"]);
        Assert.Null(ended["reload"]);
        Assert.Equal(3, history["items"]![0]!["rowsAfter"]!.GetValue<long>());
        Assert.Equal(3, read["publication"]!["rowCount"]!.GetValue<long>());
        Assert.Equal(execution["id"]!.GetValue<string>(), read["latestExecution"]!["id"]!.GetValue<string>());
        Assert.Equal(1, history["totalCount"]!.GetValue<long>());
        Assert.Equal(runId, Assert.Single(runs["items"]!.AsArray())!["id"]!.GetValue<string>());

        // The rows that were published, a page at a time, and the rows SQL would return.
        var rows = await ReadAsync(await Client.GetAsync($"/api/transformations/{id}/rows?limit=2&sort=-order_id"), HttpStatusCode.OK);
        Assert.Equal(3, rows["totalRowCount"]!.GetValue<long>());
        Assert.Equal(["3", "2"], rows["rows"]!.AsArray().Select(row => row![0]!.ToString()));
        var looked = await ReadAsync(
            await Client.PostAsJsonAsync(
                "/api/transformations/inspect/rows?limit=1", new { sql = $"SELECT customer FROM warehouse.{id} WHERE order_id = 2" }),
            HttpStatusCode.OK);
        Assert.Equal("globex", looked["rows"]![0]![0]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"/api/transformations/{Unique("missing")}/rows")).StatusCode);

        // Only the rows that meet every filter, with the total of those.
        var filtered = await ReadAsync(
            await Client.GetAsync($"/api/transformations/{id}/rows?filter=customer:Equal:acme&filter=amount:IsNotNull"),
            HttpStatusCode.OK);
        Assert.Equal((1L, "1"), (filtered["totalRowCount"]!.GetValue<long>(), filtered["rows"]![0]![0]!.ToString()));
        var ofAcme = await ReadAsync(
            await Client.GetAsync($"/api/transformations/{id}/rows?filter=customer:Contains:cm&sort=-order_id"), HttpStatusCode.OK);
        Assert.Equal(["3", "1"], ofAcme["rows"]!.AsArray().Select(row => row![0]!.ToString()));
        var noSuchColumn = await ReadAsync(
            await Client.GetAsync($"/api/transformations/{id}/rows?filter=nothing:Equal:1"), HttpStatusCode.BadRequest);
        Assert.Equal($"Transformation '{id}' has no column named 'nothing'.", noSuchColumn["detail"]!.GetValue<string>());

        // What SQL may read, as it is offered while SQL is written: the transformation's table is among it.
        var readable = await ReadAsync(await Client.GetAsync("/api/transformations/inspect/readable"), HttpStatusCode.OK);
        var own = Assert.Single(readable.AsArray(), each => each!["relation"]!["name"]!.GetValue<string>() == id)!;
        Assert.Equal(("Transformation", "warehouse"), (own["kind"]!.GetValue<string>(), own["relation"]!["schema"]!.GetValue<string>()));
        Assert.Equal(["order_id", "customer", "amount"], own["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>()));
        Assert.Contains(readable.AsArray(), each => each!["kind"]!.GetValue<string>() == "SourceDataset");

        // A run that does not exist, and one that cannot start.
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"/api/refreshes/{Guid.NewGuid()}")).StatusCode);
        var unknown = await ReadAsync(
            await Client.PostAsJsonAsync("/api/refreshes", new { transformationIds = new[] { Unique("missing") } }), HttpStatusCode.Conflict);
        Assert.Contains("is not registered", unknown["detail"]!.GetValue<string>());
    }

    [Fact]
    public async Task ARefreshIsIncrementalUnlessAReloadIsAskedForAndEachExecutionSaysWhichLoadItRan()
    {
        var (id, _) = await RegisterSalesAsync();
        async Task<JsonNode> RefreshedAsync(object request) => await ReadOnceEndedAsync(
            Client,
            (await ReadAsync(await Client.PostAsJsonAsync("/api/refreshes", request), HttpStatusCode.Accepted))["id"]!.GetValue<string>());

        var untold = await RefreshedAsync(new { transformationIds = new[] { id } });
        var reload = await RefreshedAsync(new { transformationIds = new[] { id }, type = "Reload" });
        var incremental = await RefreshedAsync(new { transformationIds = new[] { id }, type = "incremental" });
        var neither = await Client.PostAsJsonAsync("/api/refreshes", new { transformationIds = new[] { id }, type = "Sideways" });

        // The transformation has no incremental SQL, so an incremental run reloads it, and says so.
        Assert.Equal(("Incremental", "Succeeded"), (untold["type"]!.GetValue<string>(), StatusOf(untold)));
        Assert.Equal(
            ("Reload", "NoIncrementalSql"),
            (untold["executions"]![0]!["load"]!.GetValue<string>(), untold["executions"]![0]!["reloadReason"]!.GetValue<string>()));
        Assert.Equal("Reload", reload["type"]!.GetValue<string>());
        Assert.Equal("Reload", reload["executions"]![0]!["load"]!.GetValue<string>());
        Assert.Null(reload["executions"]![0]!["reloadReason"]);
        Assert.Equal("Incremental", incremental["type"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.BadRequest, neither.StatusCode);

        // The executions of the transformation say it too.
        var executions = await ReadAsync(await Client.GetAsync($"/api/transformations/{id}/executions"), HttpStatusCode.OK);
        Assert.Equal(
            ["Reload", "Reload", "Reload"], executions["items"]!.AsArray().Select(execution => execution!["load"]!.GetValue<string>()));
    }

    [Fact]
    public async Task ARefreshCanTakeWhatReadsTheNamedTransformationsAlong()
    {
        var (sales, _) = await RegisterSalesAsync();
        var totals = Unique("totals");
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/transformations", new
            {
                id = totals,
                sql = $"SELECT customer, COUNT(*) AS orders FROM warehouse.{sales} GROUP BY customer",
                columns = new object[]
                {
                    new { name = "customer", dataKind = "String", isNullable = false, maxLength = 40 },
                    new { name = "orders", dataKind = "Int64" },
                },
                mergeKeyColumns = new[] { "customer" },
            }),
            HttpStatusCode.Created);

        var started = await ReadAsync(
            await Client.PostAsJsonAsync("/api/refreshes", new { transformationIds = new[] { sales }, withDownstream = true }),
            HttpStatusCode.Accepted);
        var ended = await ReadOnceEndedAsync(Client, started["id"]!.GetValue<string>());
        var both = await ReadAsync(
            await Client.PostAsJsonAsync(
                "/api/refreshes", new { transformationIds = new[] { totals }, withUpstream = true, withDownstream = true }),
            HttpStatusCode.Accepted);
        await ReadOnceEndedAsync(Client, both["id"]!.GetValue<string>());

        Assert.Equal(
            ("Some", "SelectedWithDownstream"), (started["coverage"]!.GetValue<string>(), started["scope"]!.GetValue<string>()));
        Assert.Equal("Succeeded", StatusOf(ended));
        Assert.Equal(
            [(sales, true), (totals, false)],
            ended["executions"]!.AsArray().Select(each => (
                each!["transformationId"]!.GetValue<string>(), each["requested"]!.GetValue<bool>())));
        Assert.Equal("SelectedWithUpstreamAndDownstream", both["scope"]!.GetValue<string>());
        Assert.Equal(
            [(sales, false), (totals, true)],
            both["executions"]!.AsArray().Select(each => (
                each!["transformationId"]!.GetValue<string>(), each["requested"]!.GetValue<bool>())));
    }

    [Fact]
    public async Task ARefreshIsOfEverythingOrOfTheTransformationsThatAreNamedAndSaysWhichKindItIs()
    {
        var (first, _) = await RegisterSalesAsync();
        var (second, _) = await RegisterSalesAsync();

        // A third that is not named, so the two that are named are not all there are, whichever test runs first.
        await RegisterSalesAsync();

        var chosen = await ReadAsync(
            await Client.PostAsJsonAsync("/api/refreshes", new { transformationIds = new[] { second, first } }),
            HttpStatusCode.Accepted);
        var chosenEnded = await ReadOnceEndedAsync(Client, chosen["id"]!.GetValue<string>());
        var everything = await ReadAsync(
            await Client.PostAsJsonAsync("/api/refreshes", new { all = true }), HttpStatusCode.Accepted);
        var everythingEnded = await ReadOnceEndedAsync(Client, everything["id"]!.GetValue<string>());

        // Every transformation there is, named one by one.
        var registered = (await ReadAsync(await Client.GetAsync("/api/transformations"), HttpStatusCode.OK)).AsArray()
            .Select(each => each!["id"]!.GetValue<string>())
            .ToArray();
        var allNamed = await ReadAsync(
            await Client.PostAsJsonAsync("/api/refreshes", new { transformationIds = registered }), HttpStatusCode.Accepted);
        await ReadOnceEndedAsync(Client, allNamed["id"]!.GetValue<string>());
        var neither = await ReadAsync(await Client.PostAsJsonAsync("/api/refreshes", new { comment = "Nothing named" }), HttpStatusCode.BadRequest);
        var noneNamed = await Client.PostAsJsonAsync("/api/refreshes", new { transformationIds = Array.Empty<string>() });
        var both = await ReadAsync(
            await Client.PostAsJsonAsync("/api/refreshes", new { all = true, transformationIds = new[] { first } }),
            HttpStatusCode.BadRequest);
        var listed = await ReadAsync(await Client.GetAsync("/api/refreshes?limit=2"), HttpStatusCode.OK);

        // The two that were named, in one run, each with what its table held before and after.
        Assert.Equal(("Some", "Selected"), (chosen["coverage"]!.GetValue<string>(), chosen["scope"]!.GetValue<string>()));
        Assert.Equal("Succeeded", StatusOf(chosenEnded));
        Assert.Equal(
            new[] { first, second }.Order(StringComparer.Ordinal),
            chosenEnded["executions"]!.AsArray().Select(each => each!["transformationId"]!.GetValue<string>()));
        Assert.All(chosenEnded["executions"]!.AsArray(), each => Assert.Equal(
            (0L, 3L, 0L),
            (each!["rowsBefore"]!.GetValue<long>(), each["rowsAfter"]!.GetValue<long>(), each["rowsDeleted"]!.GetValue<long>())));

        // Everything, which is the two of this test and whatever other tests registered.
        Assert.Equal(("All", "All"), (everything["coverage"]!.GetValue<string>(), everything["scope"]!.GetValue<string>()));
        Assert.NotEqual("Running", StatusOf(everythingEnded));
        Assert.Contains(
            everythingEnded["executions"]!.AsArray(), each => each!["transformationId"]!.GetValue<string>() == first);

        // Naming every transformation is asking for everything, and the run says so.
        Assert.Equal(("All", "All"), (allNamed["coverage"]!.GetValue<string>(), allNamed["scope"]!.GetValue<string>()));
        Assert.Equal(registered.Length, allNamed["executions"]!.AsArray().Count);

        // The list of runs says the kind of each, the newest first.
        Assert.Equal(["All", "All"], listed["items"]!.AsArray().Select(run => run!["coverage"]!.GetValue<string>()));

        // A request has to say one of the two, so one that names nothing refreshes nothing.
        Assert.Equal(
            "The request names no transformation and does not say to refresh everything. It has to say one of the two.",
            neither["detail"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.BadRequest, noneNamed.StatusCode);
        Assert.Equal(
            "The request says to refresh everything and also names transformations. It has to say one of the two.",
            both["detail"]!.GetValue<string>());
    }

    [Fact]
    public async Task WhileARunIsGoingOnAnotherIsRefusedAndItCanBeCancelledFromAnyHost()
    {
        var (id, _) = await RegisterSalesAsync();
        var (other, _) = await RegisterSalesAsync();
        var table = DataTransformationInternalDefinition.OutputTableOf(id);

        // Another host over the same database, as a second instance or a command line would be.
        await using var elsewhere = await Api.StartApiAsync(Api.ConnectionString);

        JsonNode started;
        JsonNode second;
        JsonNode asked;
        JsonNode ended;
        var held = await Api.Sql.BeginBatchAsync();
        try
        {
            // The load waits for this row, which has an ID it is about to add.
            await held.ExecuteAsync(new InsertRowsCommand(table, OrderColumns, [[1L, "held up", 0m]]));
            started = await ReadAsync(await Client.PostAsJsonAsync("/api/refreshes", new { transformationIds = new[] { id } }), HttpStatusCode.Accepted);
            var runId = started["id"]!.GetValue<string>();

            second = await ReadAsync(
                await elsewhere.Client.PostAsJsonAsync("/api/refreshes", new { transformationIds = new[] { other } }), HttpStatusCode.Conflict);
            asked = await ReadAsync(await elsewhere.Client.PostAsync($"/api/refreshes/{runId}/cancel", null), HttpStatusCode.Accepted);
            ended = await ReadOnceEndedAsync(elsewhere.Client, runId);
        }
        finally
        {
            await held.DisposeAsync();
        }

        Assert.StartsWith($"A refresh is already running: run {started["id"]!.GetValue<string>()}", second["detail"]!.GetValue<string>());
        Assert.Contains($"by {NoUser}", second["detail"]!.GetValue<string>());

        // The request is recorded at once, and the host that runs the run sees it soon after.
        Assert.Equal("Running", StatusOf(asked));
        Assert.NotNull(asked["cancelRequestedAt"]);
        Assert.Equal("Cancelled", StatusOf(ended));
        Assert.Equal("Cancelled", StatusOf(Assert.Single(ended["executions"]!.AsArray())!));

        // A run that has ended cannot be cancelled, and nor can one that is not there.
        var late = await Client.PostAsync($"/api/refreshes/{ended["id"]!.GetValue<string>()}/cancel", null);
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.PostAsync($"/api/refreshes/{Guid.NewGuid()}/cancel", null)).StatusCode);

        // What was refused can run now.
        var next = await ReadAsync(await Client.PostAsJsonAsync("/api/refreshes", new { transformationIds = new[] { other } }), HttpStatusCode.Accepted);
        Assert.Equal("Succeeded", StatusOf(await ReadOnceEndedAsync(Client, next["id"]!.GetValue<string>())));
    }

    [Fact]
    public async Task ATransformationIsChangedAndRemoved()
    {
        var (id, dataset) = await RegisterSalesAsync();

        var renamed = await ReadAsync(
            await Client.PutAsJsonAsync($"/api/transformations/{id}", Sales(id, dataset, name: "Sales by order")), HttpStatusCode.OK);
        var preview = await ReadAsync(
            await Client.PutAsJsonAsync($"/api/transformations/{id}?preview=true", Sales(id, dataset, where: " WHERE order_id <> 2")),
            HttpStatusCode.OK);
        var changed = await ReadAsync(
            await Client.PutAsJsonAsync($"/api/transformations/{id}", Sales(id, dataset, where: " WHERE order_id <> 2")),
            HttpStatusCode.OK);
        var unknown = await Client.PutAsJsonAsync($"/api/transformations/{Unique("missing")}", Sales("x", dataset));
        var revisions = await ReadAsync(await Client.GetAsync($"/api/transformations/{id}/revisions"), HttpStatusCode.OK);
        var noRevisions = await Client.GetAsync($"/api/transformations/{Unique("missing")}/revisions");
        var removal = await ReadAsync(await Client.DeleteAsync($"/api/transformations/{id}?preview=true"), HttpStatusCode.OK);
        var removed = await Client.DeleteAsync($"/api/transformations/{id}");
        var gone = await Client.DeleteAsync($"/api/transformations/{id}");

        Assert.Equal(("Sales by order", 1), (renamed["name"]!.GetValue<string>(), renamed["revision"]!.GetValue<int>()));
        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(2, changed["revision"]!.GetValue<int>());
        Assert.EndsWith("WHERE order_id <> 2", changed["sql"]!.GetValue<string>());
        Assert.Empty(changed["problems"]!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        // The history: the revision the change made, then the one it was registered with. The new name made none.
        Assert.Equal([2, 1], revisions.AsArray().Select(revision => revision!["revision"]!.GetValue<int>()));
        Assert.EndsWith("WHERE order_id <> 2", revisions[0]!["sql"]!.GetValue<string>());
        Assert.DoesNotContain("WHERE", revisions[1]!["sql"]!.GetValue<string>());
        Assert.Equal(NoUser, revisions[0]!["createdBy"]!.GetValue<string>());
        Assert.Equal(
            ["order_id", "customer", "amount"],
            revisions[1]!["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>()));
        Assert.Equal(["order_id"], revisions[1]!["mergeKeyColumns"]!.AsArray().Select(column => column!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.NotFound, noRevisions.StatusCode);
        Assert.True(removal["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task WhatIsDoneToATransformationIsKeptWithWhoDidItAndWhy()
    {
        var dataset = await CreateOrdersAsync();
        var id = Unique("sales");
        var path = $"/api/transformations/{id}";

        // A definition with the reason for registering it or changing to it, which is no part of it.
        JsonNode Because(object definition, string comment)
        {
            var body = System.Text.Json.JsonSerializer.SerializeToNode(definition)!;
            body["comment"] = comment;
            return body;
        }

        // Registered with a reason, renamed with one, given other SQL without one, and saved as it is.
        await ReadAsync(
            await Client.PostAsJsonAsync("/api/transformations", Because(Sales(id, dataset), "The first of the sales tables")),
            HttpStatusCode.Created);
        await ReadAsync(
            await Client.PutAsJsonAsync(path, Because(Sales(id, dataset, name: "Sales by order"), "Said what it is")),
            HttpStatusCode.OK);
        var narrowed = Sales(id, dataset, name: "Sales by order", where: " WHERE order_id <> 2");
        await ReadAsync(await Client.PutAsJsonAsync(path, narrowed), HttpStatusCode.OK);
        await ReadAsync(await Client.PutAsJsonAsync(path, Because(narrowed, "Nothing, really")), HttpStatusCode.OK);

        var changes = await ReadAsync(await Client.GetAsync($"{path}/changes"), HttpStatusCode.OK);
        var revisions = await ReadAsync(await Client.GetAsync($"{path}/revisions"), HttpStatusCode.OK);

        // The latest first. The new name made no revision and is an entry all the same, and
        // saving the transformation as it was is none.
        Assert.Equal(
            [("Changed", 2, null), ("Changed", 1, "Said what it is"), ("Registered", 1, "The first of the sales tables")],
            changes.AsArray().Select(change => (
                change!["kind"]!.GetValue<string>(),
                change["revision"]!.GetValue<int>(),
                change["comment"]?.GetValue<string>())));
        Assert.Equal([3, 2, 1], changes.AsArray().Select(change => change!["sequence"]!.GetValue<int>()));
        Assert.Equal(
            ["Sales by order", "Sales by order", null],
            changes.AsArray().Select(change => change!["name"]?.GetValue<string>()));
        Assert.All(changes.AsArray(), change => Assert.Equal(NoUser, change!["changedBy"]!.GetValue<string>()));

        // An entry that brought a revision was made when the revision was.
        Assert.Equal([2, 1], revisions.AsArray().Select(revision => revision!["revision"]!.GetValue<int>()));
        Assert.Equal(revisions[0]!["createdAt"]!.GetValue<string>(), changes[0]!["changedAt"]!.GetValue<string>());
        Assert.Equal(revisions[1]!["createdAt"]!.GetValue<string>(), changes[2]!["changedAt"]!.GetValue<string>());

        // What is not there has no changes to read, and neither has what was removed.
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"/api/transformations/{Unique("missing")}/changes")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"{path}/changes")).StatusCode);
    }

    // What the host does by itself as it starts and stops

    [Fact]
    public async Task AHostThatStartsRecordsTheRunsThatWereLeftUnfinishedAsInterrupted()
    {
        var connectionString = await Api.CreateDatabaseAsync();
        await using var database = new PostgresSqlDbController(connectionString);
        await new AbcDwDatabase(database).SetUpAsync();
        var startedAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        var left = Guid.CreateVersion7(startedAt);
        await database.ExecuteAsync(new InsertRowsCommand(
            new SqlObjectName("transformation_registry", "refresh_run"),
            [new("id"), new("scope"), new("status"), new("started_at")],
            [[left, "All", "Running", startedAt]]));

        await using var host = await Api.StartApiAsync(connectionString);
        var run = await ReadOnceEndedAsync(host.Client, left.ToString());

        Assert.Equal("Interrupted", StatusOf(run));
        Assert.NotNull(run["completedAt"]);
    }

    [Fact]
    public async Task AHostStartsAlsoWhenItsDatabaseIsNotSetUpOrCannotBeReached()
    {
        var connectionString = await Api.CreateDatabaseAsync();

        await using var notSetUp = await Api.StartApiAsync(connectionString);
        await using var unreachable = await Api.StartApiAsync(ApiFixture.UnreachableConnectionString, signedIn: false);

        await ReadAsync(await notSetUp.Client.GetAsync("/api/health"), HttpStatusCode.OK);
        await ReadAsync(await unreachable.Client.GetAsync("/api/health"), HttpStatusCode.ServiceUnavailable);
        await ReadAsync(await notSetUp.Client.GetAsync("/api/transformations"), HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task AHostThatIsStoppedCancelsTheRunItIsAt()
    {
        var connectionString = await Api.CreateDatabaseAsync();
        await using var database = new PostgresSqlDbController(connectionString);
        await new AbcDwDatabase(database).SetUpAsync();
        var host = await Api.StartApiAsync(connectionString);
        string runId;
        var held = await database.BeginBatchAsync();
        try
        {
            // The same orders and transformation as elsewhere, in a database of this test's own.
            var source = new DataSource { Id = "erp" };
            var databases = new DatabaseSourceController(database);
            await databases.CreateAsync(source);
            var orders = new SqlObjectName("landed", "orders");
            await database.ExecuteAsync(new CreateSchemaCommand(orders.Schema));
            await database.ExecuteAsync(new CreateTableCommand(new SqlTable
            {
                Name = orders,
                Columns =
                [
                    new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                    new SqlColumn { Name = new("customer"), DataKind = SqlDataKind.String, MaxLength = 40, IsNullable = false },
                    new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2 },
                ],
                KeyColumns = [new("order_id")],
            }));
            await database.ExecuteAsync(new InsertRowsCommand(orders, OrderColumns, [[1L, "acme", 10.5m]]));
            await databases.RegisterAsync(source.Id, "orders", orders, OrderColumns);
            await ReadAsync(
                await host.Client.PostAsJsonAsync("/api/transformations", Sales("sales", "source_erp.orders")), HttpStatusCode.Created);

            await held.ExecuteAsync(new InsertRowsCommand(
                DataTransformationInternalDefinition.OutputTableOf("sales"), OrderColumns, [[1L, "held up", 0m]]));
            var started = await ReadAsync(
                await host.Client.PostAsJsonAsync("/api/refreshes", new { transformationIds = new[] { "sales" } }), HttpStatusCode.Accepted);
            runId = started["id"]!.GetValue<string>();

            // Stopping the host waits for the run to be recorded as ended.
            await host.DisposeAsync();
        }
        finally
        {
            await held.DisposeAsync();
        }

        var run = (await new DataRefreshController(database).GetRunAsync(Guid.Parse(runId)))!;
        Assert.Equal(DataRefreshStatus.Cancelled, run.Status);
        Assert.NotNull(run.CompletedAt);
    }
}
