using System.Globalization;

namespace AbcDw.Engine.Postgres;

// Checks.
public sealed partial class PostgresSqlDbController
{
    /// <summary>One column a check reads, as the system catalog describes it, or none for a check that reads no column.</summary>
    private sealed record CatalogCheckColumn(string Check, string Definition, string? Column);

    protected override async Task<List<SqlCheck>> GetChecksAsync(SqlObjectName table, CancellationToken cancellationToken)
    {
        // The definition comes back as CHECK (...), with NOT VALID after it for a check that was
        // added without the rows already there being looked at. Only the condition is kept.
        var columns = await ReadAsync(
            """
            SELECT con.conname::text, pg_get_constraintdef(con.oid, true), a.attname::text
            FROM pg_constraint con
            JOIN pg_class t ON t.oid = con.conrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            LEFT JOIN LATERAL unnest(con.conkey) AS k (attnum) ON true
            LEFT JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = k.attnum
            WHERE n.nspname = @schema AND t.relname = @name AND con.contype = 'c'
            ORDER BY con.conname, a.attnum
            """,
            reader => new CatalogCheckColumn(
                reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)),
            cancellationToken,
            ("schema", table.Schema),
            ("name", table.Name));

        return columns
            .GroupBy(column => column.Check, StringComparer.Ordinal)
            .Select(check => new SqlCheck(
                check.Key,
                check.Where(column => column.Column is not null).Select(column => new SqlColumnName(column.Column!)).ToList(),
                Condition(check.First().Definition)))
            .OrderBy(check => check.Name, StringComparer.Ordinal)
            .ToList();

        static string Condition(string definition)
        {
            var condition = definition.StartsWith("CHECK ", StringComparison.Ordinal) ? definition[6..] : definition;
            return condition.EndsWith(" NOT VALID", StringComparison.Ordinal) ? condition[..^10] : condition;
        }
    }

    // With standard_conforming_strings, which is on unless it is turned off, a backslash in
    // text between single quotes is a backslash.
    protected override string LiteralSql(object value, SqlColumn column) => value switch
    {
        bool flag => flag ? "TRUE" : "FALSE",
        short or int or long or decimal => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        float number => $"CAST('{number.ToString("R", CultureInfo.InvariantCulture)}' AS real)",
        double number => $"CAST('{number.ToString("R", CultureInfo.InvariantCulture)}' AS double precision)",
        string text => TextLiteral(text),
        Guid id => $"CAST('{id:D}' AS uuid)",
        DateOnly date => $"CAST('{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}' AS date)",
        TimeOnly time => $"CAST('{time.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)}' AS time)",
        DateTime moment =>
            $"CAST('{moment.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)}' AS timestamp)",
        DateTimeOffset instant =>
            $"CAST('{instant.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)}+00:00' " +
            "AS timestamptz)",
        _ => throw new NotSupportedException(
            $"A value of type {value.GetType().Name} cannot be written for column '{column.Name.Name}'."),
    };

    // The C collation orders text by the number of each character, and with it LIKE and
    // equality look at every character, capitals and spaces included.
    protected override string CheckTextSql(string expression) => $"({expression}) COLLATE \"C\"";

    protected override string LikeSql(string expression, string pattern) =>
        $"{CheckTextSql(expression)} LIKE {TextLiteral(pattern.Replace("\\", "\\\\", StringComparison.Ordinal))} ESCAPE '\\'";

    private static string TextLiteral(string text) => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";
}
