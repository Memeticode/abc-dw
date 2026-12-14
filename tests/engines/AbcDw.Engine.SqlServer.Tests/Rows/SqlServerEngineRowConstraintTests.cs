using AbcDw.Engine.ContractTests;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>
/// Behaviour specific to SQL Server: a rule made outside ABCDw that rows break is not one the
/// model can describe, so what SQL Server says is passed on as it is. A check made outside it
/// is one the model reads, and is told by its SQL. SQL Server reports a check with the same
/// error number as a foreign key, so the two are told apart by name.
/// </summary>
public sealed class SqlServerEngineRowConstraintTests(SqlServerFixture sqlServer)
{
    [Fact]
    public async Task RuleTheModelCannotDescribeIsReportedInTheDatabasesOwnWords()
    {
        var name = new SqlObjectName("warehouse", SqlEngineFixture.Unique("stock"));
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{name.Schema}].[{name.Name}] (
                sku nvarchar(20) PRIMARY KEY, barcode nvarchar(20) UNIQUE, quantity int CHECK (quantity >= 0));
            INSERT INTO [{name.Schema}].[{name.Name}] VALUES ('bolt', '0001', 5);
            """);

        // A unique constraint that was not made as an index of the model, and a check, which
        // the model reads however it was made.
        var check = await Assert.ThrowsAsync<SqlConstraintException>(
            () => sqlServer.InsertRowsAsync(name, ["sku", "quantity"], ["nut", -1]));
        var unique = await Assert.ThrowsAsync<SqlException>(
            () => sqlServer.InsertRowsAsync(name, ["sku", "barcode"], ["nut", "0001"]));
        // The key is one the model knows, however the table was made.
        var key = await Assert.ThrowsAsync<SqlConstraintException>(
            () => sqlServer.InsertRowsAsync(name, ["sku", "quantity"], ["bolt", 1]));

        Assert.Equal(SqlConstraintKind.BrokenCheck, check.Kind);
        Assert.Equal(547, Assert.IsType<SqlException>(check.InnerException).Number);
        Assert.Contains("would not meet the check ([quantity]>=(0))", check.Message);
        Assert.Equal(2627, unique.Number);
        Assert.Equal(SqlConstraintKind.DuplicateKey, key.Kind);
        Assert.Contains("the same key (sku)", key.Message);
    }

    [Fact]
    public async Task ForeignKeyNamedLikeAColumnIsNotBlamedForACheckOnThatColumn()
    {
        // SQL Server's message names the constraint, the database, the table, and the column,
        // each in quotes. Only the first is the rule that was broken.
        var quantity = SqlEngineFixture.Unique("quantity");
        var customers = new SqlObjectName("warehouse", SqlEngineFixture.Unique("customers"));
        await sqlServer.Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = customers,
            Columns = [new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String }],
            KeyColumns = [new("code")],
        }));
        var invoices = new SqlObjectName("warehouse", SqlEngineFixture.Unique("invoices"));
        await sqlServer.Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = invoices,
            Columns =
            [
                new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String },
                new SqlColumn { Name = new(quantity), DataKind = SqlDataKind.Int32 },
            ],
            ForeignKeys =
            [
                // The foreign key has the name of the column the check is on.
                new SqlForeignKey
                {
                    Name = quantity,
                    Columns = [new("code")],
                    ReferencedTable = customers,
                    ReferencedColumns = [new("code")],
                },
            ],
        }));
        await sqlServer.ExecuteAsync(
            $"ALTER TABLE [{invoices.Schema}].[{invoices.Name}] ADD CHECK ([{quantity}] >= 0);");

        var check = await Assert.ThrowsAsync<SqlConstraintException>(
            () => sqlServer.InsertRowsAsync(invoices, [quantity], [-1]));
        var missing = await Assert.ThrowsAsync<SqlConstraintException>(
            () => sqlServer.InsertRowsAsync(invoices, ["code", quantity], ["NOBODY", 1]));

        Assert.Equal(SqlConstraintKind.BrokenCheck, check.Kind);
        Assert.NotEqual(quantity, check.ConstraintName);
        Assert.Contains($"'{quantity}'", check.InnerException!.Message);
        Assert.Equal(SqlConstraintKind.MissingReferencedRow, missing.Kind);
        Assert.Equal(quantity, missing.ConstraintName);
    }
}
