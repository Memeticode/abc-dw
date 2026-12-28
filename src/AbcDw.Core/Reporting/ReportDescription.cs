using AbcDw.Semantic;

namespace AbcDw.Reporting;

/// <summary>What was found of a report as it was checked against a model: what its queries give, and what is wrong with it.</summary>
/// <remarks>
/// A description is worked out from the report and the model alone, and is not kept. It
/// promises that every value the report shows is an output of a query the model can
/// describe, and not that the value can be had: whether a database can supply it and the
/// person asking may read it is told when the query is read.
/// </remarks>
public sealed class ReportDescription
{
    /// <summary>Everything that was found wrong with the report: its queries first, then its parameters, then its elements. None when it holds.</summary>
    public IReadOnlyList<ReportError> Errors { get; init; } = [];

    /// <summary>Whether nothing is wrong with the report.</summary>
    public bool IsValid => Errors.Count == 0;

    /// <summary>
    /// What each query of the report gives, in the order of the report, whether an element
    /// shows it or not. The description of a query that is wrong has no root, and what is
    /// wrong with it is among the <see cref="Errors"/>.
    /// </summary>
    public IReadOnlyList<ReportQueryDescription> Queries { get; init; } = [];

    /// <summary>
    /// What is wrong with the parameters of the report, which are among the <see cref="Errors"/>
    /// too, each with the queries it keeps from being narrowed as the report says: the query
    /// of a binding that does not resolve, or every query a parameter is bound to when the
    /// parameter itself is wrong.
    /// </summary>
    internal IReadOnlyList<(ReportError Error, IReadOnlySet<string> Queries)> ParameterFaults { get; init; } = [];
}

/// <summary>What one query of a report gives.</summary>
/// <param name="Id">The ID of the query in the report.</param>
/// <param name="Description">The rows and columns of each of its nodes, as the semantic layer describes them.</param>
public sealed record ReportQueryDescription(string Id, QueryDescription Description);
