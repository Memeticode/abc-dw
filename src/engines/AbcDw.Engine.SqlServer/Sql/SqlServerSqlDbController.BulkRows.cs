using System.Data;
using Microsoft.Data.SqlClient;

namespace AbcDw.Engine.SqlServer;

// Adding many rows at once, with SQL Server's bulk copy.
//
// A bulk copy hands values over as they are and makes nothing of them on the way. A shape is
// made from its text by an expression, so rows with a column of shapes are copied into a
// table of the connection's own first, with the shapes as text, and added from there by one
// statement that makes the shapes as a row command does.
public sealed partial class SqlServerSqlDbController
{
    /// <summary>The table of the connection's own that rows with shapes are copied into first.</summary>
    private const string StagedRows = "#abcdw_rows";

    /// <summary>How many rows are handed to SQL Server at a time, so that not all are held at once.</summary>
    private const int RowsPerCopy = 10_000;

    protected override async Task WriteRowsAsync(SqlRowsWrite write, CancellationToken cancellationToken)
    {
        var table = Quote(write.Table);
        var columns = string.Join(", ", write.Columns.Select(column => Quote(column.Name)));
        if (!write.Columns.Any(column => SqlShapeText.IsShape(column.DataKind)))
        {
            Record($"INSERT BULK {table} ({columns})");
            await CopyAsync(write, table, cancellationToken);
            return;
        }

        // The table of the connection's own has the columns of the table as they are there,
        // but for the shapes, which it holds as the text they are sent as.
        var staged = write.Columns.Select(column => SqlShapeText.IsShape(column.DataKind)
            ? $"CAST(NULL AS nvarchar(max)) AS {Quote(column.Name)}"
            : Quote(column.Name));
        var made = write.Columns.Select(column => SqlShapeText.IsShape(column.DataKind)
            ? MadeShapeSql(Quote(column.Name), column)
            : Quote(column.Name));

        await StepAsync($"SELECT TOP (0) {string.Join(", ", staged)} INTO {StagedRows} FROM {table}");
        Record($"INSERT BULK {StagedRows} ({columns})");
        await CopyAsync(write, StagedRows, cancellationToken);
        await StepAsync($"INSERT INTO {table} ({columns}) SELECT {string.Join(", ", made)} FROM {StagedRows}");
        await StepAsync($"DROP TABLE {StagedRows}");

        async Task StepAsync(string sql)
        {
            Record(sql);
            await using var command = CreateCommand(write.Connection, write.Transaction, sql);
            command.CommandTimeout = write.Seconds;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>Copies the rows into a table, a number of them at a time.</summary>
    /// <param name="write">The rows and their columns.</param>
    /// <param name="destination">The table to copy into, as a statement names it.</param>
    /// <param name="cancellationToken">Cancels the copy.</param>
    private static async Task CopyAsync(SqlRowsWrite write, string destination, CancellationToken cancellationToken)
    {
        // The table's checks and foreign keys are kept and its triggers run, as for rows that a
        // statement adds, and a column that is given null holds null, whatever its default.
        const SqlBulkCopyOptions asAStatementWould =
            SqlBulkCopyOptions.CheckConstraints | SqlBulkCopyOptions.FireTriggers | SqlBulkCopyOptions.KeepNulls;
        using var copy = new SqlBulkCopy(
            (SqlConnection)write.Connection, asAStatementWould, (SqlTransaction)write.Transaction)
        {
            DestinationTableName = destination,
            BulkCopyTimeout = write.Seconds,
        };

        using var rows = new DataTable();
        foreach (var column in write.Columns)
        {
            rows.Columns.Add(column.Name.Name, SentType(column.DataKind));
            copy.ColumnMappings.Add(column.Name.Name, column.Name.Name);
        }

        await foreach (var row in write.Rows.WithCancellation(cancellationToken))
        {
            var sent = new object[write.Columns.Count];
            for (var i = 0; i < sent.Length; i++)
            {
                sent[i] = row[i] is { } value ? Sent(value, write.Columns[i].DataKind) : DBNull.Value;
            }

            rows.Rows.Add(sent);
            if (rows.Rows.Count == RowsPerCopy)
            {
                await copy.WriteToServerAsync(rows, cancellationToken);
                rows.Clear();
            }
        }

        if (rows.Rows.Count > 0)
        {
            await copy.WriteToServerAsync(rows, cancellationToken);
        }
    }

    /// <summary>The .NET type a value of a kind is handed to the bulk copy as.</summary>
    private static Type SentType(SqlDataKind kind) => kind switch
    {
        SqlDataKind.Boolean => typeof(bool),
        SqlDataKind.Int16 => typeof(short),
        SqlDataKind.Int32 => typeof(int),
        SqlDataKind.Int64 => typeof(long),
        SqlDataKind.Float32 => typeof(float),
        SqlDataKind.Float64 => typeof(double),
        SqlDataKind.Decimal => typeof(decimal),
        SqlDataKind.Uuid => typeof(Guid),
        SqlDataKind.Binary => typeof(byte[]),
        SqlDataKind.Date or SqlDataKind.DateTime => typeof(DateTime),
        SqlDataKind.Time => typeof(TimeSpan),
        SqlDataKind.DateTimeOffset => typeof(DateTimeOffset),
        SqlDataKind.String or SqlDataKind.JSON or SqlDataKind.Geography or SqlDataKind.Geometry => typeof(string),
        _ => throw new NotSupportedException($"SQL Server has no bulk copy type mapped for data kind '{kind}'."),
    };

    /// <summary>A value as it is handed to the bulk copy: as it is, but for a date, a time, and a shape.</summary>
    private static object Sent(object value, SqlDataKind kind) => value switch
    {
        DateOnly date => date.ToDateTime(TimeOnly.MinValue),
        TimeOnly time => time.ToTimeSpan(),
        string shape when SqlShapeText.IsShape(kind) => SentShape(shape, kind),
        _ => value,
    };
}
