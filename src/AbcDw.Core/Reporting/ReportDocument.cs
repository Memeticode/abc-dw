using System.Text.Json;
using AbcDw.Semantic;

namespace AbcDw.Reporting;

/// <summary>A report as text: the JSON it is written as, and how one is read from it.</summary>
/// <remarks>
/// <para>
/// The text is written the same way every time, so the same report always gives the same
/// text: what a report says is in one order, lists keep the order they were given, and what
/// is not said is left out. An element says its <c>kind</c>: <c>flow</c>, <c>metric</c>, or
/// <c>table</c>. A query stands in the report as the semantic layer writes one, read and
/// written by <see cref="SemanticQueryDocument"/> and by nothing here.
/// </para>
/// <para>
/// A report says the version of the format it is written in, and is read and written by
/// the rules of that version. Version 1 has no parameters. Versions 2 and 3 say their
/// <c>parameters</c>, after the title, also when there are none. In version 2 a parameter
/// is a <c>dateRange</c> and a binding says its <c>field</c>. In version 3 a parameter is a
/// <c>selection</c>, which says its <c>population</c>, or a <c>dateRange</c>, and a binding
/// says its <c>path</c> and, where the path is of more than one field, whether it asks for
/// a match, as <c>requireMatch</c>. A report is never moved from one version to another by
/// being read and written: one that was kept in version 1 is written again exactly as it
/// was.
/// </para>
/// <para>
/// Reading takes only what writing gives, and refuses the rest in place of passing over it,
/// so that nothing a report said is lost when it is read and written again. Everything that
/// is wrong with a text is told at once, each as a <see cref="ReportError"/>. Reading tells
/// that a text is a report, and no more: a report whose two elements have the same ID is
/// read. Whether it holds is told by <see cref="ReportDefinition.Describe"/>.
/// </para>
/// </remarks>
public static class ReportDocument
{
    /// <summary>Reads a report.</summary>
    /// <param name="text">The JSON.</param>
    /// <param name="errors">Everything that is wrong with the text. None when the report was read.</param>
    /// <returns>The report, or null when something is wrong with the text.</returns>
    public static ReportDefinition? Read(string text, out IReadOnlyList<ReportError> errors)
    {
        ArgumentNullException.ThrowIfNull(text);
        var reading = new Reading();
        ReportDefinition? report = null;
        try
        {
            using var document = JsonDocument.Parse(text);
            report = reading.Report(document.RootElement);
        }
        catch (JsonException refusal)
        {
            reading.Fail(ReportErrorCode.InvalidJson, "$", null, $"The text is no JSON. {refusal.Message}");
        }

        errors = reading.Errors;
        return errors.Count == 0 ? report : null;
    }

    /// <summary>What reads a text, and gathers what is wrong with it.</summary>
    private sealed class Reading
    {
        private static readonly string[] OfEveryElement = ["id", "kind"];
        private static readonly string[] OfFlow = ["children"];
        private static readonly string[] OfMetric = ["title", "query", "node", "output", "format"];
        private static readonly string[] OfTable = ["title", "query", "levels"];
        private static readonly string[] OfVersion1 = ["schemaVersion", "id", "title", "queries", "root"];
        private static readonly string[] OfLaterVersions = ["schemaVersion", "id", "title", "parameters", "queries", "root"];

        private readonly List<ReportError> _errors = [];

        public IReadOnlyList<ReportError> Errors => _errors;

        public void Fail(string code, string path, string? element, string message) =>
            _errors.Add(new(code, path, element, Query: null, Node: null, message));

        public ReportDefinition? Report(JsonElement element)
        {
            // The version is looked at first: what a report of another version says cannot be judged by this one's rules.
            int? written = element.ValueKind is JsonValueKind.Object
                && element.TryGetProperty("schemaVersion", out var version)
                && version.ValueKind is JsonValueKind.Number
                && version.TryGetInt32(out var number)
                    ? number
                    : null;
            if (written is < 1 or > ReportDefinition.CurrentSchemaVersion)
            {
                Fail(ReportErrorCode.UnsupportedVersion, "$.schemaVersion", null, UnsupportedVersion(written.Value));
                return null;
            }

            // A report whose version cannot be told is read by the rules of the latest, so that its version is what is told of.
            var said = Said(
                element, "$", null, "A report", written is 1 ? OfVersion1 : OfLaterVersions,
                name => written is 1 && name == "parameters"
                    ? "A report of version 1 of the format does not say 'parameters'. One that declares parameters says schemaVersion 2 or 3."
                    : null);
            if (said is null)
            {
                return null;
            }

            if (!said.TryGetValue("schemaVersion", out version))
            {
                Fail(ReportErrorCode.MissingProperty, "$.schemaVersion", null, "A report does not say its schemaVersion.");
            }
            else if (version.ValueKind is not JsonValueKind.Number || !version.TryGetInt32(out _))
            {
                Fail(ReportErrorCode.InvalidValue, "$.schemaVersion", null, "A report says its schemaVersion as something that is no whole number.");
            }

            var id = Text(said, "id", "$", null, "A report");
            var title = Text(said, "title", "$", null, "A report");
            var parameters = new List<ReportParameter>();
            if (written is not 1 && (written is not null || said.ContainsKey("parameters")))
            {
                foreach (var (item, at) in Items(said, "parameters", "$", null, written is null ? "A report" : $"A report of version {written} of the format"))
                {
                    if (Parameter(item, at, written ?? ReportDefinition.CurrentSchemaVersion) is { } parameter)
                    {
                        parameters.Add(parameter);
                    }
                }
            }

            var queries = new List<ReportQuery>();
            foreach (var (item, at) in Items(said, "queries", "$", null, "A report"))
            {
                if (Query(item, at) is { } query)
                {
                    queries.Add(query);
                }
            }

            ReportElement? root = null;
            if (said.TryGetValue("root", out var rootSaid))
            {
                root = Element(rootSaid, "$.root");
            }
            else
            {
                Fail(ReportErrorCode.MissingProperty, "$.root", null, "A report has no root element.");
            }

            // What cannot be read is told above, and the report is given up as a whole.
            return root is null
                ? null
                : new() { SchemaVersion = written ?? 1, Id = id ?? "", Title = title ?? "", Parameters = parameters, Queries = queries, Root = root };
        }

        /// <summary>A parameter, as the version of the format the report is written in says one.</summary>
        private ReportParameter? Parameter(JsonElement element, string path, int version)
        {
            if (element.ValueKind is not JsonValueKind.Object)
            {
                Fail(ReportErrorCode.InvalidValue, path, null, "A parameter is written as an object, with what it says between braces.");
                return null;
            }

            var id = element.TryGetProperty("id", out var named) && named.ValueKind is JsonValueKind.String ? named.GetString() : null;
            var what = id is null ? "A parameter" : $"Parameter '{id}'";
            var kinds = version < 3 ? "dateRange" : "selection, or dateRange";
            string? kindSaid = null;
            if (!element.TryGetProperty("kind", out var kind))
            {
                Fail(ReportErrorCode.MissingKind, $"{path}.kind", null, $"{what} does not say its kind: {kinds}.");
            }
            else if (kind.ValueKind is JsonValueKind.String && kind.GetString() is "dateRange" or "selection" && (version >= 3 || kind.GetString() is "dateRange"))
            {
                kindSaid = kind.GetString();
            }
            else
            {
                Fail(
                    ReportErrorCode.UnknownKind, $"{path}.kind", null,
                    version < 3 && kind.ValueKind is JsonValueKind.String && kind.GetString() is "selection"
                        ? $"{what} is a selection, which version {version} of the format does not have: a parameter is a dateRange there. A report that declares a selection says schemaVersion 3."
                        : $"{what} says a kind there is not, {kind.GetRawText()}. A parameter is a {(version < 3 ? "dateRange" : "selection or a dateRange")}.");
            }

            // What cannot be told of its kind is read as the kind that says the most, so that only its kind is told of.
            var isSelection = kindSaid is "selection" || (kindSaid is null && version >= 3 && element.TryGetProperty("population", out _));
            var said = Said(
                element, path, null, what, isSelection ? ["id", "kind", "label", "population", "bindings"] : ["id", "kind", "label", "bindings"],
                name => name == "population" ? $"{what} does not say 'population'. A selection says the population whose entities are chosen." : null)!;
            Text(said, "id", path, null, what);
            var label = Text(said, "label", path, null, what);
            var population = isSelection ? Text(said, "population", path, null, what) : null;
            var bindings = new List<ParameterBinding>();
            var ofBinding = $"A binding of {Lower(what)}";
            foreach (var (item, at) in Items(said, "bindings", path, null, what))
            {
                if (version < 3)
                {
                    if (Said(
                            item, at, null, ofBinding, ["query", "field"],
                            name => name is "path" or "requireMatch"
                                ? $"{ofBinding} does not say '{name}' in version {version} of the format, where it says: query, field. A report that binds by a path says schemaVersion 3."
                                : null) is { } binding)
                    {
                        bindings.Add(new()
                        {
                            Query = Text(binding, "query", at, null, ofBinding) ?? "",
                            Path = Text(binding, "field", at, null, ofBinding) ?? "",
                        });
                    }
                }
                else if (Said(
                             item, at, null, ofBinding, ["query", "path", "requireMatch"],
                             name => name == "field" ? $"{ofBinding} does not say 'field' in version 3 of the format. It says the way as its path: query, path, requireMatch." : null)
                         is { } binding)
                {
                    bool? requireMatch = null;
                    if (binding.TryGetValue("requireMatch", out var match))
                    {
                        if (match.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            requireMatch = match.GetBoolean();
                        }
                        else
                        {
                            Fail(
                                ReportErrorCode.InvalidValue, $"{at}.requireMatch", null,
                                $"{ofBinding} says requireMatch as something that is neither true nor false.");
                        }
                    }

                    bindings.Add(new()
                    {
                        Query = Text(binding, "query", at, null, ofBinding) ?? "",
                        Path = Text(binding, "path", at, null, ofBinding) ?? "",
                        RequireMatch = requireMatch,
                    });
                }
            }

            return kindSaid switch
            {
                "dateRange" => new DateRangeParameter { Id = id ?? "", Label = label ?? "", Bindings = bindings },
                "selection" => new SelectionParameter { Id = id ?? "", Label = label ?? "", Population = population ?? "", Bindings = bindings },
                _ => null,
            };
        }

        private ReportQuery? Query(JsonElement element, string path)
        {
            const string what = "A query of a report";
            if (Said(element, path, null, what, ["id", "query"]) is not { } said)
            {
                return null;
            }

            var id = Text(said, "id", path, null, what);
            if (!said.TryGetValue("query", out var asked))
            {
                Fail(ReportErrorCode.MissingProperty, $"{path}.query", null, $"{what} does not say its query.");
                return null;
            }

            var query = SemanticQueryDocument.ReadQuery(asked, $"{path}.query", out var errors);
            _errors.AddRange(errors.Select(error => new ReportError(error.Code, error.Path, Element: null, id, error.Node, error.Message)));
            return query is null ? null : new() { Id = id ?? "", Query = query };
        }

        private ReportElement? Element(JsonElement element, string path)
        {
            if (element.ValueKind is not JsonValueKind.Object)
            {
                Fail(ReportErrorCode.InvalidValue, path, null, "An element is written as an object, with what it says between braces.");
                return null;
            }

            // The ID is looked for first, so that whatever else is wrong can be told of the element by name.
            var id = element.TryGetProperty("id", out var named) && named.ValueKind is JsonValueKind.String ? named.GetString() : null;
            var what = id is null ? "An element" : $"Element '{id}'";

            string? kind = null;
            if (!element.TryGetProperty("kind", out var kindSaid))
            {
                Fail(ReportErrorCode.MissingKind, $"{path}.kind", id, $"{what} does not say its kind: flow, metric, or table.");
            }
            else if (kindSaid.ValueKind is JsonValueKind.String && kindSaid.GetString() is "flow" or "metric" or "table")
            {
                kind = kindSaid.GetString();
            }
            else
            {
                Fail(
                    ReportErrorCode.UnknownKind, $"{path}.kind", id,
                    $"{what} says a kind there is not, {kindSaid.GetRawText()}. An element is a flow, a metric, or a table.");
            }

            // An element of an unknown kind is read with what any kind says, so that only its kind is told of.
            string[] own = kind switch
            {
                "flow" => OfFlow,
                "metric" => OfMetric,
                "table" => OfTable,
                _ => [.. OfFlow, .. OfMetric, .. OfTable],
            };
            string[] takes = [.. OfEveryElement, .. own.Distinct()];
            var said = Said(element, path, id, what, takes, name =>
            {
                string[] sayIt = [.. new[] { ("a flow", OfFlow), ("a metric", OfMetric), ("a table", OfTable) }
                    .Where(each => each.Item2.Contains(name)).Select(each => each.Item1)];
                return sayIt.Length == 0
                    ? null
                    : $"{what} is a {kind}, and says '{name}', which only {string.Join(" or ", sayIt)} says. A {kind} says: {string.Join(", ", takes)}.";
            })!;

            Text(said, "id", path, id, what);
            switch (kind)
            {
                case "flow":
                    var children = new List<ReportElement>();
                    foreach (var (item, at) in Items(said, "children", path, id, what))
                    {
                        if (Element(item, at) is { } child)
                        {
                            children.Add(child);
                        }
                    }

                    return new FlowElement { Id = id ?? "", Children = children };

                case "metric":
                    return new MetricElement
                    {
                        Id = id ?? "",
                        Title = Text(said, "title", path, id, what) ?? "",
                        Query = Text(said, "query", path, id, what) ?? "",
                        Node = Text(said, "node", path, id, what) ?? "",
                        Output = Text(said, "output", path, id, what) ?? "",
                        Format = Format(said, path, id, what),
                    };

                case "table":
                    return new TableElement
                    {
                        Id = id ?? "",
                        Title = Text(said, "title", path, id, what) ?? "",
                        Query = Text(said, "query", path, id, what) ?? "",
                        Levels = Levels(said, path, id, what),
                    };

                default:
                    return null;
            }
        }

        private List<TableLevel> Levels(Dictionary<string, JsonElement> table, string path, string? id, string what)
        {
            var levels = new List<TableLevel>();
            var ofLevel = $"A level of {Lower(what)}";
            var ofColumn = $"A column of {Lower(what)}";
            foreach (var (item, at) in Items(table, "levels", path, id, what))
            {
                if (Said(item, at, id, ofLevel, ["node", "columns"]) is not { } level)
                {
                    continue;
                }

                var columns = new List<TableColumn>();
                var node = Text(level, "node", at, id, ofLevel);
                foreach (var (each, where) in Items(level, "columns", at, id, ofLevel))
                {
                    if (Said(each, where, id, ofColumn, ["output", "label", "format"]) is { } column)
                    {
                        columns.Add(new()
                        {
                            Output = Text(column, "output", where, id, ofColumn) ?? "",
                            Label = Text(column, "label", where, id, ofColumn) ?? "",
                            Format = Format(column, where, id, ofColumn),
                        });
                    }
                }

                levels.Add(new() { Node = node ?? "", Columns = columns });
            }

            return levels;
        }

        /// <summary>
        /// What an object says, by name. Tells of a name it does not take, and of one it says
        /// twice. Null, with the fault told, when it is no object.
        /// </summary>
        private Dictionary<string, JsonElement>? Said(
            JsonElement element, string path, string? id, string what, IReadOnlyList<string> takes, Func<string, string?>? belongsTo = null)
        {
            if (element.ValueKind is not JsonValueKind.Object)
            {
                Fail(ReportErrorCode.InvalidValue, path, id, $"{what} is written as an object, with what it says between braces.");
                return null;
            }

            var said = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var member in element.EnumerateObject())
            {
                if (!takes.Contains(member.Name))
                {
                    Fail(
                        ReportErrorCode.UnknownProperty, $"{path}.{member.Name}", id,
                        belongsTo?.Invoke(member.Name) ?? $"{what} does not say '{member.Name}'. It says: {string.Join(", ", takes)}.");
                }
                else if (!said.TryAdd(member.Name, member.Value))
                {
                    Fail(ReportErrorCode.DuplicateProperty, $"{path}.{member.Name}", id, $"{what} says '{member.Name}' more than once.");
                }
            }

            return said;
        }

        /// <summary>A text an object has to say under a name, or null with the fault told when it says none or something else.</summary>
        private string? Text(Dictionary<string, JsonElement> said, string name, string path, string? id, string what)
        {
            if (!said.TryGetValue(name, out var element))
            {
                Fail(ReportErrorCode.MissingProperty, $"{path}.{name}", id, $"{what} does not say its {name}.");
                return null;
            }

            if (element.ValueKind is JsonValueKind.String)
            {
                return element.GetString();
            }

            Fail(ReportErrorCode.InvalidValue, $"{path}.{name}", id, $"{what} says its {name} as something that is no text.");
            return null;
        }

        /// <summary>The items of a list an object has to say under a name, each with its path. None, with the fault told, when it says no such list.</summary>
        private IEnumerable<(JsonElement Item, string Path)> Items(Dictionary<string, JsonElement> said, string name, string path, string? id, string what)
        {
            if (!said.TryGetValue(name, out var element))
            {
                Fail(ReportErrorCode.MissingProperty, $"{path}.{name}", id, $"{what} does not say its {name}.");
                return [];
            }

            if (element.ValueKind is not JsonValueKind.Array)
            {
                Fail(ReportErrorCode.InvalidValue, $"{path}.{name}", id, $"{what} says its {name} as something that is no list.");
                return [];
            }

            return element.EnumerateArray().Select((item, at) => (item, $"{path}.{name}[{at}]")).ToArray();
        }

        /// <summary>The format an object says, or null when it says none, with the fault told when it says one there is not.</summary>
        private ReportFormat? Format(Dictionary<string, JsonElement> said, string path, string? id, string what)
        {
            if (!said.TryGetValue("format", out var element))
            {
                return null;
            }

            switch (element.ValueKind is JsonValueKind.String ? element.GetString() : null)
            {
                case "integer":
                    return ReportFormat.Integer;

                case "percent":
                    return ReportFormat.Percent;

                default:
                    Fail(
                        ReportErrorCode.UnknownFormat, $"{path}.format", id,
                        $"{what} says a format there is not, {element.GetRawText()}. A format is integer, or percent. For neither, leave it out.");
                    return null;
            }
        }

        private static string Lower(string what) => char.ToLowerInvariant(what[0]) + what[1..];
    }

    /// <summary>What is said of a report that is written in a version of the format this code does not read.</summary>
    internal static string UnsupportedVersion(int version) =>
        $"The report is written in version {version} of the format. This code reads versions 1 to {ReportDefinition.CurrentSchemaVersion}.";

    /// <summary>Writes a report as it is, whether it holds or not.</summary>
    /// <param name="report">The report.</param>
    public static string Write(ReportDefinition report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return SemanticQueryDocument.Written(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", report.SchemaVersion);
            writer.WriteString("id", report.Id);
            writer.WriteString("title", report.Title);

            // Version 1 says no parameters. They are written all the same when such a report has some, so that nothing it
            // holds is lost: it is then no report that is read back. The same goes for what a version does not say of a
            // parameter: a selection, or whether a match is asked for, in version 2.
            if (report.SchemaVersion >= 2 || report.Parameters is { Count: > 0 })
            {
                writer.WriteStartArray("parameters");
                foreach (var parameter in report.Parameters ?? [])
                {
                    writer.WriteStartObject();
                    writer.WriteString("id", parameter.Id);
                    writer.WriteString("kind", parameter is SelectionParameter ? "selection" : "dateRange");
                    writer.WriteString("label", parameter.Label);
                    if (parameter is SelectionParameter selection)
                    {
                        writer.WriteString("population", selection.Population);
                    }

                    writer.WriteStartArray("bindings");
                    foreach (var binding in parameter.Bindings ?? [])
                    {
                        writer.WriteStartObject();
                        writer.WriteString("query", binding.Query);
                        writer.WriteString(report.SchemaVersion >= 3 ? "path" : "field", binding.Path);

                        // In version 3 a path of more than one field always says whether it asks for a match: what is not said is true.
                        if (binding.RequireMatch is { } said)
                        {
                            writer.WriteBoolean("requireMatch", said);
                        }
                        else if (report.SchemaVersion >= 3 && binding.Steps.Length > 1)
                        {
                            writer.WriteBoolean("requireMatch", true);
                        }

                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            writer.WriteStartArray("queries");
            foreach (var query in report.Queries)
            {
                writer.WriteStartObject();
                writer.WriteString("id", query.Id);
                writer.WritePropertyName("query");
                SemanticQueryDocument.Write(writer, query.Query);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WritePropertyName("root");
            Write(writer, report.Root);
            writer.WriteEndObject();
        });
    }

    private static void Write(Utf8JsonWriter writer, ReportElement element)
    {
        writer.WriteStartObject();
        writer.WriteString("id", element.Id);
        switch (element)
        {
            case FlowElement flow:
                writer.WriteString("kind", "flow");
                writer.WriteStartArray("children");
                foreach (var child in flow.Children)
                {
                    Write(writer, child);
                }

                writer.WriteEndArray();
                break;

            case MetricElement metric:
                writer.WriteString("kind", "metric");
                writer.WriteString("title", metric.Title);
                writer.WriteString("query", metric.Query);
                writer.WriteString("node", metric.Node);
                writer.WriteString("output", metric.Output);
                Write(writer, metric.Format);
                break;

            case TableElement table:
                writer.WriteString("kind", "table");
                writer.WriteString("title", table.Title);
                writer.WriteString("query", table.Query);
                writer.WriteStartArray("levels");
                foreach (var level in table.Levels)
                {
                    writer.WriteStartObject();
                    writer.WriteString("node", level.Node);
                    writer.WriteStartArray("columns");
                    foreach (var column in level.Columns)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("output", column.Output);
                        writer.WriteString("label", column.Label);
                        Write(writer, column.Format);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                break;
        }

        writer.WriteEndObject();
    }

    private static void Write(Utf8JsonWriter writer, ReportFormat? format)
    {
        if (format is { } said)
        {
            writer.WriteString("format", JsonNamingPolicy.CamelCase.ConvertName(said.ToString()));
        }
    }
}
