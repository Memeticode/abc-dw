namespace AbcDw;

/// <summary>
/// A constraint of a transformation's table: a rule its rows keep. Either no two rows hold the
/// same values in some columns, every row meets a condition, or every row refers to a row of
/// a reference or of another transformation.
/// </summary>
/// <param name="Name">
/// The name the constraint has in the database. AbcDw makes it up, so that no two constraints
/// of a deployment have the same one, and it says nothing of the constraint. It is what the
/// constraint is dropped by, and it is not shown to people: a constraint is told by what it asks.
/// </param>
/// <param name="Kind">What kind of rule it is.</param>
/// <param name="Columns">
/// The columns that are unique together, in the order they were given, for a constraint of the
/// kind <see cref="DataTransformationConstraintKind.Unique"/>. For a check, the columns its
/// condition reads. For a foreign key, the columns that refer to the other table, one for each
/// column of <see cref="DataTransformationForeignKeyTarget.Columns"/> and in the same order.
/// </param>
/// <param name="Condition">What a check asks of every row. Null for the other kinds.</param>
/// <param name="Target">What a foreign key refers to. Null for the other kinds.</param>
/// <remarks>
/// <para>
/// A refresh that would break a constraint fails, and the table is left as it was: the rows the
/// input returns are loaded all of them or none. That is what tells a constraint from a
/// validation, which lets the rows in and reports what it finds.
/// </para>
/// <para>
/// A unique constraint counts null as a value, and is judged when a load is done, not row by
/// row: a load in which a value passes from one row to another is not refused when no two rows
/// hold it in the end. A check is met by a row that holds null in a column it reads.
/// </para>
/// <para>
/// A foreign key is met by a row that holds null in one of its columns. While rows refer to a
/// row of the other table, that row cannot be deleted: a refresh of the other transformation
/// that would leave it out fails, and so does removing it from a reference. A foreign key to
/// another transformation makes this one depend on it, as reading its table would: it is
/// refreshed after it, and the two cannot depend on each other in a circle.
/// </para>
/// <para>
/// A constraint is no part of what produces the rows, so adding one or dropping one makes no
/// revision of the definition. It is an entry in the record of the transformation's changes
/// all the same, as a <see cref="DataTransformationChange"/> of its own kind.
/// </para>
/// </remarks>
public sealed record DataTransformationConstraint(
    string Name,
    DataTransformationConstraintKind Kind,
    IReadOnlyList<SqlColumnName> Columns,
    SqlCheckCondition? Condition,
    DataTransformationForeignKeyTarget? Target = null)
{
    /// <summary>What a new constraint is called: a name no other constraint has, here or in another schema.</summary>
    public static string NewName(DataTransformationConstraintKind kind) => kind switch
    {
        DataTransformationConstraintKind.Unique => $"uq_{Guid.NewGuid():N}",
        DataTransformationConstraintKind.Check => $"ck_{Guid.NewGuid():N}",
        _ => $"fk_{Guid.NewGuid():N}",
    };

    /// <summary>
    /// What the constraint asks, in words, such as <c>customer, region are unique together</c>
    /// or <c>amount is at least 0</c>. It is how a constraint is told to people, who are not
    /// shown its name.
    /// </summary>
    /// <param name="columns">The columns of the table, which say how the values of a check are written.</param>
    public string Describe(IReadOnlyList<SqlColumn> columns) => Kind switch
    {
        DataTransformationConstraintKind.Unique => Columns.Count == 1
            ? $"{Columns[0].Name} is unique"
            : $"{string.Join(", ", Columns.Select(column => column.Name))} are unique together",
        DataTransformationConstraintKind.ForeignKey =>
            $"{string.Join(", ", Columns.Select(column => column.Name))} {(Columns.Count == 1 ? "refers" : "refer")} to " +
            $"{string.Join(", ", Target!.Columns.Select(column => column.Name))} of {Target.Describe()}",
        _ => SqlCheckRules.Describe(
            Condition!, columns.FirstOrDefault(column => column.Name == Condition!.Column)?.DataKind),
    };

    /// <summary>Whether another constraint asks the same of the rows.</summary>
    public bool SameAs(DataTransformationConstraint other) => Kind == other.Kind && (Kind switch
    {
        // Columns are unique together whatever order they are named in.
        DataTransformationConstraintKind.Unique => Columns.ToHashSet().SetEquals(other.Columns),
        DataTransformationConstraintKind.ForeignKey => Target!.Table == other.Target!.Table
            && Columns.Zip(Target.Columns).ToHashSet().SetEquals(other.Columns.Zip(other.Target.Columns)),
        _ => Condition!.SameAs(other.Condition!),
    });

    /// <summary>The foreign key as the database is given it. Only for a constraint of that kind.</summary>
    internal SqlForeignKey ToForeignKey() => new()
    {
        Name = Name,
        Columns = Columns,
        ReferencedTable = Target!.Table,
        ReferencedColumns = Target.Columns,
    };
}

/// <summary>
/// What a foreign key of a transformation's table refers to: the key of a reference, or the
/// merge key or the identity key of another transformation.
/// </summary>
/// <param name="Table">The table of the reference or of the transformation.</param>
/// <param name="Columns">The columns of its key, in the order the foreign key pairs them with its own.</param>
public sealed record DataTransformationForeignKeyTarget(SqlObjectName Table, IReadOnlyList<SqlColumnName> Columns)
{
    /// <summary>Whether a reference or a transformation is referred to.</summary>
    public DataTransformationDependencyKind Kind => Dependency.Kind;

    /// <summary>The ID of the reference or of the transformation.</summary>
    public string Id => Dependency.Id;

    /// <summary>What a foreign key to it makes the transformation depend on.</summary>
    public DataTransformationDependency Dependency =>
        DataTransformationDependency.Of(Table)
        ?? throw new InvalidOperationException(
            $"Table {Table.Schema}.{Table.Name} is not the table of a reference or of a transformation.");

    /// <summary>What is referred to, in words, such as <c>reference 'country'</c>.</summary>
    public string Describe() =>
        $"{(Kind is DataTransformationDependencyKind.Reference ? "reference" : "transformation")} '{Id}'";
}

/// <summary>The kinds of rule the rows of a transformation's table can be held to.</summary>
public enum DataTransformationConstraintKind
{
    /// <summary>No two rows hold the same values in the columns. Null counts as a value.</summary>
    Unique,

    /// <summary>Every row meets a condition, or holds null in a column the condition reads.</summary>
    Check,

    /// <summary>
    /// Every row refers to a row of a reference or of another transformation, by the key of
    /// that one, or holds null in one of the columns that refer to it.
    /// </summary>
    ForeignKey,
}
