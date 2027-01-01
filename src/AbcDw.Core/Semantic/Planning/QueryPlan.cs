namespace AbcDw.Semantic;

/// <summary>
/// A query with everything it asks for found in the data: for each node the relation and the
/// columns it reads, the rows that count for each value, and what a row is told by.
/// </summary>
/// <remarks>
/// <para>
/// A plan says where every value comes from and which rows go into it. It holds no SQL and
/// reads no row: what compiles it reads one node at a time, with the rows above it given as
/// the values of its parameters.
/// </para>
/// <para>
/// It is made by <see cref="SemanticQuery.Bind"/> and by nothing else, from the query, the
/// layer, the context, and the catalog as they stood. It is not taken from a caller, and it
/// gives nobody leave to read: who may read what is for whoever reads it to hold to.
/// </para>
/// </remarks>
public sealed class QueryPlan
{
    /// <summary>The plan of the root node, with those of its children inside it.</summary>
    public required PlannedNode Root { get; init; }

    /// <summary>
    /// The values the expressions of the plan state, each under the name of its parameter.
    /// They are kept out of <see cref="ToText"/> and are never written into a statement.
    /// </summary>
    public required IReadOnlyList<PlannedConstantValue> Constants { get; init; }

    /// <summary>
    /// What the plan was made from: every definition and mapping it reads, each with a
    /// signature of what it said, and every relation with the columns the plan reads. A plan
    /// holds for as long as none of them has changed.
    /// </summary>
    public required IReadOnlyList<PlanDependency> Dependencies { get; init; }

    /// <summary>
    /// The plan as text, the same every time for the same plan: for reading, and for setting
    /// one plan against another. It names relations and columns, so it is for those who may
    /// know where data is kept. It holds no value of a parameter, and none that an
    /// expression states to compare or to calculate with, wherever the expression is written,
    /// in the query, in what narrows it from outside, or in a definition: each is named by
    /// its parameter. How many groups a rank puts the members in is said, since that is
    /// what the rank is.
    /// </summary>
    public string ToText() => QueryPlanText.Write(this);
}

/// <summary>A value an expression states, under the name of the parameter that holds it.</summary>
/// <param name="Parameter">The name of the parameter.</param>
/// <param name="Kind">The kind of the value.</param>
/// <param name="Text">The value, written as <see cref="ValueText"/> reads one of the kind.</param>
public sealed record PlannedConstantValue(string Parameter, ValueKind Kind, string Text);

/// <summary>Something a plan was made from.</summary>
/// <param name="Kind">What it is: <c>population</c>, <c>mapping</c>, or <c>relation</c>.</param>
/// <param name="Id">Its ID: for a population its plural ID, for a mapping that of its population, for a relation its schema and name.</param>
/// <param name="Signature">
/// For a definition or a mapping, a signature of its text: another text gives another
/// signature. For a relation, the columns the plan reads, each with the kind of data it holds.
/// </param>
public sealed record PlanDependency(string Kind, string Id, string Signature);

/// <summary>The plan of one node.</summary>
public sealed class PlannedNode
{
    /// <summary>The ID of the node.</summary>
    public required string Id { get; init; }

    /// <summary>Whether a row is one member, or the members under a combination of segment values.</summary>
    public required QueryNodeKind Kind { get; init; }

    /// <summary>Where in the query the node is.</summary>
    public required string Path { get; init; }

    /// <summary>The relation its members are read from, with what is joined to it.</summary>
    public required PlannedSource Source { get; init; }

    /// <summary>
    /// What has to hold of the relations the node reads for each entity to be counted once:
    /// one for the source, and one for each join. Each says whether the database holds the
    /// relation to it, or it is to be checked as the node is read. What is worked out from
    /// the members a row leads to says its own, as <see cref="PlannedRelated.KeyChecks"/>.
    /// </summary>
    public required IReadOnlyList<PlannedKeyCheck> KeyChecks { get; init; }

    /// <summary>Which rows of the source the node's rows are made from, before it tells them apart by its segments.</summary>
    public required PlannedMembership Members { get; init; }

    /// <summary>
    /// What tells one row of the node from another under the same row above, shown or not:
    /// the key columns for a member, the segments for an aggregate row. None for a node of
    /// one row.
    /// </summary>
    public required IReadOnlyList<PlannedIdentity> Identity { get; init; }

    /// <summary>The outputs, in the order the description gives its columns.</summary>
    public required IReadOnlyList<PlannedOutput> Outputs { get; init; }

    /// <summary>The order of the rows: what the query asks for, then every part of the identity it did not name, so that a page is the same page each time.</summary>
    public required IReadOnlyList<PlannedSort> Sorts { get; init; }

    /// <summary>
    /// The rows a row of this node is under, from the root down, each with the parts of its
    /// identity and the parameters that hold them. Reading the node takes a value for each.
    /// </summary>
    public required IReadOnlyList<PlannedAncestor> Ancestors { get; init; }

    /// <summary>What each row opens into.</summary>
    public required IReadOnlyList<PlannedChild> Children { get; init; }
}

/// <summary>One part of what tells a row of a node from another.</summary>
/// <param name="Component">The segment, or the key field, it is.</param>
/// <param name="Parameter">The name of the parameter that holds it when a node below is read within the row.</param>
/// <param name="Expression">What gives it for each member of the node's source.</param>
/// <param name="IsNullable">Whether a row can have nothing for it. Such a row is a row of its own, and is asked for with nothing.</param>
/// <param name="Output">The ID of the output that shows it, or null when it is not shown.</param>
public sealed record PlannedIdentity(string Component, string Parameter, PlannedExpression Expression, bool IsNullable, string? Output);

/// <summary>A row above a node, as reading the node takes it.</summary>
/// <param name="Node">The ID of the node whose row it is.</param>
/// <param name="Identity">The parts of that row's identity, each with its parameter and its kind. None for a node of one row, which is above all the same.</param>
public sealed record PlannedAncestor(string Node, IReadOnlyList<PlannedAncestorValue> Identity);

/// <summary>One part of the identity of a row above.</summary>
/// <param name="Component">The segment, or the key field, it is.</param>
/// <param name="Parameter">The name of the parameter that holds it.</param>
/// <param name="Kind">The kind of the value.</param>
/// <param name="IsNullable">Whether the row above can have nothing for it.</param>
public sealed record PlannedAncestorValue(string Component, string Parameter, ValueKind Kind, bool IsNullable);

/// <summary>What a row of a node opens into.</summary>
/// <param name="Scope">Where the members of the child start from.</param>
/// <param name="Through">The field that is followed from the row, when one is.</param>
/// <param name="Node">The plan of the child.</param>
public sealed record PlannedChild(QueryChildScope Scope, string? Through, PlannedNode Node);

/// <summary>One output of a node.</summary>
public sealed class PlannedOutput
{
    /// <summary>The ID of the output.</summary>
    public required string Id { get; init; }

    /// <summary>The kind of the value. For an entity, the kind of the one value that tells it apart.</summary>
    public required ValueKind Kind { get; init; }

    /// <summary>The ID of the entity, when the output is an entity.</summary>
    public string? Entity { get; init; }

    /// <summary>Whether a row can have nothing here, as the description says.</summary>
    public required bool IsNullable { get; init; }

    /// <summary>
    /// What gives it. For a field of a member or a segment, an expression about one member.
    /// For an attribute or a calculation, an expression about all the members that count: one
    /// <see cref="PlannedMeasure"/>, or a function of several, each worked out over its own
    /// rows first and only then calculated with. A division of two measures is such a
    /// function, and gives nothing where there is nothing or zero to divide by.
    /// </summary>
    public required PlannedExpression Value { get; init; }

    /// <summary>
    /// What stands for the entity the output holds, where it is shown to people: the field its
    /// entity names for that, read from the entity itself. The output is still its key. Null
    /// when the output is no entity, its entity names no such field, or the field cannot be
    /// read, which <see cref="NotShown"/> then says.
    /// </summary>
    public PlannedExpression? Shown { get; init; }

    /// <summary>The ID of the field of the output's entity that stands for one of it, when the entity names one.</summary>
    public string? ShownField { get; init; }

    /// <summary>
    /// Why what stands for the entity is not read, when its entity names a field for that and
    /// the field cannot be read: the output then shows its key, and nothing else of the node
    /// is kept from being read for it.
    /// </summary>
    public string? NotShown { get; init; }
}

/// <summary>
/// One thing that is made of many, as a plan works it out: one aggregate, of one thing each
/// row has, over the rows that count for it. It is what an attribute is, where the attribute
/// is one aggregate, and a piece of the expression of an attribute that is worked out from
/// several: what a population says of all its members is an expression like any other, whose
/// pieces that make one of many are these.
/// </summary>
/// <remarks>
/// Nothing that each member has is set beside it: what stands beside a measure in an
/// expression is another measure, a stated value, or a function of such.
/// </remarks>
public sealed class PlannedMeasure : PlannedExpression
{
    /// <summary>The ID of the attribute whose expression it is, or is a piece of. Null for the count of a subset, which no attribute says.</summary>
    public string? Attribute { get; init; }

    /// <summary>The ID of the subset it counts the members of, where the query asked a subset for how many it holds. Null for an attribute.</summary>
    public string? Subset { get; init; }

    /// <summary>The population that declares the attribute or the subset, which is where its expression is.</summary>
    public required PopulationRef DeclaredBy { get; init; }

    /// <summary>Whether it is a piece of the attribute's expression, which is worked out from more than this. Otherwise it is the attribute.</summary>
    public bool IsPart { get; init; }

    /// <summary>Which members the query asked it over.</summary>
    public required QueryMeasureScope Scope { get; init; }

    /// <summary>The function that makes one of many: <c>count</c>, <c>sum</c>, <c>average</c>, <c>minimum</c>, or <c>maximum</c>.</summary>
    public required string Aggregate { get; init; }

    /// <summary>What each row gives to it. Null for a count, which takes the row itself.</summary>
    public PlannedExpression? Argument { get; init; }

    /// <summary>The rows that count for it. They are its own: a share's two measures seldom have the same.</summary>
    public required PlannedMembership Members { get; init; }

    /// <summary>
    /// Whether it is worked out once for each row of the node, over the members of that row,
    /// or once for all the rows of a page, over members that are the same whichever row
    /// asks. An average is worked out from the values of its own members either way, never
    /// from the averages of other rows.
    /// </summary>
    public required bool IsPerRow { get; init; }
}

/// <summary>One thing the rows of a node are ordered by.</summary>
/// <param name="Output">The ID of the output, when rows are ordered by one.</param>
/// <param name="Identity">The part of the identity, when rows are ordered by one that no named output shows.</param>
/// <param name="Direction">Which way. Rows with nothing come last either way.</param>
/// <param name="IsTieBreaker">Whether the query did not ask for it: it is there so that rows that are equal by what was asked keep one order.</param>
public sealed record PlannedSort(string? Output, string? Identity, QuerySortDirection Direction, bool IsTieBreaker);
