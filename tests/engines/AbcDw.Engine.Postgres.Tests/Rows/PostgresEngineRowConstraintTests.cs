using AbcDw.Engine.ContractTests;
using Npgsql;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// Behaviour specific to PostgreSQL: a rule made outside ABCDw that rows break is not one the
/// model can describe, so what PostgreSQL says is passed on as it is. A check made outside it
/// is one the model reads, and is told by its SQL.
/// </summary>
public sealed class PostgresEngineRowConstraintTests(PostgresFixture postgres)
{
    [Fact]
    public async Task RuleTheModelCannotDescribeIsReportedInTheDatabasesOwnWords()
    {
        var name = new SqlObjectName("warehouse", SqlEngineFixture.Unique("stock"));
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{name.Schema}"."{name.Name}" (
                sku text PRIMARY KEY, barcode text UNIQUE, quantity integer CHECK (quantity >= 0));
            INSERT INTO "{name.Schema}"."{name.Name}" VALUES ('bolt', '0001', 5);
            """);

        // A unique constraint that was not made as an index of the model, and a check, which
        // the model reads however it was made.
        var check = await Assert.ThrowsAsync<SqlConstraintException>(
            () => postgres.InsertRowsAsync(name, ["sku", "quantity"], ["nut", -1]));
        var unique = await Assert.ThrowsAsync<PostgresException>(
            () => postgres.InsertRowsAsync(name, ["sku", "barcode"], ["nut", "0001"]));
        // The key is one the model knows, however the table was made.
        var key = await Assert.ThrowsAsync<SqlConstraintException>(
            () => postgres.InsertRowsAsync(name, ["sku", "quantity"], ["bolt", 1]));

        Assert.Equal(SqlConstraintKind.BrokenCheck, check.Kind);
        Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(check.InnerException).SqlState);
        Assert.Contains("would not meet the check (quantity >= 0)", check.Message);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, unique.SqlState);
        Assert.Equal(SqlConstraintKind.DuplicateKey, key.Kind);
        Assert.Contains("the same key (sku)", key.Message);
    }
}
