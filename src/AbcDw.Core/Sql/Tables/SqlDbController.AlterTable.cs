using System.Globalization;

namespace AbcDw;

// Adding, dropping, and changing the columns of an existing table.
public abstract partial class SqlDbController
{
    /// <summary>
    /// The statement that adds columns to a table. An added column always allows null, and has
    /// the max length or the precision and scale it asks for.
    /// </summary>
    protected abstract string AddColumnsSql(SqlObjectName table, IReadOnlyList<SqlColumn> columns);

    /// <summary>The statement that drops columns of a table.</summary>
    protected abstract string DropColumnsSql(SqlObjectName table, IReadOnlyList<SqlColumnName> columns);

    /// <summary>The statement that gives a column of a table another name.</summary>
    protected abstract string RenameColumnSql(SqlObjectName table, SqlColumnName column, SqlColumnName to);

    /// <summary>
    /// An existing column that is given another kind or size, or that is made to allow null or
    /// to stop allowing it.
    /// </summary>
    /// <param name="Current">The column as it is in the database, under the name it has before the command.</param>
    /// <param name="To">The column as it is to be. It has been given its new name by the time it is altered.</param>
    /// <param name="ChangesKindOrSize">
    /// Whether the column's kind or size is to differ. When false, the column's type stays
    /// exactly what it is, also when the engine would use another type for a new column like it.
    /// </param>
    /// <param name="AllowsNull">Whether the column allows null afterwards.</param>
    protected sealed record SqlColumnAlteration(SqlColumn Current, SqlColumn To, bool ChangesKindOrSize, bool AllowsNull);

    /// <summary>
    /// The statements that give columns another kind or size and change whether they allow
    /// null. They run after the columns have been renamed.
    /// </summary>
    protected abstract Task<IReadOnlyList<string>> AlterColumnsSqlAsync(
        SqlObjectName table, IReadOnlyList<SqlColumnAlteration> columns, CancellationToken cancellationToken);

    /// <summary>
    /// The expression for how long the text in a column is, counted as .NET counts the length
    /// of a string, which is how <see cref="SqlColumn.MaxLength"/> is counted.
    /// </summary>
    /// <param name="column">The quoted column name.</param>
    protected abstract string TextLengthSql(string column);

    /// <summary>A column of a table together with a view that reads it.</summary>
    protected sealed record SqlColumnReader(SqlColumnName Column, SqlObjectName View);

    /// <summary>
    /// The columns of a table that views read, each with a view that reads it, in any order. A
    /// view counts when it names the table itself, not when it reads another view that does.
    /// </summary>
    protected abstract Task<List<SqlColumnReader>> GetColumnReadersAsync(
        SqlObjectName table, CancellationToken cancellationToken);

    private async Task AlterTableAsync(AlterTableCommand command, CancellationToken cancellationToken)
    {
        if (command.AddColumns.Count == 0 && command.DropColumns.Count == 0 && command.ChangeColumns.Count == 0)
        {
            return;
        }

        var label = Label(command.Table);
        SqlColumnRules.CheckAdded(command.Table, command.AddColumns);
        var table = await GetTableAsync(command.Table, cancellationToken)
            ?? throw new InvalidOperationException($"Cannot alter table {label} because it does not exist.");
        var existing = table.Columns.Select(column => column.Name).ToHashSet();

        var repeated = command.AddColumns
            .Where(column => existing.Contains(column.Name))
            .Concat(command.AddColumns
                .GroupBy(column => column.Name)
                .Where(group => group.Count() > 1)
                .Select(group => group.First()))
            .ToList();
        if (repeated.Count > 0)
        {
            throw new InvalidOperationException(
                $"Cannot add columns to {label} that it already has or that are listed twice: " +
                $"{string.Join(", ", repeated.Select(column => column.Name.Name))}.");
        }

        var missing = command.DropColumns.Where(column => !existing.Contains(column)).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"Cannot drop columns that {label} does not have: " +
                $"{string.Join(", ", missing.Select(column => column.Name))}.");
        }

        var keys = command.DropColumns.Where(table.KeyColumns.Contains).ToList();
        if (keys.Count > 0)
        {
            throw new InvalidOperationException(
                $"Cannot drop key columns of {label}: {string.Join(", ", keys.Select(column => column.Name))}.");
        }

        // Engines disagree on what dropping such a column does: one refuses, another silently
        // drops the index or foreign key with it. So it is refused everywhere.
        var inUse = table.Indexes
            .SelectMany(index => index.KeyColumns.Select(key => key.Column).Concat(index.IncludedColumns))
            .Concat(table.ForeignKeys.SelectMany(foreignKey => foreignKey.Columns))
            .ToHashSet();
        var used = command.DropColumns.Where(inUse.Contains).ToList();
        if (used.Count > 0)
        {
            throw new InvalidOperationException(
                $"Cannot drop columns of {label} that an index or foreign key uses: " +
                $"{string.Join(", ", used.Select(column => column.Name))}.");
        }

        // The same holds for a check: one engine refuses, another drops the check with it.
        var checkedColumns = command.DropColumns
            .Where(column => table.Checks.Any(check => check.Columns.Contains(column)))
            .ToList();
        if (checkedColumns.Count > 0)
        {
            throw new InvalidOperationException(
                $"Cannot drop columns of {label} that a check uses: " +
                $"{string.Join(", ", checkedColumns.Select(column => column.Name))}. Drop the check first.");
        }

        CheckChangedNames(command, existing);

        // Engines disagree here too. One refuses to drop a column that a view reads, or to give
        // it another type, and lets it be renamed. Another does all three and leaves the view
        // broken, or describing the column as it was. So all three are refused everywhere.
        //
        // The views are put in the order of their names here, so that a refusal names them
        // in the same order whichever engine found them.
        var readers = (command.DropColumns.Count > 0 || command.ChangeColumns.Count > 0
                ? await GetColumnReadersAsync(command.Table, cancellationToken)
                : [])
            .OrderBy(reader => reader.View.Schema, StringComparer.Ordinal)
            .ThenBy(reader => reader.View.Name, StringComparer.Ordinal)
            .ToLookup(reader => reader.Column, reader => reader.View);
        var read = command.DropColumns.Where(readers.Contains).ToList();
        if (read.Count > 0)
        {
            throw new InvalidOperationException(
                $"Cannot drop columns of {label} that a view reads: " +
                $"{string.Join(", ", read.Select(column => $"{column.Name} ({Label(readers[column].First())})"))}.");
        }

        var statements = await ChangeColumnsStatementsAsync(table, command.ChangeColumns, readers, cancellationToken);
        if (command.DropColumns.Count > 0)
        {
            // What is dropped goes first, so that a column can take the name of one that goes.
            statements.Insert(0, DropColumnsSql(command.Table, command.DropColumns.Distinct().ToArray()));
        }

        if (command.AddColumns.Count > 0)
        {
            statements.Add(AddColumnsSql(command.Table, command.AddColumns));
            statements.AddRange(command.AddColumns
                .Where(column => column.Comment is not null)
                .Select(column => ColumnCommentSql(command.Table, column.Name, column.Comment)));
        }

        if (statements.Count > 0)
        {
            await RunInTransactionAsync(statements, cancellationToken);
        }
    }

    /// <summary>Checks that the columns to change are there, and that no two columns end up with one name.</summary>
    private static void CheckChangedNames(AlterTableCommand command, HashSet<SqlColumnName> existing)
    {
        var label = Label(command.Table);
        var changed = command.ChangeColumns.Select(change => change.Column).ToList();

        var missing = changed.Where(column => !existing.Contains(column)).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"Cannot change columns that {label} does not have: " +
                $"{string.Join(", ", missing.Select(column => column.Name))}.");
        }

        var repeated = changed
            .GroupBy(column => column)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .Concat(changed.Where(command.DropColumns.Contains))
            .ToList();
        if (repeated.Count > 0)
        {
            throw new InvalidOperationException(
                $"Cannot change columns of {label} that are listed twice or that are also dropped: " +
                $"{string.Join(", ", repeated.Select(column => column.Name))}.");
        }

        // A column that is renamed keeps its old name until it is, so that name is not free
        // for another column to be renamed to by the same command.
        var taken = existing
            .Except(command.DropColumns)
            .Concat(command.AddColumns.Select(column => column.Name))
            .ToHashSet();
        foreach (var change in command.ChangeColumns.Where(change => change.To.Name != change.Column))
        {
            if (!taken.Add(change.To.Name))
            {
                throw new InvalidOperationException(
                    $"Cannot rename column '{change.Column.Name}' of {label} to '{change.To.Name.Name}' " +
                    "because the table would have two columns of that name.");
            }
        }
    }

    /// <summary>
    /// Checks the changes to a table's columns against the table and its rows, and returns the
    /// statements that make them: first the ones that clear values, then the ones that rename
    /// columns, then the ones that alter them, then the ones that change their comments.
    /// </summary>
    private async Task<List<string>> ChangeColumnsStatementsAsync(
        SqlTable table,
        IReadOnlyList<SqlColumnChange> changes,
        ILookup<SqlColumnName, SqlObjectName> readers,
        CancellationToken cancellationToken)
    {
        var statements = new List<string>();
        if (changes.Count == 0)
        {
            return statements;
        }

        var label = Label(table.Name);
        var current = table.Columns.ToDictionary(column => column.Name);
        var referencing = changes.Any(change => SqlColumnChangeRules.ChangesKindOrSize(current[change.Column], change.To))
            ? await GetReferencingForeignKeysAsync(table.Name, cancellationToken)
            : [];
        foreach (var change in changes)
        {
            SqlColumnChangeRules.Check(table, change, referencing, readers[change.Column].ToList());
        }

        // What each change needs of the values the column holds, as a condition that picks
        // out the rows that stand in its way.
        var checks = new List<(SqlColumnChange Change, string Condition, bool IsConflict)>();
        foreach (var change in changes)
        {
            if (current[change.Column].IsNullable && !SqlColumnChangeRules.AllowsNull(table, change))
            {
                checks.Add((change, $"{Quote(change.Column)} IS NULL", IsConflict: false));
            }

            if (ConflictSql(current[change.Column], change.To) is { } conflict)
            {
                checks.Add((change, conflict, IsConflict: true));
            }
        }

        var counts = await CountRowsAsync(table.Name, checks.Select(check => check.Condition).ToList(), cancellationToken);
        for (var i = 0; i < checks.Count; i++)
        {
            var (change, condition, isConflict) = checks[i];
            if (counts[i] == 0)
            {
                continue;
            }

            if (isConflict && change.ClearConflictingValues)
            {
                statements.Add($"UPDATE {Quote(table.Name)} SET {Quote(change.Column)} = NULL WHERE {condition}");
                continue;
            }

            var rows = counts[i] == 1 ? "1 row holds" : $"{counts[i]} rows hold";
            throw new InvalidOperationException(
                $"Column '{change.Column.Name}' of {label} cannot " +
                (isConflict
                    ? $"become {SqlColumnRules.KindAndSize(change.To)} because {rows} a value that does not fit."
                    : $"stop allowing null because {rows} no value in it."));
        }

        statements.AddRange(changes
            .Where(change => change.To.Name != change.Column)
            .Select(change => RenameColumnSql(table.Name, change.Column, change.To.Name)));

        var alterations = changes
            .Select(change => new SqlColumnAlteration(
                current[change.Column],
                change.To,
                SqlColumnChangeRules.ChangesKindOrSize(current[change.Column], change.To),
                SqlColumnChangeRules.AllowsNull(table, change)))
            .Where(alteration => alteration.ChangesKindOrSize || alteration.AllowsNull != alteration.Current.IsNullable)
            .ToList();
        if (alterations.Count > 0)
        {
            statements.AddRange(await AlterColumnsSqlAsync(table.Name, alterations, cancellationToken));
        }

        statements.AddRange(changes
            .Where(change => change.To.Comment != current[change.Column].Comment)
            .Select(change => ColumnCommentSql(table.Name, change.To.Name, change.To.Comment)));
        return statements;
    }

    private async Task<IReadOnlyList<SqlColumnChangeConflict>> GetColumnChangeConflictsAsync(
        GetColumnChangeConflictsQuery query, CancellationToken cancellationToken)
    {
        var label = Label(query.Table);
        var columns = (await GetTableColumnsAsync(query.Table, cancellationToken)).ToDictionary(column => column.Name);
        if (columns.Count == 0)
        {
            throw new InvalidOperationException(
                $"Cannot look for values that conflict with a change because table {label} does not exist.");
        }

        var checks = new List<(SqlColumnChange Change, string Condition)>();
        foreach (var change in query.Changes)
        {
            var current = columns.GetValueOrDefault(change.Column)
                ?? throw new InvalidOperationException($"{label} has no column named '{change.Column.Name}' to change.");
            SqlColumnRules.CheckColumn(query.Table, change.To);
            SqlColumnChangeRules.CheckKind(query.Table, current, change.To);
            if (ConflictSql(current, change.To) is { } condition)
            {
                checks.Add((change, condition));
            }
        }

        var counts = await CountRowsAsync(query.Table, checks.Select(check => check.Condition).ToList(), cancellationToken);
        return checks
            .Select((check, i) => new SqlColumnChangeConflict(check.Change, counts[i]))
            .Where(conflict => conflict.RowCount > 0)
            .ToArray();
    }

    /// <summary>Counts the rows of a table that meet each of some conditions, reading the table once.</summary>
    private async Task<IReadOnlyList<long>> CountRowsAsync(
        SqlObjectName table, IReadOnlyList<string> conditions, CancellationToken cancellationToken)
    {
        if (conditions.Count == 0)
        {
            return [];
        }

        // Added up as 64-bit numbers, which a count is not on every engine. A table with no
        // rows gives null, and the type of a sum differs between engines.
        var sums = conditions.Select(condition => $"SUM(CASE WHEN {condition} THEN CAST(1 AS bigint) ELSE 0 END)");
        var rows = await ReadAsync(
            $"SELECT {string.Join(", ", sums)} FROM {Quote(table)}",
            reader => Enumerable.Range(0, conditions.Count)
                .Select(i => reader.IsDBNull(i) ? 0 : Convert.ToInt64(reader.GetValue(i)))
                .ToArray(),
            cancellationToken);
        return rows[0];
    }

    /// <summary>
    /// The condition that a row holds a value in a column that the column could not hold as
    /// it is to be, or null when it can go on holding whatever it holds now. A row that holds
    /// null in the column never meets the condition.
    /// </summary>
    /// <param name="current">The column as it is in the database.</param>
    /// <param name="to">The column as it is to be, of a kind the column can become.</param>
    /// <remarks>
    /// The engines would refuse most such values themselves. They are looked for here because
    /// some are not refused: an engine can drop spaces from the end of text that is too long,
    /// count its characters differently, or round a number to the decimal places that are left.
    /// </remarks>
    private string? ConflictSql(SqlColumn current, SqlColumn to)
    {
        var column = Quote(current.Name);
        var isWhole = SqlColumnRules.HoldsWholeNumbers(current.DataKind);

        if (current.DataKind is SqlDataKind.String && to.DataKind is SqlDataKind.String)
        {
            return to.MaxLength is { } maxLength && !(current.MaxLength <= maxLength)
                ? $"{TextLengthSql(column)} > {maxLength}"
                : null;
        }

        if (isWhole && SqlColumnRules.HoldsWholeNumbers(to.DataKind))
        {
            // Written the same way whatever the culture of the machine this runs on.
            var (min, max) = SqlColumnRules.WholeNumberRange(to.DataKind);
            return min > SqlColumnRules.WholeNumberRange(current.DataKind).Min
                ? string.Create(CultureInfo.InvariantCulture, $"({column} < {min} OR {column} > {max})")
                : null;
        }

        if (isWhole && to.DataKind is SqlDataKind.Decimal)
        {
            // A whole number fits when it has no more digits than the column keeps before the decimal point.
            var digits = (to.Precision ?? SqlColumnRules.DefaultPrecision) - (to.Scale ?? SqlColumnRules.DefaultScale);
            return digits < MostDigits(current.DataKind)
                ? $"({column} <= -{PowerOfTen(digits)} OR {column} >= {PowerOfTen(digits)})"
                : null;
        }

        if (isWhole && to.DataKind is SqlDataKind.String)
        {
            // Written as text, a number takes a character for each digit and one for a minus sign.
            return to.MaxLength is { } maxLength && maxLength <= MostDigits(current.DataKind)
                ? $"({column} <= -{PowerOfTen(maxLength - 1)} OR {column} >= {PowerOfTen(maxLength)})"
                : null;
        }

        if (current.DataKind is SqlDataKind.Decimal && to.DataKind is SqlDataKind.Decimal)
        {
            // A comparison with a precision or scale that is not known is false, so the
            // values of a column that does not say how many digits it holds are always looked at.
            var precision = to.Precision ?? SqlColumnRules.DefaultPrecision;
            var scale = to.Scale ?? SqlColumnRules.DefaultScale;
            var conditions = new List<string>();
            if (!(current.Scale <= scale))
            {
                // What is left after dividing by the smallest step the column keeps is what
                // a number has beyond its decimal places. Rounding could overflow instead.
                var step = scale == 0 ? "1" : $"0.{new string('0', scale - 1)}1";
                conditions.Add($"{column} % {step} <> 0");
            }

            if (!(current.Precision - current.Scale <= precision - scale))
            {
                conditions.Add($"ABS({column}) >= {PowerOfTen(precision - scale)}");
            }

            return conditions.Count > 0 ? $"({string.Join(" OR ", conditions)})" : null;
        }

        return null;
    }

    /// <summary>How many digits the longest whole number of a kind has.</summary>
    private static int MostDigits(SqlDataKind kind) =>
        SqlColumnRules.WholeNumberRange(kind).Max.ToString(CultureInfo.InvariantCulture).Length;

    /// <summary>One followed by a number of zeros, as a number written in SQL.</summary>
    private static string PowerOfTen(int exponent) => $"1{new string('0', exponent)}";
}
