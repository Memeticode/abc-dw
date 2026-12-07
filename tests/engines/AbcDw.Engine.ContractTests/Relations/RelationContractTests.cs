using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>Listing everything rows can be read from, and reading the columns of any of it.</summary>
public abstract class RelationContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private async Task<(SqlObjectName Table, SqlObjectName View)> CreateOrdersAndViewAsync(string schema)
    {
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        var table = new SqlObjectName(schema, "orders");
        var view = new SqlObjectName(schema, "large_orders");
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(table)));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT order_id, amount FROM {schema}.orders WHERE amount > 100",
        }));
        return (table, view);
    }

    [Fact]
    public async Task RelationsAreTheTablesAndViewsOfEverySchemaInNameOrder()
    {
        var first = Unique("first");
        var second = Unique("second");
        var (table, view) = await CreateOrdersAndViewAsync(first);
        var other = new SqlObjectName(second, "customers");
        await Controller.ExecuteAsync(new CreateSchemaCommand(second));
        await Controller.ExecuteAsync(new CreateTableCommand(OrdersTable(other)));

        var relations = await Controller.QueryAsync(new GetRelationsQuery());

        Assert.Equal(
            [new SqlRelation(view, SqlRelationKind.View), new SqlRelation(table, SqlRelationKind.Table)],
            relations.Where(relation => relation.Name.Schema == first));
        Assert.Equal(
            [new SqlRelation(other, SqlRelationKind.Table)], relations.Where(relation => relation.Name.Schema == second));
        Assert.Equal(
            relations.OrderBy(relation => relation.Name.Schema, StringComparer.Ordinal)
                .ThenBy(relation => relation.Name.Name, StringComparer.Ordinal),
            relations);
    }

    [Fact]
    public async Task RelationsLeaveOutTheSchemasOfTheEngineItself()
    {
        var relations = await Controller.QueryAsync(new GetRelationsQuery());

        Assert.NotEmpty(relations);
        Assert.DoesNotContain(relations, relation => relation.Name.Schema is
            "pg_catalog" or "information_schema" or "sys" or "INFORMATION_SCHEMA");
    }

    [Fact]
    public async Task ColumnsOfATableAreReadWithTheirKinds()
    {
        var (table, _) = await CreateOrdersAndViewAsync(Unique("sales"));

        var columns = await Controller.QueryAsync(new GetRelationColumnsQuery(table));

        Assert.NotNull(columns);
        Assert.Equal(["order_id", "customer", "amount", "ordered_on"], columns.Select(column => column.Name));
        Assert.All(columns, column => Assert.Null(column.Unusable));
        Assert.All(columns, column => Assert.False(string.IsNullOrWhiteSpace(column.TypeName)));
        Assert.Equal(
            [SqlDataKind.Int64, SqlDataKind.String, SqlDataKind.Decimal, SqlDataKind.Date],
            columns.Select(column => column.Column!.DataKind));
        Assert.Equal(columns.Select(column => column.Name), columns.Select(column => column.Column!.Name.Name));
        Assert.False(columns[0].Column!.IsNullable);
        Assert.True(columns[1].Column!.IsNullable);
    }

    [Fact]
    public async Task ColumnsOfAViewAreRead()
    {
        var (_, view) = await CreateOrdersAndViewAsync(Unique("sales"));

        var columns = await Controller.QueryAsync(new GetRelationColumnsQuery(view));

        Assert.NotNull(columns);
        Assert.Equal(["order_id", "amount"], columns.Select(column => column.Name));
        Assert.Equal([SqlDataKind.Int64, SqlDataKind.Decimal], columns.Select(column => column.Column!.DataKind));
    }

    [Fact]
    public async Task AColumnWhoseTypeHasNoDataKindIsReportedAndTheOthersAreStillRead()
    {
        var table = new SqlObjectName("warehouse", Unique("shapes"));
        await Engine.CreateTableWithUnsupportedColumnAsync(table);

        var columns = await Controller.QueryAsync(new GetRelationColumnsQuery(table));

        Assert.NotNull(columns);
        Assert.Equal(["id", "outline"], columns.Select(column => column.Name));
        Assert.Equal(SqlDataKind.Int64, columns[0].Column!.DataKind);
        Assert.Null(columns[0].Unusable);
        Assert.Null(columns[1].Column);
        Assert.Equal($"No data kind represents its type, {columns[1].TypeName}.", columns[1].Unusable);
    }

    [Fact]
    public async Task ARelationThatDoesNotExistHasNoColumnsToRead()
    {
        Assert.Null(await Controller.QueryAsync(new GetRelationColumnsQuery(new("warehouse", Unique("missing")))));
        Assert.Null(await Controller.QueryAsync(new GetRelationColumnsQuery(new(Unique("missing"), "orders"))));
    }

    [Fact]
    public async Task RelationsAndTheirColumnsCanBeReadInsideABatch()
    {
        var schema = Unique("sales");
        await using var batch = await Controller.BeginBatchAsync();
        await batch.ExecuteAsync(new CreateSchemaCommand(schema));
        await batch.ExecuteAsync(new CreateTableCommand(OrdersTable(new(schema, "orders"))));

        var inside = await batch.QueryAsync(new GetRelationsQuery());
        var columns = await batch.QueryAsync(new GetRelationColumnsQuery(new(schema, "orders")));

        // The batch sees what it has made. Nobody else does, and it is gone when the batch is not committed.
        Assert.Contains(new SqlRelation(new(schema, "orders"), SqlRelationKind.Table), inside);
        Assert.Equal(4, columns!.Count);
    }
}
