using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace AbcDw.Engine.SqlServer;

// Reading and changing rows.
public sealed partial class SqlServerSqlDbController
{
    /// <summary>Tables and views.</summary>
    private static readonly string[] ReadableTypes = ["U", "V"];

    /// <summary>Compares text exactly, so equality does not depend on the database's collation.</summary>
    private const string ExactCollation = "Latin1_General_100_BIN2";

    /// <summary>Compares text ignoring case, whatever the database's collation.</summary>
    private const string IgnoreCaseCollation = "Latin1_General_100_CI_AS";

    private const string RowNumber = "[abcdw_row_number]";

    /// <summary>SQL Server takes at most 2,100 parameters in one statement; this leaves room to spare.</summary>
    protected override int MaxParametersPerStatement => 2000;

    /// <summary>SQL Server takes at most 1,000 rows in the VALUES list of an INSERT.</summary>
    protected override int MaxRowsPerStatement => 1000;

    // SQL Server tells the rule that was broken by the number of the error: 2627 for a key,
    // 2601 for a unique index, and 547 for a foreign key or for a check, which are told apart
    // by name. The name of the rule is only in the words of the message, in quotes.
    protected override SqlBrokenRule? BrokenRuleOf(Exception exception)
    {
        if (exception is not SqlException { Number: 2627 or 2601 or 547 } error)
        {
            return null;
        }

        // The message of 547 names the constraint first, in double quotes, and then the
        // database, the table, and the column. Only the first is taken, because a foreign key
        // can have the same name as a column.
        if (error.Number == 547)
        {
            var constraint = DoubleQuotedName().Match(error.Message);
            return new SqlBrokenRule(
                SqlBrokenRuleKind.ForeignKeyOrCheck, constraint.Success ? [constraint.Groups[1].Value] : []);
        }

        // The other two name the key or the index and the table, in single quotes and in an
        // order that depends on the error. A table is named with its schema, so it cannot be
        // taken for a key or an index.
        return new SqlBrokenRule(
            SqlBrokenRuleKind.KeyOrUniqueIndex,
            SingleQuotedName().Matches(error.Message).Select(match => match.Groups[1].Value).ToArray());
    }

    [GeneratedRegex("\"([^\"]+)\"")]
    private static partial Regex DoubleQuotedName();

    [GeneratedRegex("'([^']+)'")]
    private static partial Regex SingleQuotedName();

    protected override async Task<List<SqlCatalogColumn>> GetReadableColumnsAsync(
        SqlObjectName source, CancellationToken cancellationToken)
    {
        var columns = await GetCatalogColumnsAsync(source, ReadableTypes, cancellationToken);
        return columns.Count == 0 && await ObjectExistsAsync(source, SynonymTypes, cancellationToken)
            ? await GetSynonymColumnsAsync(source, cancellationToken)
            : columns;
    }

    // SQL Server already sorts null as the smallest value.
    protected override string SortSql(SqlSort sort) => $"{Quote(sort.Column)} {(sort.Descending ? "DESC" : "ASC")}";

    protected override string TextMatchSql(string column, string parameter) =>
        $"{column} COLLATE {IgnoreCaseCollation} LIKE @{parameter} ESCAPE '\\'";

    protected override string ExactTextSql(string column) => $"{column} COLLATE {ExactCollation}";

    /// <summary>Escapes the characters that have a special meaning in a LIKE pattern.</summary>
    protected override string EscapeLike(string text) =>
        text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");

    protected override string UpsertSql(SqlTable table, IReadOnlyList<SqlColumnName> columns, string values)
    {
        var columnList = string.Join(", ", columns.Select(Quote));
        var match = string.Join(
            " AND ", table.KeyColumns.Select(key => $"target.{Quote(key)} = source.{Quote(key)}"));
        var assignments = columns
            .Where(column => !table.KeyColumns.Contains(column))
            .Select(column => $"target.{Quote(column)} = source.{Quote(column)}")
            .ToList();
        var whenMatched = assignments.Count > 0
            ? $"WHEN MATCHED THEN UPDATE SET {string.Join(", ", assignments)} "
            : "";
        var inserted = string.Join(", ", columns.Select(column => $"source.{Quote(column)}"));

        // HOLDLOCK keeps another session from adding the same key between the match and the insert.
        return $"MERGE INTO {Quote(table.Name)} WITH (HOLDLOCK) AS target " +
               $"USING (VALUES {values}) AS source ({columnList}) ON {match} " +
               $"{whenMatched}WHEN NOT MATCHED THEN INSERT ({columnList}) VALUES ({inserted})";
    }

    protected override async Task<long> ExecuteRowStatementAsync(DbCommand command, CancellationToken cancellationToken)
    {
        // The count the client reports also includes rows changed by the table's triggers.
        // @@ROWCOUNT, read straight after the statement, counts the statement's own rows only.
        command.CommandText = $"SET NOCOUNT ON;\n{command.CommandText};\nSELECT @@ROWCOUNT;";
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
    }

    protected override async Task<SqlRowSet> ReadRowsAsync(SqlRowsRead read, CancellationToken cancellationToken)
    {
        // One statement returns both the total and the page, so they are read together.
        // The outer join keeps the total when the page is empty.
        var orderBy = read.Orderings.Count > 0 ? string.Join(", ", read.Orderings) : "(SELECT NULL)";
        var selected = read.Columns.Select(column => ReadSql($"page.{Quote(column.Name)}", column));
        var first = read.Offset.ToString(CultureInfo.InvariantCulture);
        var last = ((long)read.Offset + read.Limit).ToString(CultureInfo.InvariantCulture);
        var sql =
            $"""
            WITH filtered AS (
                SELECT * FROM {Quote(read.Source)}{(read.IsFunction ? "()" : "")}{read.Where}
            ),
            numbered AS (
                SELECT *, ROW_NUMBER() OVER (ORDER BY {orderBy}) AS {RowNumber} FROM filtered
            )
            SELECT total.matching, page.{RowNumber}, {string.Join(", ", selected)}
            FROM (SELECT COUNT_BIG(*) AS matching FROM filtered) AS total
            LEFT JOIN numbered AS page ON page.{RowNumber} > {first} AND page.{RowNumber} <= {last}
            ORDER BY page.{RowNumber}
            """;

        // Read as a role, the statement is run through the routine of the role, as it stands,
        // so that what the source reads and calls has the rights of the role and no others.
        var values = read.Values;
        if (read.RunAs is { } runAs)
        {
            (sql, values) = ThroughRoutine(runAs, sql, read.Values);
        }

        // Inside a batch the rows are read as the batch has left them.
        await using var connection = BatchConnection is null ? await OpenConnectionAsync(cancellationToken) : null;
        await using var command = CreateCommand(BatchConnection ?? connection!, BatchTransaction, sql);
        AddParameters(command, values);

        long total = 0;
        var rows = new List<IReadOnlyList<object?>>();
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                total = reader.GetInt64(0);
                if (reader.IsDBNull(1))
                {
                    // The outer join produced the total with no page row beside it.
                    continue;
                }

                var row = new object?[read.Columns.Count];
                for (var i = 0; i < read.Columns.Count; i++)
                {
                    row[i] = reader.IsDBNull(i + 2) ? null : ReadValue(reader, i + 2, read.Columns[i].DataKind);
                }

                rows.Add(row);
            }
        }
        catch (SqlException error) when (RefusalIn(error.Message) is { } refusal)
        {
            throw new ReadRefusedException(refusal, error);
        }

        return new SqlRowSet { Columns = read.Columns, Rows = rows, TotalRowCount = total };
    }

    private static object ReadValue(DbDataReader reader, int ordinal, SqlDataKind kind) => kind switch
    {
        SqlDataKind.Boolean => reader.GetBoolean(ordinal),
        // Convert covers the narrower types that map to the same kind, such as tinyint and money.
        SqlDataKind.Int16 => Convert.ToInt16(reader.GetValue(ordinal), CultureInfo.InvariantCulture),
        SqlDataKind.Int32 => reader.GetInt32(ordinal),
        SqlDataKind.Int64 => reader.GetInt64(ordinal),
        SqlDataKind.Float32 => reader.GetFloat(ordinal),
        SqlDataKind.Float64 => reader.GetDouble(ordinal),
        SqlDataKind.Decimal => Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture),
        SqlDataKind.String => reader.GetString(ordinal),
        SqlDataKind.Uuid => reader.GetGuid(ordinal),
        SqlDataKind.Binary => reader.GetFieldValue<byte[]>(ordinal),
        SqlDataKind.Date => reader.GetFieldValue<DateOnly>(ordinal),
        SqlDataKind.Time => reader.GetFieldValue<TimeOnly>(ordinal),
        SqlDataKind.DateTime => DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Unspecified),
        SqlDataKind.DateTimeOffset => reader.GetFieldValue<DateTimeOffset>(ordinal).ToUniversalTime(),
        SqlDataKind.JSON => reader.GetString(ordinal),
        SqlDataKind.Geography or SqlDataKind.Geometry => ReadShape(reader.GetString(ordinal), kind),
        _ => throw new NotSupportedException($"The SQL Server engine cannot read {kind} values."),
    };
}
