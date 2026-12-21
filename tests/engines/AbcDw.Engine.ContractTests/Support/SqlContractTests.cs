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

    /// <summary>The data kinds the engine holds, in the order of <see cref="SqlDataKind"/>.</summary>
    protected SqlDataKind[] Kinds => [.. Engine.DataKinds];

    /// <summary>One value of each of <see cref="Kinds"/>, in their order, which another seed gives another value of.</summary>
    protected object[] OneOfEachKind(int seed)
    {
        var values = new Dictionary<SqlDataKind, object>
        {
            [SqlDataKind.Boolean] = seed % 2 == 0,
            [SqlDataKind.Int16] = (short)(seed + 1),
            [SqlDataKind.Int32] = seed + 2,
            [SqlDataKind.Int64] = seed + 3L,
            [SqlDataKind.Float32] = seed + 0.5f,
            [SqlDataKind.Float64] = seed + 0.25,
            [SqlDataKind.Decimal] = seed + 12.34m,
            [SqlDataKind.String] = $"text {seed}",
            [SqlDataKind.Uuid] = new Guid(seed, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11),
            [SqlDataKind.Binary] = new byte[] { 1, 2, (byte)seed },
            [SqlDataKind.Date] = new DateOnly(2026, 1, 1).AddDays(seed),
            [SqlDataKind.Time] = new TimeOnly(12, 30, seed),
            [SqlDataKind.DateTime] = new DateTime(2026, 1, 5, 10, 0, seed),
            [SqlDataKind.DateTimeOffset] = new DateTimeOffset(2026, 1, 5, 10, 0, seed, TimeSpan.Zero),
            [SqlDataKind.JSON] = $$"""{"seed": {{seed}}}""",
            [SqlDataKind.Geography] = $"POINT ({seed}.5 51.25)",
            [SqlDataKind.Geometry] = $"SRID=28992;LINESTRING (0 0, {seed} 4.5)",
        };
        return Kinds.Select(kind => values[kind]).ToArray();
    }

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
