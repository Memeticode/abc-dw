using AbcDw.Semantic;

namespace AbcDw.Reporting;

/// <summary>
/// Something a reader of a report may set while looking at it, which narrows what some of
/// its queries give. The report declares that there is such a thing and what it narrows.
/// What a reader sets is never part of the report: it is given beside it each time a page
/// is read, as <see cref="ReportValues"/>.
/// </summary>
/// <remarks>
/// <para>
/// A parameter is a <see cref="DateRangeParameter"/> or a <see cref="SelectionParameter"/>.
/// One parameter can narrow several queries, and one query by several ways: the report says
/// which, and nothing is narrowed because two fields happen to have the same name. A query
/// the parameter is not bound to is not narrowed by it.
/// </para>
/// <para>
/// What a report may declare goes by the version of the format it is written in. Version 1
/// has no parameters. Version 2 has one, a period, bound to a field of the rows of a query
/// whose every node is about those rows. Version 3 has as many as it says, of either kind,
/// each bound by a <see cref="ParameterBinding.Path"/>.
/// </para>
/// </remarks>
public abstract class ReportParameter
{
    private protected ReportParameter()
    {
    }

    /// <summary>
    /// A stable ID, which a reader's values are given by, and which no other parameter of
    /// the report has. It follows <see cref="DefinitionRules.IdPattern"/>, and is at most
    /// <see cref="MaxIdLength"/> characters, so that what it narrows a query by can be named
    /// after it.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>What the parameter is called where it is set: on one line, of at most <see cref="DefinitionRules.MaxNameLength"/> characters.</summary>
    public required string Label { get; init; }

    /// <summary>The queries the parameter narrows, each with the way to what it narrows them by. At least one.</summary>
    public IReadOnlyList<ParameterBinding> Bindings { get; init; } = [];

    /// <summary>What the ID of what a parameter narrows a query by starts with. The ID of the parameter follows it.</summary>
    internal const string ConditionPrefix = "parameter-";

    /// <summary>The longest ID of a parameter, in characters.</summary>
    public const int MaxIdLength = DefinitionRules.MaxIdLength - 10;

    /// <summary>
    /// The ID of what the parameter narrows a query by through one of its bindings: the
    /// parameter's own for the first binding it has to that query, and with the number of the
    /// binding after it from the second on. It stays the same for as long as the report does.
    /// </summary>
    /// <param name="ordinal">Which of the parameter's bindings to the query it is, from 1.</param>
    internal string ConditionId(int ordinal) => ordinal == 1
        ? ConditionPrefix + Id
        : $"{ConditionPrefix}{Id}-{ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
}

/// <summary>
/// A period a reader may set: a first day and a last day, both taken. It narrows each query
/// it is bound to by a date: to the rows whose date is in the period, or to what a row
/// leads to of which the date is.
/// </summary>
public sealed class DateRangeParameter : ReportParameter;

/// <summary>
/// Some entities of one population a reader may choose, by their keys: some products. It
/// narrows each query it is bound to by a field that leads to one entity of that
/// population: to the rows that lead to one of those chosen, or to what a row leads to that
/// does.
/// </summary>
/// <remarks>
/// A report that declares one is of version 3. What a reader chooses is keys and nothing
/// else: whether there is an entity with such a key, and whether the reader may read it, is
/// not asked, and a key of no entity narrows to nothing.
/// </remarks>
public sealed class SelectionParameter : ReportParameter
{
    /// <summary>
    /// The plural ID of the population whose entities are chosen. Its entities are told
    /// apart by one key field that holds a text or an integer.
    /// </summary>
    public required string Population { get; init; }

    /// <summary>The most keys a reader may choose at once.</summary>
    public const int MaxKeys = 100;
}

/// <summary>One query a parameter narrows, and the way from its rows to what the parameter is about.</summary>
public sealed class ParameterBinding
{
    /// <summary>The ID of the query in the report.</summary>
    public required string Query { get; init; }

    /// <summary>
    /// The fields that lead from the entity the root of the query asks to what the parameter
    /// is about, with a dot between them: <c>orders.lines.product</c>. Every field but the
    /// last leads to many entities, each a field of the entity the one before leads to. The
    /// last is the field the parameter narrows by: one that holds one date for a period, and
    /// one that leads to one entity of the population for a selection.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A path of one field narrows the rows of the query themselves. A longer one narrows
    /// what a row leads to along it, and with it everything the row shows of that.
    /// </para>
    /// <para>
    /// Version 2 of the format writes it as <c>field</c>, and it is one field there.
    /// </para>
    /// </remarks>
    public required string Path { get; init; }

    /// <summary>
    /// For a path of more than one field: whether a row of the query is left out when
    /// nothing it leads to along the path is left. Null where the report does not say,
    /// which is as true. With false, such a row stays and shows nothing of what was
    /// narrowed away. It is not said for a path of one field, where the rows themselves are
    /// narrowed, and version 2 of the format does not have it.
    /// </summary>
    public bool? RequireMatch { get; init; }

    /// <summary>The fields of the path, in order.</summary>
    internal string[] Steps => (Path ?? "").Split('.');
}
