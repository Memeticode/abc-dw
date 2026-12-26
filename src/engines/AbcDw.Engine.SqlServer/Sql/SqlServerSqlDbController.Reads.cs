using Microsoft.Data.SqlClient;

namespace AbcDw.Engine.SqlServer;

// Reading a page of rows worked out from a relation and what is joined to it, as a role.
public sealed partial class SqlServerSqlDbController
{
    // SQL Server puts nothing first, so a row with nothing is put behind the others by a term of its own.
    protected override string OrderNullsLastSql(string expression, bool descending) =>
        $"CASE WHEN {expression} IS NULL THEN 1 ELSE 0 END, {expression} {(descending ? "DESC" : "ASC")}";

    protected override string CountSql(string what) => $"COUNT_BIG({what})";

    // SQL Server numbers rows only in an order, and takes one that says nothing.
    protected override string NoOrderSql => "(ORDER BY (SELECT NULL))";

    protected override bool IsFixedWidthText(string typeName) => typeName is "char" or "nchar";

    // SQL Server returns a column of a fixed width with the spaces it is filled with.
    protected override string UnpaddedSql(string column) => $"RTRIM({column})";

    // SQL Server has no value that is itself a condition: a bit is set against one.
    protected override string TruthSql(string value) => $"{value} = 1";

    // The statement is one statement. SQL Server gives all of it the data as it was at one
    // moment only where the database is set to: the read is refused before this where it is not.
    protected override async Task<List<object?[]>> RunReadAsync(SqlReadStatement statement, CancellationToken cancellationToken)
    {
        SqlDataKind[] kinds = [.. Enumerable.Repeat(SqlDataKind.Int64, statement.KeyChecks + 1), .. statement.Outputs];
        var (sql, values) = ThroughRoutine(statement.RunAs, statement.Sql, statement.Values);

        // Inside a batch the rows are read as the batch has left them.
        await using var connection = BatchConnection is null ? await OpenConnectionAsync(cancellationToken) : null;
        await using var command = CreateCommand(BatchConnection ?? connection!, BatchTransaction, sql);
        AddParameters(command, values);

        var rows = new List<object?[]>();
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new object?[kinds.Length];
                for (var i = 0; i < kinds.Length; i++)
                {
                    row[i] = reader.IsDBNull(i) ? null : ReadValue(reader, i, kinds[i]);
                }

                rows.Add(row);
            }
        }
        catch (SqlException error) when (RefusalIn(error.Message) is { } refusal)
        {
            throw new ReadRefusedException(refusal, error);
        }

        return rows;
    }
}
