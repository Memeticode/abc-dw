namespace AbcDw;

/// <summary>What a check asks of a column.</summary>
public enum SqlCheckKind
{
    /// <summary>The column compares to a value as <see cref="SqlCheckCondition.Comparison"/> says.</summary>
    Compare,

    /// <summary>The column holds a value from the first of two values to the second, both included.</summary>
    Between,

    /// <summary>The column holds one of the values.</summary>
    OneOf,

    /// <summary>The column holds text with a character in it other than a space.</summary>
    NotBlank,

    /// <summary>The column holds text of at least <see cref="SqlCheckCondition.Length"/> characters.</summary>
    MinLength,

    /// <summary>
    /// The column holds text that matches a pattern, in which <c>%</c> stands for any text and
    /// <c>_</c> for any one character.
    /// </summary>
    Like,

    /// <summary>The column compares to another column of the same row as <see cref="SqlCheckCondition.Comparison"/> says.</summary>
    CompareColumns,
}

/// <summary>How one value compares to another in a check.</summary>
public enum SqlComparison
{
    Equal,
    NotEqual,
    LessThan,
    LessThanOrEqual,
    GreaterThan,
    GreaterThanOrEqual,
}

/// <summary>
/// A condition on the rows of a table that a check holds them to, said in a way every engine
/// can write in its own SQL and that can be told in words.
/// </summary>
/// <remarks>
/// <para>
/// What each kind needs, beside <see cref="Column"/>, is listed on <see cref="SqlCheckKind"/>
/// and checked by <see cref="SqlCheckRules.Check"/>: a comparison for <see cref="SqlCheckKind.Compare"/>
/// and <see cref="SqlCheckKind.CompareColumns"/>, values for <see cref="SqlCheckKind.Compare"/>
/// (one), <see cref="SqlCheckKind.Between"/> (two), <see cref="SqlCheckKind.OneOf"/> (one or
/// more), and <see cref="SqlCheckKind.Like"/> (the pattern), a length for
/// <see cref="SqlCheckKind.MinLength"/>, and another column for <see cref="SqlCheckKind.CompareColumns"/>.
/// </para>
/// <para>
/// A value is written as <see cref="SqlValueText"/> reads one for the column. Text is
/// compared character for character on every engine: capitals and spaces at the end count.
/// </para>
/// </remarks>
public sealed record SqlCheckCondition
{
    /// <summary>What the check asks of the column.</summary>
    public required SqlCheckKind Kind { get; init; }

    /// <summary>The column the check is about.</summary>
    public required SqlColumnName Column { get; init; }

    /// <summary>How the column compares to the value or to the other column.</summary>
    public SqlComparison? Comparison { get; init; }

    /// <summary>The values, as text, or the pattern.</summary>
    public IReadOnlyList<string> Values { get; init; } = [];

    /// <summary>The fewest characters the text in the column has.</summary>
    public int? Length { get; init; }

    /// <summary>The column that <see cref="Column"/> is compared to.</summary>
    public SqlColumnName? OtherColumn { get; init; }

    /// <summary>The columns the condition reads.</summary>
    public IReadOnlyList<SqlColumnName> Columns => OtherColumn is { } other ? [Column, other] : [Column];

    /// <summary>Whether two conditions ask the same, value for value.</summary>
    public bool SameAs(SqlCheckCondition other) =>
        Kind == other.Kind
        && Column == other.Column
        && Comparison == other.Comparison
        && Values.SequenceEqual(other.Values, StringComparer.Ordinal)
        && Length == other.Length
        && OtherColumn == other.OtherColumn;
}
