using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The pieces of SQL text an engine hands out through <see cref="ISqlDialect"/>, used here to
/// write view definitions that every engine accepts.
/// </summary>
public abstract class DialectContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private ISqlDialect Dialect => Controller.Dialect;

    [Fact]
    public async Task QuotedNamesCanBeUsedInADefinitionEvenWhenTheyAreReservedWords()
    {
        var table = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                new SqlColumn { Name = new("order"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("user"), DataKind = SqlDataKind.String },
            ],
            KeyColumns = [new("order")],
        }));
        await Engine.InsertRowsAsync(table, ["order", "user"], [1L, "Ada"]);

        var view = new SqlObjectName("transform", Unique("v_orders"));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition =
                $"SELECT {Dialect.Quote(new SqlColumnName("order"))}, {Dialect.Quote("user")} " +
                $"FROM {Dialect.Quote(table)}",
        }));

        Assert.Equal(new object?[][] { new object?[] { 1L, "Ada" } }, await RowsAsync(view, "order", "user"));
    }

    [Fact]
    public void UnsafeNameIsRejected()
    {
        Assert.Throws<ArgumentException>(() => Dialect.Quote("orders; DROP TABLE x"));
        Assert.Throws<ArgumentException>(() => Dialect.Quote(new SqlColumnName("a\"b")));
        Assert.Throws<ArgumentException>(() => Dialect.Quote(new SqlObjectName("warehouse", "a]b")));

        // A line break at the end is part of the name, and no name may have one.
        Assert.Throws<ArgumentException>(() => Dialect.Quote("orders\n"));
    }

    [Fact]
    public async Task CurrentTimestampIsTheMomentItIsReadAsAnInstant()
    {
        var view = new SqlObjectName("transform", Unique("v_now"));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT {Dialect.CurrentTimestamp} AS moment",
        }));

        var before = DateTimeOffset.UtcNow.AddMinutes(-5);
        var result = await Controller.QueryAsync(new GetRowsQuery(view, 1));

        Assert.Equal(SqlDataKind.DateTimeOffset, Assert.Single(result.Columns).DataKind);
        var moment = Assert.IsType<DateTimeOffset>(Assert.Single(result.Rows)[0]);
        Assert.InRange(moment, before, DateTimeOffset.UtcNow.AddMinutes(5));
    }
}
