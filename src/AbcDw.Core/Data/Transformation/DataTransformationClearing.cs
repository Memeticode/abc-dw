namespace AbcDw;

/// <summary>
/// What a change to a transformation does that its table cannot take with its rows in it:
/// why, how many rows it deletes, and what goes with them.
/// </summary>
/// <param name="Reasons">Why the table cannot keep its rows, in words, such as <c>column 'amount' is taken away</c>.</param>
/// <param name="Rows">How many rows the table holds, which are deleted.</param>
/// <param name="AlsoCleared">
/// The transformations whose tables are cleared too, because their rows refer to rows of this
/// one, directly or through others: each before any it refers to.
/// </param>
/// <param name="DroppedIndexes">The indexes of the table that the change leaves no room for, which go.</param>
/// <param name="DroppedConstraints">The constraints of the table that the change leaves no room for, which go.</param>
/// <remarks>
/// The table is deleted and created again by its procedures, as the change makes them: with the
/// columns, the keys, and the constraints and indexes that are left, and the views of the
/// transformation's validations. It is empty until it is next refreshed, and so are the tables
/// that were cleared with it.
/// </remarks>
public sealed record DataTransformationClearing(
    IReadOnlyList<string> Reasons,
    long Rows,
    IReadOnlyList<string> AlsoCleared,
    IReadOnlyList<DataTransformationIndex> DroppedIndexes,
    IReadOnlyList<DataTransformationConstraint> DroppedConstraints)
{
    /// <summary>What the clearing does, a sentence for each thing, as the warnings of a change.</summary>
    /// <param name="columns">The columns of the table as it is before the change, which say how a check is written.</param>
    public IReadOnlyList<string> Describe(IReadOnlyList<SqlColumn> columns) =>
    [
        $"Its table is cleared, because {Joined(Reasons)}: " +
        (Rows switch
        {
            0 => "it holds no rows.",
            1 => "the 1 row it holds is deleted.",
            _ => $"the {Rows} rows it holds are deleted.",
        }) +
        " It stays empty until it is refreshed.",
        .. AlsoCleared.Select(other =>
            $"The table of transformation '{other}' is cleared too, because its rows refer to rows that are deleted. " +
            "It stays empty until it is refreshed."),
        .. DroppedIndexes.Select(index => $"Its index ordered by {index.OrderedBy} goes, because the columns no longer allow it."),
        .. DroppedConstraints.Select(constraint =>
            $"Its constraint that {constraint.Describe(columns)} goes, because the columns no longer allow it."),
    ];

    /// <summary>Things in a sentence: <c>a</c>, <c>a and b</c>, <c>a, b and c</c>.</summary>
    internal static string Joined(IReadOnlyList<string> things) => things.Count switch
    {
        0 => "",
        1 => things[0],
        _ => $"{string.Join(", ", things.Take(things.Count - 1))} and {things[^1]}",
    };
}
