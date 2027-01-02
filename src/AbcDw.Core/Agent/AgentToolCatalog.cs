using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// The tools the agent has in a deployment, and the two a provider is sent in their place:
/// one that lists them, and one that uses one of them.
/// </summary>
/// <remarks>
/// <para>
/// A provider is always sent the same two tools, <see cref="ListTool"/> and
/// <see cref="UseTool"/>, whatever the catalogue holds. The agent asks the first what it can
/// do for the user it is talking with, and runs what it finds through the second. So what a
/// provider is sent of tools never changes: not when a version of AbcDw adds a tool, and not
/// with the role of the user. That matters beyond tidiness, since a provider may hold what it
/// remembers of a chat to the tools the chat began with.
/// </para>
/// <para>
/// What is listed for a user is what their role may use, and nothing else is run for them.
/// The catalogue is not what guards the deployment, though: whatever runs a tool, an
/// <see cref="IAgentToolRunner"/>, holds the user to what they may do, as it would be held
/// had they asked themselves.
/// </para>
/// </remarks>
public sealed partial class AgentToolCatalog
{
    /// <summary>The name of the tool that lists the tools of the catalogue.</summary>
    public const string ListTool = "list_tools";

    /// <summary>The name of the tool that uses a tool of the catalogue.</summary>
    public const string UseTool = "use_tool";

    private readonly IReadOnlyList<AgentToolArea> _areas;
    private readonly IReadOnlyList<AgentToolEntry> _entries;

    /// <param name="areas">The areas the tools fall into, in the order they are listed.</param>
    /// <param name="entries">The tools, each in one of the areas, in the order they are listed.</param>
    /// <exception cref="ArgumentException">
    /// An area or a tool breaks a rule of its own, two have the same name, a tool is in no
    /// area, or a tool is named as one of the two a provider is sent.
    /// </exception>
    public AgentToolCatalog(IReadOnlyList<AgentToolArea> areas, IReadOnlyList<AgentToolEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(areas);
        ArgumentNullException.ThrowIfNull(entries);
        foreach (var area in areas)
        {
            area.Check();
        }

        foreach (var entry in entries)
        {
            entry.Check();
            if (areas.All(area => area.Name != entry.Area))
            {
                throw new ArgumentException($"The tool '{entry.Name}' is in the area '{entry.Area}', which there is none of.");
            }

            if (entry.Name is ListTool or UseTool)
            {
                throw new ArgumentException($"'{entry.Name}' is one of the two tools a provider is sent, and no tool of the catalogue.");
            }
        }

        if (entries.GroupBy(entry => entry.Name).FirstOrDefault(group => group.Count() > 1) is { } twice)
        {
            throw new ArgumentException($"Two tools are named '{twice.Key}'. Each tool has a name of its own.");
        }

        if (areas.GroupBy(area => area.Name).FirstOrDefault(group => group.Count() > 1) is { } same)
        {
            throw new ArgumentException($"Two areas are named '{same.Key}'. Each area has a name of its own.");
        }

        _areas = areas;
        _entries = entries;
    }

    /// <summary>The two tools a provider is sent, which are the same for every chat.</summary>
    public static IReadOnlyList<AgentTool> Tools { get; } =
    [
        new AgentTool
        {
            Name = ListTool,
            Description =
                "Lists what you can do in this deployment of AbcDw for the person you are talking with: the tools their " +
                "role lets you use, by area. Call it without an area to see the areas and the name of each tool with a " +
                "line on what it does. Call it with an area to see what each tool of that area takes as its input, " +
                "which you need before you use one. Tools are used with use_tool. A tool marked \"changes\" changes " +
                "something. In a chat in manual mode it is not carried out for you: using it puts the change to the " +
                "person, who confirms or dismisses it. In a chat in auto mode it is carried out at once. What is listed " +
                "is all there is: if nothing listed does what is asked, say so.",
            InputSchema =
                """{"type":"object","properties":{"area":{"type":"string","description":"The name of an area, to see its tools in full. Left out, every area is listed with the names of its tools."}},"additionalProperties":false}""",
        },
        new AgentTool
        {
            Name = UseTool,
            Description =
                "Uses one of the tools that list_tools lists, by its name, with the input that tool takes. It runs as the " +
                "person you are talking with, so it reads what they may read and nothing more. The result is what the " +
                "deployment answered, as JSON, or says what was wrong with the call so that you can correct it. For a " +
                "tool that changes something, the result says whether the change was proposed or made. Proposed, " +
                "which is what happens in manual mode, it says what the change would do: nothing is changed until the " +
                "person confirms, and you are told what they decided. Made, which is what happens in auto mode, it " +
                "says what the deployment answered.",
            InputSchema =
                """{"type":"object","properties":{"tool":{"type":"string","description":"The name of the tool, as list_tools gives it."},"input":{"type":"object","description":"What the tool takes, as list_tools describes it for the tool's area. Left out for a tool that takes nothing."},"why":{"type":"string","description":"For a tool that changes something: why the change is made, in a sentence. In auto mode it is kept in the history of what is changed. Left out for a tool that reads."}},"required":["tool"],"additionalProperties":false}""",
        },
    ];

    /// <summary>The tools a user of a role may use, in the order they are listed.</summary>
    public IReadOnlyList<AgentToolEntry> For(UserRole role) => _entries.Where(entry => entry.Role <= role).ToArray();

    /// <summary>The areas in which a user of a role has a tool, in the order they are listed.</summary>
    public IReadOnlyList<AgentToolArea> AreasFor(UserRole role) =>
        _areas.Where(area => _entries.Any(entry => entry.Area == area.Name && entry.Role <= role)).ToArray();

    /// <summary>
    /// What a call of one of the two tools is about, for whoever shows the chat: the tool of
    /// the catalogue it uses, when it uses one that there is, and the input it gives it.
    /// </summary>
    public AgentToolUse Describe(AgentToolCall call)
    {
        ArgumentNullException.ThrowIfNull(call);

        // A tool of the catalogue that was called by its own name is a use of it, as RunAsync takes it.
        if (_entries.FirstOrDefault(entry => entry.Name == call.Tool) is { } direct)
        {
            return new AgentToolUse(direct.Name, direct, call.Input);
        }

        if (call.Tool != UseTool || !TryReadInput(call.Input, out var input))
        {
            return new AgentToolUse(call.Tool, null, call.Input);
        }

        var name = input["tool"] is JsonValue named && named.TryGetValue<string>(out var text) ? text : null;
        return new AgentToolUse(
            name ?? call.Tool,
            _entries.FirstOrDefault(entry => entry.Name == name),
            (input["input"] as JsonObject)?.ToJsonString() ?? "{}");
    }

    /// <summary>
    /// Answers a call of one of the two tools for a user of a role. A call that cannot be
    /// answered is answered with what was wrong with it, for the agent to read: nothing is thrown.
    /// </summary>
    /// <param name="call">The call the agent made.</param>
    /// <param name="role">The role of the user whose chat it is.</param>
    /// <param name="runner">What runs a tool of the catalogue for that user.</param>
    /// <param name="cancellationToken">Stops the call.</param>
    public async Task<AgentToolResult> RunAsync(
        AgentToolCall call, UserRole role, IAgentToolRunner runner, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(runner);
        if (!TryReadInput(call.Input, out var input))
        {
            return Wrong(call, "The input of a call is a JSON object.");
        }

        switch (call.Tool)
        {
            case ListTool:
                var area = AreaAsked(input, out var asked);
                return area is not null && AreasFor(role).All(each => each.Name != area)
                    ? Wrong(call, $"There is no area '{asked}'. The areas are: {string.Join(", ", AreasFor(role).Select(each => each.Name))}.")
                    : new AgentToolResult(call.Id, List(role, area));

            case UseTool:
                if (input["tool"] is not JsonValue toolName || !toolName.TryGetValue<string>(out var name))
                {
                    return Wrong(call, "Say which tool to use, as \"tool\": the name list_tools gives it.");
                }

                // A tool the user's role may not use is, to the agent, a tool that is not there.
                if (For(role).FirstOrDefault(entry => entry.Name == name) is not { } tool)
                {
                    return Wrong(call, $"There is no tool '{name}'. Call list_tools for the tools there are.");
                }

                var given = input["input"];
                if (given is not null and not JsonObject)
                {
                    return Wrong(call, $"The input of the tool '{name}' is a JSON object.");
                }

                var why = input["why"] is JsonValue reason && reason.TryGetValue<string>(out var said) ? said : null;
                return await UseAsync(call, tool, (JsonObject?)given ?? [], why, runner, cancellationToken).ConfigureAwait(false);

            default:
                // A tool of the catalogue that is called by its own name, and not through the tool
                // that uses one, is used all the same: what was meant is plain, and holding the
                // agent to the form would cost a round and gain nothing.
                return For(role).FirstOrDefault(entry => entry.Name == call.Tool) is { } direct
                    ? await UseAsync(call, direct, input, null, runner, cancellationToken).ConfigureAwait(false)
                    : Wrong(call, $"There is no tool '{call.Tool}'. You have two: {ListTool}, and {UseTool} for what it lists.");
        }
    }

    private static async Task<AgentToolResult> UseAsync(
        AgentToolCall call, AgentToolEntry tool, JsonObject input, string? why, IAgentToolRunner runner, CancellationToken cancellationToken)
    {
        if (tool.WhatIsWrongWith(input) is { } wrong)
        {
            return Wrong(call, wrong);
        }

        var outcome = await runner.RunAsync(tool, input.ToJsonString(), why, cancellationToken).ConfigureAwait(false);
        return new AgentToolResult(call.Id, outcome.Content, outcome.IsError)
        {
            IsProposal = outcome.IsProposal,
            IsChange = outcome.IsChange,
        };
    }

    /// <summary>
    /// Which of the listings a chat holds are no longer what is listed for a user of a role:
    /// the name of every area the chat listed in full whose tools are listed otherwise now or
    /// are no longer there, and null among them, first, where the list of the areas with the
    /// names of their tools is another now. None where the chat listed nothing, or everything
    /// it listed still holds.
    /// </summary>
    /// <remarks>
    /// A chat lists its tools when it first needs them and goes by what it read from then on,
    /// for as long as it lasts. What is listed is what this version of AbcDw has for the role
    /// the user has now, so a listing in a chat stops holding when AbcDw is updated, and when
    /// its user is given another role. Nothing else tells the agent: it would go on saying
    /// that something cannot be done which can be by now. Of each listing the last one counts,
    /// and one that was answered as wrong counts for nothing.
    /// </remarks>
    /// <param name="role">The role the user whose chat it is has now.</param>
    /// <param name="messages">The messages of the chat that the agent is held to have read, in the order they were said.</param>
    public IReadOnlyList<string?> ListedOtherwise(UserRole role, IEnumerable<AgentMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);

        // What each listing was asked of, by the ID of its call, and what the last listing of each was answered with.
        // The list of all areas is kept under no name, which no area has.
        const string all = "";
        var asked = new Dictionary<string, string>(StringComparer.Ordinal);
        var read = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in messages.SelectMany(message => message.Parts))
        {
            switch (part)
            {
                case AgentToolCall { Tool: ListTool } call when TryReadInput(call.Input, out var input):
                    asked[call.Id] = AreaAsked(input, out _) ?? all;
                    break;
                case AgentToolCall call:
                    // An ID that a provider gave a listing is the ID of this call from here on.
                    asked.Remove(call.Id);
                    break;
                case AgentToolResult { IsError: false } result when asked.TryGetValue(result.CallId, out var of):
                    read[of] = result.Content;
                    break;
            }
        }

        var mine = AreasFor(role).Select(area => area.Name).ToArray();
        var otherwise = new List<string?>();
        if (read.TryGetValue(all, out var listed) && listed != List(role))
        {
            otherwise.Add(null);
        }

        // The areas there are, in the order they are listed, and after them those that are no longer there.
        otherwise.AddRange(mine.Where(area => read.TryGetValue(area, out var then) && then != List(role, area)));
        otherwise.AddRange(read.Keys.Where(area => area != all && !mine.Contains(area)).Order(StringComparer.Ordinal));
        return otherwise;
    }

    /// <summary>
    /// The area a call of the tool that lists asks for, as it is meant: "Reference data" is
    /// reference_data. Null for a call that names none, which asks for all of them.
    /// </summary>
    /// <param name="input">What the tool was called with.</param>
    /// <param name="asWritten">The area as the call wrote it, for saying that there is none of the name.</param>
    private static string? AreaAsked(JsonObject input, out string? asWritten)
    {
        asWritten = input["area"] is JsonValue named && named.TryGetValue<string>(out var text) ? text : null;
        return asWritten?.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
    }

    /// <summary>What the tool that lists says for a user of a role: every area with the names of its tools, or one area in full.</summary>
    public string List(UserRole role, string? area = null)
    {
        var mine = For(role);
        if (area is null)
        {
            return new JsonObject
            {
                ["areas"] = new JsonArray(AreasFor(role)
                    .Select(each => (JsonNode)new JsonObject
                    {
                        ["area"] = each.Name,
                        ["about"] = each.About,
                        ["tools"] = new JsonArray(mine
                            .Where(entry => entry.Area == each.Name)
                            .Select(entry =>
                            {
                                var tool = new JsonObject { ["name"] = entry.Name, ["does"] = entry.Summary };
                                if (entry.Changes)
                                {
                                    tool["changes"] = true;
                                }

                                return (JsonNode)tool;
                            })
                            .ToArray()),
                    })
                    .ToArray()),
                ["next"] = $"Call {ListTool} with an area to see what each of its tools takes, then {UseTool}.",
            }.ToJsonString(ListFormat);
        }

        var listed = _areas.First(each => each.Name == area);
        return new JsonObject
        {
            ["area"] = listed.Name,
            ["about"] = listed.About,
            ["tools"] = new JsonArray(mine
                .Where(entry => entry.Area == listed.Name)
                .Select(entry =>
                {
                    var tool = new JsonObject { ["name"] = entry.Name, ["does"] = entry.Summary };
                    if (entry.Changes)
                    {
                        tool["changes"] = true;
                    }

                    if (entry.Details is not null)
                    {
                        tool["how"] = entry.Details;
                    }

                    tool["input"] = JsonNode.Parse(entry.InputSchema);
                    return (JsonNode)tool;
                })
                .ToArray()),
        }.ToJsonString(ListFormat);
    }

    // What is listed is read by a model: no escaping beyond what JSON needs, so that a quote in a description stays a quote.
    private static readonly JsonSerializerOptions ListFormat = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static AgentToolResult Wrong(AgentToolCall call, string why) => new(call.Id, why, IsError: true);

    private static bool TryReadInput(string json, out JsonObject input)
    {
        input = [];
        try
        {
            if (JsonNode.Parse(json) is JsonObject read)
            {
                input = read;
                return true;
            }
        }
        catch (JsonException)
        {
            // Not JSON at all, which is said the same way as JSON that is no object.
        }

        return false;
    }

    [GeneratedRegex(@"^[a-z][a-z0-9_]*\z")]
    internal static partial Regex NamePattern();
}

/// <summary>An area the tools of a catalogue fall into, such as reference data.</summary>
/// <param name="Name">What the area is called where a tool names it: lower-case letters, digits, and underscores, after a letter.</param>
/// <param name="About">What the area is about, in a sentence, for the agent to read.</param>
public sealed record AgentToolArea(string Name, string About)
{
    internal void Check()
    {
        if (Name is null || !AgentToolCatalog.NamePattern().IsMatch(Name))
        {
            throw new ArgumentException($"'{Name}' is not the name of an area: lower-case letters, digits, and underscores, after a letter.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(About);
    }
}

/// <summary>A tool of a catalogue: something the agent can do in the deployment for a user whose role allows it.</summary>
public sealed record AgentToolEntry
{
    /// <summary>What the tool is called, by the rule a name of an <see cref="AgentTool"/> follows.</summary>
    public required string Name { get; init; }

    /// <summary>The area the tool is in, by its name.</summary>
    public required string Area { get; init; }

    /// <summary>What the tool does, in a line, which is what is listed where the tools are only named.</summary>
    public required string Summary { get; init; }

    /// <summary>What more there is to know to use the tool well, such as how a filter is written. Null when the summary says it all.</summary>
    public string? Details { get; init; }

    /// <summary>What the tool takes, as a JSON Schema of an object, as text.</summary>
    public required string InputSchema { get; init; }

    /// <summary>The least role a user has for whom the tool is used, and to whom it is listed.</summary>
    public required UserRole Role { get; init; }

    /// <summary>
    /// Whether the tool changes something. In a chat in manual mode such a tool is not run for
    /// the agent: its use is put to the user as a proposal, which they confirm or dismiss. In a
    /// chat in auto mode it is run at once, as the user.
    /// </summary>
    public bool Changes { get; init; }

    internal void Check()
    {
        AgentTool.CheckName(Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(Area);
        ArgumentException.ThrowIfNullOrWhiteSpace(Summary);
        if (!Enum.IsDefined(Role))
        {
            throw new ArgumentException($"'{Role}' is not a role a tool can ask for.");
        }

        if (InputSchema is null || !AgentTool.IsJsonObject(InputSchema))
        {
            throw new ArgumentException($"What the tool '{Name}' takes is said as a JSON Schema of an object.");
        }
    }

    /// <summary>
    /// What is wrong with an input for the tool that can be told without running it: it lacks
    /// something the tool needs, or holds something the tool does not take. Null when nothing is.
    /// </summary>
    /// <remarks>
    /// What each value is, is not looked at here. Whatever runs the tool reads the values as
    /// what they are to be, and says so when one is not.
    /// </remarks>
    internal string? WhatIsWrongWith(JsonObject input)
    {
        var schema = JsonNode.Parse(InputSchema)!.AsObject();
        var known = (schema["properties"] as JsonObject)?.Select(property => property.Key).ToArray() ?? [];
        var required = (schema["required"] as JsonArray)?.Select(name => name!.GetValue<string>()).ToArray() ?? [];
        var takes = known.Length == 0 ? "It takes nothing." : $"It takes: {string.Join(", ", known)}.";
        if (required.FirstOrDefault(name => input[name] is null) is { } missing)
        {
            return $"The tool '{Name}' needs '{missing}'. {takes}";
        }

        return input.FirstOrDefault(property => !known.Contains(property.Key)) is { Key: { } unknown }
            ? $"The tool '{Name}' does not take '{unknown}'. {takes}"
            : null;
    }
}

/// <summary>What a call of the agent is about: which tool it means, and what it gives it.</summary>
/// <param name="Name">The name of the tool that is meant: the tool of the catalogue a use names, or the tool that was called.</param>
/// <param name="Tool">The tool of the catalogue, when the call uses one that there is.</param>
/// <param name="Input">What the tool is given, as JSON.</param>
public sealed record AgentToolUse(string Name, AgentToolEntry? Tool, string Input);

/// <summary>What using a tool of a catalogue came to.</summary>
/// <param name="Content">What the deployment answered, or what was wrong, for the agent to read.</param>
/// <param name="IsError">Whether the tool could not be used as it was asked to be.</param>
public sealed record AgentToolOutcome(string Content, bool IsError = false)
{
    /// <summary>
    /// Whether the tool was not run because it changes something, and its use was put to the
    /// user as a proposal. The content then says so to the agent, with what the change would do.
    /// </summary>
    public bool IsProposal { get; init; }

    /// <summary>
    /// Whether the tool changed something: the chat is in auto mode, and the change was made
    /// at once, as the user. The content then says so to the agent, with what the deployment answered.
    /// </summary>
    public bool IsChange { get; init; }
}

/// <summary>Runs the tools of a catalogue for the user whose chat it is.</summary>
/// <remarks>
/// <para>
/// It is what holds the user to what they may do. A tool is run as the user, by what would
/// answer them had they asked themselves, so the agent reads and does for a user exactly what
/// that user may, however it came to make the call.
/// </para>
/// <para>
/// A tool that changes something, as <see cref="AgentToolEntry.Changes"/> says, is not run
/// here in a chat that is in manual mode. Its use is looked over as far as that can be done
/// without making it, and answered as a proposal, <see cref="AgentToolOutcome.IsProposal"/>,
/// for the user to decide. In a chat in auto mode it is looked over the same way and then
/// run, and answered as a change that was made, <see cref="AgentToolOutcome.IsChange"/>.
/// </para>
/// </remarks>
public interface IAgentToolRunner
{
    /// <summary>Runs a tool with an input, and answers with what came of it. What goes wrong with the call is an outcome, and not thrown.</summary>
    /// <param name="tool">The tool.</param>
    /// <param name="input">What it is given, as a JSON object.</param>
    /// <param name="why">Why the agent says a change is made, for a tool that changes something, or null when it said nothing.</param>
    /// <param name="cancellationToken">Stops the tool.</param>
    Task<AgentToolOutcome> RunAsync(AgentToolEntry tool, string input, string? why, CancellationToken cancellationToken = default);
}
