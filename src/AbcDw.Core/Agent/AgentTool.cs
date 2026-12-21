using System.Text.Json;
using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// Something the agent can ask the deployment to do for it while it answers, such as reading
/// the columns of a dataset: what it is called, what it is for, and what it is called with.
/// </summary>
/// <remarks>
/// A tool is described to the provider, which decides when to call it and answers with an
/// <see cref="AgentToolCall"/>. Nothing of what the tool does is here, and the provider never
/// runs one: the deployment does, as the user whose chat it is, and tells the agent what
/// came of it.
/// </remarks>
public sealed partial record AgentTool
{
    /// <summary>The longest name a tool can have.</summary>
    public const int MaxNameLength = 64;

    /// <summary>
    /// What the tool is called, which tells it from every other tool the agent is given. It
    /// must be at most <see cref="MaxNameLength"/> characters, start with a lower-case letter,
    /// and contain only lower-case ASCII letters, digits, and underscores, which every
    /// provider takes as a name.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>What the tool does and when to call it, in words the agent reads.</summary>
    public required string Description { get; init; }

    /// <summary>What the tool is called with: a JSON Schema of an object, as text.</summary>
    public required string InputSchema { get; init; }

    /// <summary>Checks that the tool is one an agent can be given.</summary>
    /// <exception cref="ArgumentException">
    /// The name breaks the rule <see cref="Name"/> states, the description says nothing, or
    /// the schema is not a JSON object.
    /// </exception>
    public void Check()
    {
        CheckName(Name);
        if (string.IsNullOrWhiteSpace(Description))
        {
            throw new ArgumentException($"Tool '{Name}' says nothing of what it is for.");
        }

        if (!IsJsonObject(InputSchema))
        {
            throw new ArgumentException($"What tool '{Name}' is called with is described by a JSON Schema of an object.");
        }
    }

    /// <summary>Checks that text can be the name of a tool.</summary>
    /// <exception cref="ArgumentException">The name breaks the rule <see cref="Name"/> states.</exception>
    public static void CheckName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength || !NamePattern().IsMatch(name))
        {
            throw new ArgumentException(
                $"The name '{name}' of a tool must be 1 to {MaxNameLength} characters, start with a lower-case " +
                "letter, and contain only lower-case ASCII letters, digits, and underscores.");
        }
    }

    /// <summary>Whether text is one JSON object and nothing else.</summary>
    internal static bool IsJsonObject(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"^[a-z][a-z0-9_]*\z")]
    private static partial Regex NamePattern();
}
