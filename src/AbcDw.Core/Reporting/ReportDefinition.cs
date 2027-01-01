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
/// what was read, the period that is set, or the products that are chosen. It can declare
/// that a reader may set something, as one of its <see cref="Parameters"/>, and which of
/// its queries that narrows, by which way. What a reader sets is given beside the report
/// when a page is read, and <see cref="ContextOf"/> makes of it what the query is asked
/// under.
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
    public const int CurrentSchemaVersion = 3;

    /// <summary>
    /// The version of the document format the report is written in: 1, 2 for a report that
    /// says one period bound to a field of its rows, or 3 for a report that says its
    /// <see cref="Parameters"/> of either kind, each bound by a path. It says how the
    /// document is read and what the report may declare, and is neither how often the report
    /// was changed nor how fresh its data is. A report stays in the version it was written
    /// in: one of version 1 or 2 is read, written, and asked as it always was.
    /// </summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>A stable ID, which stays the same when the title changes. It follows <see cref="DefinitionRules.IdPattern"/>.</summary>
    public required string Id { get; init; }

    /// <summary>What the report is called where it is shown: on one line, of at most <see cref="DefinitionRules.MaxNameLength"/> characters.</summary>
    public required string Title { get; init; }

    /// <summary>
    /// What a reader may set while looking at the report. None in version 1, one period at
    /// most in version 2, and as many as the report says in version 3.
    /// </summary>
    public IReadOnlyList<ReportParameter> Parameters { get; init; } = [];

    /// <summary>The questions the report asks, in the order they were written. An element names one by its ID.</summary>
    public IReadOnlyList<ReportQuery> Queries { get; init; } = [];

    /// <summary>The element everything else of the report is inside: a flow, or a single metric or table.</summary>
    public required ReportElement Root { get; init; }

    /// <summary>Checks the report, in itself and against a model, without reading any data.</summary>
    /// <param name="model">The model whose entities and fields the queries of the report name.</param>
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
    /// application narrows it by, with what the reader set added to it.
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
    /// a parameter the report does not declare, is of another kind than the parameter takes,
    /// is a period that ends before it starts, or holds a key of another type than the
    /// population is told apart by, whichever query is asked. A query that a parameter is
    /// bound to is not to be asked when that binding does not hold against the model,
    /// whether or not anything is set. A query no parameter is bound to is asked as the
    /// application gave it.
    /// </returns>
    /// <remarks>
    /// <para>
    /// A binding by one field narrows the rows of the query themselves, as a filter. A
    /// binding by a longer path narrows what a row leads to along it, as a path filter
    /// that is followed through every field but the last. Each is named after its parameter,
    /// with the number of the binding from the second one to the same query on, so that the
    /// same report narrowed the same way is always asked under the same names.
    /// </para>
    /// <para>
    /// The keys of a selection are taken each once and in one order, so that the same
    /// keys are the same selection however they were given.
    /// </para>
    /// </remarks>
    public ReportQueryContext ContextOf(string query, ReportValues? values, QueryContext? trusted, SemanticModel model)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(model);
        var given = values ?? ReportValues.None;
        var declared = (Parameters ?? []).Where(parameter => parameter is not null).ToArray();

        var wrong = new List<ReportError>();
        void Wrong(string code, string path, string message) => wrong.Add(new(code, path, Element: null, Query: null, Node: null, message));

        // What a reader chose of each selection, as the key of its population takes it.
        var chosen = new Dictionary<string, (string Field, ValueKind Kind, IReadOnlyList<object> Keys)>(StringComparer.Ordinal);
        foreach (var id in given.Ranges.Keys.Concat(given.Selections.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var path = $"$.values.{id}";
            if (declared.FirstOrDefault(each => each.Id == id) is not { } parameter)
            {
                Wrong(
                    ReportErrorCode.UnknownParameter, path,
                    $"A value is given for '{id}', and report '{Id}' declares no such parameter. " +
                    (declared.Length == 0 ? "It declares none." : $"It declares: {string.Join(", ", declared.Select(each => each.Id))}."));
                continue;
            }

            if (given.Ranges.TryGetValue(id, out var range))
            {
                if (parameter is not DateRangeParameter)
                {
                    Wrong(
                        ReportErrorCode.IncompatibleValue, path,
                        $"A period is given for '{id}', which is a selection. It takes the keys that are chosen, as a list.");
                }
                else if (range.Through < range.From)
                {
                    Wrong(
                        ReportErrorCode.ReversedRange, path,
                        $"The period given for '{id}' ends on {range.Through:yyyy-MM-dd}, before it starts on {range.From:yyyy-MM-dd}.");
                }
            }

            if (given.Selections.TryGetValue(id, out var keys))
            {
                if (parameter is not SelectionParameter selection)
                {
                    Wrong(
                        ReportErrorCode.IncompatibleValue, path,
                        $"Keys are given for '{id}', which is a period. It takes its two days, 'from' and 'through'.");
                }
                else if (Keys(selection, keys, path, model, Wrong) is { } typed)
                {
                    chosen[id] = typed;
                }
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

        static ValueExpression Day(DateOnly day) => new() { Kind = ValueKind.Date, Text = day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) };
        static FunctionExpression Is(string function, Expression left, Expression right) => new() { Function = function, Arguments = [left, right] };

        var filters = new List<QueryCondition>();
        var pathFilters = new List<QueryPathFilter>();
        foreach (var parameter in declared)
        {
            // What the parameter narrows by, said of the entity the last field of a path is a field of. None where nothing is set.
            Func<string, Expression>? narrowedBy = null;
            if (parameter is DateRangeParameter && given.Ranges.TryGetValue(parameter.Id, out var range))
            {
                narrowedBy = field => range.From == range.Through
                    ? Is("equals", new FieldExpression { Path = [field] }, Day(range.From))
                    : Is(
                        "and",
                        Is("greater-than-or-equals", new FieldExpression { Path = [field] }, Day(range.From)),
                        Is("less-than-or-equals", new FieldExpression { Path = [field] }, Day(range.Through)));
            }
            else if (parameter is SelectionParameter && chosen.TryGetValue(parameter.Id, out var of))
            {
                // The entity the field leads to is one of those chosen where its key is one of theirs.
                narrowedBy = field =>
                {
                    var same = of.Keys
                        .Select(key => (Expression)Is(
                            "equals",
                            new FieldExpression { Path = [field, of.Field] },
                            new ValueExpression { Kind = of.Kind, Text = Convert.ToString(key, System.Globalization.CultureInfo.InvariantCulture)! }))
                        .ToArray();
                    return same.Length == 1 ? same[0] : new FunctionExpression { Function = "or", Arguments = same };
                };
            }

            if (narrowedBy is null)
            {
                continue;
            }

            var ordinal = 0;
            foreach (var binding in (parameter.Bindings ?? []).Where(binding => binding?.Query == query))
            {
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

                // One field narrows the rows themselves. More narrow what a row leads to through every field but the last.
                var id = parameter.ConditionId(++ordinal);
                var steps = binding.Steps;
                if (steps.Length == 1)
                {
                    filters.Add(new(id, root.Entity, narrowedBy(steps[0])));
                }
                else
                {
                    pathFilters.Add(new(id, steps[..^1], narrowedBy(steps[^1]), binding.RequireMatch ?? true));
                }
            }
        }

        // With nothing of the reader's to add, what the application gave is given on as it is.
        return filters.Count == 0 && pathFilters.Count == 0
            ? new() { Context = trusted }
            : new()
            {
                Context = new()
                {
                    Restrictions = trusted?.Restrictions ?? [],
                    Filters = [.. trusted?.Filters ?? [], .. filters],
                    PathFilters = [.. trusted?.PathFilters ?? [], .. pathFilters],
                },
            };
    }

    /// <summary>
    /// The question that lists what a reader can choose of one selection of the report: the
    /// entities of its population, each with its key and with what stands for it, as
    /// <see cref="ReportOptions"/> says.
    /// </summary>
    /// <param name="parameter">The ID of a selection the report declares.</param>
    /// <param name="search">
    /// What was typed to find an entity, or null for all of them. It finds the entities whose
    /// label holds it, or whose key does where the key is a text, whatever its capitals, and
    /// the entity whose key is the number typed where the key is a number.
    /// </param>
    /// <param name="model">The model the population is found in.</param>
    /// <returns>The options, or null when the report declares no selection of that ID.</returns>
    /// <remarks>
    /// Only the selection itself is asked to hold: its population, and the one field its
    /// entities are told apart by. A binding of the report that does not hold keeps a query
    /// from being read, and not the entities from being listed.
    /// </remarks>
    public ReportOptions? OptionsOf(string parameter, string? search, SemanticModel model)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        ArgumentNullException.ThrowIfNull(model);
        var parameters = Parameters ?? [];
        var at = Enumerable.Range(0, parameters.Count).FirstOrDefault(each => parameters[each] is SelectionParameter { Id: var id } && id == parameter, -1);
        if (at < 0)
        {
            return null;
        }

        var selection = (SelectionParameter)parameters[at];
        if (SchemaVersion < 3
            || model.FindByPlural(selection.Population ?? "") is not { } population
            || ReportDescriber.SelectionKey(population) is not (var key, var kind))
        {
            // Told as describing the report tells it: the version that has no selection, the population, or its key.
            var kindAt = $"$.parameters[{at}].kind";
            var populationAt = $"$.parameters[{at}].population";
            return new()
            {
                Population = selection.Population ?? "",
                Errors = [.. Describe(model).Errors.Where(error => error.Path == kindAt || error.Path == populationAt)],
            };
        }

        // What stands for an entity where it is shown: the field the population names for that, where it is one value and not the key itself.
        var label = population.RepresentationField is { } shown && shown != key
            ? population.EntityAttributeFields.FirstOrDefault(field => field.Id == shown && field.IsSingle && field.Kind is not ValueKind.JSON)
            : null;

        Expression? filter = null;
        if (search?.Trim() is { Length: > 0 } typed)
        {
            static FunctionExpression Holds(string field, string text) => new()
            {
                Function = "contains",
                Arguments = [new FieldExpression { Path = [field] }, new ValueExpression { Kind = ValueKind.Text, Text = text }],
            };

            var found = new List<Expression>();
            if (label is { Kind: ValueKind.Text })
            {
                found.Add(Holds(label.Id, typed));
            }

            if (kind is ValueKind.Text)
            {
                found.Add(Holds(key, typed));
            }
            else if (long.TryParse(typed, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var number))
            {
                found.Add(new FunctionExpression
                {
                    Function = "equals",
                    Arguments =
                    [
                        new FieldExpression { Path = [key] },
                        new ValueExpression { Kind = ValueKind.Integer, Text = number.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                    ],
                });
            }

            if (found.Count == 0)
            {
                return new() { Population = population.PluralId, HasLabel = label is not null, MatchesNothing = true };
            }

            filter = found.Count == 1 ? found[0] : new FunctionExpression { Function = "or", Arguments = found };
        }

        return new()
        {
            Population = population.PluralId,
            HasLabel = label is not null,
            Query = new()
            {
                Root = new MemberQueryNode
                {
                    Id = ReportOptions.Node,
                    Source = population.Reference,
                    Fields = label is null ? [new(ReportOptions.Key, key)] : [new(ReportOptions.Key, key), new(ReportOptions.Label, label.Id)],
                    Filter = filter,
                    Sorts = label is null ? [new(ReportOptions.Key)] : [new(ReportOptions.Label), new(ReportOptions.Key)],
                },
            },
        };
    }

    /// <summary>
    /// The keys a reader chose of a selection, as the key of its population takes them: each
    /// once, in one order. Null, with what is wrong told, when a key is of another type,
    /// when there is none, or when there are more than a selection may hold.
    /// </summary>
    private static (string Field, ValueKind Kind, IReadOnlyList<object> Keys)? Keys(
        SelectionParameter selection, IReadOnlyList<object> keys, string path, SemanticModel model, Action<string, string, string> wrong)
    {
        // A selection whose population cannot be chosen from is told of as a binding that does not hold, and its keys are not judged.
        if (model.FindByPlural(selection.Population ?? "") is not { } population || ReportDescriber.SelectionKey(population) is not (var field, var kind))
        {
            return null;
        }

        if (keys.Count == 0)
        {
            wrong(
                ReportErrorCode.EmptySelection, path,
                $"The selection given for '{selection.Id}' holds no key. To choose nothing, leave '{selection.Id}' out.");
            return null;
        }

        var holds = kind is ValueKind.Text ? "a text" : "a whole number";
        var typed = true;
        for (var at = 0; at < keys.Count; at++)
        {
            if (kind is ValueKind.Text ? keys[at] is not string : keys[at] is not long)
            {
                typed = false;
                wrong(
                    ReportErrorCode.InvalidKey, $"{path}[{at}]",
                    $"The selection given for '{selection.Id}' holds {(keys[at] is string text ? $"the text \"{text}\"" : $"the number {Convert.ToString(keys[at], System.Globalization.CultureInfo.InvariantCulture)}")}" +
                    $", and the entities of population '{population.PluralId}' are told apart by field '{field}', which holds {holds}. A key is written as {holds}.");
            }
        }

        if (!typed)
        {
            return null;
        }

        // The same keys are the same selection, in whatever order and however often they were given. A text is another
        // key than the same letters in other capitals, as the data has it.
        IReadOnlyList<object> once = kind is ValueKind.Text
            ? [.. keys.Cast<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]
            : [.. keys.Cast<long>().Distinct().Order().Cast<object>()];
        if (once.Count > SelectionParameter.MaxKeys)
        {
            wrong(
                ReportErrorCode.TooManyKeys, path,
                $"The selection given for '{selection.Id}' holds {once.Count} keys. A selection holds {SelectionParameter.MaxKeys} at most.");
            return null;
        }

        return (field, kind, once);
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
