namespace AbcDw.Reporting;

/// <summary>One number with a title, such as the count of all calls.</summary>
/// <remarks>
/// The number is an output of the root node of a query, and that node gives exactly one
/// row: an aggregate node with no segments.
/// </remarks>
public sealed class MetricElement : ReportElement
{
    /// <summary>What the number is called where it is shown: on one line, of at most <see cref="Semantic.DefinitionRules.MaxNameLength"/> characters.</summary>
    public required string Title { get; init; }

    /// <summary>The ID of the query of the report that gives the number.</summary>
    public required string Query { get; init; }

    /// <summary>The ID of the node of that query whose one row holds the number: its root.</summary>
    public required string Node { get; init; }

    /// <summary>The ID of the output of that node that is the number: an integer or a number.</summary>
    public required string Output { get; init; }

    /// <summary>How the number is shown, or null for the way a value of its kind is shown by itself.</summary>
    public ReportFormat? Format { get; init; }
}
