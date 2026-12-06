using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>
/// Behaviour specific to SQL Server when columns are changed: a column made outside ABCDw
/// keeps the type and collation it was made with unless its kind or size is changed, and a
/// view that no longer works still stands in the way.
/// </summary>
public sealed class SqlServerEngineColumnChangeTests(SqlServerFixture sqlServer)
{
    private ISqlDbController Controller => sqlServer.Controller;

    private async Task<SqlColumn> ColumnAsync(SqlObjectName table, string name) =>
        (await Controller.QueryAsync(new GetTableQuery(table)))!.Columns.Single(column => column.Name.Name == name);

    /// <summary>The type, size in bytes, collation, and nullability SQL Server has for a column, as one text.</summary>
    private async Task<string?> DeclaredAsync(SqlObjectName table, string column) =>
        (await sqlServer.ReadAsync(
            $"""
            SELECT CONCAT(TYPE_NAME(c.system_type_id), ' ', c.max_length, ' ', ISNULL(c.collation_name, '-'), ' ',
                          CASE WHEN c.is_nullable = 1 THEN 'null' ELSE 'not null' END)
            FROM sys.columns c
            WHERE c.object_id = OBJECT_ID(N'[{table.Schema}].[{table.Name}]') AND c.name = N'{column}'
            """)).Single();

    /// <summary>Creates a table of the kinds of column the model would not make itself, holding one row.</summary>
    private async Task<SqlObjectName> CreateHandMadeAsync()
    {
        var name = new SqlObjectName("warehouse", SqlEngineFixture.Unique("made_by_hand"));
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{name.Schema}].[{name.Name}] (
                id bigint NOT NULL PRIMARY KEY,
                narrow varchar(30) COLLATE Latin1_General_CS_AS NULL,
                stamp datetime NULL,
                cash money NULL,
                padded nchar(2) NULL);
            INSERT INTO [{name.Schema}].[{name.Name}] VALUES (1, 'Narrow', '2026-01-05T10:11:12', 1.5, N'ab');
            """);
        return name;
    }

    [Fact]
    public async Task ColumnThatOnlyChangesWhetherItAllowsNullKeepsTheTypeItWasMadeWith()
    {
        // SQL Server is told a column's whole type to change whether it allows null. Told the
        // type the model would give a new column, it would turn varchar into nvarchar,
        // datetime into datetime2, and money into decimal, and reset the collation.
        var table = await CreateHandMadeAsync();
        var columns = (await Controller.QueryAsync(new GetTableQuery(table)))!.Columns;

        await Controller.ExecuteAsync(new AlterTableCommand(table)
        {
            ChangeColumns = columns
                .Where(column => column.Name.Name != "id")
                .Select(column => new SqlColumnChange(column.Name, new SqlColumn
                {
                    Name = column.Name,
                    DataKind = column.DataKind,
                    IsNullable = false,
                    MaxLength = column.MaxLength,
                    Precision = column.Precision,
                    Scale = column.Scale,
                }))
                .ToArray(),
        });

        Assert.Equal("varchar 30 Latin1_General_CS_AS not null", await DeclaredAsync(table, "narrow"));
        Assert.Equal("datetime 8 - not null", await DeclaredAsync(table, "stamp"));
        Assert.Equal("money 8 - not null", await DeclaredAsync(table, "cash"));
        Assert.StartsWith("nchar 4 ", await DeclaredAsync(table, "padded"));
        Assert.False((await ColumnAsync(table, "narrow")).IsNullable);
    }

    [Fact]
    public async Task RenamedColumnKeepsTheTypeItWasMadeWith()
    {
        var table = await CreateHandMadeAsync();

        await Controller.ExecuteAsync(new AlterTableCommand(table)
        {
            ChangeColumns =
            [
                new SqlColumnChange(new("narrow"), new SqlColumn { Name = new("slim"), DataKind = SqlDataKind.String, MaxLength = 30 }),
            ],
        });

        Assert.Equal("varchar 30 Latin1_General_CS_AS null", await DeclaredAsync(table, "slim"));
    }

    [Fact]
    public async Task TextColumnThatIsGivenAnotherSizeGetsTheModelsTypeAndKeepsACollationOfItsOwn()
    {
        var table = await CreateHandMadeAsync();

        await Controller.ExecuteAsync(new AlterTableCommand(table)
        {
            ChangeColumns =
            [
                new SqlColumnChange(new("narrow"), new SqlColumn { Name = new("narrow"), DataKind = SqlDataKind.String, MaxLength = 50 }),
            ],
        });

        // Two bytes for each of the fifty characters.
        Assert.Equal("nvarchar 100 Latin1_General_CS_AS null", await DeclaredAsync(table, "narrow"));
        Assert.Equal(50, (await ColumnAsync(table, "narrow")).MaxLength);
        Assert.Equal("Narrow", (await Controller.QueryAsync(new GetRowsQuery(table, 10))).Rows[0][1]);
    }

    [Fact]
    public async Task ViewThatNoLongerWorksCountsAsReadingEveryColumn()
    {
        // SQL Server lets a column be renamed behind the model's back, which leaves a view that
        // reads it broken. What such a view reads can no longer be worked out.
        var table = new SqlObjectName("warehouse", SqlEngineFixture.Unique("countries"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, MaxLength = 3 },
                new SqlColumn { Name = new("label"), DataKind = SqlDataKind.String, MaxLength = 40 },
                new SqlColumn { Name = new("rank"), DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [new("code")],
        }));
        var view = new SqlObjectName("transform", SqlEngineFixture.Unique("v_countries"));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT code, label FROM {table.Schema}.{table.Name}",
        }));
        await sqlServer.ExecuteAsync($"EXEC sp_rename N'[{table.Schema}].[{table.Name}].[label]', N'name', N'COLUMN'");
        var rank = new AlterTableCommand(table)
        {
            ChangeColumns =
            [
                new SqlColumnChange(new("rank"), new SqlColumn { Name = new("position"), DataKind = SqlDataKind.Int32 }),
            ],
        };
        var refusal =
            $"Column 'rank' of {table.Schema}.{table.Name} cannot be renamed because view {view.Schema}.{view.Name} reads it.";

        var alone = await Assert.ThrowsAsync<InvalidOperationException>(() => Controller.ExecuteAsync(rank));
        // Inside a batch the failed look at the view must not end the batch's transaction.
        var batched = await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(new BatchCommand([rank])));

        Assert.Equal(refusal, alone.Message);
        Assert.Equal(refusal, batched.Failure.Reason);

        await Controller.ExecuteAsync(new BatchCommand([new DropObjectCommand(view, SqlObjectKind.View), rank]));
        Assert.Equal(SqlDataKind.Int32, (await ColumnAsync(table, "position")).DataKind);
    }
}
