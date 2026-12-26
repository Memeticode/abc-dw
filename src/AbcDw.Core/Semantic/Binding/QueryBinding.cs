namespace AbcDw.Semantic;

/// <summary>
/// What came of finding a query in the data: its plan, or why there is none. There is none
/// when the query is wrong as a query, which its description says, or when it is rightly
/// asked and something between it and the data is missing or not safe.
/// </summary>
public sealed class QueryBinding
{
    /// <summary>
    /// The description of the query, made from the model and the context the plan was made
    /// from. When the query is wrong it holds what is wrong, as describing it alone would
    /// tell, and nothing was looked for in the data.
    /// </summary>
    public required QueryDescription Description { get; init; }

    /// <summary>The plan. Null when the query is wrong or something is in the way.</summary>
    public QueryPlan? Plan { get; init; }

    /// <summary>Everything that keeps the described query from being read. None when there is a plan, or when the query is wrong as a query.</summary>
    public IReadOnlyList<BindingDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>Whether there is a plan.</summary>
    public bool IsBound => Plan is not null;
}
