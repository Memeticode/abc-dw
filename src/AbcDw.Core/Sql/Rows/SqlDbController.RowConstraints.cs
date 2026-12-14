namespace AbcDw;

// Working out which rule of a table a refused change to its rows broke.
public abstract partial class SqlDbController
{
    /// <summary>What a command does to rows.</summary>
    private enum RowChange
    {
        Add,
        AddOrChange,
        Change,
        Remove,
    }

    /// <summary>The verb for what a command does to rows, as used in messages.</summary>
    private static string Verb(RowChange change) => change switch
    {
        RowChange.Add => "add",
        RowChange.AddOrChange => "add or change",
        RowChange.Change => "change",
        _ => "remove",
    };

    /// <summary>What kind of rule an engine's exception says rows broke.</summary>
    protected enum SqlBrokenRuleKind
    {
        /// <summary>The table's key or a unique index.</summary>
        KeyOrUniqueIndex,

        /// <summary>A foreign key, of the table or of another that refers to it.</summary>
        ForeignKey,

        /// <summary>A check of the table.</summary>
        Check,

        /// <summary>A foreign key or a check, for an engine that tells the two apart by name only.</summary>
        ForeignKeyOrCheck,
    }

    /// <summary>What an engine can tell from its own exception about a rule that rows broke.</summary>
    /// <param name="Kind">
    /// What kind of rule was broken. An engine can say one when it cannot tell it from a rule
    /// the model does not know: such a rule matches none of the table's rules of that kind.
    /// </param>
    /// <param name="Names">
    /// The names in the exception that can be the name of the rule, in the order it mentions
    /// them. The first that is the name of a rule of the table is taken for it, so a name that
    /// could also be the name of something else must be left out.
    /// </param>
    protected sealed record SqlBrokenRule(SqlBrokenRuleKind Kind, IReadOnlyList<string> Names);

    /// <summary>
    /// Reads from an exception that the database refused rows because they would break a key,
    /// a unique index, a foreign key, or a check. Null when the exception says something else.
    /// </summary>
    protected abstract SqlBrokenRule? BrokenRuleOf(Exception exception);

    /// <summary>
    /// The name the database knows a table's key by, which is the name it mentions when a row
    /// repeats the key. Null when the table has no key.
    /// </summary>
    protected abstract Task<string?> GetKeyNameAsync(SqlObjectName table, CancellationToken cancellationToken);

    /// <summary>
    /// Finds the rule of the table that the database says was broken, and describes it. Null
    /// when the rule is not one the model knows for the table, or it could not be looked up.
    /// </summary>
    /// <param name="broken">What the engine read from the database's exception.</param>
    /// <param name="table">The table whose rows the command was changing.</param>
    /// <param name="change">What the command was doing to the rows.</param>
    /// <param name="written">The columns the command gives values to.</param>
    /// <param name="error">The database's exception.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    private async Task<SqlConstraintException?> DescribeBrokenRuleAsync(
        SqlBrokenRule broken,
        SqlObjectName table,
        RowChange change,
        IReadOnlyCollection<SqlColumnName> written,
        Exception error,
        CancellationToken cancellationToken)
    {
        try
        {
            return broken.Kind switch
            {
                SqlBrokenRuleKind.KeyOrUniqueIndex =>
                    await DescribeDuplicateAsync(broken, table, change, error, cancellationToken),
                SqlBrokenRuleKind.ForeignKey =>
                    await DescribeBrokenForeignKeyAsync(broken, table, change, written, error, cancellationToken),
                SqlBrokenRuleKind.Check => await DescribeBrokenCheckAsync(broken, table, change, error, cancellationToken),
                _ => await DescribeBrokenForeignKeyAsync(broken, table, change, written, error, cancellationToken)
                    ?? await DescribeBrokenCheckAsync(broken, table, change, error, cancellationToken),
            };
        }
        catch (Exception lookup) when (lookup is not OperationCanceledException)
        {
            // The rules of the table could not be read. What the database said is all there is.
            return null;
        }
    }

    private async Task<SqlConstraintException?> DescribeDuplicateAsync(
        SqlBrokenRule broken, SqlObjectName table, RowChange change, Exception error, CancellationToken cancellationToken)
    {
        var keyName = await GetKeyNameAsync(table, cancellationToken);
        var uniqueIndexes = (await GetIndexesAsync(table, cancellationToken)).Where(index => index.IsUnique).ToList();

        foreach (var name in broken.Names)
        {
            if (name == keyName)
            {
                var key = await GetKeyColumnsAsync(table, cancellationToken);
                return new SqlConstraintException(
                    SqlConstraintKind.DuplicateKey,
                    table,
                    null,
                    null,
                    $"Cannot {Attempt(change, table)} because a row would have the same key " +
                    $"({string.Join(", ", key.Select(column => column.Name))}) as another row.",
                    error);
            }

            if (uniqueIndexes.FirstOrDefault(candidate => candidate.Name == name) is { } index)
            {
                return new SqlConstraintException(
                    SqlConstraintKind.DuplicateInUniqueIndex,
                    table,
                    index.Name,
                    null,
                    $"Cannot {Attempt(change, table)} because a row would have the same " +
                    $"{string.Join(", ", index.KeyColumns.Select(key => key.Column.Name))} as another row, " +
                    "which a unique index of the table does not allow.",
                    error);
            }
        }

        return null;
    }

    private async Task<SqlConstraintException?> DescribeBrokenForeignKeyAsync(
        SqlBrokenRule broken,
        SqlObjectName table,
        RowChange change,
        IReadOnlyCollection<SqlColumnName> written,
        Exception error,
        CancellationToken cancellationToken)
    {
        var own = await GetForeignKeysAsync(table, cancellationToken);
        var referring = await GetReferencingForeignKeysAsync(table, cancellationToken);

        foreach (var name in broken.Names)
        {
            var outgoing = own.FirstOrDefault(foreignKey => foreignKey.Name == name);
            var incoming = referring.FirstOrDefault(reference => reference.ForeignKey.Name == name);
            if (outgoing is null && incoming is null)
            {
                continue;
            }

            // A foreign key from the table to itself can be broken from either end. Which end
            // it was follows from what the command did, when that leaves no doubt.
            bool? rowIsMissing = (outgoing, incoming) switch
            {
                (not null, null) => true,
                (null, not null) => false,
                _ => EndThatBroke(outgoing!, incoming!.ForeignKey, change, written),
            };

            return rowIsMissing switch
            {
                true => new SqlConstraintException(
                    SqlConstraintKind.MissingReferencedRow,
                    table,
                    name,
                    outgoing!.ReferencedTable,
                    $"Cannot {Attempt(change, table)} because a row would refer, through " +
                    $"{string.Join(", ", outgoing.Columns.Select(column => column.Name))}, to a row of " +
                    $"{Label(outgoing.ReferencedTable)} that does not exist.",
                    error),
                false => new SqlConstraintException(
                    SqlConstraintKind.StillReferenced,
                    table,
                    name,
                    incoming!.Table,
                    $"Cannot {Attempt(change, table)} because rows of {Label(incoming.Table)} " +
                    $"refer to them through {string.Join(", ", incoming.ForeignKey.Columns.Select(column => column.Name))}.",
                    error),
                null => null,
            };
        }

        return null;
    }

    private async Task<SqlConstraintException?> DescribeBrokenCheckAsync(
        SqlBrokenRule broken, SqlObjectName table, RowChange change, Exception error, CancellationToken cancellationToken)
    {
        var checks = await GetChecksAsync(table, cancellationToken);
        foreach (var name in broken.Names)
        {
            if (checks.FirstOrDefault(check => check.Name == name) is { } check)
            {
                return new SqlConstraintException(
                    SqlConstraintKind.BrokenCheck,
                    table,
                    check.Name,
                    null,
                    $"Cannot {Attempt(change, table)} because a row would not meet the check {check.Definition}.",
                    error);
            }
        }

        return null;
    }

    /// <summary>
    /// Tells which end of a foreign key a command broke when its table is at both ends: true
    /// when a row would refer to a missing row, false when a row that is referred to would
    /// go, and null when the command could have done either.
    /// </summary>
    private static bool? EndThatBroke(
        SqlForeignKey outgoing, SqlForeignKey incoming, RowChange change, IReadOnlyCollection<SqlColumnName> written)
    {
        switch (change)
        {
            case RowChange.Add:
                return true;
            case RowChange.Remove:
                return false;
        }

        var writesReferring = outgoing.Columns.Any(written.Contains);
        var writesReferredTo = incoming.ReferencedColumns.Any(written.Contains);
        return writesReferring == writesReferredTo ? null : writesReferring;
    }

    /// <summary>What a command was trying to do, as the middle of a sentence.</summary>
    private static string Attempt(RowChange change, SqlObjectName table) => change is RowChange.Add
        ? $"add rows to {Label(table)}"
        : $"{Verb(change)} rows of {Label(table)}";
}
