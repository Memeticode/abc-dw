namespace AbcDw.Semantic;

/// <summary>
/// A piece of logic a definition carries, as a small tree: which sales orders are open, what
/// a segment is drawn from, how a total is worked out.
/// </summary>
/// <remarks>
/// <para>
/// A tree is made of five kinds of piece and no more. A <see cref="FieldExpression"/> names a
/// field, a <see cref="ValueExpression"/> states a value, and a
/// <see cref="FunctionExpression"/> applies a function to other pieces. A
/// <see cref="MembersExpression"/> stands for the members a population says something of, and
/// an <see cref="OperationExpression"/> does something with many entities: takes some of them,
/// counts them, or makes one value of what each has. What can be said of values grows by
/// adding a function to <see cref="ExpressionFunction.All"/>, and what can be done with many
/// entities by adding an operation to <see cref="ExpressionOperation.All"/>, never by a new
/// kind of piece.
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

    /// <summary>
    /// Where the piece stands in the line of text it was read from. Null for a piece that was
    /// not read from text. It is no part of what the expression says: it is not written with
    /// a definition, and two pieces that differ only by it say the same.
    /// </summary>
    public ExpressionSpan? At { get; internal init; }
}

/// <summary>A run of characters in the line of text an expression is written as.</summary>
/// <param name="Start">The place of its first character, counted from nothing: 0 for the first character of the line.</param>
/// <param name="Length">How many characters it takes.</param>
public readonly record struct ExpressionSpan(int Start, int Length);

/// <summary>
/// The piece that names a field by the way to it: <c>status</c>, <c>customer</c> and then
/// <c>country</c> for the country of the customer, or <c>orders</c> and then
/// <c>total-amount</c> for what the orders of a customer come to.
/// </summary>
public sealed class FieldExpression : Expression
{
    /// <summary>
    /// What gives the many entities the way starts from, when it does not start from what the
    /// expression is about: the members at hand, or what an operation leaves of some, as in
    /// <c>members().open-orders</c> and <c>orders.where(is-open).total-amount</c>. Every step
    /// is then something the population of those entities says of all its members. Null when
    /// the way starts from what the expression is about. Never another field: a way that goes
    /// on from a field is one field, with every step in its <see cref="Path"/>.
    /// </summary>
    public Expression? Receiver { get; init; }

    /// <summary>
    /// The IDs of the fields to go through. From an entity, every step but the last leads
    /// somewhere: a relation field to one entity of another population, whose fields come
    /// next, or a field that leads to many entities of a population. After such a field, and
    /// after a <see cref="Receiver"/>, comes what that population says of all its members:
    /// any number of its subsets, each of which takes some of the entities, and then at most
    /// one attribute, which is one value and where the way ends.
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

/// <summary>The piece that applies a function to other pieces, such as <c>divide</c> to a total and a count.</summary>
public sealed class FunctionExpression : Expression
{
    /// <summary>The ID of the function, one of <see cref="ExpressionFunction.All"/>.</summary>
    public required string Function { get; init; }

    /// <summary>What the function is applied to, in the order the function takes them.</summary>
    public IReadOnlyList<Expression> Arguments { get; init; } = [];
}

/// <summary>
/// The piece that stands for the members a population says something of, written
/// <c>members()</c>: all of its entities where all are asked, those of a row where a row is,
/// and those an entity leads to where the field is read off them.
/// </summary>
/// <remarks>
/// It stands only in what a population says of all its members: the expression of an
/// attribute or of a subset. It is never implied: whatever is done with the members at hand
/// names them, as in <c>members().count()</c>.
/// </remarks>
public sealed class MembersExpression : Expression
{
}

/// <summary>
/// The piece that does something with many entities, written after what gives them:
/// <c>members().where(is-open)</c>, <c>orders.count()</c>, <c>orders.where(is-open).sum(amount)</c>.
/// </summary>
public sealed class OperationExpression : Expression
{
    /// <summary>The ID of the operation, one of <see cref="ExpressionOperation.All"/>.</summary>
    public required string Operation { get; init; }

    /// <summary>What gives the entities it is done with: the members at hand, a field that leads to many, or what another operation leaves of some.</summary>
    public required Expression Receiver { get; init; }

    /// <summary>
    /// What the operation takes between its brackets, each about one of the entities: the
    /// condition that says which are taken, or what each has that is made one of. A name
    /// there is a field of that one entity.
    /// </summary>
    public IReadOnlyList<Expression> Arguments { get; init; } = [];
}
