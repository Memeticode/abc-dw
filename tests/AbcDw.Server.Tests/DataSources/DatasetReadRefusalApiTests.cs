using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// That a dataset says, through the API, when the SQL of a transformation or a validation
/// would be refused it: such SQL runs as the role <c>abcdw_engineer</c>, and not as the login
/// the dataset is registered and looked at with.
/// </summary>
public sealed class DatasetReadRefusalApiTests(ApiFixture api) : ApiTests(api)
{
    [Fact]
    public async Task ADatasetSaysWhyATransformationCannotReadItFromWhenItIsRegisteredAndNoLongerOnceItCan()
    {
        var source = Unique("erp");
        await ReadAsync(await Client.PostAsJsonAsync("/api/data-sources", new { id = source }), HttpStatusCode.Created);
        var landed = Unique("landed");
        var table = new SqlObjectName(landed, "orders");
        await Api.Sql.ExecuteAsync(new CreateSchemaCommand(landed));
        await Api.Sql.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns = [new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false }],
            KeyColumns = [new("order_id")],
        }));
        await Api.Sql.ExecuteAsync(new InsertRowsCommand(table, [new("order_id")], [[1L], [2L]]));
        var path = $"/api/data-sources/{source}/datasets/orders";
        var view = $"source_{source}.orders";
        var reading = new { sql = $"SELECT order_id FROM {view}" };

        // Registered, its view is given to the consumers, whose role the engineer has, so there is nothing to say.
        var registered = await ReadAsync(
            await Client.PostAsJsonAsync(
                $"/api/data-sources/{source}/datasets",
                new { id = "orders", backingRelation = new { schema = landed, name = "orders" }, columns = new[] { "order_id" } }),
            HttpStatusCode.Created);
        Assert.True(registered.AsObject().ContainsKey("readRefusal"));
        Assert.Null(registered["readRefusal"]);
        await ReadAsync(await Client.PostAsJsonAsync("/api/transformations/inspect/rows", reading), HttpStatusCode.OK);

        // Taken from them, as whoever administers the database can, the dataset says what the SQL
        // of a transformation will be told, while it is as it was registered and can be looked at.
        await Api.ExecuteAsync($"REVOKE SELECT ON {view} FROM abcdw_consumer");

        var refused = await GetAsync(path);
        Assert.Equal($"Role abcdw_engineer has not been given {view} to read.", refused["readRefusal"]!.GetValue<string>());
        Assert.Empty(refused["problems"]!.AsArray());
        Assert.Equal(2L, (await GetAsync($"{path}/rows"))["totalRowCount"]!.GetValue<long>());
        await AssertProblemAsync(
            await Client.PostAsJsonAsync("/api/transformations/inspect/rows", reading),
            HttpStatusCode.Conflict,
            "permission denied for view orders");

        await Api.ExecuteAsync($"GRANT SELECT ON {view} TO abcdw_consumer");

        Assert.Null((await GetAsync(path))["readRefusal"]);
    }

    [Fact]
    public async Task ADatasetThatNoLongerAgreesWithTheDatabaseSaysThatAndIsNotAskedWhetherSqlMayReadIt()
    {
        var source = Unique("erp");
        await ReadAsync(await Client.PostAsJsonAsync("/api/data-sources", new { id = source }), HttpStatusCode.Created);
        var landed = Unique("landed");
        var table = new SqlObjectName(landed, "orders");
        await Api.Sql.ExecuteAsync(new CreateSchemaCommand(landed));
        await Api.Sql.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns = [new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false }],
            KeyColumns = [new("order_id")],
        }));
        await ReadAsync(
            await Client.PostAsJsonAsync(
                $"/api/data-sources/{source}/datasets",
                new { id = "orders", backingRelation = new { schema = landed, name = "orders" }, columns = new[] { "order_id" } }),
            HttpStatusCode.Created);

        // Both at once: the view is taken from the consumers, and it is dropped.
        await Api.ExecuteAsync($"REVOKE SELECT ON source_{source}.orders FROM abcdw_consumer");
        await Api.ExecuteAsync($"DROP VIEW source_{source}.orders");

        var dataset = await GetAsync($"/api/data-sources/{source}/datasets/orders");
        Assert.Equal(
            [$"Its view, source_{source}.orders, is missing."],
            dataset["problems"]!.AsArray().Select(problem => problem!.GetValue<string>()));
        Assert.Null(dataset["readRefusal"]);
    }
}
