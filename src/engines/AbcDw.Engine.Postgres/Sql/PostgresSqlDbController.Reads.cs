using System.Data.Common;
using System.Globalization;
using Npgsql;

namespace AbcDw.Engine.Postgres;

// Reading a page of rows worked out from a relation and what is joined to it, as a role.
public sealed partial class PostgresSqlDbController
{
    // PostgreSQL puts nothing last where the smallest comes first, and first the other way round.
    protected override string OrderNullsLastSql(string value, string compared, bool descending, bool canBeNothing) =>
        descending ? $"{compared} DESC{(canBeNothing ? " NULLS LAST" : "")}" : compared;

    protected override string CountSql(string what) => $"count({what})";

    protected override string NoOrderSql => "()";

    protected override string PageCutSql(string offset, string limit) => $"LIMIT @{limit} + 1 OFFSET @{offset}";

    // PostgreSQL folds a row that is read from nothing into each place that names it, so every check would be worked
    // out twice: once where it is returned, and once where the rows are joined to it. An offset of no rows keeps the
    // row one of its own, which is worked out once. Measured where a check reads a million rows: 1.7 seconds became 1.1.
    protected override string ChecksOnceSql => "\nOFFSET 0";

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
        ? $"round({Operand(numerator)}::numeric(26, 10) / NULLIF({Operand(denominator)}::numeric(38, 10), 0), 10)"
        : $"{Operand(numerator)}::double precision / NULLIF({Operand(denominator)}::double precision, 0)";

    /// <summary>What a type is said of: a name or a value as it is, and anything longer in brackets.</summary>
    private static string Operand(string expression) =>
        expression.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '"' or '@') ? expression : $"({expression})";

    protected override string WholeNumberSql(string value, bool isOneThing) => $"{(isOneThing ? value : $"({value})")}::bigint";

    protected override string FloatSql(string value, bool isOneThing) => $"{(isOneThing ? value : $"({value})")}::double precision";

    // PostgreSQL multiplies and adds numerics exactly, whatever their types: a product has the places of both its
    // numbers together, and a sum those of the number that has more. So a number is taken to ten places first only
    // where it may hold more, and a product is rounded to ten only where it may have more.
    protected override string? ExactFactorSql(SqlExactNumber number, bool isFirst) => ToTenPlacesSql(number);

    protected override string? ExactTermSql(SqlExactNumber number) => ToTenPlacesSql(number);

    protected override string? ExactProductSql(string product, int? places) => places <= 10 ? null : $"round({product}, 10)";

    /// <summary>A number rounded to ten decimal places, a half going away from zero, or null for one that is known to have no more.</summary>
    private static string? ToTenPlacesSql(SqlExactNumber number) => number.Places <= 10 ? null : $"round({number.Sql}, 10)";

    protected override bool IsNumberOutOfRange(Exception exception) =>
        exception is PostgresException { SqlState: PostgresErrorCodes.NumericValueOutOfRange };

    // PostgreSQL gives a part of a date as a numeric, which is taken as the integer it is.
    protected override string DatePartSql(SqlReadDatePartOf part, string date) =>
        $"CAST(EXTRACT({(part is SqlReadDatePartOf.Year ? "YEAR" : "MONTH")} FROM {date}) AS integer)";

    // character(n), which PostgreSQL calls bpchar: text filled with blanks.
    protected override bool IsFixedWidthText(string typeName) => typeName == "bpchar";

    // PostgreSQL leaves the spaces a column of a fixed width is filled with behind when the
    // value is taken as text.
    protected override string UnpaddedSql(string column) => $"({column})::text";

    // What the routine of a role returns is said to be of one type in each place, so each
    // place of the statement is made that type. A numeric that exact numbers added or multiplied
    // gave has only the places those numbers had, so it is given its ten where it is returned.
    protected override string ReadAsKindSql(string expression, SqlDataKind kind, bool hasTenPlaces = false) =>
        hasTenPlaces ? $"{expression}::numeric(38, 10)" : $"{expression}::{ReadTypeName(kind)}";

    // The statement is one statement inside the routine, so PostgreSQL gives all of it the
    // data as it was at one moment: the key checks and the rows cannot be of two.
    protected override async Task<List<object?[]>> RunReadAsync(SqlReadStatement statement, CancellationToken cancellationToken)
    {
        const string name = "abcdw_statement";
        SqlDataKind[] kinds = [.. Enumerable.Repeat(SqlDataKind.Int64, statement.Leading), .. statement.Outputs];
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
