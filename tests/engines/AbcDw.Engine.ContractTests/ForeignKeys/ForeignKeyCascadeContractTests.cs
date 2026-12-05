using System.Data.Common;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>Foreign keys that delete the rows that refer to a deleted row.</summary>
public abstract class ForeignKeyCascadeContractTests(SqlEngineFixture engine) : ForeignKeyContractTestsBase(engine)
{
    /// <summary>A table keyed on <c>id</c> whose <c>parent_id</c> columns each cascade from one of the given tables.</summary>
    private async Task<SqlObjectName> CreateCascadingChildAsync(string prefix, params SqlObjectName[] parents)
    {
        var name = new SqlObjectName("warehouse", Unique(prefix));
        await Controller.ExecuteAsync(new CreateTableCommand(CascadingChild(name, parents)));
        return name;
    }

    private static SqlTable CascadingChild(SqlObjectName name, params SqlObjectName[] parents) => new()
    {
        Name = name,
        Columns = parents
            .Select((_, i) => new SqlColumn { Name = new($"parent_id{i}"), DataKind = SqlDataKind.Int64 })
            .Prepend(new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int64, IsNullable = false })
            .ToArray(),
        KeyColumns = [new("id")],
        ForeignKeys = parents
            .Select((parent, i) => ForeignKey(Unique("fk"), parent, $"parent_id{i}", "id", SqlForeignKeyAction.Cascade))
            .ToArray(),
    };

    [Fact]
    public async Task CascadingForeignKeyDeletesTheRowsThatReferToADeletedRow()
    {
        var customers = await CreateCustomersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));
        var foreignKey = ForeignKey(Unique("fk"), customers, "customer_code", "code", SqlForeignKeyAction.Cascade);
        await Controller.ExecuteAsync(new CreateTableCommand(InvoicesTable(name, foreignKey)));
        await Engine.InsertRowsAsync(customers, ["code"], ["ACME"]);
        await Engine.InsertRowsAsync(name, ["invoice_id", "customer_code"], [1L, "ACME"], [2L, "ACME"], [3L, null]);

        await Engine.DeleteRowsAsync(customers);

        // The row that referred to nothing is still there.
        Assert.Equal(
            new object?[][] { new object?[] { 3L, null } },
            await RowsAsync(name, "invoice_id", "customer_code"));
        var table = await Controller.QueryAsync(new GetTableQuery(name));
        Assert.NotNull(table);
        AssertSameForeignKey(foreignKey, Assert.Single(table.ForeignKeys));
    }

    [Fact]
    public async Task CascadingForeignKeyStillRejectsARowThatRefersToAMissingRow()
    {
        var customers = await CreateCustomersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));
        await Controller.ExecuteAsync(new CreateTableCommand(InvoicesTable(
            name, ForeignKey(Unique("fk"), customers, "customer_code", "code", SqlForeignKeyAction.Cascade))));

        await AssertBreaksAsync(
            SqlConstraintKind.MissingReferencedRow, () => Engine.InsertRowsAsync(name, ["invoice_id", "customer_code"], [1L, "NOBODY"]));
    }

    [Fact]
    public async Task DeleteCascadesThroughAChainOfTables()
    {
        var top = await CreateCascadingChildAsync("top");
        var middle = await CreateCascadingChildAsync("middle", top);
        var bottom = await CreateCascadingChildAsync("bottom", middle);
        await Engine.InsertRowsAsync(top, ["id"], [1L]);
        await Engine.InsertRowsAsync(middle, ["id", "parent_id0"], [10L, 1L]);
        await Engine.InsertRowsAsync(bottom, ["id", "parent_id0"], [100L, 10L], [101L, 10L]);

        await Engine.DeleteRowsAsync(top);

        Assert.Empty(await RowsAsync(middle, "id"));
        Assert.Empty(await RowsAsync(bottom, "id"));
    }

    [Fact]
    public async Task TableCanCascadeFromSeveralUnrelatedTables()
    {
        var left = await CreateCascadingChildAsync("left");
        var right = await CreateCascadingChildAsync("right");

        var bottom = await CreateCascadingChildAsync("bottom", left, right);

        var table = await Controller.QueryAsync(new GetTableQuery(bottom));
        Assert.NotNull(table);
        Assert.Equal(2, table.ForeignKeys.Count);
        Assert.All(table.ForeignKeys, foreignKey => Assert.Equal(SqlForeignKeyAction.Cascade, foreignKey.OnDelete));
    }

    [Fact]
    public async Task TableCanCascadeFromATableAndAlsoReferToItWithoutCascading()
    {
        var customers = await CreateCustomersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));

        await Controller.ExecuteAsync(new CreateTableCommand(InvoicesTable(
            name,
            ForeignKey(Unique("fk_a"), customers, "customer_code", "code", SqlForeignKeyAction.Cascade),
            ForeignKey(Unique("fk_b"), customers, "contact_email", "email"))));

        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task TwoCascadingForeignKeysToOneTableAreRejected()
    {
        var customers = await CreateCustomersAsync();
        var name = new SqlObjectName("warehouse", Unique("invoices"));

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new CreateTableCommand(InvoicesTable(
            name,
            ForeignKey(Unique("fk_a"), customers, "customer_code", "code", SqlForeignKeyAction.Cascade),
            ForeignKey(Unique("fk_b"), customers, "contact_email", "email", SqlForeignKeyAction.Cascade)))));

        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task TwoCascadingRoutesToOneTableThroughOtherTablesAreRejected()
    {
        var top = await CreateCascadingChildAsync("top");
        var left = await CreateCascadingChildAsync("left", top);
        var right = await CreateCascadingChildAsync("right", top);
        var name = new SqlObjectName("warehouse", Unique("bottom"));

        var error = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateTableCommand(CascadingChild(name, left, right))));

        Assert.Contains(top.Name, error.Message);
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)));
    }

    [Fact]
    public async Task CascadingForeignKeyFromATableToItselfIsRejected()
    {
        var name = new SqlObjectName("warehouse", Unique("employees"));

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateTableCommand(CascadingChild(name, name))));

        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(name, SqlObjectKind.Table)));
    }
}
