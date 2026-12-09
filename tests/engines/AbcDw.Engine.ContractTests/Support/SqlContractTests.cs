using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>Shared helpers for the contract tests.</summary>
public abstract class SqlContractTests(SqlEngineFixture engine)
{
    protected SqlEngineFixture Engine { get; } = engine;

    /// <summary>
    /// The controller under test. It reaches the database every test class shares, unless a
    /// class needs one of its own and says so here.
    /// </summary>
    protected virtual ISqlDbController Controller => Engine.Controller;

    protected static string Unique(string prefix) => SqlEngineFixture.Unique(prefix);

    /// <summary>An orders table keyed on <c>order_id</c>.</summary>
    protected static SqlTable OrdersTable(SqlObjectName name) => new()
    {
        Name = name,
        Columns =
        [
            new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
            new SqlColumn { Name = new("customer"), DataKind = SqlDataKind.String },
            new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal },
            new SqlColumn { Name = new("ordered_on"), DataKind = SqlDataKind.Date },
        ],
        KeyColumns = [new("order_id")],
    };

    /// <summary>
    /// Checks that a change to rows is refused because it would break a rule of the table, and
    /// that the refusal says which kind of rule and carries what the database itself said.
    /// </summary>
    protected static async Task<SqlConstraintException> AssertBreaksAsync(SqlConstraintKind kind, Func<Task> change)
    {
        var refusal = await Assert.ThrowsAsync<SqlConstraintException>(change);
        Assert.Equal(kind, refusal.Kind);
        Assert.IsAssignableFrom<System.Data.Common.DbException>(refusal.InnerException);
        return refusal;
    }

    protected static string[] ColumnNames(IEnumerable<SqlColumn> columns) =>
        columns.Select(column => column.Name.Name).ToArray();

    protected static SqlDataKind[] DataKinds(IEnumerable<SqlColumn> columns) =>
        columns.Select(column => column.DataKind).ToArray();

    /// <summary>Reads the named columns of every row in a table or view.</summary>
    protected async Task<object?[][]> RowsAsync(SqlObjectName source, params string[] columns)
    {
        var result = await Controller.QueryAsync(new GetRowsQuery(source, GetRowsQuery.MaxLimit)
        {
            Columns = columns.Select(column => new SqlColumnName(column)).ToArray(),
        });
        return result.Rows.Select(row => row.ToArray()).ToArray();
    }
}
