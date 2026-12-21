using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The whole way from a connection to a SQL Server to SQL that reads one of its tables,
/// through the API: the connection and its try, a source on one of its databases, a dataset,
/// its rows, the SQL of a transformation over it, which runs as the engineer's role, and the
/// constraints, indexes, and keys of its tables, for the Definition tab and the diagram.
/// </summary>
public sealed class SqlServerSourceApiTests(ApiFixture api) : ApiTests(api), IAsyncLifetime
{
    private (string Address, string Database, string Login, string Password) _server;
    private string _connection = "";

    public async ValueTask InitializeAsync()
    {
        _server = await Api.CreateSqlServerToConnectToAsync();
        await ReadAsync(
            await Client.PostAsync("/api/administration/database/connection-kinds/SqlServer/enable", null),
            HttpStatusCode.OK);
        _connection = Unique("mssql");
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>The rows of an answer, each as its values joined by bars, a null as nothing.</summary>
    private static string[] Values(JsonNode answer) =>
        answer["rows"]!.AsArray()
            .Select(row => string.Join("|", row!.AsArray().Select(value => value?.GetValue<object>().ToString())))
            .ToArray();

    private static string[] Texts(JsonNode? array, string property) =>
        array!.AsArray().Select(each => each![property]!.GetValue<string>()).ToArray();

    private object Connection(string encryption = "Require") => new
    {
        id = _connection,
        kind = "SqlServer",
        server = _server.Address,
        port = 1433,
        database = "master",
        login = _server.Login,
        password = _server.Password,
        encryption,
    };

    [Fact]
    public async Task ATableOfASqlServerBecomesADatasetThatATransformationReads()
    {
        // Trying it first, then making it.
        var tried = await ReadAsync(
            await Client.PostAsJsonAsync("/api/connections?test=true", Connection()), HttpStatusCode.OK);
        Assert.True(tried["reached"]!.GetValue<bool>(), tried.ToJsonString());
        Assert.Contains(_server.Database, tried["databases"]!.AsArray().Select(each => each!.GetValue<string>()));

        var made = await ReadAsync(await Client.PostAsJsonAsync("/api/connections", Connection()), HttpStatusCode.Created);
        Assert.Equal("SqlServer", made["kind"]!.GetValue<string>());
        Assert.Equal("Require", made["encryption"]!.GetValue<string>());

        var source = Unique("sales");
        await ReadAsync(
            await Client.PostAsJsonAsync(
                "/api/data-sources", new { id = source, connectionId = _connection, database = _server.Database }),
            HttpStatusCode.Created);

        // What the database holds, with SQL Server's names for the types of its columns.
        var columns = await ReadAsync(
            await Client.GetAsync($"/api/data-sources/{source}/relations/dbo/Orders/columns"), HttpStatusCode.OK);
        Assert.Contains("\"nvarchar\"", columns.ToJsonString());

        await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{source}/datasets", new
            {
                id = "orders",
                backingRelation = new { schema = "dbo", name = "Orders" },
                columns = new[] { "OrderId", "Customer", "Total", "PlacedAt" },
            }),
            HttpStatusCode.Created);

        var rows = await ReadAsync(
            await Client.GetAsync($"/api/data-sources/{source}/datasets/orders/rows"), HttpStatusCode.OK);
        Assert.Equal(2, rows["totalRowCount"]!.GetValue<long>());
        Assert.Equal(["1|Müller|12.5|2026-11-02T09:15:00", "2|Acme|899|"], Values(rows));

        // A transformation's SQL runs as the engineer's role, which did not make the connection.
        var read = await ReadAsync(
            await Client.PostAsJsonAsync("/api/transformations/inspect/rows", new
            {
                sql = $"SELECT \"Customer\", \"Total\" * 2 AS doubled FROM source_{source}.orders WHERE \"OrderId\" = 1",
            }),
            HttpStatusCode.OK);
        Assert.Equal(["Müller|25"], Values(read));
    }

    [Fact]
    public async Task TheConstraintsIndexesAndKeysOfItsTablesAreReadForTheDefinitionAndTheDiagram()
    {
        await ReadAsync(await Client.PostAsJsonAsync("/api/connections", Connection()), HttpStatusCode.Created);
        var source = Unique("sales");
        await ReadAsync(
            await Client.PostAsJsonAsync(
                "/api/data-sources", new { id = source, connectionId = _connection, database = _server.Database }),
            HttpStatusCode.Created);

        // What the page asks first: whether this database can read them. It can wherever it can connect.
        var kind = (await GetAsync("/api/administration/database/connection-kinds")).AsArray()
            .Single(each => each!["kind"]!.GetValue<string>() == "SqlServer")!;
        Assert.Equal("Available", kind["definitions"]!.GetValue<string>());
        Assert.Null(kind["definitionsReason"]);

        // Of a table that is not registered yet, as SQL Server would declare them. The login only
        // reads the rows, so the condition of the check is said to be there and not shown.
        var constraints = await GetAsync($"/api/data-sources/{source}/relations/dbo/OrderLines/constraints");
        Assert.Equal(["CK_OrderLines_Quantity", "FK_OrderLines_Orders", "PK_OrderLines"], Texts(constraints, "name"));
        Assert.Equal(["Check", "ForeignKey", "PrimaryKey"], Texts(constraints, "kind"));
        Assert.Equal(
            [
                $"CHECK (a condition the login {_server.Login} may not see)",
                "FOREIGN KEY ([OrderId]) REFERENCES [dbo].[Orders] ([OrderId])",
                "PRIMARY KEY CLUSTERED ([OrderId], [Line])",
            ],
            Texts(constraints, "definition"));
        Assert.Equal("Orders", constraints[1]!["referencedRelation"]!["name"]!.GetValue<string>());
        Assert.Equal(["Quantity"], constraints[0]!["columns"]!.AsArray().Select(column => column!.GetValue<string>()));

        var indexes = await GetAsync($"/api/data-sources/{source}/relations/dbo/OrderLines/indexes");
        Assert.Equal(["IX_OrderLines_Product", "PK_OrderLines"], Texts(indexes, "name"));
        Assert.Equal(["nonclustered", "clustered"], Texts(indexes, "method"));
        Assert.Equal(["Quantity"], indexes[0]!["includedColumns"]!.AsArray().Select(column => column!.GetValue<string>()));
        Assert.Equal("PK_OrderLines", indexes[1]!["constraint"]!.GetValue<string>());

        // A table that is not there has none to read.
        await ReadAsync(
            await Client.GetAsync($"/api/data-sources/{source}/relations/dbo/Nothing/constraints"), HttpStatusCode.NotFound);

        // The diagram of the source: the dataset, the table its foreign key refers to, which no
        // dataset reads, with its columns, and the keys of both.
        await ReadAsync(
            await Client.PostAsJsonAsync($"/api/data-sources/{source}/datasets", new
            {
                id = "order_lines",
                backingRelation = new { schema = "dbo", name = "OrderLines" },
                columns = new[] { "OrderId", "Line", "Product", "Quantity" },
            }),
            HttpStatusCode.Created);
        var diagram = await GetAsync($"/api/data-sources/{source}/diagram");
        Assert.Null(diagram["keysError"]);
        Assert.Equal(["order_lines"], Texts(diagram["datasets"], "id"));
        var other = Assert.Single(diagram["otherRelations"]!.AsArray())!;
        Assert.Equal("Orders", other["relation"]!["name"]!.GetValue<string>());
        Assert.Equal(["OrderId", "Customer", "Total", "PlacedAt"], Texts(other["columns"], "name"));
        var keys = diagram["keys"]!.AsArray();
        Assert.Equal(["OrderLines", "Orders"], keys.Select(relation => relation!["relation"]!["name"]!.GetValue<string>()));
        Assert.Equal(["FK_OrderLines_Orders", "PK_OrderLines"], Texts(keys[0]!["keys"], "name"));
        Assert.Equal(["PK_Orders"], Texts(keys[1]!["keys"], "name"));
    }

    [Fact]
    public async Task AConnectionToASqlServerThatIsToBeEncryptedAnotherWayIsRefusedWithTheWayItCanBe()
    {
        var response = await Client.PostAsJsonAsync("/api/connections", Connection(encryption: "Prefer"));

        var problem = await ReadAsync(response, HttpStatusCode.Conflict);
        Assert.StartsWith(
            "A link to a SQL Server is encrypted here as Require only, not as Prefer.",
            problem["detail"]!.GetValue<string>());
        await ReadAsync(await Client.GetAsync($"/api/connections/{_connection}"), HttpStatusCode.NotFound);
    }
}
