using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AbcDw.Semantic;

namespace AbcDw.Server;

/// <summary>
/// A page of a query as JSON, and the rows a page is asked under as they come back from a
/// client that was given them in an earlier page.
/// </summary>
/// <remarks>
/// What tells a row from another travels with the row as its <c>identity</c>, whole, and is
/// sent back as it was given to ask for the rows under that row. A whole number or a decimal
/// is written as text there, as everywhere in the API, so that no digit is lost on the way,
/// and is read back as the kind of value the query says that part is.
/// </remarks>
internal static class QueryPageJson
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>
    /// A page that was read. It says how many rows there are in all only when that was
    /// counted. A column that holds an entity whose population names a field to stand for it says
    /// so as <c>representation</c>, with why it is not read where it is not, and a row then
    /// has what stands for each such entity under <c>shown</c>, beside its key under <c>values</c>.
    /// </summary>
    public static JsonObject Write(QueryPage page)
    {
        var written = WriteRows(page);
        foreach (var stands in page.Representations)
        {
            var column = written["columns"]!.AsArray().First(each => each!["id"]!.GetValue<string>() == stands.Output)!;
            var said = new JsonObject { ["entity"] = stands.Entity, ["field"] = stands.Field };
            if (stands.Kind is { } kind)
            {
                said["kind"] = Word(kind);
            }

            if (stands.NotShown is { } why)
            {
                said["notShown"] = why;
            }

            column["representation"] = said;
        }

        if (page.Representations.Any(stands => stands.NotShown is null))
        {
            foreach (var (row, at) in page.Rows.Select((row, at) => (row, at)))
            {
                written["rows"]![at]!["shown"] = Values(row.Shown);
            }
        }

        if (page.Total is { } total)
        {
            written["total"] = total;
        }

        return written;
    }

    private static JsonObject WriteRows(QueryPage page) => new()
    {
        ["node"] = page.Node,
        ["columns"] = new JsonArray(page.Columns
            .Select(column => (JsonNode)new JsonObject
            {
                ["id"] = column.Id,
                ["kind"] = column.Kind is { } kind ? Word(kind) : null,
                ["nullable"] = column.Nullable,
            })
            .ToArray()),
        ["rows"] = new JsonArray(page.Rows
            .Select(row => (JsonNode)new JsonObject { ["identity"] = Values(row.Identity), ["values"] = Values(row.Values) })
            .ToArray()),
        ["children"] = new JsonArray(page.Children
            .Select(child => (JsonNode)new JsonObject
            {
                ["node"] = child.Node,
                ["scope"] = Word(child.Scope),
                ["through"] = child.Through,
            })
            .ToArray()),
        ["offset"] = page.Offset,
        ["limit"] = page.Limit,
        ["hasMore"] = page.HasMore,
        ["version"] = page.Version,
    };

    /// <summary>
    /// Why a page was not read, as the extra fields of a problem: its <c>code</c>, and what
    /// is wrong with the query or what is in the way between it and the data.
    /// </summary>
    /// <param name="failure">Why.</param>
    /// <param name="withPhysical">Whether tables and columns are named, which is for those who may know where data is kept.</param>
    public static Dictionary<string, object?> Write(QueryPageFailure failure, bool withPhysical)
    {
        var fields = new Dictionary<string, object?> { ["code"] = failure.Code };
        if (failure.Errors.Count > 0)
        {
            fields["errors"] = failure.Errors.Select(error => new { code = error.Code, path = error.Path, node = error.Node, message = error.Message });
        }

        if (failure.Diagnostics.Count > 0)
        {
            fields["diagnostics"] = failure.Diagnostics.Select(diagnostic => new
            {
                code = diagnostic.Code,
                path = diagnostic.Path,
                node = diagnostic.Node,
                reference = diagnostic.Reference,
                message = diagnostic.Message,
                physical = withPhysical ? diagnostic.Physical : null,
            });
        }

        if (withPhysical && failure.Physical is { } physical)
        {
            fields["physical"] = physical;
        }

        return fields;
    }

    /// <summary>
    /// The rows a page is asked under, read from what a client sends: a list of
    /// <c>{"node": …, "identity": {…}}</c>, each identity as a page gave it.
    /// </summary>
    /// <param name="ancestors">What was sent, or nothing for a page under no row.</param>
    /// <param name="description">The description of the query, which says the kind of each part of an identity. Null when the query is wrong.</param>
    /// <remarks>
    /// A part is read as the kind the query says it is. What is not written as that kind is
    /// passed on as what it is, which is no value of any kind, and reading the page then says
    /// that the rows are not the rows the node is under: the query is the judge of a path,
    /// not this.
    /// </remarks>
    /// <exception cref="ArgumentException">What was sent is not a list of such rows.</exception>
    public static IReadOnlyList<QueryRowKey> ReadAncestors(JsonElement? ancestors, QueryNodeDescription? description)
    {
        if (ancestors is not { } given || given.ValueKind is JsonValueKind.Null)
        {
            return [];
        }

        const string shape = "The rows a page is asked under are a list, each written as {\"node\": \"…\", \"identity\": {…}} with the identity a page gave the row.";
        if (given.ValueKind is not JsonValueKind.Array)
        {
            throw new ArgumentException(shape);
        }

        var keys = new List<QueryRowKey>();
        foreach (var row in given.EnumerateArray())
        {
            if (row.ValueKind is not JsonValueKind.Object
                || !row.TryGetProperty("node", out var node) || node.ValueKind is not JsonValueKind.String
                || !row.TryGetProperty("identity", out var identity) || identity.ValueKind is not JsonValueKind.Object
                || row.EnumerateObject().Count() != 2)
            {
                throw new ArgumentException(shape);
            }

            var kinds = (Find(description, node.GetString()!)?.Identity ?? [])
                .Where(part => (part.Segment ?? part.Field) is not null)
                .ToDictionary(part => (part.Segment ?? part.Field)!, part => part.Kind, StringComparer.Ordinal);
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var part in identity.EnumerateObject())
            {
                values[part.Name] = Value(part.Value, kinds.GetValueOrDefault(part.Name));
            }

            keys.Add(new(node.GetString()!, values));
        }

        return keys;
    }

    private static QueryNodeDescription? Find(QueryNodeDescription? node, string id) =>
        node is null || node.Id == id ? node : node.Children.Select(child => Find(child.Node, id)).FirstOrDefault(found => found is not null);

    /// <summary>A part of an identity as the kind of value it is, or as it came when it is not written as one.</summary>
    private static object? Value(JsonElement json, ValueKind? kind)
    {
        var text = json.ValueKind switch
        {
            JsonValueKind.String => json.GetString(),
            JsonValueKind.Number => json.GetRawText(),
            _ => null,
        };
        return (json.ValueKind, kind) switch
        {
            (JsonValueKind.Null, _) => null,
            (JsonValueKind.True or JsonValueKind.False, _) => json.GetBoolean(),
            (_, ValueKind.Integer) when long.TryParse(text, NumberStyles.AllowLeadingSign, Invariant, out var whole) => whole,
            (_, ValueKind.Number) when decimal.TryParse(text, NumberStyles.Number, Invariant, out var number) => number,
            (JsonValueKind.String, ValueKind.Date) when DateOnly.TryParseExact(text, "yyyy-MM-dd", Invariant, DateTimeStyles.None, out var date) => date,
            (JsonValueKind.String, ValueKind.DateTime) when DateTime.TryParse(text, Invariant, DateTimeStyles.RoundtripKind, out var moment) => moment,
            (JsonValueKind.String, ValueKind.Text or null) => text,

            // Nothing a part of an identity can be: the query says so when the page is read.
            _ => json.Clone(),
        };
    }

    private static JsonObject Values(IReadOnlyDictionary<string, object?> values) =>
        new(values.Select(pair => KeyValuePair.Create(pair.Key, SqlValueJson.ToJson(pair.Value))));

    private static string Word<TEnum>(TEnum value) where TEnum : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
}
