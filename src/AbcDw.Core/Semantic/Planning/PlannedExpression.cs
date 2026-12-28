namespace AbcDw.Semantic;

/// <summary>
/// An expression of a definition or a query with every field it names found in the data: a
/// column, a stated value held as a parameter, or a function of such.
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

    /// <summary>The kind of value it gives. For a thing, the kind of the one value that tells it apart.</summary>
    public required ValueKind Kind { get; init; }

    /// <summary>The ID of the entity, when what it gives is a thing, told by its key.</summary>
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

    /// <summary>Whether a row can have nothing here: the column can be empty, or the way to it goes through a thing that may be missing.</summary>
    public required bool IsNullable { get; init; }
}

/// <summary>A value an expression states, held as a parameter and never written into a statement.</summary>
public sealed class PlannedConstant : PlannedExpression
{
    /// <summary>The name of the parameter that holds the value: one of <see cref="QueryPlan.Constants"/>.</summary>
    public required string Parameter { get; init; }
}

/// <summary>A function of the catalogue applied to other pieces: a comparison, a combination of conditions, or a part of a date.</summary>
public sealed class PlannedFunction : PlannedExpression
{
    /// <summary>The ID of the function, one of <see cref="ExpressionFunction.All"/>.</summary>
    public required string Function { get; init; }

    /// <summary>What it is applied to.</summary>
    public required IReadOnlyList<PlannedExpression> Arguments { get; init; }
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
/// them apart: everything that narrows them holds first, a population, a restriction, and a
/// filter alike, as it does for a count. Members with the same value are put in the order of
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
