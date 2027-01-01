namespace AbcDw.Semantic;

/// <summary>
/// Which rows of a node's source count for something: where they start, every condition they
/// meet, and the rows above that they are within. A row counts when all of it holds.
/// </summary>
/// <remarks>
/// It is the <see cref="QueryMembers"/> of the description with each ID put back to what it
/// names: what the expression of the field the members are led to by takes of them, the
/// condition of a restriction or a filter of the context, what a path filter of the context
/// asks of them, the filter of a node, and the values of the rows above as parameters.
/// Nothing of the description is left out, whatever a measure is over: a total has no rows
/// above it, and every condition.
/// </remarks>
public sealed class PlannedMembership
{
    /// <summary>The row of another entity the members start from, when they are what that row leads to. Null when they start from every row of the source.</summary>
    public PlannedStart? Start { get; init; }

    /// <summary>The conditions, each with where it comes from: those the field the members are led to by takes them by, then the restrictions and filters of the context, then what its path filters ask, then the filters of nodes, then that of a measure, and last those the expression that is worked out takes some of the members by.</summary>
    public required IReadOnlyList<PlannedPredicate> Predicates { get; init; }

    /// <summary>The rows above that the members are within, the outermost first, each with the values that are asked for as parameters.</summary>
    public required IReadOnlyList<PlannedRowConstraint> Rows { get; init; }
}

/// <summary>Where a condition comes from. They are kept apart: nothing a query says takes the place of what the application requires.</summary>
public enum PredicateOrigin
{
    /// <summary>A restriction of the context, which the application requires and a query cannot lift.</summary>
    Restriction,

    /// <summary>A filter of the context, which the person asking has set.</summary>
    Filter,

    /// <summary>
    /// The condition of a path filter of the context whose path ends at the members: what
    /// the person asking has chosen of them, by the fields the filter names.
    /// </summary>
    PathFilter,

    /// <summary>
    /// That a member leads to at least one member of a collection a path filter of the
    /// context narrows, after everything that narrows the collection: an order has a line
    /// left, and a customer, where a path filter asks for a match, an order.
    /// </summary>
    PathMatch,

    /// <summary>The filter of a node of the query.</summary>
    NodeFilter,

    /// <summary>The filter of a measure, which says which of the members it is over it counts.</summary>
    Measure,

    /// <summary>
    /// A condition an expression takes some of the members by: that of a <c>where</c>, also
    /// where a subset of the population or a field that leads to many is what states it. It
    /// is of the definitions, and holds for the one thing that is worked out from those
    /// members: what stands beside it in the same expression is over members of its own.
    /// </summary>
    Taken,
}

/// <summary>One condition the members meet.</summary>
/// <param name="Origin">Where it comes from.</param>
/// <param name="Reference">
/// What tells it from another condition of the same origin: the ID of the restriction, the
/// filter, or the path filter of the context or of the node, for a match the ID of the field
/// that leads to the collection, and for the filter of a measure and for a condition an
/// expression takes members by, the condition as it is written. Written so, it holds the
/// values the condition states. It is for telling conditions apart, and is not shown: what a
/// plan says of itself as text names <paramref name="Condition"/>, which holds a parameter
/// in place of each value.
/// </param>
/// <param name="Condition">The condition, with its fields found in the data and each value it states as a parameter.</param>
public sealed record PlannedPredicate(PredicateOrigin Origin, string Reference, PlannedExpression Condition)
{
    /// <summary>
    /// For a condition an expression takes members by: the definition whose expression states
    /// it, in the words a message names it by, where that is another definition than the one
    /// that is being worked out. A subset of the population, as <c>field 'open-orders' of
    /// population 'orders'</c>, or a field that leads to many by an expression, as
    /// <c>field 'large-orders' of entity 'customer'</c>. Null where the expression that is
    /// worked out states the condition itself, and for every other origin.
    /// </summary>
    public string? DeclaredBy { get; init; }
}

/// <summary>A row above that members are within: for each part of its identity, the members have the value the parameter holds.</summary>
/// <param name="Node">The ID of the node whose row it is.</param>
/// <param name="Values">Each part of that row's identity, as it is read from this node's source, with its parameter.</param>
public sealed record PlannedRowConstraint(string Node, IReadOnlyList<PlannedRowValue> Values);

/// <summary>One part of the identity of a row above, as a node below reads it.</summary>
/// <param name="Component">The segment, or the key field, it is.</param>
/// <param name="Expression">What gives it for each member of this node's source.</param>
/// <param name="Parameter">The parameter that holds the value of the row above. Where it holds nothing, the members are those that have nothing there.</param>
public sealed record PlannedRowValue(string Component, PlannedExpression Expression, string Parameter);

/// <summary>
/// The row of another entity that the members of a branch start from: they are what it leads
/// to through one field.
/// </summary>
public sealed class PlannedStart
{
    /// <summary>The ID of the node whose row it is.</summary>
    public required string Node { get; init; }

    /// <summary>The ID of the field of that row's entity that is followed.</summary>
    public required string Through { get; init; }

    /// <summary>Whether the field leads to many: the members are then those that lead back to the row. Otherwise they are the one entity the row leads to.</summary>
    public required bool IsToMany { get; init; }

    /// <summary>
    /// What is set against the row above for each member. For a field that leads to many, the
    /// column that holds the key of the row above. For one that leads to one, the member's own key.
    /// </summary>
    public required PlannedExpression Column { get; init; }

    /// <summary>The parameters that hold the key of the row above, one for each of its key fields.</summary>
    public required IReadOnlyList<string> Parameters { get; init; }

    /// <summary>For a field that leads to one: the relation of the row above, where what it leads to is looked up by its key.</summary>
    public SqlObjectName? ParentRelation { get; init; }

    /// <summary>For a field that leads to one: the key columns of the row above, in the order of the parameters.</summary>
    public IReadOnlyList<SqlColumnName> ParentKeyColumns { get; init; } = [];

    /// <summary>For a field that leads to one: the column of the row above that holds the key of what it leads to.</summary>
    public SqlColumnName? ParentColumn { get; init; }
}
