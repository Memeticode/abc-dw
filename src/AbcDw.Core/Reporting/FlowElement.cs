namespace AbcDw.Reporting;

/// <summary>Elements one after another, in the order they are read. A flow can hold flows.</summary>
public sealed class FlowElement : ReportElement
{
    /// <summary>The elements, in order. At least one.</summary>
    public IReadOnlyList<ReportElement> Children { get; init; } = [];
}
