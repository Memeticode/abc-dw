namespace AbcDw;

/// <summary>
/// A constraint of a transformation's table: a rule its rows keep. Either no two rows hold the
/// same values in some columns, or every row meets a condition.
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
/// condition reads.
/// </param>
/// <param name="Condition">What a check asks of every row. Null for a unique constraint.</param>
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
/// A constraint is no part of what produces the rows, so adding one or dropping one makes no
/// revision of the definition. It is an entry in the record of the transformation's changes
/// all the same, as a <see cref="DataTransformationChange"/> of its own kind.
/// </para>
/// </remarks>
public sealed record DataTransformationConstraint(
    string Name,
    DataTransformationConstraintKind Kind,
    IReadOnlyList<SqlColumnName> Columns,
    SqlCheckCondition? Condition)
{
    /// <summary>What a new constraint is called: a name no other constraint has, here or in another schema.</summary>
    public static string NewName(DataTransformationConstraintKind kind) =>
        $"{(kind is DataTransformationConstraintKind.Unique ? "uq" : "ck")}_{Guid.NewGuid():N}";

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
        _ => SqlCheckRules.Describe(
            Condition!, columns.FirstOrDefault(column => column.Name == Condition!.Column)?.DataKind),
    };

    /// <summary>Whether another constraint asks the same of the rows.</summary>
    public bool SameAs(DataTransformationConstraint other) => Kind == other.Kind && (Kind switch
    {
        // Columns are unique together whatever order they are named in.
        DataTransformationConstraintKind.Unique => Columns.ToHashSet().SetEquals(other.Columns),
        _ => Condition!.SameAs(other.Condition!),
    });
}

/// <summary>The kinds of rule the rows of a transformation's table can be held to.</summary>
public enum DataTransformationConstraintKind
{
    /// <summary>No two rows hold the same values in the columns. Null counts as a value.</summary>
    Unique,

    /// <summary>Every row meets a condition, or holds null in a column the condition reads.</summary>
    Check,
}
