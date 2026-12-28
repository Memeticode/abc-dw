using AbcDw.Semantic;

namespace AbcDw.Reporting;

/// <summary>
/// A report as it is kept: its title, the questions it asks of the semantic layer, and the
/// elements that show the answers, in the order a person reads them.
/// </summary>
/// <remarks>
/// <para>
/// A report asks nothing by itself. Each of its <see cref="Queries"/> is a
/// <see cref="SemanticQuery"/> with an ID of its own, and each element that shows data names
/// one of them, a node of it, and the outputs of that node it shows. What is asked and how
/// it is shown are so two separate things: two elements can show the same query, a caption
/// can change, and an element can move, without the question changing.
/// </para>
/// <para>
/// A report holds no SQL, no table or column, and nothing that says who may see which rows:
/// that is for the application to say when the report is read, never for the report. Nor
/// does it hold what changes while a person looks at it, such as the rows that are opened,
/// what was read, or the period that is set. It can declare that a reader may set something,
/// as one of its <see cref="Parameters"/>, and which of its queries that narrows. What a
/// reader sets is given beside the report when a page is read, and
/// <see cref="ContextOf"/> makes of it what the query is asked under.
/// </para>
/// <para>
/// <see cref="ReportDocument"/> reads a report from JSON and writes it. Reading tells only
/// that a text is a report. Whether the report holds, in itself and against a model, is told
/// by <see cref="Describe"/>, of a report that was read and of one made in code alike.
/// </para>
/// </remarks>
public sealed class ReportDefinition
{
    /// <summary>
    /// The latest version of the document format that this code reads and writes. It reads
    /// and writes every version from 1 to this one, each as that version is written.
    /// </summary>
    public const int CurrentSchemaVersion = 2;

    /// <summary>
    /// The version of the document format the report is written in: 1, or 2 for a report
    /// that says its <see cref="Parameters"/>. It says how the document is read, and is
    /// neither how often the report was changed nor how fresh its data is. A report stays in
    /// the version it was written in: one of version 1 is read, written, and asked as it
    /// always was.
    /// </summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>A stable ID, which stays the same when the title changes. It follows <see cref="DefinitionRules.IdPattern"/>.</summary>
    public required string Id { get; init; }

    /// <summary>What the report is called where it is shown: on one line, of at most <see cref="DefinitionRules.MaxNameLength"/> characters.</summary>
    public required string Title { get; init; }

    /// <summary>
    /// What a reader may set while looking at the report: none, or one for now. A report
    /// that declares one is of version 2.
    /// </summary>
    public IReadOnlyList<ReportParameter> Parameters { get; init; } = [];

    /// <summary>The questions the report asks, in the order they were written. An element names one by its ID.</summary>
    public IReadOnlyList<ReportQuery> Queries { get; init; } = [];

    /// <summary>The element everything else of the report is inside: a flow, or a single metric or table.</summary>
    public required ReportElement Root { get; init; }

    /// <summary>Checks the report, in itself and against a model, without reading any data.</summary>
    /// <param name="model">The model whose entities, populations, and fields the queries of the report name.</param>
    /// <returns>
    /// The description of each query, and everything that was found wrong with the report,
    /// each with a code that stays the same, where in the report it is, and why. A report
    /// with nothing wrong is one whose every shown value is an output of a query that the
    /// model can describe. That a database can supply it, and that the person asking may
    /// read it, is not told here.
    /// </returns>
    public ReportDescription Describe(SemanticModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new ReportDescriber(model).Describe(this);
    }

    /// <summary>
    /// What one query of the report is asked under when a page of it is read: what the
    /// application narrows it by, with what the reader set added as filters.
    /// </summary>
    /// <param name="query">The ID of the query in the report.</param>
    /// <param name="values">What the reader set. Null for nothing.</param>
    /// <param name="trusted">
    /// What the application narrows the query by, which a reader has no say in. It is kept
    /// whole, whatever the reader set or cleared. Null for nothing.
    /// </param>
    /// <param name="model">The model the queries of the report are asked of.</param>
    /// <returns>
    /// The context to ask the query under, or what is wrong. A value is wrong when it is for
    /// a parameter the report does not declare, or is a period that ends before it starts,
    /// whichever query is asked. A query that a parameter is bound to is not to be asked
    /// when that binding does not hold against the model, whether or not anything is set.
    /// A query no parameter is bound to is asked as the application gave it.
    /// </returns>
    public ReportQueryContext ContextOf(string query, ReportValues? values, QueryContext? trusted, SemanticModel model)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(model);
        var ranges = (values ?? ReportValues.None).Ranges;
        var periods = (Parameters ?? []).OfType<DateRangeParameter>().ToArray();

        var wrong = new List<ReportError>();
        foreach (var (id, range) in ranges.OrderBy(each => each.Key, StringComparer.Ordinal))
        {
            var path = $"$.values.{id}";
            if (periods.All(parameter => parameter.Id != id))
            {
                wrong.Add(new(
                    ReportErrorCode.UnknownParameter, path, Element: null, Query: null, Node: null,
                    $"A value is given for '{id}', and report '{Id}' declares no such parameter. " +
                    (periods.Length == 0 ? "It declares none." : $"It declares: {string.Join(", ", periods.Select(parameter => parameter.Id))}.")));
            }
            else if (range.Through < range.From)
            {
                wrong.Add(new(
                    ReportErrorCode.ReversedRange, path, Element: null, Query: null, Node: null,
                    $"The period given for '{id}' ends on {range.Through:yyyy-MM-dd}, before it starts on {range.From:yyyy-MM-dd}."));
            }
        }

        var description = Describe(model);
        var broken = description.Errors.Any(error => error.Code == ReportErrorCode.UnsupportedVersion)
            ? description.Errors
            : [.. description.ParameterFaults.Where(fault => fault.Queries.Contains(query)).Select(fault => fault.Error)];
        if (wrong.Count > 0 || broken.Count > 0)
        {
            return new() { ValueErrors = wrong, BindingErrors = broken };
        }

        var filters = new List<QueryCondition>();
        foreach (var parameter in periods)
        {
            if (!ranges.TryGetValue(parameter.Id, out var range)
                || (parameter.Bindings ?? []).FirstOrDefault(binding => binding?.Query == query) is not { } binding)
            {
                continue;
            }

            if (description.Queries.FirstOrDefault(each => each.Id == query)?.Description.Root is not { } root)
            {
                // The query cannot be described, so nothing says what its members are. It is not asked as if nothing narrowed it.
                var ofQuery = description.Errors.Where(error => error.Query == query && error.Path.StartsWith("$.queries", StringComparison.Ordinal)).ToArray();
                return new()
                {
                    BindingErrors = ofQuery.Length > 0
                        ? ofQuery
                        : [new(ReportErrorCode.UnknownQuery, "$.queries", Element: null, query, Node: null, $"Report '{Id}' has no query '{query}' that can be narrowed.")],
                };
            }

            static ValueExpression Day(DateOnly day) => new() { Kind = ValueKind.Date, Text = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) };
            FunctionExpression Is(string function, DateOnly day) => new() { Function = function, Arguments = [new FieldExpression { Path = [binding.Field] }, Day(day)] };
            filters.Add(new(
                ReportParameter.ConditionPrefix + parameter.Id,
                root.Entity,
                range.From == range.Through
                    ? Is("equals", range.From)
                    : new FunctionExpression { Function = "and", Arguments = [Is("greater-than-or-equals", range.From), Is("less-than-or-equals", range.Through)] }));
        }

        // With nothing of the reader's to add, what the application gave is given on as it is.
        return filters.Count == 0
            ? new() { Context = trusted }
            : new() { Context = new() { Restrictions = trusted?.Restrictions ?? [], Filters = [.. trusted?.Filters ?? [], .. filters] } };
    }
}

/// <summary>One question a report asks, under an ID that its elements name it by.</summary>
public sealed class ReportQuery
{
    /// <summary>
    /// A stable ID, which no other query of the report has. An element may have the same
    /// ID: queries and elements are named apart. It follows <see cref="DefinitionRules.IdPattern"/>.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>The question, as the semantic layer takes one.</summary>
    public required SemanticQuery Query { get; init; }
}
