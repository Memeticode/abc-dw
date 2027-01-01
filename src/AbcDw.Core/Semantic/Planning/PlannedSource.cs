namespace AbcDw.Semantic;

/// <summary>
/// Where the members of a node are read from: the relation its population is mapped to, one row
/// for each entity, the relations joined to it for the fields of what an entity leads to, and
/// what is worked out for an entity from the many entities it leads to.
/// </summary>
public sealed class PlannedSource
{
    /// <summary>The ID of the entity.</summary>
    public required string Entity { get; init; }

    /// <summary>The relation the population is mapped to.</summary>
    public required SqlObjectName Relation { get; init; }

    /// <summary>The alias the relation is read under.</summary>
    public required string Alias { get; init; }

    /// <summary>The key fields of the entity with their columns, which tell one row from another.</summary>
    public required IReadOnlyList<PlannedKeyColumn> Key { get; init; }

    /// <summary>The columns of the relation that anything of the node reads, shown or not, in order of their names.</summary>
    public required IReadOnlyList<SqlColumnName> Columns { get; init; }

    /// <summary>The joins, in the order they were first needed. One for each way from the entity through relation fields, however often it is used.</summary>
    public required IReadOnlyList<PlannedJoin> Joins { get; init; }

    /// <summary>
    /// What is worked out for each row from the members it leads to through a field that
    /// leads to many entities, in the order they were first needed. One for each such field,
    /// however many entities of it are asked and however often.
    /// </summary>
    public IReadOnlyList<PlannedRelated> Related { get; init; } = [];
}

/// <summary>
/// The members a row leads to through a field of its entity that leads to many entities, read
/// beside the row for what is said of them together: the orders of a customer, for their
/// count and what they come to.
/// </summary>
/// <remarks>
/// <para>
/// It gives each row of the node at most one row of its own, whatever number of members the
/// row leads to, so it never repeats a row of the node and never drops one: a customer with
/// no order keeps its row, with a count of zero and nothing for a sum.
/// </para>
/// <para>
/// The members are the entities that lead back to the row, every one of them, or what the
/// path filters of the context that go through the field leave of them
/// (<see cref="Conditions"/>). That is all of what settles them. A condition on the rows of
/// the node says which rows there are, and takes no member away from any row. Two fields
/// that lead back by a relation field to entities of the same population are two of these,
/// each over its own members, also where both are read from the same relation. So are the
/// members of one field as two sets of path filters leave them.
/// </para>
/// <para>
/// What an expression takes of those members, by a <c>where</c>, by a subset of their
/// population, or as a field that an expression works out from this one, is no other input:
/// it is the same members, of which each thing that is worked out counts those that meet its
/// own conditions (<see cref="PlannedRelatedMeasure.Conditions"/>).
/// </para>
/// <para>
/// Its relation is read under names of its own, which are no names of the node's source, so
/// that what is set against the row is told from the row whatever the columns are called.
/// </para>
/// <para>
/// The members are a source like the one they are read beside: a relation with one row for
/// each member, what is joined to it, and what is worked out for each member from the
/// members that member leads to in turn. So what is made one of for a row is whatever is
/// worked out for a member, a column or not, and each level is taken together at its own
/// grain before the next: the lines of an order for each order, and only then the orders of
/// a customer for each customer. A count of orders is of orders however many lines they
/// have, and an average is over orders and never over lines.
/// </para>
/// </remarks>
public sealed class PlannedRelated
{
    /// <summary>The name it is known by in the node: what a <see cref="PlannedRelatedValue"/> names it by, and the alias its relation is read under.</summary>
    public required string Alias { get; init; }

    /// <summary>
    /// The field that leads to the members, as the way to it from the entity of the source: its
    /// ID where it is a field of that entity, such as <c>orders</c>, and after the relation
    /// fields that lead to the entity that has it where the members are those of an entity a
    /// row leads to, such as <c>customer.orders</c>.
    /// </summary>
    public required string Through { get; init; }

    /// <summary>The ID of the relation field of the members' entity that leads back to the row.</summary>
    public required string Relation { get; init; }

    /// <summary>
    /// Where the members are read from: the relation their population is mapped to under
    /// <see cref="Alias"/>, what is joined to it, and what is worked out for each member from
    /// the members it leads to, which <see cref="PlannedSource.Related"/> of it holds.
    /// </summary>
    public required PlannedSource Source { get; init; }

    /// <summary>
    /// What has to hold of the relations it reads for each member to be counted once: one for
    /// the relation of the members, and one for each join.
    /// </summary>
    public required IReadOnlyList<PlannedKeyCheck> KeyChecks { get; init; }

    /// <summary>
    /// What tells the entity the members belong to: the key column of the source's own relation,
    /// under its alias, or the key column of the relation an entity a row leads to is joined
    /// by, under the alias of that join. A row that leads to no such entity is set against nothing.
    /// </summary>
    public required PlannedColumn Owner { get; init; }

    /// <summary>What a member names its row by: the column of the members' relation that holds the key of the row. A member that has nothing there belongs to no row.</summary>
    public required PlannedColumn Back { get; init; }

    /// <summary>What is worked out from the members, each once however often it is asked.</summary>
    public required IReadOnlyList<PlannedRelatedMeasure> Measures { get; init; }

    /// <summary>
    /// The path filters of the context that narrow the members, in the order the context has
    /// them, each with the fields it is followed by. None where the members are every entity
    /// that leads back. The same field is read once for each set of filters that reaches
    /// it: the orders of a customer as they are, and beside them the orders that a filter
    /// on its open orders leaves.
    /// </summary>
    public IReadOnlyList<PlannedPathFilter> NarrowedAlong { get; init; } = [];

    /// <summary>
    /// What those path filters leave of the members, as conditions every member meets before
    /// anything is made of them: the condition of each filter whose path ends at the members
    /// (<see cref="PredicateOrigin.PathFilter"/>), and that a member still leads to one of
    /// each collection a path goes on through (<see cref="PredicateOrigin.PathMatch"/>).
    /// They are of the members, and so of everything that is worked out from them: what an
    /// expression takes some of them by is asked of those that are left.
    /// </summary>
    public IReadOnlyList<PlannedPredicate> Conditions { get; init; } = [];
}

/// <summary>A path filter of the context, as a plan names it where it narrows something.</summary>
/// <param name="Id">The ID of the filter.</param>
/// <param name="Through">The IDs of the fields it is followed by, in order, as the context names them.</param>
public sealed record PlannedPathFilter(string Id, IReadOnlyList<string> Through);

/// <summary>
/// One thing the members a row leads to come to, as a plan works it out: one aggregate, of one
/// value that is worked out for each member. It is what an attribute of the members'
/// population is, where the attribute is one aggregate, and a piece of the expression of an
/// attribute that is worked out from several.
/// </summary>
/// <remarks>
/// What each member gives is an expression about one member, bound in the members' own
/// source. It is not held to be a column: it can be a field, a field of what the member
/// leads to, a part of a date, a calculation, or what a population says of the members
/// that member leads to, which is one value for the member like any other.
/// </remarks>
public sealed class PlannedRelatedMeasure
{
    /// <summary>
    /// The ID of the attribute whose expression it is, or is a piece of: the first that asked
    /// for it. Null where an expression does it with the members itself, as
    /// <c>orders.count()</c> does, and no attribute of their population says it.
    /// </summary>
    public string? Attribute { get; init; }

    /// <summary>The population that declares the attribute, which is where its expression is: the population of the members.</summary>
    public required PopulationRef DeclaredBy { get; init; }

    /// <summary>
    /// The aggregate as it is written, such as <c>sum(amount)</c>, with the conditions the
    /// members meet to count for it, such as <c>sum(amount) where is-open</c>. It is what
    /// tells one thing the members come to from another: the same aggregate over the same
    /// members is worked out once, whichever attributes and fields are worked out from it.
    /// Written so, it holds the values its conditions state, so it is for telling one thing
    /// from another and is not shown: what a plan says of itself as text is made of
    /// <see cref="Argument"/> and <see cref="Conditions"/>, as they are found in the data.
    /// </summary>
    public required string Said { get; init; }

    /// <summary>Whether it is a piece of the attribute's expression, which is worked out from more than this. Otherwise it is the attribute.</summary>
    public bool IsPart { get; init; }

    /// <summary>The function that makes one of many: <c>count</c>, <c>sum</c>, <c>average</c>, <c>minimum</c>, or <c>maximum</c>.</summary>
    public required string Aggregate { get; init; }

    /// <summary>What each member gives to it, as it is worked out in the members' source. Null for a count, which takes the member itself.</summary>
    public PlannedExpression? Argument { get; init; }

    /// <summary>
    /// The conditions a member meets to count for it, beyond those every member of the input
    /// meets: what an expression took some of the members by before it made one of them, as
    /// in <c>orders.where(is-open).count()</c> and <c>orders.open-orders.total-amount</c>.
    /// None where it is over all of them. Each is bound in the members' own source. They are
    /// its own: another thing worked out from the same members counts by its own, so that
    /// all of them are read from the members once.
    /// </summary>
    public IReadOnlyList<PlannedPredicate> Conditions { get; init; } = [];

    /// <summary>The kind of value it gives.</summary>
    public required ValueKind Kind { get; init; }

    /// <summary>
    /// Whether a row can have nothing for it. A count is zero for a row that leads to no
    /// member. Anything else is nothing for such a row, and for a row whose members have
    /// nothing to give.
    /// </summary>
    public required bool IsNullable { get; init; }
}

/// <summary>A key field of an entity with the column that holds it.</summary>
/// <param name="Field">The ID of the field.</param>
/// <param name="Column">The column.</param>
/// <param name="Kind">The kind of value: for a field that leads to an entity, the kind of that entity's key.</param>
/// <param name="DataKind">The kind of data the column holds.</param>
public sealed record PlannedKeyColumn(string Field, SqlColumnName Column, ValueKind Kind, SqlDataKind DataKind);

/// <summary>
/// The relation of an entity that an entity leads to, joined for its fields: at most one row
/// of it for each row it is joined to, and none where the entity is missing.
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

    /// <summary>The column of that relation that holds the key of the entity it leads to.</summary>
    public required SqlColumnName FromColumn { get; init; }

    /// <summary>The ID of the entity that is joined.</summary>
    public required string Entity { get; init; }

    /// <summary>The relation that population is mapped to.</summary>
    public required SqlObjectName Relation { get; init; }

    /// <summary>The column of it that holds its key, which the join is on.</summary>
    public required SqlColumnName KeyColumn { get; init; }

    /// <summary>The columns of it that anything of the node reads, in order of their names.</summary>
    public required IReadOnlyList<SqlColumnName> Columns { get; init; }
}

/// <summary>
/// Something that has to hold for a plan to count each entity once: a relation holds one row
/// for each value of its key, and none with an empty key.
/// </summary>
/// <param name="Population">The plural ID of the population that is mapped to the relation.</param>
/// <param name="Relation">The relation.</param>
/// <param name="Columns">The columns of its key.</param>
/// <param name="Proof">How it is known to hold, or how it is to be made sure of.</param>
public sealed record PlannedKeyCheck(string Population, SqlObjectName Relation, IReadOnlyList<SqlColumnName> Columns, KeyProof Proof);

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
