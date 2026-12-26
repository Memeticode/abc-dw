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

/// <summary>A function of the catalogue applied to other pieces: a comparison, or a combination of conditions.</summary>
public sealed class PlannedFunction : PlannedExpression
{
    /// <summary>The ID of the function, one of <see cref="ExpressionFunction.All"/>.</summary>
    public required string Function { get; init; }

    /// <summary>What it is applied to.</summary>
    public required IReadOnlyList<PlannedExpression> Arguments { get; init; }
}
