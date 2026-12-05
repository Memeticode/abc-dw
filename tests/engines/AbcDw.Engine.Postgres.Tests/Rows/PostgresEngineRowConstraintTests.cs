using AbcDw.Engine.ContractTests;
using Npgsql;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// Behaviour specific to PostgreSQL: a rule made outside ABCDw that rows break is not one the
/// model can describe, so what PostgreSQL says is passed on as it is.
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

        // A check, and a unique constraint that was not made as an index of the model.
        var check = await Assert.ThrowsAsync<PostgresException>(
            () => postgres.InsertRowsAsync(name, ["sku", "quantity"], ["nut", -1]));
        var unique = await Assert.ThrowsAsync<PostgresException>(
            () => postgres.InsertRowsAsync(name, ["sku", "barcode"], ["nut", "0001"]));
        // The key is one the model knows, however the table was made.
        var key = await Assert.ThrowsAsync<SqlConstraintException>(
            () => postgres.InsertRowsAsync(name, ["sku", "quantity"], ["bolt", 1]));

        Assert.Equal(PostgresErrorCodes.CheckViolation, check.SqlState);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, unique.SqlState);
        Assert.Equal(SqlConstraintKind.DuplicateKey, key.Kind);
        Assert.Contains("the same key (sku)", key.Message);
    }
}
