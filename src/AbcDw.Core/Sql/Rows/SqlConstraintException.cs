namespace AbcDw;

/// <summary>The rule of a table that a change to its rows broke.</summary>
public enum SqlConstraintKind
{
    /// <summary>A row would have the same key as another row of the table.</summary>
    DuplicateKey,

    /// <summary>
    /// A row would have the same values as another row in the columns a unique index of the
    /// table is ordered by.
    /// </summary>
    DuplicateInUniqueIndex,

    /// <summary>A row would refer, through a foreign key of the table, to a row that is not there.</summary>
    MissingReferencedRow,

    /// <summary>
    /// A row that rows of a table refer to, through a foreign key of theirs, would be removed
    /// or would lose the values they refer to.
    /// </summary>
    StillReferenced,

    /// <summary>
    /// A row would not meet a check of the table. The message says the check in the engine's
    /// own SQL, as <see cref="SqlCheck.Definition"/> has it.
    /// </summary>
    BrokenCheck,
}

/// <summary>
/// A command that adds, changes, or removes rows was refused by the database because it would
/// break a rule of the table: its key, a unique index, a foreign key, or a check. Nothing was
/// changed.
/// </summary>
/// <remarks>
/// <para>
/// The message says which rule, in the same words on every database engine, and the inner
/// exception is what the database itself reported. Inside a <see cref="BatchCommand"/> this
/// exception is the cause of the <see cref="SqlBatchException"/>.
/// </para>
/// <para>
/// It is thrown only when the rule that was broken is one the model can describe for the
/// table. When the database refuses rows for another reason, its own exception is passed on
/// unchanged.
/// </para>
/// </remarks>
public sealed class SqlConstraintException : InvalidOperationException
{
    public SqlConstraintException(
        SqlConstraintKind kind,
        SqlObjectName table,
        string? constraintName,
        SqlObjectName? otherTable,
        string message,
        Exception innerException)
        : base(message, innerException)
    {
        Kind = kind;
        Table = table;
        ConstraintName = constraintName;
        OtherTable = otherTable;
    }

    /// <summary>The kind of rule that was broken.</summary>
    public SqlConstraintKind Kind { get; }

    /// <summary>The table whose rows the command was changing.</summary>
    public SqlObjectName Table { get; }

    /// <summary>
    /// The name of the unique index, foreign key, or check that was broken, or null when it
    /// was the table's key.
    /// </summary>
    public string? ConstraintName { get; }

    /// <summary>
    /// The table at the other end of the foreign key that was broken: the one a row would
    /// refer to for <see cref="SqlConstraintKind.MissingReferencedRow"/>, and the one whose
    /// rows refer to this table for <see cref="SqlConstraintKind.StillReferenced"/>. Null when
    /// no foreign key was broken.
    /// </summary>
    public SqlObjectName? OtherTable { get; }
}
