using Microsoft.Data.SqlClient;

namespace AbcDw.Engine.SqlServer;

// Reading a page of rows worked out from a relation and what is joined to it, as a role.
public sealed partial class SqlServerSqlDbController
{
    // SQL Server puts nothing first, so a row with nothing is put behind the others by a term of its own.
    protected override string OrderNullsLastSql(string value, string compared, bool descending, bool canBeNothing) =>
        $"{(canBeNothing ? $"CASE WHEN {value} IS NULL THEN 1 ELSE 0 END, " : "")}{compared}{(descending ? " DESC" : "")}";

    protected override string CountSql(string what) => $"COUNT_BIG({what})";

    // SQL Server adds integers up as an integer of their own width, which a sum can run out
    // of: taken as a decimal first, it cannot.
    protected override string SumSql(string value, SqlDataKind kind) => kind switch
    {
        SqlDataKind.Decimal => $"SUM({value})",
        SqlDataKind.Float32 or SqlDataKind.Float64 => $"SUM(CAST({value} AS float))",
        _ => $"SUM(CAST({value} AS decimal(38, 0)))",
    };

    // SQL Server works the places of a quotient out from the types of the two sides: these
    // give it twelve, cut off and not rounded, which rounding to ten then makes right. The
    // result is said to have ten, so that it is written as PostgreSQL writes it.
    protected override string DivisionSql(string numerator, string denominator, bool isExact) => isExact
        ? $"CAST(ROUND(CAST({numerator} AS decimal(26, 10)) / NULLIF(CAST({denominator} AS decimal(38, 10)), 0), 10) AS decimal(38, 10))"
        : $"CAST({numerator} AS float) / NULLIF(CAST({denominator} AS float), 0)";

    protected override string WholeNumberSql(string value, bool isOneThing) => $"CAST({value} AS bigint)";

    protected override string FloatSql(string value, bool isOneThing) => $"CAST({value} AS float)";

    // SQL Server gives a product the decimal places its type has room for once the digits before the point are
    // seen to: two decimals as columns hold them leave it six, cut off. Taken as these two types, the product is a
    // decimal(38, 10), which SQL Server rounds to its ten places itself, a half going away from zero. They leave
    // the first number thirteen digits before its decimal point and the second fourteen.
    protected override string? ExactFactorSql(SqlExactNumber number, bool isFirst) =>
        $"CAST({number.Sql} AS decimal({(isFirst ? 23 : 24)}, 10))";

    // A sum has the places its type has room for as well, which for two decimals of different types can be fewer
    // than either has. Each taken as a decimal(38, 10), the sum is one too, and exact. What an exact calculation
    // gave is one already.
    protected override string? ExactTermSql(SqlExactNumber number) =>
        number.IsWorkedOut ? null : $"CAST({number.Sql} AS decimal(38, 10))";

    protected override string? ExactProductSql(string product, int? places) => null;

    protected override bool IsNumberOutOfRange(Exception exception) =>
        exception is SqlException error && error.Errors.Cast<SqlError>().Any(each => each.Number == 8115);

    protected override string DatePartSql(SqlReadDatePartOf part, string date) =>
        $"{(part is SqlReadDatePartOf.Year ? "YEAR" : "MONTH")}({date})";

    // SQL Server numbers rows only in an order, and takes one that says nothing.
    protected override string NoOrderSql => "(ORDER BY (SELECT NULL))";

    protected override string PageCutSql(string offset, string limit) => $"OFFSET @{offset} ROWS FETCH NEXT @{limit} + 1 ROWS ONLY";

    // SQL Server puts a named set of rows into every place that names it, so a page that each set of groups named
    // would be cut once for each: measured on a million rows, a page far down took three times as long as numbering
    // every row does. Worked out for the row it is joined to, each set of groups names the page once, and SQL Server
    // joins it instead where that is cheaper.
    protected override bool ReadsGroupsPerRow => true;

    // A page is cut from numbered rows, which SQL Server takes as a wish for few rows, and plans for: a loop that
    // looks up what is joined row by row. Where the read also counts all its rows, every row is read, and such a
    // plan looks up every one of them. Measured over 100,000 rows that each lead to ten: four seconds, against a
    // third of one with the hint.
    protected override string CountedReadEndSql => "\nOPTION (USE HINT('DISABLE_OPTIMIZER_ROWGOAL'))";

    protected override bool IsFixedWidthText(string typeName) => typeName is "char" or "nchar";

    // SQL Server returns a column of a fixed width with the spaces it is filled with.
    protected override string UnpaddedSql(string column) => $"RTRIM({column})";

    // SQL Server has no value that is itself a condition: a bit is set against one.
    protected override string TruthSql(string value) => $"{value} = 1";

    // Nor is a condition a value there: it is a bit of one where it holds, of zero where it does not, and nothing
    // where neither can be told.
    protected override string TruthValueSql(string condition) =>
        $"CASE WHEN {condition} THEN CAST(1 AS bit) WHEN NOT ({condition}) THEN CAST(0 AS bit) END";

    // The statement is one statement. SQL Server gives all of it the data as it was at one
    // moment only where the database is set to: the read is refused before this where it is not.
    protected override async Task<List<object?[]>> RunReadAsync(SqlReadStatement statement, CancellationToken cancellationToken)
    {
        SqlDataKind[] kinds = [.. Enumerable.Repeat(SqlDataKind.Int64, statement.Leading), .. statement.Outputs];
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
                    // A check is a small whole number of whatever width SQL Server gave it.
                    row[i] = reader.IsDBNull(i) ? null
                        : i < statement.Leading ? Convert.ToInt64(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)
                        : ReadValue(reader, i, kinds[i]);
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
