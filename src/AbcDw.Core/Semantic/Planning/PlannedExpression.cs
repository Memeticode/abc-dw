namespace AbcDw.Semantic;

/// <summary>
/// An expression of a definition or a query with every field it names found in the data: a
/// column, a stated value held as a parameter, what a population says of the members a row
/// leads to, or a function of such.
/// </summary>
/// <remarks>
/// It is the expression that was written, piece for piece, with nothing added and no SQL in
/// it. How it is said in a database is for what compiles a plan to write.
/// </remarks>
public abstract class PlannedExpression
{
    private protected PlannedExpression()
    {
    }

    /// <summary>The kind of value it gives. For an entity, the kind of the one value that tells it apart.</summary>
    public required ValueKind Kind { get; init; }

    /// <summary>The ID of the entity, when what it gives is an entity, told by its key.</summary>
    public string? Entity { get; init; }
}

/// <summary>A column of the relation a node reads, or of one it is joined to.</summary>
public sealed class PlannedColumn : PlannedExpression
{
    /// <summary>The alias of the relation the column is of: the node's own, or that of a join.</summary>
    public required string Alias { get; init; }

    /// <summary>The column.</summary>
    public required SqlColumnName Column { get; init; }

    /// <summary>The kind of data the column holds.</summary>
    public required SqlDataKind DataKind { get; init; }

    /// <summary>The field it is, as the way to it from the entity of the node, such as <c>person.country</c>.</summary>
    public required string Path { get; init; }

    /// <summary>Whether a row can have nothing here: the column can be empty, or the way to it goes through an entity that may be missing.</summary>
    public required bool IsNullable { get; init; }
}

/// <summary>A value an expression states, held as a parameter and never written into a statement.</summary>
public sealed class PlannedConstant : PlannedExpression
{
    /// <summary>The name of the parameter that holds the value: one of <see cref="QueryPlan.Constants"/>.</summary>
    public required string Parameter { get; init; }
}

/// <summary>
/// A function of the catalogue applied to other pieces: a calculation, a comparison, a
/// combination of conditions, or a part of a date. Its <see cref="PlannedExpression.Kind"/>
/// is what the function says it gives for the kinds it was applied to.
/// </summary>
public sealed class PlannedFunction : PlannedExpression
{
    /// <summary>The ID of the function, one of <see cref="ExpressionFunction.All"/>.</summary>
    public required string Function { get; init; }

    /// <summary>What it is applied to.</summary>
    public required IReadOnlyList<PlannedExpression> Arguments { get; init; }
}

/// <summary>
/// What a population says of the members one row leads to: one value for the row, such as the
/// number of a customer's orders or what they come to. It is one of the things a
/// <see cref="PlannedRelated"/> of the node's source works out.
/// </summary>
/// <remarks>
/// <para>
/// It is a value of the row like any other the row has, so it can be shown, compared in a
/// condition, ordered by, and ranked by. The members it is worked out over are the entities the
/// field leads to, which lead back to the row and are among those the expression of the field
/// takes, where one works the field out, and no others: nothing that narrows the rows of the
/// node narrows them.
/// </para>
/// <para>
/// A field of the row's entity that an expression works out as the way to it is the same
/// value. Both name the same <see cref="Measure"/> of the same <see cref="PlannedRelated"/>,
/// so the two cannot come apart.
/// </para>
/// </remarks>
public sealed class PlannedRelatedValue : PlannedExpression
{
    /// <summary>The alias of the <see cref="PlannedRelated"/> that works it out: one of <see cref="PlannedSource.Related"/> of the node.</summary>
    public required string Input { get; init; }

    /// <summary>What is worked out: one of <see cref="PlannedRelated.Measures"/> of that input.</summary>
    public required PlannedRelatedMeasure Measure { get; init; }

    /// <summary>The way to it from the entity of the node, such as <c>orders.total-amount</c>.</summary>
    public required string Path { get; init; }

    /// <summary>
    /// Whether the members are those of an entity the row leads to, and not of the row itself,
    /// as the orders of the customer of an order are. A row that leads to no such entity has
    /// nothing here, also where a count is asked: what the count would be of is not there.
    /// </summary>
    public bool IsOfAnEntityLedTo { get; init; }

    /// <summary>
    /// Whether a row can have nothing here. It cannot where a count is asked of the members
    /// the row itself leads to: a row that leads to no member has zero.
    /// </summary>
    public bool IsNullable => Measure.IsNullable || IsOfAnEntityLedTo;
}

/// <summary>
/// The rank of each member among the members of a node, by a value each has: which of so
/// many groups of equal size it falls in when they are put in the order of the value, the
/// smallest first. A member that has nothing for the value has no rank, and is not counted
/// among those that are ranked.
/// </summary>
/// <remarks>
/// <para>
/// The members that are ranked are those a node's rows are made from, before the node tells
/// them apart: everything that narrows them holds first, a restriction and a filter alike,
/// as it does for a count. Members with the same value are put in the order of
/// their key, so that a rank is the same each time it is asked.
/// </para>
/// <para>
/// A rank belongs to the node that asks for its segment. Where a node below is read within a
/// row that a rank tells apart, the rank is still the one the node above gave, among that
/// node's members, which is why a rank carries them.
/// </para>
/// </remarks>
public sealed class PlannedRank : PlannedExpression
{
    /// <summary>The function, as it was written: <c>ntile</c>, <c>decile</c>, or <c>quartile</c>.</summary>
    public required string Function { get; init; }

    /// <summary>What the members are put in the order of.</summary>
    public required PlannedExpression Value { get; init; }

    /// <summary>How many groups they are put in.</summary>
    public required int Groups { get; init; }

    /// <summary>The ID of the node whose members are ranked.</summary>
    public required string Node { get; init; }

    /// <summary>The members that are ranked: those of that node, as the node that reads the rank reads them.</summary>
    public required PlannedMembership Among { get; init; }
}
