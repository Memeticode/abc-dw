using AbcDw.Semantic;

namespace AbcDw.Reporting;

/// <summary>
/// What one query of a report is asked under when a page of it is read: what the
/// application narrows it by, and what the reader set, together. Or why it is not to be
/// asked at all.
/// </summary>
/// <remarks>
/// It is made by <see cref="ReportDefinition.ContextOf"/>, which every way of reading a page
/// goes through, so that a kept report, one that is not saved, and the agent's reading are
/// narrowed alike.
/// </remarks>
public sealed class ReportQueryContext
{
    /// <summary>
    /// What to give the semantic layer beside the query. What the application gave is in it
    /// as it was given, with what the reader set after it as filters. It is the very context
    /// the application gave when the reader set nothing that narrows the query, and null
    /// when the application gave none either. Null as well when the query is not to be asked.
    /// </summary>
    public QueryContext? Context { get; init; }

    /// <summary>
    /// What is wrong with the values the reader gave: a parameter the report does not
    /// declare, a period that ends before it starts. Each with a path under <c>$.values</c>.
    /// It is the request that is wrong.
    /// </summary>
    public IReadOnlyList<ReportError> ValueErrors { get; init; } = [];

    /// <summary>
    /// Why a parameter that narrows this query cannot narrow it as the model is now, such as
    /// a field the entity no longer has. Each with a path into the report. The query is then
    /// not asked, whether or not the reader set anything: what the report says is narrowed
    /// is never read as if it were not.
    /// </summary>
    public IReadOnlyList<ReportError> BindingErrors { get; init; } = [];

    /// <summary>Whether the query is to be asked, under <see cref="Context"/>.</summary>
    public bool IsUsable => ValueErrors.Count == 0 && BindingErrors.Count == 0;
}
