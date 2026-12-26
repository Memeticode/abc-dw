namespace AbcDw.Semantic;

/// <summary>
/// Where the members of a node are read from: the relation its entity is mapped to, one row
/// for each thing, and the relations joined to it for the fields of what a thing leads to.
/// </summary>
public sealed class PlannedSource
{
    /// <summary>The ID of the entity.</summary>
    public required string Entity { get; init; }

    /// <summary>The relation the entity is mapped to.</summary>
    public required SqlObjectName Relation { get; init; }

    /// <summary>The alias the relation is read under.</summary>
    public required string Alias { get; init; }

    /// <summary>The key fields of the entity with their columns, which tell one row from another.</summary>
    public required IReadOnlyList<PlannedKeyColumn> Key { get; init; }

    /// <summary>The columns of the relation that anything of the node reads, shown or not, in order of their names.</summary>
    public required IReadOnlyList<SqlColumnName> Columns { get; init; }

    /// <summary>The joins, in the order they were first needed. One for each way from the entity through relation fields, however often it is used.</summary>
    public required IReadOnlyList<PlannedJoin> Joins { get; init; }
}

/// <summary>A key field of an entity with the column that holds it.</summary>
/// <param name="Field">The ID of the field.</param>
/// <param name="Column">The column.</param>
/// <param name="Kind">The kind of value: for a field that leads to a thing, the kind of that thing's key.</param>
/// <param name="DataKind">The kind of data the column holds.</param>
public sealed record PlannedKeyColumn(string Field, SqlColumnName Column, ValueKind Kind, SqlDataKind DataKind);

/// <summary>
/// The relation of an entity that a thing leads to, joined for its fields: at most one row
/// of it for each row it is joined to, and none where the thing is missing.
/// </summary>
/// <remarks>
/// A join never drops a row and never repeats one. A member with no person keeps its row,
/// with nothing for the person's fields, and the key of the joined relation is what keeps a
/// member from being counted twice.
/// </remarks>
public sealed class PlannedJoin
{
    /// <summary>The relation fields that lead here from the entity of the node, in order. Two ways to the same entity are two joins.</summary>
    public required IReadOnlyList<string> Path { get; init; }

    /// <summary>The alias the joined relation is read under.</summary>
    public required string Alias { get; init; }

    /// <summary>The alias of the relation it is joined to: the node's own, or that of the join before it on the way.</summary>
    public required string FromAlias { get; init; }

    /// <summary>The column of that relation that holds the key of the thing it leads to.</summary>
    public required SqlColumnName FromColumn { get; init; }

    /// <summary>The ID of the entity that is joined.</summary>
    public required string Entity { get; init; }

    /// <summary>The relation that entity is mapped to.</summary>
    public required SqlObjectName Relation { get; init; }

    /// <summary>The column of it that holds its key, which the join is on.</summary>
    public required SqlColumnName KeyColumn { get; init; }

    /// <summary>The columns of it that anything of the node reads, in order of their names.</summary>
    public required IReadOnlyList<SqlColumnName> Columns { get; init; }
}

/// <summary>
/// Something that has to hold for a plan to count each thing once: a relation holds one row
/// for each value of its key, and none with an empty key.
/// </summary>
/// <param name="Entity">The ID of the entity the relation is mapped to.</param>
/// <param name="Relation">The relation.</param>
/// <param name="Columns">The columns of its key.</param>
/// <param name="Proof">How it is known to hold, or how it is to be made sure of.</param>
public sealed record PlannedKeyCheck(string Entity, SqlObjectName Relation, IReadOnlyList<SqlColumnName> Columns, KeyProof Proof);

/// <summary>How a relation is known to hold one row for each key.</summary>
/// <remarks>
/// There are two ways today. More can come without the rest of a plan changing: a key that a
/// managed view hands on from its source, one that a refresh has checked, one that was
/// checked for the revision of a dataset that is still published.
/// </remarks>
public enum KeyProof
{
    /// <summary>
    /// The database holds the relation to it: a primary key or a unique constraint is over
    /// columns of the key, and every column of the key is one that cannot be empty.
    /// </summary>
    /// <remarks>
    /// A key of the database over part of the key holds the relation to one row for each
    /// value of the whole. It does not fill the other columns, so that is asked of each.
    /// </remarks>
    EnforcedByDatabase,

    /// <summary>
    /// Nothing holds the relation to it. Whatever reads the plan checks it first, against
    /// the same rows it then reads, and gives no answer when it does not hold.
    /// </summary>
    CheckedAtExecution,
}
