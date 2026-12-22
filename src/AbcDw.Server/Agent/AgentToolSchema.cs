using System.Text.Json.Nodes;

namespace AbcDw.Server;

/// <summary>
/// What a tool of the agent takes, said piece by piece: the JSON Schema of its input is put
/// together from these, so that the tools of every feature say a text, a list, or a page of
/// rows the same way.
/// </summary>
internal static class AgentToolSchema
{
    /// <summary>The most rows one call of a tool reads.</summary>
    public const int MaxRows = 100;

    /// <summary>
    /// How the agent is to write SQL that it gives a tool: over lines, as the page lays SQL out
    /// when it is asked to, since what is registered is kept as it was written and read by people.
    /// </summary>
    public const string SqlLayoutNote =
        "Write the SQL laid out over lines, never as one long line: each clause keyword (SELECT, FROM, WHERE, GROUP BY, " +
        "HAVING, ORDER BY) on a line of its own, what belongs to it on the lines under it, indented by two spaces, one " +
        "column or condition to a line, each JOIN on a line of its own under FROM, and keywords in capitals. It is " +
        "kept as you write it, and people read and edit it afterwards.";

    public static JsonObject Text(string description) => new() { ["type"] = "string", ["description"] = description };

    public static JsonObject Flag(string description) => new() { ["type"] = "boolean", ["description"] = description };

    public static JsonObject Whole(string description, int? least = null, int? most = null)
    {
        var number = new JsonObject { ["type"] = "integer", ["description"] = description };
        if (least is not null)
        {
            number["minimum"] = least;
        }

        if (most is not null)
        {
            number["maximum"] = most;
        }

        return number;
    }

    public static JsonObject OneOf(string description, IEnumerable<string> values) => new()
    {
        ["type"] = "string",
        ["enum"] = new JsonArray(values.Select(value => (JsonNode?)value).ToArray()),
        ["description"] = description,
    };

    public static JsonObject ListOf(JsonObject items, string description) =>
        new() { ["type"] = "array", ["items"] = items, ["description"] = description };

    public static JsonObject Texts(string description) => ListOf(new JsonObject { ["type"] = "string" }, description);

    /// <summary>An object with the properties given, and no others.</summary>
    public static JsonObject Thing(string? description, (string Name, JsonObject Schema)[] properties, params string[] required)
    {
        var thing = new JsonObject { ["type"] = "object" };
        if (description is not null)
        {
            thing["description"] = description;
        }

        thing["properties"] = new JsonObject(properties.Select(property => KeyValuePair.Create(property.Name, (JsonNode?)property.Schema)));
        if (required.Length > 0)
        {
            thing["required"] = new JsonArray(required.Select(name => (JsonNode?)name).ToArray());
        }

        thing["additionalProperties"] = false;
        return thing;
    }

    /// <summary>What a tool takes: an object with the properties given, as the text a binding holds.</summary>
    public static string Takes((string Name, JsonObject Schema)[] properties, params string[] required) =>
        Thing(null, properties, required).ToJsonString();

    /// <summary>How many rows a tool that reads a page of them is to read.</summary>
    public static (string, JsonObject) Limit => ("limit", Whole("How many to read at most. 50 when left out.", 1, MaxRows));

    /// <summary>How many rows such a tool is to skip.</summary>
    public static (string, JsonObject) Offset => ("offset", Whole("How many to skip, to read a later page. 0 when left out.", 0));
}
