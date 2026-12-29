namespace AbcDw.Semantic;

/// <summary>
/// A piece of logic a definition carries, as a small tree: which sales orders are open, what
/// a segment is drawn from, how a total is worked out.
/// </summary>
/// <remarks>
/// <para>
/// A tree is made of three kinds of piece and no more. A <see cref="FieldExpression"/> names a
/// field, a <see cref="ValueExpression"/> states a value, and a
/// <see cref="FunctionExpression"/> applies a function to other pieces. What can be said
/// grows by adding a function to <see cref="ExpressionFunction.All"/>, never by a new kind
/// of piece.
/// </para>
/// <para>
/// An expression names fields, never columns, and holds no SQL: how it is worked out in a
/// database is for each engine to write. What it gives, and whether it holds together, is
/// told against a model by <see cref="SemanticModel.ResultOf"/>.
/// </para>
/// </remarks>
public abstract class Expression
{
    private protected Expression()
    {
    }
}

/// <summary>
/// The piece that names a field of an entity, by the way to it: <c>status</c>, or
/// <c>customer</c> and then <c>country</c> for the country of the customer.
/// </summary>
public sealed class FieldExpression : Expression
{
    /// <summary>
    /// The IDs of the fields to go through, from the entity the expression is about. Every
    /// step but the last leads somewhere: a relation field to one entity of another population, whose
    /// fields come next, or a field that leads to a population, after which comes the one
    /// thing that population says of all its members.
    /// </summary>
    public required IReadOnlyList<string> Path { get; init; }
}

/// <summary>The piece that states a value, such as the text <c>open</c> or the number <c>100</c>.</summary>
public sealed class ValueExpression : Expression
{
    /// <summary>The kind of the value. Never <see cref="ValueKind.JSON"/>.</summary>
    public required ValueKind Kind { get; init; }

    /// <summary>The value, written as <see cref="ValueText"/> reads one of the kind.</summary>
    public required string Text { get; init; }
}

/// <summary>The piece that applies a function to other pieces, such as <c>sum</c> to the amount.</summary>
public sealed class FunctionExpression : Expression
{
    /// <summary>The ID of the function, one of <see cref="ExpressionFunction.All"/>.</summary>
    public required string Function { get; init; }

    /// <summary>What the function is applied to, in the order the function takes them.</summary>
    public IReadOnlyList<Expression> Arguments { get; init; } = [];
}
