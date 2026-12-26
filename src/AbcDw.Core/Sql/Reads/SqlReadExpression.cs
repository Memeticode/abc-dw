namespace AbcDw;

/// <summary>
/// A piece of a <see cref="ReadQuery"/> that gives a value for each row: a column, a value
/// sent with the query, a comparison, or a combination of conditions.
/// </summary>
/// <remarks>The set is closed, and holds what the reads that exist need and nothing more.</remarks>
public abstract record SqlReadExpression
{
    private protected SqlReadExpression()
    {
    }

    /// <summary>The kind of value it gives.</summary>
    public abstract SqlDataKind Kind { get; }
}

/// <summary>A column of a relation the read names.</summary>
/// <param name="Alias">The alias of the relation.</param>
/// <param name="Column">The column.</param>
/// <param name="DataKind">The kind of data it holds.</param>
/// <param name="IsFixedWidth">
/// Whether it is text of a fixed width, which the database fills with spaces at the end.
/// Those are no part of the value: the column is read, compared, and ordered without them.
/// </param>
public sealed record SqlReadColumn(string Alias, SqlColumnName Column, SqlDataKind DataKind, bool IsFixedWidth = false)
    : SqlReadExpression
{
    public override SqlDataKind Kind => DataKind;
}

/// <summary>A value sent with the query.</summary>
/// <param name="Name">The name of one of <see cref="ReadQuery.Values"/>.</param>
/// <param name="DataKind">The kind of the value.</param>
public sealed record SqlReadParameter(string Name, SqlDataKind DataKind) : SqlReadExpression
{
    public override SqlDataKind Kind => DataKind;
}

/// <summary>
/// Two values set against each other. It holds or it does not: where either is nothing it
/// does not hold, except for <see cref="SqlReadComparisonOperator.Same"/>.
/// </summary>
/// <param name="Operator">How they are compared.</param>
/// <param name="Left">The first value.</param>
/// <param name="Right">The second value.</param>
public sealed record SqlReadComparison(SqlReadComparisonOperator Operator, SqlReadExpression Left, SqlReadExpression Right)
    : SqlReadExpression
{
    public override SqlDataKind Kind => SqlDataKind.Boolean;
}

/// <summary>How two values are compared. Text is compared character for character, and is larger where it goes on.</summary>
public enum SqlReadComparisonOperator
{
    Equal,
    NotEqual,
    LessThan,
    LessThanOrEqual,
    GreaterThan,
    GreaterThanOrEqual,

    /// <summary>Equal, or both nothing. It always holds or does not, whatever is missing.</summary>
    Same,
}

/// <summary>Conditions combined.</summary>
/// <param name="Operator">How they are combined.</param>
/// <param name="Operands">The conditions: one for <see cref="SqlReadLogicOperator.Not"/>, one or more for the others.</param>
public sealed record SqlReadLogic(SqlReadLogicOperator Operator, IReadOnlyList<SqlReadExpression> Operands) : SqlReadExpression
{
    public override SqlDataKind Kind => SqlDataKind.Boolean;
}

/// <summary>How conditions are combined.</summary>
public enum SqlReadLogicOperator
{
    /// <summary>All of them hold.</summary>
    And,

    /// <summary>At least one of them holds.</summary>
    Or,

    /// <summary>The one does not hold. Where it cannot be told whether it holds, neither can this.</summary>
    Not,
}
