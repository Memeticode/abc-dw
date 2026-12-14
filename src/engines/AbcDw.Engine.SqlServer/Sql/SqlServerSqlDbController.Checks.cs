using System.Globalization;

namespace AbcDw.Engine.SqlServer;

// Checks.
public sealed partial class SqlServerSqlDbController
{
    /// <summary>One column a check reads, as the system catalog describes it, or none for a check that reads no column.</summary>
    private sealed record CatalogCheckColumn(string Check, string Definition, string? Column, int ColumnId);

    // The definition of a check is kept with those of views, triggers, and routines, which a
    // batch that creates a trigger holds until it ends. So it is read without waiting, as the
    // definition of a trigger is: a check that another connection is in the middle of making
    // or dropping is of another table, since a table that is being changed is locked whole.
    // SQL Server keeps which columns a check reads as what the check depends on.
    protected override async Task<List<SqlCheck>> GetChecksAsync(SqlObjectName table, CancellationToken cancellationToken)
    {
        var columns = await ReadAsync(
            """
            SELECT cc.name, cc.definition, c.name, CAST(ISNULL(c.column_id, 0) AS int)
            FROM sys.check_constraints cc WITH (NOLOCK)
            LEFT JOIN sys.sql_expression_dependencies d WITH (NOLOCK)
                   ON d.referencing_id = cc.object_id AND d.referenced_id = cc.parent_object_id
            LEFT JOIN sys.columns c ON c.object_id = cc.parent_object_id AND c.column_id = d.referenced_minor_id
            WHERE cc.parent_object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))
            """,
            reader => new CatalogCheckColumn(
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetInt32(3)),
            cancellationToken,
            ("schema", table.Schema),
            ("name", table.Name));

        return columns
            .GroupBy(column => column.Check, StringComparer.Ordinal)
            .Select(check => new SqlCheck(
                check.Key,
                check
                    .Where(column => column.Column is not null)
                    .OrderBy(column => column.ColumnId)
                    .Select(column => new SqlColumnName(column.Column!))
                    .Distinct()
                    .ToList(),
                check.First().Definition))
            .OrderBy(check => check.Name, StringComparer.Ordinal)
            .ToList();
    }

    // A value of a type other than a number is written as text that is converted to the type,
    // in the forms that read the same whatever the language of the session.
    protected override string LiteralSql(object value, SqlColumn column) => value switch
    {
        bool flag => flag ? "CAST(1 AS bit)" : "CAST(0 AS bit)",
        short or int or long or decimal => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        float number => $"CAST('{number.ToString("R", CultureInfo.InvariantCulture)}' AS real)",
        double number => $"CAST('{number.ToString("R", CultureInfo.InvariantCulture)}' AS float)",
        string text => TextLiteral(text),
        Guid id => $"CAST('{id:D}' AS uniqueidentifier)",
        DateOnly date => $"CAST('{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}' AS date)",
        TimeOnly time => $"CAST('{time.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)}' AS time(7))",
        DateTime moment =>
            $"CAST('{moment.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)}' AS datetime2(7))",
        DateTimeOffset instant =>
            $"CAST('{instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)}+00:00' " +
            "AS datetimeoffset(7))",
        _ => throw new NotSupportedException(
            $"A value of type {value.GetType().Name} cannot be written for column '{column.Name.Name}'."),
    };

    // A binary collation compares by the number of each character. SQL Server still takes two
    // texts that differ only in spaces at the end for equal, and the shorter for no smaller,
    // so a character that comes before every other is put at the end of both: then the spaces
    // count, and text that goes on is larger than where it stops.
    protected override string CheckTextSql(string expression) =>
        $"({expression} + NCHAR(0)) COLLATE {ExactCollation}";

    // LIKE looks at spaces at the end, and a bracket starts a set of characters, so it is escaped.
    protected override string LikeSql(string expression, string pattern) =>
        $"{expression} COLLATE {ExactCollation} LIKE " +
        TextLiteral(pattern.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("[", "\\[", StringComparison.Ordinal)) +
        " ESCAPE '\\'";

    private static string TextLiteral(string text) => $"N'{text.Replace("'", "''", StringComparison.Ordinal)}'";
}
