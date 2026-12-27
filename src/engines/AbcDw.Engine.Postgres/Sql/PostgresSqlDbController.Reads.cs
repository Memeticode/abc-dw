using System.Data.Common;
using System.Globalization;
using Npgsql;

namespace AbcDw.Engine.Postgres;

// Reading a page of rows worked out from a relation and what is joined to it, as a role.
public sealed partial class PostgresSqlDbController
{
    protected override string OrderNullsLastSql(string expression, bool descending) =>
        $"{expression} {(descending ? "DESC" : "ASC")} NULLS LAST";

    protected override string CountSql(string what) => $"count({what})";

    protected override string NoOrderSql => "()";

    // PostgreSQL adds integers up as a 64-bit integer or a numeric as their width has it:
    // taken as numeric first, the sum is one whatever the width.
    protected override string SumSql(string value, SqlDataKind kind) => kind switch
    {
        SqlDataKind.Decimal => $"sum({value})",
        SqlDataKind.Float32 or SqlDataKind.Float64 => $"sum(({value})::double precision)",
        _ => $"sum(({value})::numeric)",
    };

    // PostgreSQL divides numerics to the place the result needs and rounds there, so the
    // result is right to ten places, and rounding it to ten gives it that many.
    protected override string DivisionSql(string numerator, string denominator, bool isExact) => isExact
        ? $"round(({numerator})::numeric(26, 10) / NULLIF(({denominator})::numeric(38, 10), 0), 10)"
        : $"({numerator})::double precision / NULLIF(({denominator})::double precision, 0)";

    protected override bool IsNumberOutOfRange(Exception exception) =>
        exception is PostgresException { SqlState: PostgresErrorCodes.NumericValueOutOfRange };

    // character(n), which PostgreSQL calls bpchar: text filled with blanks.
    protected override bool IsFixedWidthText(string typeName) => typeName == "bpchar";

    // PostgreSQL leaves the spaces a column of a fixed width is filled with behind when the
    // value is taken as text.
    protected override string UnpaddedSql(string column) => $"({column})::text";

    // What the routine of a role returns is said to be of one type in each place, so each
    // place of the statement is made that type.
    protected override string ReadAsKindSql(string expression, SqlDataKind kind) => $"{expression}::{ReadTypeName(kind)}";

    // The statement is one statement inside the routine, so PostgreSQL gives all of it the
    // data as it was at one moment: the key checks and the rows cannot be of two.
    protected override async Task<List<object?[]>> RunReadAsync(SqlReadStatement statement, CancellationToken cancellationToken)
    {
        const string name = "abcdw_statement";
        SqlDataKind[] kinds = [.. Enumerable.Repeat(SqlDataKind.Int64, statement.KeyChecks + 1), .. statement.Outputs];
        var returns = string.Join(
            ", ", kinds.Select((kind, at) => $"v{at.ToString(CultureInfo.InvariantCulture)} {ReadTypeName(kind)}"));
        var sql = RunAsSql(statement.RunAs, name, statement.Values, returns);
        IReadOnlyList<SqlParameterValue> values =
            [.. statement.Values, new SqlParameterValue(name, SqlDataKind.String, ThroughRoutine(statement.Sql, statement.Values))];

        if (BatchConnection is { } batchConnection)
        {
            // Inside a batch the rows are read as the batch has left them.
            return await ReadPlainlyAsync((NpgsqlConnection)batchConnection, () => ReadOnAsync(batchConnection, BatchTransaction));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken);
        return await ReadPlainlyAsync((NpgsqlConnection)connection, () => ReadOnAsync(connection, null));

        async Task<List<object?[]>> ReadOnAsync(DbConnection onConnection, DbTransaction? inTransaction)
        {
            var rows = new List<object?[]>();
            await using var select = CreateCommand(onConnection, inTransaction, sql);
            AddParameters(select, values);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new object?[kinds.Length];
                for (var i = 0; i < kinds.Length; i++)
                {
                    row[i] = reader.IsDBNull(i) ? null : ReadValue(reader, i, kinds[i]);
                }

                rows.Add(row);
            }

            return rows;
        }
    }
}
