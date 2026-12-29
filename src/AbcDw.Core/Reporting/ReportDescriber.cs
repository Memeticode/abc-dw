using AbcDw.Semantic;

namespace AbcDw.Reporting;

/// <summary>
/// What checks a report against a model: its queries first, each described once by the
/// semantic layer, then its parameters, each against the queries it is bound to, then its
/// elements in the order of the report, each against the query it names.
/// </summary>
/// <remarks>
/// Everything that is wrong is gathered, not only the first thing. What cannot be found is
/// told once, and what hangs on it is passed over: an element that names a query the report
/// does not have is told of that, and not of each of its columns.
/// </remarks>
internal sealed class ReportDescriber(SemanticModel model)
{
    private readonly List<ReportError> _errors = [];
    private readonly Dictionary<string, Asked> _queries = new(StringComparer.Ordinal);
    private readonly HashSet<string> _elementIds = new(StringComparer.Ordinal);
    private readonly HashSet<ReportElement> _elements = new(ReferenceEqualityComparer.Instance);
    private readonly List<(ReportError Error, IReadOnlySet<string> Queries)> _parameterFaults = [];

    /// <summary>A query of the report as its elements find it: its nodes by ID, each with the node above it. None when the query is wrong.</summary>
    private sealed record Asked(string Id, QueryNodeDescription? Root, Dictionary<string, Placed> Nodes);

    /// <summary>A node of a query, and the node it is a child of, which the root has none of.</summary>
    private sealed record Placed(QueryNodeDescription Node, QueryNodeDescription? Parent);

    /// <summary>What an element shows: an output of a node of a query.</summary>
    private sealed record Shown(string Element, string What, string Query, QueryNodeDescription Node);

    public ReportDescription Describe(ReportDefinition report)
    {
        if (report.SchemaVersion is < 1 or > ReportDefinition.CurrentSchemaVersion)
        {
            // Only the version is told of, as when such a report is read: what else it says cannot be judged by the rules of this version.
            Fail(ReportErrorCode.UnsupportedVersion, "$.schemaVersion", ReportDocument.UnsupportedVersion(report.SchemaVersion));
            return new() { Errors = _errors };
        }

        CheckId("a report", report.Id, "$.id", element: null, query: null);
        Title(report.Title, "The report", "$", element: null);
        var described = Queries(report.Queries ?? []);
        Parameters(report);
        Element(report.Root, "$.root");
        return new() { Errors = _errors, Queries = described, ParameterFaults = _parameterFaults };
    }

    // Parameters

    private void Parameters(ReportDefinition report)
    {
        var parameters = report.Parameters ?? [];
        if (parameters.Count == 0)
        {
            return;
        }

        static HashSet<string> BoundBy(ReportParameter? parameter) =>
            parameter is DateRangeParameter range
                ? new((range.Bindings ?? []).Where(binding => binding?.Query is not null).Select(binding => binding.Query), StringComparer.Ordinal)
                : [];

        if (report.SchemaVersion < 2)
        {
            Fault(
                ReportErrorCode.ParametersNotInVersion, "$.parameters", query: null, parameters.SelectMany(BoundBy).ToHashSet(StringComparer.Ordinal),
                $"The report is written in version {report.SchemaVersion} of the format, which has no parameters, and declares " +
                $"{(parameters.Count == 1 ? "one" : parameters.Count)}. A report that declares a parameter says schemaVersion 2.");
        }

        for (var at = 0; at < parameters.Count; at++)
        {
            var path = $"$.parameters[{at}]";
            if (parameters[at] is not { } parameter)
            {
                Fail(ReportErrorCode.MissingProperty, path, "A parameter of the report is missing.");
                continue;
            }

            var bound = BoundBy(parameter);
            var what = $"Parameter '{parameter.Id}'";
            if (at == 1)
            {
                Fault(
                    ReportErrorCode.TooManyParameters, path, query: null, parameters.SelectMany(BoundBy).ToHashSet(StringComparer.Ordinal),
                    $"The report declares {parameters.Count} parameters. For now a report declares one at most.");
            }

            try
            {
                DefinitionRules.CheckId("a parameter of a report", parameter.Id ?? "");
                if (parameter.Id!.Length > ReportParameter.MaxIdLength)
                {
                    Fault(
                        ReportErrorCode.InvalidId, $"{path}.id", query: null, bound,
                        $"'{parameter.Id}' cannot be the ID of a parameter of a report. The ID of a parameter is at most " +
                        $"{ReportParameter.MaxIdLength} characters: what it narrows a query by is named after it.");
                }
            }
            catch (ArgumentException refusal)
            {
                Fault(ReportErrorCode.InvalidId, $"{path}.id", query: null, bound, refusal.Message);
            }

            if (string.IsNullOrWhiteSpace(parameter.Label))
            {
                Fault(
                    ReportErrorCode.MissingLabel, $"{path}.label", query: null, bound,
                    $"{what} has no label. A label cannot be left out or blank.");
            }
            else if (Refusal("label", Lower(what), parameter.Label) is { } refusal)
            {
                Fault(ReportErrorCode.InvalidLabel, $"{path}.label", query: null, bound, refusal);
            }

            if (parameter is DateRangeParameter range)
            {
                Bindings(range, what, path);
            }
        }
    }

    private void Bindings(DateRangeParameter parameter, string what, string path)
    {
        var bindings = parameter.Bindings ?? [];
        if (bindings.Count == 0)
        {
            Fault(
                ReportErrorCode.NoBindings, $"{path}.bindings", query: null, new HashSet<string>(),
                $"{what} is bound to no query, and so narrows nothing. A parameter says at least one query it narrows, and the field it narrows it by.");
        }

        var queries = new HashSet<string>(StringComparer.Ordinal);
        for (var at = 0; at < bindings.Count; at++)
        {
            var where = $"{path}.bindings[{at}]";
            if (bindings[at] is not { } binding)
            {
                Fail(ReportErrorCode.MissingProperty, where, $"A binding of {Lower(what)} is missing.");
                continue;
            }

            var id = binding.Query;
            HashSet<string> one = id is null ? [] : [id];
            if (id is not null && !queries.Add(id))
            {
                Fault(
                    ReportErrorCode.DuplicateBinding, $"{where}.query", id, one,
                    $"{what} is bound to query '{id}' more than once. A parameter narrows a query by one field.");
                continue;
            }

            if (id is null || !_queries.TryGetValue(id, out var asked))
            {
                Fault(
                    ReportErrorCode.UnknownQuery, $"{where}.query", id, one,
                    $"{what} is bound to query '{id}', which the report does not have. " +
                    (_queries.Count == 0 ? "The report has no queries." : $"It has: {string.Join(", ", _queries.Keys)}."));
                continue;
            }

            // A query that is wrong is told of where it stands, and what is bound to it is not judged.
            if (asked.Root is not { } root)
            {
                continue;
            }

            if (Followed(root) is { } followed)
            {
                Fault(
                    ReportErrorCode.UnsupportedBindingScope, $"{where}.query", id, one,
                    $"{what} is bound to query '{id}', whose node '{followed.Node.Id}' starts from what a row leads to through field " +
                    $"'{followed.Through}'. For now a parameter narrows a query whose every node is about the members of the row above it.");
            }

            Field(binding, what, root, $"{where}.field", one);
        }
    }

    /// <summary>The first child anywhere under a node that starts from what a row leads to, and not from the members of the row.</summary>
    private static QueryChildDescription? Followed(QueryNodeDescription node) => node.Children
        .Select(child => child.Scope is QueryChildScope.ParentMembers ? Followed(child.Node) : child)
        .FirstOrDefault(found => found is not null);

    private void Field(ParameterBinding binding, string what, QueryNodeDescription root, string where, HashSet<string> one)
    {
        var field = binding.Field ?? "";
        var of = $"entity '{root.Entity}', which query '{binding.Query}' asks";
        if (model.FindBySingular(root.Entity) is not { } entity)
        {
            return;
        }

        ExpressionResult result;
        try
        {
            result = model.ResultOf(entity, new FieldExpression { Path = [field] });
        }
        catch (ArgumentException refusal)
        {
            Fault(
                ReportErrorCode.UnknownBindingField, where, binding.Query, one,
                field.Contains('.', StringComparison.Ordinal)
                    ? $"{what} is bound to '{field}', which is a way through several fields. A parameter is bound to a field of {of}, itself."
                    : $"{what} is bound to field '{field}' of {of}. {refusal.Message}");
            return;
        }

        if (result.Kind is not ValueKind.Date || result.Forms.Count > 0)
        {
            Fault(
                ReportErrorCode.IncompatibleBindingField, where, binding.Query, one,
                $"{what} is bound to field '{field}' of {of}, which is {result.InWords}. A period narrows by a field that holds one date.");
        }
    }

    /// <summary>Tells of something wrong with a parameter, and keeps which queries it keeps from being narrowed as the report says.</summary>
    private void Fault(string code, string path, string? query, IReadOnlySet<string> queries, string message)
    {
        var error = new ReportError(code, path, Element: null, query, Node: null, message);
        _errors.Add(error);
        _parameterFaults.Add((error, queries));
    }

    // Queries

    private List<ReportQueryDescription> Queries(IReadOnlyList<ReportQuery> queries)
    {
        var described = new List<ReportQueryDescription>();
        for (var at = 0; at < queries.Count; at++)
        {
            var path = $"$.queries[{at}]";
            if (queries[at] is not { } query)
            {
                Fail(ReportErrorCode.MissingProperty, path, "A query of the report is missing.");
                continue;
            }

            var id = query.Id;
            CheckId("a query of a report", id, $"{path}.id", element: null, query: id);

            // An element finds a query by its ID, so of two with the same ID it finds the first.
            var isFirst = id is not null && !_queries.ContainsKey(id);
            if (id is not null && !isFirst)
            {
                Fail(
                    ReportErrorCode.DuplicateQueryId, $"{path}.id", element: null, id, node: null,
                    $"Two queries of the report have the ID '{id}'. An element names a query by its ID, so each query has its own.");
            }

            QueryDescription? description = null;
            if (query.Query is null)
            {
                Fail(ReportErrorCode.MissingProperty, $"{path}.query", element: null, id, node: null, $"Query '{id}' of the report asks nothing.");
            }
            else
            {
                description = query.Query.Describe(model);
                foreach (var error in description.Errors)
                {
                    // The semantic layer tells where in the query. Where the query is in the report goes before it.
                    var within = error.Path.StartsWith('$') ? error.Path[1..] : $".{error.Path}";
                    Fail(error.Code, $"{path}.query{within}", element: null, id, error.Node, error.Message);
                }

                described.Add(new(id ?? "", description));
            }

            if (isFirst)
            {
                var nodes = new Dictionary<string, Placed>(StringComparer.Ordinal);
                var root = description is { IsValid: true } ? description.Root : null;
                if (root is not null)
                {
                    Index(root, parent: null, nodes);
                }

                _queries.Add(id!, new(id!, root, nodes));
            }
        }

        return described;
    }

    private static void Index(QueryNodeDescription node, QueryNodeDescription? parent, Dictionary<string, Placed> nodes)
    {
        nodes[node.Id] = new(node, parent);
        foreach (var child in node.Children)
        {
            Index(child.Node, node, nodes);
        }
    }

    // Elements

    private void Element(ReportElement? element, string path)
    {
        if (element is null)
        {
            Fail(ReportErrorCode.MissingProperty, path, "An element of the report is missing.");
            return;
        }

        var id = element.Id;
        if (!_elements.Add(element))
        {
            // The same element twice is also how an element would come to hold itself, so it is not looked into again.
            Fail(
                ReportErrorCode.DuplicateElementId, $"{path}.id", id, query: null, node: null,
                $"Element '{id}' is in the report more than once. An element is in one place.");
            return;
        }

        CheckId("an element of a report", id, $"{path}.id", id, query: null);
        if (id is not null && !_elementIds.Add(id))
        {
            Fail(
                ReportErrorCode.DuplicateElementId, $"{path}.id", id, query: null, node: null,
                $"Two elements of the report have the ID '{id}'. An element is told from every other by its ID, however deep either is.");
        }

        switch (element)
        {
            case FlowElement flow:
                Flow(flow, path);
                break;

            case MetricElement metric:
                Metric(metric, path);
                break;

            case TableElement table:
                Table(table, path);
                break;
        }
    }

    private void Flow(FlowElement flow, string path)
    {
        var children = flow.Children ?? [];
        if (children.Count == 0)
        {
            Fail(
                ReportErrorCode.NoChildren, $"{path}.children", flow.Id, query: null, node: null,
                $"Flow '{flow.Id}' holds no element. A flow holds at least one.");
        }

        for (var at = 0; at < children.Count; at++)
        {
            Element(children[at], $"{path}.children[{at}]");
        }
    }

    private void Metric(MetricElement metric, string path)
    {
        var what = $"Metric '{metric.Id}'";
        Title(metric.Title, what, path, metric.Id);
        if (Query(metric.Query, what, path, metric.Id) is not { Root: not null } asked
            || Node(asked, metric.Node, what, $"{path}.node", metric.Id) is not { } placed)
        {
            return;
        }

        var node = placed.Node;
        if (placed.Parent is not null)
        {
            Fail(
                ReportErrorCode.NodeNotRoot, $"{path}.node", metric.Id, asked.Id, node.Id,
                $"{what} shows node '{node.Id}', which is not the root of query '{asked.Id}': a row of it is under a row of node " +
                $"'{placed.Parent.Id}', and a metric is under none. A metric shows a number of the root, '{asked.Root.Id}'.");
            return;
        }

        if (node.Rows is not QueryRows.One)
        {
            Fail(
                ReportErrorCode.MetricOfManyRows, $"{path}.node", metric.Id, asked.Id, node.Id,
                $"{what} shows node '{node.Id}' of query '{asked.Id}', which gives a row for each " +
                (node.Rows is QueryRows.EachMember ? "member" : "combination of its segments") +
                ". A metric shows one number: ask it of an aggregate node with no segments.");
        }

        var shown = new Shown(metric.Id, what, asked.Id, node);
        if (Output(shown, metric.Output, $"{path}.output") is not { } column)
        {
            return;
        }

        if (column.Kind is not (ValueKind.Integer or ValueKind.Number))
        {
            Fail(
                ReportErrorCode.MetricNotNumeric, $"{path}.output", metric.Id, asked.Id, node.Id,
                $"{what} shows output '{column.Id}' of node '{node.Id}', which is {InWords(column)}. A metric shows an integer or a number.");
            return;
        }

        Format(shown, column, metric.Format, $"{path}.format");
    }

    private void Table(TableElement table, string path)
    {
        var what = $"Table '{table.Id}'";
        Title(table.Title, what, path, table.Id);
        var asked = Query(table.Query, what, path, table.Id);
        var levels = table.Levels ?? [];
        if (levels.Count == 0)
        {
            Fail(
                ReportErrorCode.NoLevels, $"{path}.levels", table.Id, asked?.Id, node: null,
                $"{what} has no level. A table has at least one, which shows the root of its query.");
        }

        // The node of the level before, when it was found. A level after one that was not is not checked against it.
        QueryNodeDescription? above = null;
        for (var at = 0; at < levels.Count; at++)
        {
            var where = $"{path}.levels[{at}]";
            if (levels[at] is not { } level)
            {
                Fail(ReportErrorCode.MissingProperty, where, table.Id, asked?.Id, node: null, $"Level {at + 1} of {Lower(what)} is missing.");
                above = null;
                continue;
            }

            var placed = asked is { Root: not null } ? Node(asked, level.Node, what, $"{where}.node", table.Id) : null;
            if (placed is not null && asked is { Root: not null })
            {
                if (at == 0 && placed.Parent is not null)
                {
                    Fail(
                        ReportErrorCode.NodeNotRoot, $"{where}.node", table.Id, asked.Id, placed.Node.Id,
                        $"The first level of {Lower(what)} shows node '{placed.Node.Id}', which is not the root of query '{asked.Id}'. " +
                        $"A table starts from the root, '{asked.Root.Id}', and each level after it shows a child of the level before.");
                }
                else if (at > 0 && above is not null && !ReferenceEquals(placed.Parent, above))
                {
                    Fail(
                        ReportErrorCode.LevelNotBelowPrevious, $"{where}.node", table.Id, asked.Id, placed.Node.Id,
                        $"Level {at + 1} of {Lower(what)} shows node '{placed.Node.Id}', which is no child of node '{above.Id}', the node " +
                        $"of the level before. Node '{placed.Node.Id}' is " +
                        (placed.Parent is { } parent ? $"a child of node '{parent.Id}'." : $"the root of query '{asked.Id}'."));
                }
            }

            above = placed?.Node;
            Columns(table, level, placed is null || asked is null ? null : new(table.Id, what, asked.Id, placed.Node), at, where);
        }
    }

    /// <summary>Checks the columns of a level: against its node when that was found, and by themselves either way.</summary>
    private void Columns(TableElement table, TableLevel level, Shown? shown, int levelAt, string path)
    {
        var columns = level.Columns ?? [];
        var element = table.Id;
        var ofLevel = $"Level {levelAt + 1} of table '{table.Id}'";
        if (columns.Count == 0)
        {
            Fail(
                ReportErrorCode.NoColumns, $"{path}.columns", element, table.Query, shown?.Node.Id,
                $"{ofLevel} has no column. A level shows at least one output of its node.");
        }

        var outputs = new HashSet<string>(StringComparer.Ordinal);
        for (var at = 0; at < columns.Count; at++)
        {
            var where = $"{path}.columns[{at}]";
            if (columns[at] is not { } column)
            {
                Fail(ReportErrorCode.MissingProperty, where, element, table.Query, shown?.Node.Id, $"Column {at + 1} of {Lower(ofLevel)} is missing.");
                continue;
            }

            var found = shown is null ? null : Output(shown, column.Output, $"{where}.output");
            if (column.Output is not null && !outputs.Add(column.Output))
            {
                Fail(
                    ReportErrorCode.DuplicateColumn, $"{where}.output", element, table.Query, shown?.Node.Id,
                    $"{ofLevel} shows output '{column.Output}' more than once. A level shows an output in one column.");
            }

            var ofColumn = $"column of output '{column.Output}' in {Lower(ofLevel)}";
            if (string.IsNullOrWhiteSpace(column.Label))
            {
                Fail(
                    ReportErrorCode.MissingLabel, $"{where}.label", element, table.Query, shown?.Node.Id,
                    $"The {ofColumn} has no label. A label cannot be left out or blank.");
            }
            else if (Refusal("label", $"the {ofColumn}", column.Label) is { } refusal)
            {
                Fail(ReportErrorCode.InvalidLabel, $"{where}.label", element, table.Query, shown?.Node.Id, refusal);
            }

            if (shown is not null && found is not null)
            {
                Format(shown, found, column.Format, $"{where}.format");
            }
        }
    }

    // What an element names

    /// <summary>The query an element names, with the fault told when the report has none of that ID.</summary>
    private Asked? Query(string? id, string what, string path, string? element)
    {
        if (id is not null && _queries.TryGetValue(id, out var asked))
        {
            return asked;
        }

        Fail(
            ReportErrorCode.UnknownQuery, $"{path}.query", element, id, node: null,
            $"{what} names query '{id}', which the report does not have. " +
            (_queries.Count == 0 ? "The report has no queries." : $"It has: {string.Join(", ", _queries.Keys)}."));
        return null;
    }

    /// <summary>The node an element names in its query, with the fault told when the query has none of that ID.</summary>
    private Placed? Node(Asked asked, string? id, string what, string where, string? element)
    {
        if (id is not null && asked.Nodes.TryGetValue(id, out var placed))
        {
            return placed;
        }

        Fail(
            ReportErrorCode.UnknownNode, where, element, asked.Id, id,
            $"{what} names node '{id}', which query '{asked.Id}' does not have. It has: {string.Join(", ", asked.Nodes.Keys)}.");
        return null;
    }

    /// <summary>
    /// The output an element shows of a node, when the node shows it and it is one value.
    /// What only tells a row from another, and is not asked for to be shown, is no output.
    /// </summary>
    private QueryColumn? Output(Shown shown, string? id, string where)
    {
        var node = shown.Node;
        if (node.Columns.FirstOrDefault(column => string.Equals(column.Id, id, StringComparison.Ordinal)) is not { } found)
        {
            Fail(
                ReportErrorCode.UnknownOutput, where, shown.Element, shown.Query, node.Id,
                $"{shown.What} shows output '{id}' of node '{node.Id}', which that node of query '{shown.Query}' does not show. " +
                $"It shows: {string.Join(", ", node.Columns.Select(column => column.Id))}.");
            return null;
        }

        if (found.Forms.Count > 0)
        {
            Fail(
                ReportErrorCode.MultiValuedOutput, where, shown.Element, shown.Query, node.Id,
                $"{shown.What} shows output '{found.Id}' of node '{node.Id}', which holds {InWords(found)} for each row. An element shows one value.");
            return null;
        }

        if (found.Kind is null)
        {
            Fail(
                ReportErrorCode.EntityOutput, where, shown.Element, shown.Query, node.Id,
                $"{shown.What} shows output '{found.Id}' of node '{node.Id}', which is a thing of {InWords(found)} and not a value. " +
                "Ask the query for one of its fields, and show that.");
            return null;
        }

        return found;
    }

    private void Format(Shown shown, QueryColumn column, ReportFormat? format, string where)
    {
        var (isFor, asked, takes) = format switch
        {
            null => (true, "", ""),
            ReportFormat.Integer => (column.Kind is ValueKind.Integer, "an integer", "An integer is shown of an integer."),
            ReportFormat.Percent => (
                column.Kind is ValueKind.Integer or ValueKind.Number, "a percentage", "A percentage is shown of a number or an integer."),
            _ => (false, $"'{format}'", "There is no such format."),
        };
        if (!isFor)
        {
            Fail(
                ReportErrorCode.IncompatibleFormat, where, shown.Element, shown.Query, shown.Node.Id,
                $"{shown.What} shows output '{column.Id}' of node '{shown.Node.Id}' as {asked}, and it is {InWords(column)}. {takes}");
        }
    }

    private void Title(string? title, string what, string path, string? element)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            Fail(
                ReportErrorCode.MissingTitle, $"{path}.title", element, query: null, node: null,
                $"{what} has no title. A title cannot be left out or blank.");
        }
        else if (Refusal("title", Lower(what), title) is { } refusal)
        {
            Fail(ReportErrorCode.InvalidTitle, $"{path}.title", element, query: null, node: null, refusal);
        }
    }

    /// <summary>Why a title or a label that says something is not one, by the rule the names of the semantic layer follow, or null when it is.</summary>
    private static string? Refusal(string what, string of, string text)
    {
        try
        {
            DefinitionRules.CheckName(what, of, text);
            return null;
        }
        catch (ArgumentException refusal)
        {
            return refusal.Message;
        }
    }

    private void CheckId(string what, string? id, string where, string? element, string? query)
    {
        try
        {
            DefinitionRules.CheckId(what, id ?? "");
        }
        catch (ArgumentException refusal)
        {
            Fail(ReportErrorCode.InvalidId, where, element, query, node: null, refusal.Message);
        }
    }

    /// <summary>What a column holds, as the semantic layer says it: <c>Text</c>, <c>List of Number</c>, <c>entity 'person'</c>.</summary>
    private static string InWords(QueryColumn column) =>
        new ExpressionResult { Kind = column.Kind, Entity = column.Entity, Forms = column.Forms }.InWords;

    private static string Lower(string what) => char.ToLowerInvariant(what[0]) + what[1..];

    private void Fail(string code, string path, string message) => Fail(code, path, element: null, query: null, node: null, message);

    private void Fail(string code, string path, string? element, string? query, string? node, string message) =>
        _errors.Add(new(code, path, element, query, node, message));
}
