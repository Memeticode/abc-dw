using System.Globalization;

namespace AbcDw;

// Adding checks to an existing table, dropping them, and reading them.
public abstract partial class SqlDbController
{
    /// <summary>The most rows that break a new check whose keys a refusal lists.</summary>
    private const int MaxRowsShown = 5;

    /// <summary>The checks of a table in name order. Empty when the table does not exist or has none.</summary>
    protected abstract Task<List<SqlCheck>> GetChecksAsync(SqlObjectName table, CancellationToken cancellationToken);

    /// <summary>
    /// A value written into SQL, as one of the type of a column: the value of a check, which
    /// is part of the check's definition and so cannot be sent apart from it.
    /// </summary>
    /// <param name="value">The value, of the .NET type listed on <see cref="SqlRowSet"/> for the column's data kind.</param>
    /// <param name="column">The column the value is compared to.</param>
    protected abstract string LiteralSql(object value, SqlColumn column);

    /// <summary>
    /// An expression of text as a check compares it: character for character, by the number
    /// of each character, so that capitals count, and spaces at the end make it longer and so
    /// larger. Applied to both sides of a comparison.
    /// </summary>
    /// <param name="expression">The expression, such as a quoted column name or a value written by <see cref="LiteralSql"/>.</param>
    protected abstract string CheckTextSql(string expression);

    /// <summary>
    /// The condition that text matches a pattern in which <c>%</c> stands for any text and
    /// <c>_</c> for any one character, and every other character for itself, capitals and
    /// spaces at the end included.
    /// </summary>
    /// <param name="expression">The quoted column name.</param>
    /// <param name="pattern">The pattern, which <see cref="SqlCheckRules"/> has checked.</param>
    protected abstract string LikeSql(string expression, string pattern);

    private async Task CreateCheckAsync(CreateCheckCommand command, CancellationToken cancellationToken)
    {
        var label = Label(command.Table);
        var table = await GetTableAsync(command.Table, cancellationToken)
            ?? throw new InvalidOperationException(
                $"Cannot create a check on table {label} because it does not exist.");
        var condition = CheckConditionSql(table, command.Condition);
        var kind = table.Columns.First(column => column.Name == command.Condition.Column).DataKind;
        var words = SqlCheckRules.Describe(command.Condition, kind);

        // Quoting the name checks that it is safe to write into the statement.
        var statement = $"ALTER TABLE {Quote(command.Table)} ADD CONSTRAINT {Quote(command.Name)} CHECK ({condition})";
        if (command.Name == command.Table.Name
            || await ConstraintNameIsTakenAsync(command.Table.Schema, command.Name, cancellationToken))
        {
            throw new InvalidOperationException(
                $"Cannot create the check that {words} on {label} because schema '{command.Table.Schema}' already " +
                "has a constraint, table, view, procedure, or function of that name.");
        }

        // The database would refuse too, but say nothing of which rows. A row that holds null in
        // a column the condition reads meets it, so it is not one of these.
        await CheckRowsMeetAsync(table, condition, words, cancellationToken);
        try
        {
            await RunAsync(statement, cancellationToken);
        }
        catch (Exception refused) when (BrokenRuleOf(refused) is not null)
        {
            // A row that does not meet it came in since the rows were looked at.
            throw new InvalidOperationException(
                $"Cannot add the check that {words} to {label} because rows of it do not meet it.", refused);
        }
    }

    /// <summary>
    /// Checks that every row of a table meets a condition, and when rows do not, says how many
    /// and gives the keys of the first few.
    /// </summary>
    private async Task CheckRowsMeetAsync(
        SqlTable table, string condition, string words, CancellationToken cancellationToken)
    {
        var key = table.KeyColumns
            .Select(name => table.Columns.First(column => column.Name == name))
            .ToList();
        var broken = await ReadRowsAsync(
            new SqlRowsRead(
                table.Name,
                key.Count > 0 ? key : [table.Columns[0]],
                $" WHERE NOT ({condition})",
                key.Select(column => $"{Quote(column.Name)} ASC").ToList(),
                [],
                key.Count > 0 ? MaxRowsShown : 1,
                0),
            cancellationToken);
        if (broken.TotalRowCount == 0)
        {
            return;
        }

        var count = broken.TotalRowCount;
        var rows = count == 1 ? "1 row does" : $"{count} rows do";
        var keys = key.Count == 0
            ? ""
            : $": the {(count == 1 ? "row" : "rows")} with the key " +
              string.Join(", ", broken.Rows.Select(row => KeyText(key, row))) +
              (count > broken.Rows.Count ? ", and others" : "");
        throw new InvalidOperationException(
            $"Cannot add the check that {words} to {Label(table.Name)} because {rows} not meet it{keys}.");

        static string KeyText(IReadOnlyList<SqlColumn> key, IReadOnlyList<object?> row)
        {
            var parts = key.Select((column, i) => key.Count == 1
                ? ValueText(row[i])
                : $"{column.Name.Name} {ValueText(row[i])}");
            return key.Count == 1 ? parts.First() : $"({string.Join(", ", parts)})";
        }

        static string ValueText(object? value) => value switch
        {
            null => "null",
            string text => $"\"{text}\"",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };
    }

    private async Task DropCheckAsync(DropCheckCommand command, CancellationToken cancellationToken)
    {
        var statement = $"ALTER TABLE {Quote(command.Table)} DROP CONSTRAINT {Quote(command.Name)}";
        var checks = await GetChecksAsync(command.Table, cancellationToken);
        if (checks.Any(check => check.Name == command.Name))
        {
            await RunAsync(statement, cancellationToken);
        }
    }

    /// <summary>
    /// A condition of a table written in the engine's SQL, after it has been checked against
    /// the table's columns.
    /// </summary>
    /// <exception cref="ArgumentException">The condition breaks a rule of <see cref="SqlCheckRules"/>.</exception>
    private string CheckConditionSql(SqlTable table, SqlCheckCondition condition)
    {
        var values = SqlCheckRules.ValuesOf(table.Name, table.Columns, condition);
        var column = table.Columns.First(candidate => candidate.Name == condition.Column);
        var isText = column.DataKind is SqlDataKind.String;
        var name = Quote(column.Name);
        var left = isText ? CheckTextSql(name) : name;
        string Value(int i) => isText ? CheckTextSql(LiteralSql(values[i], column)) : LiteralSql(values[i], column);

        switch (condition.Kind)
        {
            case SqlCheckKind.Compare:
                return $"{left} {Operator(condition.Comparison!.Value)} {Value(0)}";

            case SqlCheckKind.Between:
                return $"{left} >= {Value(0)} AND {left} <= {Value(1)}";

            case SqlCheckKind.OneOf:
                return $"{left} IN ({string.Join(", ", values.Select((_, i) => Value(i)))})";

            case SqlCheckKind.NotBlank:
                // Spaces are taken from both ends, and nothing else.
                return $"{TextLengthSql($"TRIM({name})")} > 0";

            case SqlCheckKind.MinLength:
                return string.Create(CultureInfo.InvariantCulture, $"{TextLengthSql(name)} >= {condition.Length}");

            case SqlCheckKind.Like:
                return LikeSql(name, condition.Values[0]);

            default:
            {
                var other = Quote(condition.OtherColumn!.Value);
                return isText
                    ? $"{left} {Operator(condition.Comparison!.Value)} {CheckTextSql(other)}"
                    : $"{left} {Operator(condition.Comparison!.Value)} {other}";
            }
        }

        static string Operator(SqlComparison comparison) => comparison switch
        {
            SqlComparison.Equal => "=",
            SqlComparison.NotEqual => "<>",
            SqlComparison.LessThan => "<",
            SqlComparison.LessThanOrEqual => "<=",
            SqlComparison.GreaterThan => ">",
            _ => ">=",
        };
    }
}
