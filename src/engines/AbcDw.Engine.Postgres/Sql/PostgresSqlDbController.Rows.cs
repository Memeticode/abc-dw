using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using Npgsql;

namespace AbcDw.Engine.Postgres;

// Reading and changing rows.
public sealed partial class PostgresSqlDbController
{
    /// <summary>Tables, partitioned tables, views, materialized views, and foreign tables.</summary>
    private static readonly string[] ReadableKinds = ["r", "p", "v", "m", "f"];

    /// <summary>PostgreSQL takes at most 65,535 parameters in one statement; this leaves room to spare.</summary>
    protected override int MaxParametersPerStatement => 60000;

    // PostgreSQL names the rule that was broken in a field of its own.
    protected override SqlBrokenRule? BrokenRuleOf(Exception exception) => exception switch
    {
        PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } error =>
            new SqlBrokenRule(SqlBrokenRuleKind.KeyOrUniqueIndex, NamesIn(error)),
        PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } error =>
            new SqlBrokenRule(SqlBrokenRuleKind.ForeignKey, NamesIn(error)),
        PostgresException { SqlState: PostgresErrorCodes.CheckViolation } error =>
            new SqlBrokenRule(SqlBrokenRuleKind.Check, NamesIn(error)),
        _ => null,
    };

    private static string[] NamesIn(PostgresException error) =>
        error.ConstraintName is { Length: > 0 } name ? [name] : [];

    protected override Task<List<SqlCatalogColumn>> GetReadableColumnsAsync(
        SqlObjectName source, CancellationToken cancellationToken) =>
        GetCatalogColumnsAsync(source, ReadableKinds, cancellationToken);

    // PostgreSQL puts null last by default. Null sorts as the smallest value in ABCDw, so
    // where nulls go is pinned.
    protected override string SortSql(SqlSort sort) =>
        $"{Quote(sort.Column)} {(sort.Descending ? "DESC NULLS LAST" : "ASC NULLS FIRST")}";

    protected override string TextMatchSql(string column, string parameter) =>
        $"{column} ILIKE @{parameter} ESCAPE '\\'";

    /// <summary>Escapes the characters that have a special meaning in a LIKE pattern.</summary>
    protected override string EscapeLike(string text) =>
        text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    protected override string UpsertSql(SqlTable table, IReadOnlyList<SqlColumnName> columns, string values)
    {
        // EXCLUDED is the row that could not be added because its key is already there.
        var assignments = columns
            .Where(column => !table.KeyColumns.Contains(column))
            .Select(column => $"{Quote(column)} = EXCLUDED.{Quote(column)}")
            .ToList();
        var onConflict =
            $"ON CONFLICT ({string.Join(", ", table.KeyColumns.Select(Quote))}) " +
            (assignments.Count > 0 ? $"DO UPDATE SET {string.Join(", ", assignments)}" : "DO NOTHING");

        return $"INSERT INTO {Quote(table.Name)} ({string.Join(", ", columns.Select(Quote))}) VALUES {values} {onConflict}";
    }

    protected override async Task<SqlRowSet> ReadRowsAsync(SqlRowsRead read, CancellationToken cancellationToken)
    {
        var from = Quote(read.Source) + (read.IsFunction ? "()" : "");
        var orderBy = read.Orderings.Count > 0 ? $" ORDER BY {string.Join(", ", read.Orderings)}" : "";
        var countSql = $"SELECT count(*) FROM {from}{read.Where}";
        var page =
            $"FROM {from}{read.Where}{orderBy} " +
            $"LIMIT {read.Limit.ToString(CultureInfo.InvariantCulture)} " +
            $"OFFSET {read.Offset.ToString(CultureInfo.InvariantCulture)}";
        var rowsSql = $"SELECT {string.Join(", ", read.Columns.Select(ReadSql))} {page}";
        IReadOnlyList<SqlParameterValue> countValues = read.Values;
        IReadOnlyList<SqlParameterValue> rowsValues = read.Values;

        if (read.RunAs is { } runAs)
        {
            // Both statements are run through the routine of the role, as they stand, so that
            // what the source calls has the rights of the role. The routine returns rows of
            // any shape, so each column is read as the type its kind is read as, and said to be so.
            const string statement = "abcdw_statement";
            var typed = read.Columns
                .Select(column => (Name: Quote(column.Name), Read: ReadSql(column), Type: ReadTypeName(column.DataKind)))
                .ToList();
            var rowsThrough = ThroughRoutine(
                $"SELECT {string.Join(", ", typed.Select(column => $"{column.Read}::{column.Type}"))} {page}", read.Values);
            var countThrough = ThroughRoutine(countSql, read.Values);
            rowsSql = RunAsSql(
                runAs, statement, read.Values, string.Join(", ", typed.Select(column => $"{column.Name} {column.Type}")));
            countSql = RunAsSql(runAs, statement, read.Values, "total bigint");
            rowsValues = [.. read.Values, new SqlParameterValue(statement, SqlDataKind.String, rowsThrough)];
            countValues = [.. read.Values, new SqlParameterValue(statement, SqlDataKind.String, countThrough)];
        }

        if (BatchConnection is { } batchConnection)
        {
            // Inside a batch the rows are read as the batch has left them. The batch's own
            // changes cannot move between the two statements.
            return await ReadPlainlyAsync(
                (NpgsqlConnection)batchConnection, () => ReadBothAsync(batchConnection, BatchTransaction));
        }

        // One snapshot for both statements, so the total always matches the page.
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);
        var result = await ReadPlainlyAsync((NpgsqlConnection)connection, () => ReadBothAsync(connection, transaction));
        await transaction.CommitAsync(cancellationToken);
        return result;

        async Task<SqlRowSet> ReadBothAsync(DbConnection onConnection, DbTransaction? inTransaction)
        {
            return new SqlRowSet
            {
                Columns = read.Columns,
                TotalRowCount = await CountAsync(onConnection, inTransaction),
                Rows = await PageAsync(onConnection, inTransaction),
            };
        }

        async Task<long> CountAsync(DbConnection onConnection, DbTransaction? inTransaction)
        {
            await using var count = CreateCommand(onConnection, inTransaction, countSql);
            AddParameters(count, countValues);
            return (long)(await count.ExecuteScalarAsync(cancellationToken))!;
        }

        async Task<List<IReadOnlyList<object?>>> PageAsync(DbConnection onConnection, DbTransaction? inTransaction)
        {
            var rows = new List<IReadOnlyList<object?>>();
            await using var select = CreateCommand(onConnection, inTransaction, rowsSql);
            AddParameters(select, rowsValues);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new object?[read.Columns.Count];
                for (var i = 0; i < read.Columns.Count; i++)
                {
                    row[i] = reader.IsDBNull(i) ? null : ReadValue(reader, i, read.Columns[i].DataKind);
                }

                rows.Add(row);
            }

            return rows;
        }
    }

    // Many rows at once go to PostgreSQL with COPY, as text. Each value is written as
    // PostgreSQL writes a value of its kind, and PostgreSQL reads it as the type of its
    // column: whichever type of that kind the column has, and wherever PostGIS is.
    protected override async Task WriteRowsAsync(SqlRowsWrite write, CancellationToken cancellationToken)
    {
        var copy =
            $"COPY {Quote(write.Table)} ({string.Join(", ", write.Columns.Select(column => Quote(column.Name)))}) " +
            "FROM STDIN";
        Record(copy);
        var writer = await ((NpgsqlConnection)write.Connection).BeginTextImportAsync(copy, cancellationToken);
        writer.Timeout = (int)Math.Min(write.Seconds * 1000L, int.MaxValue);
        try
        {
            var line = new StringBuilder();
            await foreach (var row in write.Rows.WithCancellation(cancellationToken))
            {
                line.Clear();
                for (var i = 0; i < write.Columns.Count; i++)
                {
                    if (i > 0)
                    {
                        line.Append('\t');
                    }

                    AppendCopied(line, row[i], write.Columns[i].DataKind);
                }

                line.Append('\n');
                await writer.WriteAsync(line, cancellationToken);
            }
        }
        catch
        {
            // PostgreSQL is told that the rows end here in failure, and keeps none of them.
            try
            {
                await writer.CancelAsync();
            }
            catch (Exception gone) when (gone is NpgsqlException or InvalidOperationException or IOException)
            {
                // The connection is lost, or PostgreSQL has ended the copy itself: either way no row is kept.
            }

            throw;
        }

        // PostgreSQL says what it refuses once it has been told that the rows have ended.
        await writer.DisposeAsync();
    }

    /// <summary>
    /// Writes a value as COPY takes one in its text form: null as <c>\N</c>, and a backslash, a
    /// tab, and the end of a line each behind a backslash, so that no value can be taken for
    /// the end of a column, of a row, or of the rows.
    /// </summary>
    private static void AppendCopied(StringBuilder line, object? value, SqlDataKind kind)
    {
        const string moment = "yyyy-MM-dd HH:mm:ss.ffffff";
        var invariant = CultureInfo.InvariantCulture;
        switch (value)
        {
            case null:
                line.Append("\\N");
                break;
            case bool flag:
                line.Append(flag ? 't' : 'f');
                break;
            case string shape when SqlShapeText.IsShape(kind):
                CheckShapeIsHeld(shape, kind);
                AppendEscaped(line, shape);
                break;
            case string text:
                AppendEscaped(line, text);
                break;
            case byte[] bytes:
                line.Append("\\\\x").Append(Convert.ToHexString(bytes));
                break;
            case float number:
                line.Append(
                    float.IsNaN(number) ? "NaN"
                    : float.IsPositiveInfinity(number) ? "Infinity"
                    : float.IsNegativeInfinity(number) ? "-Infinity"
                    : number.ToString("R", invariant));
                break;
            case double number:
                line.Append(
                    double.IsNaN(number) ? "NaN"
                    : double.IsPositiveInfinity(number) ? "Infinity"
                    : double.IsNegativeInfinity(number) ? "-Infinity"
                    : number.ToString("R", invariant));
                break;
            case DateOnly date:
                line.Append(date.ToString("yyyy-MM-dd", invariant));
                break;
            case TimeOnly time:
                line.Append(time.ToString("HH:mm:ss.ffffff", invariant));
                break;
            case DateTime dateTime:
                line.Append(dateTime.ToString(moment, invariant));
                break;

            // An instant is written in UTC and says so, whatever time zone the session is in.
            case DateTimeOffset instant:
                line.Append(instant.UtcDateTime.ToString(moment, invariant)).Append("+00");
                break;
            case short or int or long or decimal or Guid:
                line.Append(((IFormattable)value).ToString(null, invariant));
                break;
            default:
                throw new NotSupportedException(
                    $"The PostgreSQL engine cannot copy a value of type {value.GetType().Name} into a table.");
        }
    }

    private static void AppendEscaped(StringBuilder line, string text)
    {
        foreach (var character in text)
        {
            switch (character)
            {
                case '\\':
                    line.Append("\\\\");
                    break;
                case '\t':
                    line.Append("\\t");
                    break;
                case '\n':
                    line.Append("\\n");
                    break;
                case '\r':
                    line.Append("\\r");
                    break;
                default:
                    line.Append(character);
                    break;
            }
        }
    }

    private static object ReadValue(DbDataReader reader, int ordinal, SqlDataKind kind) => kind switch
    {
        SqlDataKind.Boolean => reader.GetBoolean(ordinal),
        SqlDataKind.Int16 => reader.GetInt16(ordinal),
        SqlDataKind.Int32 => reader.GetInt32(ordinal),
        SqlDataKind.Int64 => reader.GetInt64(ordinal),
        SqlDataKind.Float32 => reader.GetFloat(ordinal),
        SqlDataKind.Float64 => reader.GetDouble(ordinal),
        SqlDataKind.Decimal => reader.GetDecimal(ordinal),
        SqlDataKind.String => reader.GetString(ordinal),
        SqlDataKind.Uuid => reader.GetGuid(ordinal),
        SqlDataKind.Binary => reader.GetFieldValue<byte[]>(ordinal),
        SqlDataKind.Date => reader.GetFieldValue<DateOnly>(ordinal),
        SqlDataKind.Time => reader.GetFieldValue<TimeOnly>(ordinal),
        SqlDataKind.DateTime => reader.GetDateTime(ordinal),
        SqlDataKind.DateTimeOffset => reader.GetFieldValue<DateTimeOffset>(ordinal),
        SqlDataKind.JSON => reader.GetString(ordinal),
        SqlDataKind.Geography or SqlDataKind.Geometry => ReadShape(reader.GetString(ordinal), kind),
        _ => throw new NotSupportedException($"The PostgreSQL engine cannot read {kind} values."),
    };
}
