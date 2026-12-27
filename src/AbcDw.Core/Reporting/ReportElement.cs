using AbcDw.Semantic;

namespace AbcDw.Reporting;

/// <summary>One part of a report: something that holds other parts, or something that shows data.</summary>
/// <remarks>
/// An element is one of three kinds: a <see cref="FlowElement"/>, a <see cref="MetricElement"/>,
/// or a <see cref="TableElement"/>. Each kind has only what it uses. No element says where
/// on a screen it stands or how wide it is: the order of the elements is the report's, and
/// fitting them to a screen is for what shows the report.
/// </remarks>
public abstract class ReportElement
{
    private protected ReportElement()
    {
    }

    /// <summary>
    /// A stable ID, which no other element of the report has, however deep either is. It
    /// stays the same when the element moves or its caption changes. It follows
    /// <see cref="DefinitionRules.IdPattern"/>.
    /// </summary>
    public required string Id { get; init; }
}

/// <summary>How a value is shown. The value itself stays as the query gives it.</summary>
public enum ReportFormat
{
    /// <summary>A whole number. For an output that is an integer.</summary>
    Integer,

    /// <summary>A share of a whole: 0.6 is shown as 60%. For an output that is a number or an integer.</summary>
    Percent,
}
