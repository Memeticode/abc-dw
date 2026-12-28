using AbcDw.Semantic;

namespace AbcDw.Reporting;

/// <summary>
/// Something a reader of a report may set while looking at it, which narrows what some of
/// its queries give. The report declares that there is such a thing and what it narrows.
/// What a reader sets is never part of the report: it is given beside it each time a page
/// is read, as <see cref="ReportValues"/>.
/// </summary>
/// <remarks>
/// A parameter is of one kind for now: a <see cref="DateRangeParameter"/>.
/// </remarks>
public abstract class ReportParameter
{
    private protected ReportParameter()
    {
    }

    /// <summary>
    /// A stable ID, which a reader's values are given by. It follows
    /// <see cref="DefinitionRules.IdPattern"/>, and is at most <see cref="MaxIdLength"/>
    /// characters, so that what it narrows a query by can be named after it.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>What the parameter is called where it is set: on one line, of at most <see cref="DefinitionRules.MaxNameLength"/> characters.</summary>
    public required string Label { get; init; }

    /// <summary>What the ID of what a parameter narrows a query by starts with. The ID of the parameter follows it.</summary>
    internal const string ConditionPrefix = "parameter-";

    /// <summary>The longest ID of a parameter, in characters.</summary>
    public const int MaxIdLength = DefinitionRules.MaxIdLength - 10;
}

/// <summary>
/// A period a reader may set: a first day and a last day, both taken. It narrows each query
/// it is bound to, to the members whose date is in the period.
/// </summary>
/// <remarks>
/// One parameter can narrow several queries, each by a field of its own: the report says
/// which, and nothing is narrowed because two fields happen to have the same name. A query
/// the parameter is not bound to is not narrowed by it.
/// </remarks>
public sealed class DateRangeParameter : ReportParameter
{
    /// <summary>The queries the period narrows, each with the field that holds the date. At least one, and a query once.</summary>
    public IReadOnlyList<ParameterBinding> Bindings { get; init; } = [];
}

/// <summary>One query a parameter narrows, and the field of its members that the parameter is about.</summary>
public sealed class ParameterBinding
{
    /// <summary>The ID of the query in the report.</summary>
    public required string Query { get; init; }

    /// <summary>
    /// The ID of a field of the entity the root of the query asks: a field of the entity
    /// itself that holds one date. Every node of the query is about members of that entity.
    /// </summary>
    public required string Field { get; init; }
}
