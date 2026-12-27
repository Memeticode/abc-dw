namespace AbcDw.Reporting;

/// <summary>Rows with columns, in which a row can open into the rows of the next level.</summary>
/// <remarks>
/// A table follows one way down a query: its first level shows the root node, and each
/// level after it a child of the node of the level before. It may stop before the query
/// does. A table with one level is a flat table.
/// </remarks>
public sealed class TableElement : ReportElement
{
    /// <summary>What the table is called where it is shown: on one line, of at most <see cref="Semantic.DefinitionRules.MaxNameLength"/> characters.</summary>
    public required string Title { get; init; }

    /// <summary>The ID of the query of the report whose rows the table shows.</summary>
    public required string Query { get; init; }

    /// <summary>The levels, from the outermost in. At least one.</summary>
    public IReadOnlyList<TableLevel> Levels { get; init; } = [];
}

/// <summary>The rows of one node of a query as a table shows them: which columns, in which order.</summary>
public sealed class TableLevel
{
    /// <summary>The ID of the node whose rows these are.</summary>
    public required string Node { get; init; }

    /// <summary>The columns, in the order they are shown. At least one, and no output twice.</summary>
    public IReadOnlyList<TableColumn> Columns { get; init; } = [];
}

/// <summary>One column of a level of a table.</summary>
public sealed class TableColumn
{
    /// <summary>The ID of the output of the level's node that the column shows: one value for each row.</summary>
    public required string Output { get; init; }

    /// <summary>
    /// What the column is called where it is shown: on one line, of at most
    /// <see cref="Semantic.DefinitionRules.MaxNameLength"/> characters. It can change without anything else changing.
    /// </summary>
    public required string Label { get; init; }

    /// <summary>How the values are shown, or null for the way a value of its kind is shown by itself.</summary>
    public ReportFormat? Format { get; init; }
}
