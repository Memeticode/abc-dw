using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>
/// Behaviour specific to SQL Server: a text column has to be given an indexable size before
/// it can be indexed.
/// </summary>
public sealed class SqlServerTextIndexTests(SqlServerFixture sqlServer)
{
    [Fact]
    public async Task IndexingATextColumnThatHoldsAValueTooLongToIndexFailsAndChangesNothing()
    {
        // SQL Server can index at most 450 characters of text, so indexing an existing text
        // column means giving it that size, which its values must fit.
        var name = new SqlObjectName("warehouse", SqlEngineFixture.Unique("notes"));
        await sqlServer.Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns = [new SqlColumn { Name = new("note"), DataKind = SqlDataKind.String }],
        }));
        await sqlServer.InsertRowsAsync(name, ["note"], [new string('x', 451)]);
        // An index's name is its schema's alone, so each test gives its index a name of its own.
        var index = new SqlIndex { Name = SqlEngineFixture.Unique("ix_note"), KeyColumns = [new SqlSort(new("note"))] };

        await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(
            () => sqlServer.Controller.ExecuteAsync(new CreateIndexCommand(name, index)));

        Assert.Null(await sqlServer.Controller.QueryAsync(new GetIndexQuery(name, index.Name)));
        // The column kept its unbounded size.
        await sqlServer.InsertRowsAsync(name, ["note"], [new string('y', 5000)]);
    }

    [Fact]
    public async Task IndexingATextColumnGivesItAnIndexableSizeOnce()
    {
        var name = new SqlObjectName("warehouse", SqlEngineFixture.Unique("notes"));
        await sqlServer.Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns =
            [
                new SqlColumn { Name = new("note"), DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = new("other"), DataKind = SqlDataKind.String },
            ],
        }));
        await sqlServer.InsertRowsAsync(name, ["note", "other"], [new string('x', 450), new string('z', 5000)]);

        await sqlServer.Controller.ExecuteAsync(new CreateIndexCommand(
            name,
            new SqlIndex
            {
                Name = SqlEngineFixture.Unique("ix_note"),
                KeyColumns = [new SqlSort(new("note"))],
                IncludedColumns = [new("other")],
            }));
        // A second index on the same column has nothing left to resize.
        var preview = await sqlServer.Controller.QueryAsync(new PreviewBatchQuery(
            [
                new CreateIndexCommand(
                    name,
                    new SqlIndex
                    {
                        Name = SqlEngineFixture.Unique("ix_note_again"),
                        KeyColumns = [new SqlSort(new("note"), Descending: true)],
                    }),
            ]));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Single(Assert.Single(preview.Steps).Statements);
        var table = await sqlServer.Controller.QueryAsync(new GetTableQuery(name));
        Assert.NotNull(table);
        Assert.False(table.Columns[0].IsNullable);
        // The indexed column is now limited, which the model knows and says; the included one is not.
        Assert.Equal(450, table.Columns[0].MaxLength);
        Assert.Null(table.Columns[1].MaxLength);
        var error = await Assert.ThrowsAsync<ArgumentException>(
            () => sqlServer.InsertRowsAsync(name, ["note", "other"], [new string('x', 451), "short"]));
        Assert.Contains("450", error.Message);
        await sqlServer.InsertRowsAsync(name, ["note", "other"], ["short", new string('z', 5000)]);
    }
}
