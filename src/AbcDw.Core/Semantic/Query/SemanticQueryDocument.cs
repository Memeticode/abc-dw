using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AbcDw.Semantic;

/// <summary>
/// A query, its context, and its description as text: the JSON they are written as, and how
/// a query and a context are read from it.
/// </summary>
/// <remarks>
/// <para>
/// The text is written the same way every time, so the same query always gives the same
/// text. A node says its <c>kind</c>, <c>members</c> or <c>aggregate</c>, and a child its
/// <c>scope</c>, <c>parentMembers</c> or <c>related</c>. What is empty is left out.
/// </para>
/// <para>
/// Reading takes only what writing gives, and refuses the rest in place of passing over it:
/// a node of members that says segments is wrong, not a node of members. Everything that is
/// wrong with a text is told at once, each as a <see cref="QueryError"/> with a code that
/// stays the same and the path to where it is. Reading tells that a text is a query. Whether
/// the query holds against a model is told by <see cref="SemanticQuery.Describe"/>.
/// </para>
/// <para>
/// An expression is written as its tree, or for a person as the line of text
/// <see cref="ExpressionText"/> gives. Reading takes either.
/// </para>
/// </remarks>
public static class SemanticQueryDocument
{
    private static readonly JsonWriterOptions Writing = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // Reading

    /// <summary>Reads a query.</summary>
    /// <param name="text">The JSON.</param>
    /// <param name="errors">Everything that is wrong with the text. None when the query was read.</param>
    /// <returns>The query, or null when something is wrong with the text.</returns>
    public static SemanticQuery? ReadQuery(string text, out IReadOnlyList<QueryError> errors)
    {
        var reading = new Reading("$");
        SemanticQuery? query = null;
        if (reading.Parse(text) is { } document)
        {
            using (document)
            {
                query = reading.Query(document.RootElement, "$");
            }
        }

        errors = reading.Errors;
        return errors.Count == 0 ? query : null;
    }

    /// <summary>Reads a query that is written inside a larger document, such as a report.</summary>
    /// <param name="element">The query, as it stands in that document.</param>
    /// <param name="path">The path to the query in that document. Every path of what is wrong starts with it.</param>
    /// <param name="errors">Everything that is wrong with the query. None when it was read.</param>
    /// <returns>The query, or null when something is wrong with it.</returns>
    internal static SemanticQuery? ReadQuery(JsonElement element, string path, out IReadOnlyList<QueryError> errors)
    {
        var reading = new Reading(path);
        var query = reading.Query(element, path);
        errors = reading.Errors;
        return errors.Count == 0 ? query : null;
    }

    /// <summary>Reads what narrows a query from outside it.</summary>
    /// <param name="text">The JSON.</param>
    /// <param name="errors">Everything that is wrong with the text, with paths that start with <c>$context</c>. None when it was read.</param>
    /// <returns>The context, or null when something is wrong with the text.</returns>
    public static QueryContext? ReadContext(string text, out IReadOnlyList<QueryError> errors)
    {
        var reading = new Reading("$context");
        QueryContext? context = null;
        if (reading.Parse(text) is { } document)
        {
            using (document)
            {
                if (reading.Said(document.RootElement, "$context", null, "A context", ["restrictions", "filters", "pathFilters"]) is { } said)
                {
                    context = new()
                    {
                        Restrictions = reading.Conditions(said, "restrictions", "restriction"),
                        Filters = reading.Conditions(said, "filters", "filter"),
                        PathFilters = reading.PathFilters(said),
                    };
                }
            }
        }

        errors = reading.Errors;
        return errors.Count == 0 ? context : null;
    }

    /// <summary>What reads a text, and gathers what is wrong with it.</summary>
    private sealed class Reading(string root)
    {
        private readonly List<QueryError> _errors = [];

        public IReadOnlyList<QueryError> Errors => _errors;

        public void Fail(string code, string path, string? node, string message) => _errors.Add(new(code, path, node, message));

        public JsonDocument? Parse(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            try
            {
                return JsonDocument.Parse(text);
            }
            catch (JsonException refusal)
            {
                Fail(QueryErrorCode.InvalidJson, root, null, $"The text is no JSON. {refusal.Message}");
                return null;
            }
        }

        /// <summary>
        /// What an object says, by name. Tells of a name it does not take, and of one it says
        /// twice. Null, with the fault told, when it is no object.
        /// </summary>
        public Dictionary<string, JsonElement>? Said(
            JsonElement element, string path, string? node, string what, IReadOnlyList<string> takes, Func<string, string?>? belongsTo = null)
        {
            if (element.ValueKind is not JsonValueKind.Object)
            {
                Fail(QueryErrorCode.InvalidValue, path, node, $"{what} is written as an object, with what it says between braces.");
                return null;
            }

            var said = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var member in element.EnumerateObject())
            {
                if (!takes.Contains(member.Name))
                {
                    Fail(
                        QueryErrorCode.UnknownProperty, $"{path}.{member.Name}", node,
                        belongsTo?.Invoke(member.Name)
                        ?? $"{what} does not say '{member.Name}'. It says: {string.Join(", ", takes)}.");
                }
                else if (!said.TryAdd(member.Name, member.Value))
                {
                    Fail(QueryErrorCode.DuplicateProperty, $"{path}.{member.Name}", node, $"{what} says '{member.Name}' more than once.");
                }
            }

            return said;
        }

        /// <summary>A text an object says under a name, or null when it says none, with the fault told when it has to or says something else.</summary>
        public string? Text(Dictionary<string, JsonElement> said, string name, string path, string? node, string what, bool isRequired)
        {
            if (!said.TryGetValue(name, out var element))
            {
                if (isRequired)
                {
                    Fail(QueryErrorCode.MissingProperty, $"{path}.{name}", node, $"{what} does not say its {name}.");
                }

                return null;
            }

            if (element.ValueKind is JsonValueKind.String)
            {
                return element.GetString();
            }

            Fail(QueryErrorCode.InvalidValue, $"{path}.{name}", node, $"{what} says its {name} as something that is no text.");
            return null;
        }

        /// <summary>The items of a list an object says under a name, each with its path. None when it says no such list.</summary>
        public IEnumerable<(JsonElement Item, string Path)> Items(Dictionary<string, JsonElement> said, string name, string path, string? node, string what)
        {
            if (!said.TryGetValue(name, out var element))
            {
                return [];
            }

            if (element.ValueKind is not JsonValueKind.Array)
            {
                Fail(QueryErrorCode.InvalidValue, $"{path}.{name}", node, $"{what} says its {name} as something that is no list.");
                return [];
            }

            return element.EnumerateArray().Select((item, at) => (item, $"{path}.{name}[{at}]")).ToArray();
        }

        public Expression? Expression(Dictionary<string, JsonElement> said, string name, string path, string? node)
        {
            if (!said.TryGetValue(name, out var element))
            {
                return null;
            }

            try
            {
                return SemanticDocument.ReadExpression(element);
            }
            catch (ArgumentException refusal)
            {
                Fail(QueryErrorCode.InvalidExpression, $"{path}.{name}", node, refusal.Message);
                return null;
            }
        }

        private static readonly string[] OfEveryNode = ["id", "kind", "source", "filter", "sorts", "children"];
        private static readonly string[] OfMembers = ["fields"];
        private static readonly string[] OfAggregate = ["segments", "attributes", "calculations", "subsets"];

        public SemanticQuery? Query(JsonElement element, string path)
        {
            if (Said(element, path, null, "A query", ["root"]) is not { } said)
            {
                return null;
            }

            if (!said.TryGetValue("root", out var root))
            {
                Fail(QueryErrorCode.MissingProperty, $"{path}.root", null, "The query has no root node.");
                return null;
            }

            return Node(root, $"{path}.root") is { } node ? new() { Root = node } : null;
        }

        public QueryNode? Node(JsonElement element, string path)
        {
            if (element.ValueKind is not JsonValueKind.Object)
            {
                Fail(QueryErrorCode.InvalidValue, path, null, "A node is written as an object, with what it says between braces.");
                return null;
            }

            // The ID is looked for first, so that whatever else is wrong can be told of the node by name.
            var id = element.TryGetProperty("id", out var named) && named.ValueKind is JsonValueKind.String ? named.GetString() : null;
            var what = id is null ? "A node" : $"Node '{id}'";

            string? kind = null;
            if (!element.TryGetProperty("kind", out var kindSaid))
            {
                Fail(QueryErrorCode.MissingKind, $"{path}.kind", id, $"{what} does not say its kind: members, or aggregate.");
            }
            else if (kindSaid.ValueKind is JsonValueKind.String && kindSaid.GetString() is "members" or "aggregate")
            {
                kind = kindSaid.GetString();
            }
            else
            {
                Fail(
                    QueryErrorCode.UnknownKind, $"{path}.kind", id,
                    $"{what} says a kind there is not, {kindSaid.GetRawText()}. A node is of members, or aggregate.");
            }

            // A node of an unknown kind is read with what either kind says, so that only its kind is told of.
            string[] takes = kind switch
            {
                "members" => [.. OfEveryNode, .. OfMembers],
                "aggregate" => [.. OfEveryNode, .. OfAggregate],
                _ => [.. OfEveryNode, .. OfMembers, .. OfAggregate],
            };
            var said = Said(element, path, id, what, takes, name =>
                OfAggregate.Contains(name) ? $"{what} is of members, and says '{name}', which only an aggregate node says. A node of members says fields."
                : OfMembers.Contains(name) ? $"{what} is aggregate, and says '{name}', which only a node of members says. An aggregate node says segments, attributes, calculations, and subsets."
                : null)!;

            Text(said, "id", path, id, what, isRequired: true);
            PopulationRef? source = null;
            if (said.TryGetValue("source", out var sourceSaid))
            {
                source = Source(sourceSaid, $"{path}.source", id, what);
            }
            else
            {
                Fail(QueryErrorCode.MissingProperty, $"{path}.source", id, $"{what} does not say which population it asks.");
            }

            var filter = Expression(said, "filter", path, id);
            var sorts = new List<QuerySort>();
            foreach (var (item, at) in Items(said, "sorts", path, id, what))
            {
                if (Said(item, at, id, $"A sort of {Lower(what)}", ["output", "direction"]) is not { } sort)
                {
                    continue;
                }

                var output = Text(sort, "output", at, id, $"A sort of {Lower(what)}", isRequired: true);
                var direction = Text(sort, "direction", at, id, $"A sort of {Lower(what)}", isRequired: false) switch
                {
                    null or "ascending" => QuerySortDirection.Ascending,
                    "descending" => QuerySortDirection.Descending,
                    var other => Refuse(QueryErrorCode.InvalidValue, $"{at}.direction", id, $"A sort of {Lower(what)} is '{other}'. It is ascending, or descending."),
                };
                sorts.Add(new(output ?? "", direction));
            }

            var children = new List<QueryChild>();
            foreach (var (item, at) in Items(said, "children", path, id, what))
            {
                if (Said(item, at, id, $"A child of {Lower(what)}", ["scope", "through", "node"]) is not { } child)
                {
                    continue;
                }

                var scope = QueryChildScope.ParentMembers;
                if (!child.TryGetValue("scope", out var scopeSaid))
                {
                    Fail(
                        QueryErrorCode.MissingScope, $"{at}.scope", id,
                        $"A child of {Lower(what)} does not say where its members start from: parentMembers, or related.");
                }
                else if (scopeSaid.ValueKind is JsonValueKind.String && scopeSaid.GetString() is "parentMembers" or "related")
                {
                    scope = scopeSaid.GetString() is "related" ? QueryChildScope.Related : QueryChildScope.ParentMembers;
                }
                else
                {
                    Fail(
                        QueryErrorCode.UnknownScope, $"{at}.scope", id,
                        $"A child of {Lower(what)} says a scope there is not, {scopeSaid.GetRawText()}. It is parentMembers, or related.");
                }

                var through = Text(child, "through", at, id, $"A child of {Lower(what)}", isRequired: false);
                QueryNode? below = null;
                if (child.TryGetValue("node", out var nodeSaid))
                {
                    below = Node(nodeSaid, $"{at}.node");
                }
                else
                {
                    Fail(QueryErrorCode.MissingProperty, $"{at}.node", id, $"A child of {Lower(what)} has no node.");
                }

                if (below is not null)
                {
                    children.Add(new() { Scope = scope, Through = through, Node = below });
                }
            }

            // What cannot be read is told above, and the query is given up as a whole: these stand in until then.
            source ??= new PopulationRef();
            if (kind is "members")
            {
                return new MemberQueryNode
                {
                    Id = id ?? "",
                    Source = source,
                    Filter = filter,
                    Sorts = sorts,
                    Children = children,
                    Fields = Selections(said, "fields", "path", path, id, what, "field").Select(each => new QueryField(each.Id, each.Of)).ToArray(),
                };
            }

            return new AggregateQueryNode
            {
                Id = id ?? "",
                Source = source,
                Filter = filter,
                Sorts = sorts,
                Children = children,
                Segments = Selections(said, "segments", "segment", path, id, what, "segment").Select(each => new QuerySegment(each.Id, each.Of)).ToArray(),
                Attributes = Selections(said, "attributes", "attribute", path, id, what, "attribute").Select(each => new QueryAttribute(each.Id, each.Of)).ToArray(),
                Calculations = Calculations(said, path, id, what),
                Subsets = Selections(said, "subsets", "subset", path, id, what, "subset").Select(each => new QuerySubset(each.Id, each.Of)).ToArray(),
            };
        }

        /// <summary>The outputs of one kind a node asks for: each an ID, and what of the population or the member it shows.</summary>
        private List<(string Id, string Of)> Selections(
            Dictionary<string, JsonElement> said, string list, string of, string path, string? node, string what, string each)
        {
            var selections = new List<(string, string)>();
            foreach (var (item, at) in Items(said, list, path, node, what))
            {
                var label = $"A {each} of {Lower(what)}";
                if (Said(item, at, node, label, ["id", of]) is { } selection)
                {
                    selections.Add((
                        Text(selection, "id", at, node, label, isRequired: true) ?? "",
                        Text(selection, of, at, node, label, isRequired: true) ?? ""));
                }
            }

            return selections;
        }

        private List<QueryCalculation> Calculations(Dictionary<string, JsonElement> said, string path, string? node, string what)
        {
            var calculations = new List<QueryCalculation>();
            foreach (var (item, at) in Items(said, "calculations", path, node, what))
            {
                var label = $"A calculation of {Lower(what)}";
                if (Said(item, at, node, label, ["id", "measure", "divide"]) is not { } calculation)
                {
                    continue;
                }

                var id = Text(calculation, "id", at, node, label, isRequired: true) ?? "";
                var hasMeasure = calculation.TryGetValue("measure", out var measureSaid);
                var hasDivision = calculation.TryGetValue("divide", out _);
                if (hasMeasure && hasDivision)
                {
                    Fail(
                        QueryErrorCode.AmbiguousCalculation, at, node,
                        $"Calculation '{id}' of {Lower(what)} says both a measure and a division. It is one of the two.");
                }
                else if (hasMeasure)
                {
                    calculations.Add(new() { Id = id, Measure = Measure(measureSaid, $"{at}.measure", node, what) });
                }
                else if (hasDivision)
                {
                    calculations.Add(new()
                    {
                        Id = id,
                        Divide = Items(calculation, "divide", at, node, label).Select(part => Measure(part.Item, part.Path, node, what)!).ToArray(),
                    });
                }
                else
                {
                    Fail(
                        QueryErrorCode.EmptyCalculation, at, node,
                        $"Calculation '{id}' of {Lower(what)} says neither a measure nor a division.");
                }
            }

            return calculations;
        }

        private QueryMeasure? Measure(JsonElement element, string path, string? node, string what)
        {
            var label = $"A measure of {Lower(what)}";
            if (Said(element, path, node, label, ["attribute", "scope", "filter"]) is not { } measure)
            {
                return null;
            }

            var attribute = Text(measure, "attribute", path, node, label, isRequired: true) ?? "";
            var scope = QueryMeasureScope.Current;
            if (measure.TryGetValue("scope", out var scopeSaid))
            {
                scope = scopeSaid.ValueKind is JsonValueKind.String ? scopeSaid.GetString() switch
                {
                    "current" => QueryMeasureScope.Current,
                    "parent" => QueryMeasureScope.Parent,
                    "total" => QueryMeasureScope.Total,
                    _ => NoSuchScope(),
                } : NoSuchScope();

                QueryMeasureScope NoSuchScope() => Refuse(
                    QueryErrorCode.UnknownScope, $"{path}.scope", node,
                    $"{label} says a scope there is not, {scopeSaid.GetRawText()}. It is current, parent, or total.",
                    QueryMeasureScope.Current);
            }

            return new(attribute, scope, Expression(measure, "filter", path, node));
        }

        /// <summary>A reference to a population, by its plural ID.</summary>
        private PopulationRef? Source(JsonElement element, string path, string? node, string what)
        {
            const string shape = "It is written as {\"population\": \"the plural ID of a population\"}.";
            if (element.ValueKind is not JsonValueKind.Object)
            {
                Fail(QueryErrorCode.InvalidSource, path, node, $"{what} does not name the population it asks as one is named. {shape}");
                return null;
            }

            string? population = null;
            var isWrong = false;
            foreach (var member in element.EnumerateObject())
            {
                if (member.Name is not "population" || member.Value.ValueKind is not JsonValueKind.String)
                {
                    Fail(
                        QueryErrorCode.InvalidSource, $"{path}.{member.Name}", node,
                        $"{what} names the population it asks with '{member.Name}', as something that is no reference to one. {shape}");
                    isWrong = true;
                }
                else if (population is not null)
                {
                    Fail(QueryErrorCode.InvalidSource, $"{path}.{member.Name}", node, $"{what} names the population it asks more than once. {shape}");
                    isWrong = true;
                }
                else
                {
                    population = member.Value.GetString();
                }
            }

            if (isWrong)
            {
                return null;
            }

            if (population is null)
            {
                Fail(QueryErrorCode.InvalidSource, path, node, $"{what} names no population to ask. {shape}");
                return null;
            }

            return new() { Population = population };
        }

        public IReadOnlyList<QueryCondition> Conditions(Dictionary<string, JsonElement> said, string list, string each)
        {
            var conditions = new List<QueryCondition>();
            foreach (var (item, at) in Items(said, list, root, null, "A context"))
            {
                var label = $"A {each} of the context";
                if (Said(item, at, null, label, ["id", "entity", "condition"]) is not { } condition)
                {
                    continue;
                }

                var id = Text(condition, "id", at, null, label, isRequired: true);
                var entity = Text(condition, "entity", at, null, label, isRequired: true);
                if (!condition.ContainsKey("condition"))
                {
                    Fail(QueryErrorCode.MissingProperty, $"{at}.condition", null, $"{label} does not say its condition.");
                }
                else if (Expression(condition, "condition", at, null) is { } expression)
                {
                    conditions.Add(new(id ?? "", entity ?? "", expression));
                }
            }

            return conditions;
        }

        /// <summary>The path filters a context says: each with its ID, the fields it is followed by, its condition, and whether it asks for a match, which it does where it does not say.</summary>
        public IReadOnlyList<QueryPathFilter> PathFilters(Dictionary<string, JsonElement> said)
        {
            const string label = "A path filter of the context";
            var filters = new List<QueryPathFilter>();
            foreach (var (item, at) in Items(said, "pathFilters", root, null, "A context"))
            {
                if (Said(item, at, null, label, ["id", "through", "condition", "requireMatch"]) is not { } filter)
                {
                    continue;
                }

                var id = Text(filter, "id", at, null, label, isRequired: true);
                var through = new List<string>();
                var isFollowed = true;
                if (!filter.ContainsKey("through"))
                {
                    Fail(QueryErrorCode.MissingProperty, $"{at}.through", null, $"{label} does not say the fields it is followed by.");
                    isFollowed = false;
                }

                foreach (var (step, stepAt) in Items(filter, "through", at, null, label))
                {
                    if (step.ValueKind is JsonValueKind.String)
                    {
                        through.Add(step.GetString()!);
                    }
                    else
                    {
                        Fail(QueryErrorCode.InvalidValue, stepAt, null, $"{label} names a field it is followed by as something that is no text.");
                        isFollowed = false;
                    }
                }

                var requires = true;
                if (filter.TryGetValue("requireMatch", out var required))
                {
                    if (required.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        requires = required.GetBoolean();
                    }
                    else
                    {
                        Fail(QueryErrorCode.InvalidValue, $"{at}.requireMatch", null, $"{label} says whether it asks for a match as something that is neither true nor false.");
                        isFollowed = false;
                    }
                }

                if (!filter.ContainsKey("condition"))
                {
                    Fail(QueryErrorCode.MissingProperty, $"{at}.condition", null, $"{label} does not say its condition.");
                }
                else if (Expression(filter, "condition", at, null) is { } expression && isFollowed)
                {
                    filters.Add(new(id ?? "", through, expression, requires));
                }
            }

            return filters;
        }

        private TValue Refuse<TValue>(string code, string path, string? node, string message, TValue instead = default!)
        {
            Fail(code, path, node, message);
            return instead;
        }

        private QuerySortDirection Refuse(string code, string path, string? node, string message) =>
            Refuse(code, path, node, message, QuerySortDirection.Ascending);

        private static string Lower(string what) => char.ToLowerInvariant(what[0]) + what[1..];
    }

    // Writing

    /// <summary>Writes a query.</summary>
    /// <param name="query">The query.</param>
    /// <param name="expressionsAsText">Whether each filter is written as a line of text, for a person, and not as its tree.</param>
    public static string Write(SemanticQuery query, bool expressionsAsText = false)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Written(writer => Write(writer, query, expressionsAsText));
    }

    /// <summary>Writes a query into a larger document, such as a report, as <see cref="Write(SemanticQuery, bool)"/> writes one alone.</summary>
    internal static void Write(Utf8JsonWriter writer, SemanticQuery query, bool expressionsAsText = false)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("root");
        Write(writer, query.Root, expressionsAsText);
        writer.WriteEndObject();
    }

    /// <summary>Writes what narrows a query from outside it.</summary>
    /// <param name="context">The context.</param>
    /// <param name="expressionsAsText">Whether each condition is written as a line of text, for a person, and not as its tree.</param>
    public static string Write(QueryContext context, bool expressionsAsText = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Written(writer =>
        {
            writer.WriteStartObject();
            foreach (var (name, conditions) in new[] { ("restrictions", context.Restrictions), ("filters", context.Filters) })
            {
                if (conditions.Count == 0)
                {
                    continue;
                }

                writer.WriteStartArray(name);
                foreach (var condition in conditions)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", condition.Id);
                    writer.WriteString("entity", condition.Entity);
                    writer.WritePropertyName("condition");
                    SemanticDocument.WriteExpression(writer, condition.Condition, expressionsAsText);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            if (context.PathFilters.Count > 0)
            {
                writer.WriteStartArray("pathFilters");
                foreach (var filter in context.PathFilters)
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", filter.Id);
                    Texts(writer, "through", filter.Through);
                    writer.WritePropertyName("condition");
                    SemanticDocument.WriteExpression(writer, filter.Condition, expressionsAsText);
                    writer.WriteBoolean("requireMatch", filter.RequireMatch);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        });
    }

    /// <summary>
    /// Writes the description of a query: the description of its root under <c>root</c>, or
    /// what is wrong with it under <c>errors</c>. Where the context has path filters, each is
    /// written under <c>pathFilters</c> as the model has it, without its condition: a
    /// description holds nothing a person has chosen.
    /// </summary>
    public static string Write(QueryDescription description)
    {
        ArgumentNullException.ThrowIfNull(description);
        return Written(writer =>
        {
            writer.WriteStartObject();
            if (description.Root is { } root && description.IsValid)
            {
                writer.WritePropertyName("root");
                Write(writer, root);
                if (description.PathFilters.Count > 0)
                {
                    writer.WriteStartArray("pathFilters");
                    foreach (var filter in description.PathFilters)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("id", filter.Id);
                        writer.WriteStartArray("through");
                        foreach (var step in filter.Through)
                        {
                            writer.WriteStartObject();
                            writer.WriteString("field", step.Field);
                            writer.WriteString("of", step.Of);
                            writer.WriteString("leadsTo", step.LeadsTo);
                            if (step.StartsFrom.Count > 0)
                            {
                                Texts(writer, "startsFrom", step.StartsFrom);
                            }

                            writer.WriteEndObject();
                        }

                        writer.WriteEndArray();
                        writer.WriteString("entity", filter.Entity);
                        writer.WriteBoolean("requireMatch", filter.RequireMatch);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                }
            }
            else
            {
                writer.WriteStartArray("errors");
                foreach (var error in description.Errors)
                {
                    writer.WriteStartObject();
                    writer.WriteString("code", error.Code);
                    writer.WriteString("path", error.Path);
                    if (error.Node is not null)
                    {
                        writer.WriteString("node", error.Node);
                    }

                    writer.WriteString("message", error.Message);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        });
    }

    /// <summary>The text a writer gives, written as every document of the semantic layer is: indented, with line feeds between the lines.</summary>
    internal static string Written(Action<Utf8JsonWriter> write)
    {
        using var text = new MemoryStream();
        using (var writer = new Utf8JsonWriter(text, Writing))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(text.ToArray());
    }

    private static string Word<TEnum>(TEnum value) where TEnum : struct, Enum =>
        JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private static void Write(Utf8JsonWriter writer, PopulationRef reference)
    {
        writer.WriteStartObject();
        if (reference.Population is { } population)
        {
            writer.WriteString("population", population);
        }

        writer.WriteEndObject();
    }

    private static void Write(Utf8JsonWriter writer, QueryNode node, bool expressionsAsText)
    {
        writer.WriteStartObject();
        writer.WriteString("id", node.Id);
        writer.WriteString("kind", node is MemberQueryNode ? "members" : "aggregate");
        writer.WritePropertyName("source");
        Write(writer, node.Source);
        if (node.Filter is { } filter)
        {
            writer.WritePropertyName("filter");
            SemanticDocument.WriteExpression(writer, filter, expressionsAsText);
        }

        void Each<TItem>(string name, IReadOnlyList<TItem> items, Action<TItem> write)
        {
            if (items.Count == 0)
            {
                return;
            }

            writer.WriteStartArray(name);
            foreach (var item in items)
            {
                writer.WriteStartObject();
                write(item);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        void Selection(string id, string of, string what)
        {
            writer.WriteString("id", id);
            writer.WriteString(of, what);
        }

        switch (node)
        {
            case MemberQueryNode ofMembers:
                Each("fields", ofMembers.Fields, field => Selection(field.Id, "path", field.Path));
                break;

            case AggregateQueryNode aggregate:
                Each("segments", aggregate.Segments, segment => Selection(segment.Id, "segment", segment.Segment));
                Each("attributes", aggregate.Attributes, attribute => Selection(attribute.Id, "attribute", attribute.Attribute));
                Each("calculations", aggregate.Calculations, calculation =>
                {
                    writer.WriteString("id", calculation.Id);
                    if (calculation.Measure is { } measure)
                    {
                        writer.WritePropertyName("measure");
                        Write(writer, measure, expressionsAsText);
                    }

                    if (calculation.Divide is { } parts)
                    {
                        writer.WriteStartArray("divide");
                        foreach (var part in parts)
                        {
                            Write(writer, part, expressionsAsText);
                        }

                        writer.WriteEndArray();
                    }
                });
                Each("subsets", aggregate.Subsets, subset => Selection(subset.Id, "subset", subset.Subset));
                break;
        }

        Each("sorts", node.Sorts, sort => WriteSort(writer, sort));
        Each("children", node.Children, child =>
        {
            writer.WriteString("scope", Word(child.Scope));
            if (child.Through is { } through)
            {
                writer.WriteString("through", through);
            }

            writer.WritePropertyName("node");
            Write(writer, child.Node, expressionsAsText);
        });
        writer.WriteEndObject();
    }

    private static void WriteSort(Utf8JsonWriter writer, QuerySort sort)
    {
        writer.WriteString("output", sort.Output);
        writer.WriteString("direction", Word(sort.Direction));
    }

    private static void Write(Utf8JsonWriter writer, QueryMeasure measure, bool expressionsAsText)
    {
        writer.WriteStartObject();
        writer.WriteString("attribute", measure.Attribute);
        writer.WriteString("scope", Word(measure.Scope));
        if (measure.Filter is { } filter)
        {
            writer.WritePropertyName("filter");
            SemanticDocument.WriteExpression(writer, filter, expressionsAsText);
        }

        writer.WriteEndObject();
    }

    // Writing a description

    private static void Write(Utf8JsonWriter writer, QueryNodeDescription node)
    {
        writer.WriteStartObject();
        writer.WriteString("id", node.Id);
        writer.WriteString("kind", Word(node.Kind));
        writer.WritePropertyName("source");
        Write(writer, node.Source);
        writer.WriteString("entity", node.Entity);
        writer.WriteString("rows", Word(node.Rows));
        Texts(writer, "rowPath", node.RowPath);

        writer.WriteStartArray("identity");
        foreach (var part in node.Identity)
        {
            writer.WriteStartObject();
            Said(writer, "output", part.Output);
            Said(writer, "segment", part.Segment);
            Said(writer, "field", part.Field);
            Said(writer, "kind", part.Kind is { } kind ? Word(kind) : null);
            Said(writer, "entity", part.Entity);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WritePropertyName("members");
        Write(writer, node.Members);

        // What the path filters of the context leave to follow from a member of the node, where any applies.
        if (node.Paths.Count > 0)
        {
            writer.WriteStartArray("paths");
            foreach (var path in node.Paths)
            {
                writer.WriteStartObject();
                writer.WriteString("filter", path.Filter);
                Texts(writer, "remaining", path.Remaining);
                Said(writer, "inheritedFrom", path.InheritedFrom);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        writer.WriteStartArray("columns");
        foreach (var column in node.Columns)
        {
            writer.WriteStartObject();
            writer.WriteString("id", column.Id);
            Said(writer, "kind", column.Kind is { } kind ? Word(kind) : null);
            Said(writer, "entity", column.Entity);
            Texts(writer, "forms", column.Forms.Select(Word).ToArray());
            writer.WriteBoolean("nullable", column.Nullable);
            Said(writer, "path", column.Path);
            if (column.Related is { } related)
            {
                writer.WriteStartObject("related");
                writer.WriteString("through", related.Through);
                writer.WriteString("attribute", related.Attribute);
                writer.WritePropertyName("declaredBy");
                Write(writer, related.DeclaredBy);
                writer.WriteBoolean("workedOut", related.IsWorkedOut);
                writer.WritePropertyName("members");
                Write(writer, related.Members);
                writer.WriteEndObject();
            }

            if (column.Segment is { } segment)
            {
                writer.WriteStartObject("segment");
                writer.WriteString("segment", segment.Segment);
                writer.WritePropertyName("declaredBy");
                Write(writer, segment.DeclaredBy);
                writer.WriteBoolean("workedOut", segment.IsWorkedOut);
                writer.WriteEndObject();
            }

            if (column.Measure is { } measure)
            {
                writer.WritePropertyName("measure");
                Write(writer, measure);
            }

            if (column.Divide is { } parts)
            {
                writer.WriteStartArray("divide");
                foreach (var part in parts)
                {
                    Write(writer, part);
                }

                writer.WriteEndArray();
            }

            if (column.Subset is { } counted)
            {
                writer.WriteStartObject("subset");
                writer.WriteString("subset", counted.Subset);
                writer.WritePropertyName("declaredBy");
                Write(writer, counted.DeclaredBy);
                writer.WritePropertyName("members");
                Write(writer, counted.Members);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("sorts");
        foreach (var sort in node.Sorts)
        {
            writer.WriteStartObject();
            WriteSort(writer, sort);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("children");
        foreach (var child in node.Children)
        {
            writer.WriteStartObject();
            writer.WriteString("scope", Word(child.Scope));
            Said(writer, "through", child.Through);
            writer.WritePropertyName("node");
            Write(writer, child.Node);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void Write(Utf8JsonWriter writer, QueryMeasureDescription measure)
    {
        writer.WriteStartObject();
        writer.WriteString("attribute", measure.Attribute);
        writer.WriteString("scope", Word(measure.Scope));

        // A description is for a person to read: the condition is the line it is written as.
        Said(writer, "filter", measure.Filter is { } filter ? ExpressionText.Write(filter) : null);
        writer.WritePropertyName("declaredBy");
        Write(writer, measure.DeclaredBy);
        writer.WriteBoolean("workedOut", measure.IsWorkedOut);
        writer.WritePropertyName("members");
        Write(writer, measure.Members);
        writer.WriteEndObject();
    }

    private static void Write(Utf8JsonWriter writer, QueryMembers members)
    {
        writer.WriteStartObject();
        writer.WriteString("entity", members.Entity);
        if (members.Start is { } start)
        {
            writer.WriteStartObject("start");
            writer.WriteString("node", start.Node);
            writer.WriteString("through", start.Through);
            writer.WriteEndObject();
        }

        Texts(writer, "context", members.Context);
        Texts(writer, "filters", members.Filters);
        if (members.PathFilters.Count > 0)
        {
            Texts(writer, "pathFilters", members.PathFilters);
        }

        if (members.Matches.Count > 0)
        {
            writer.WriteStartArray("matches");
            foreach (var match in members.Matches)
            {
                writer.WriteStartObject();
                writer.WriteString("through", match.Through);
                Texts(writer, "filters", match.Filters);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        writer.WriteStartArray("within");
        foreach (var row in members.Within)
        {
            writer.WriteStartObject();
            writer.WriteString("node", row.Node);
            if (row.IsMember)
            {
                writer.WriteBoolean("member", true);
            }
            else
            {
                Texts(writer, "segments", row.Segments);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void Said(Utf8JsonWriter writer, string name, string? text)
    {
        if (text is not null)
        {
            writer.WriteString(name, text);
        }
    }

    private static void Texts(Utf8JsonWriter writer, string name, IReadOnlyList<string> texts)
    {
        writer.WriteStartArray(name);
        foreach (var text in texts)
        {
            writer.WriteStringValue(text);
        }

        writer.WriteEndArray();
    }
}
