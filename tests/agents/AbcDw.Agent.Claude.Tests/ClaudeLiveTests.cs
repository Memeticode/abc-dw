using Xunit;

namespace AbcDw.Agent.Claude.Tests;

/// <summary>
/// Asking Anthropic itself, which the other tests of the provider never do: that a request as
/// the provider writes it is one Claude takes, and that an answer goes back as Claude gave it
/// and is read again.
/// </summary>
/// <remarks>
/// It runs only where a key is given, in the variable <see cref="KeyVariable"/>, and is
/// skipped everywhere else, since it is sent to Anthropic's servers and is charged to the
/// account of the key: a few thousand tokens for a run. <see cref="ModelVariable"/> names
/// another model than the one the provider starts with.
/// </remarks>
public sealed class ClaudeLiveTests
{
    /// <summary>The variable of the environment that holds a key of Anthropic's for this test.</summary>
    public const string KeyVariable = "ABCDW_TEST_CLAUDE_KEY";

    /// <summary>The variable of the environment that names the model to ask, when it is not the provider's own.</summary>
    public const string ModelVariable = "ABCDW_TEST_CLAUDE_MODEL";

    private static readonly AgentTool CountRows = new()
    {
        Name = "count_rows",
        Description = "Counts the rows of a dataset of the warehouse. Call it whenever you are asked how many rows a dataset has.",
        InputSchema =
            """{"type":"object","properties":{"dataset":{"type":"string","description":"The name of the dataset."}},"required":["dataset"],"additionalProperties":false}""",
    };

    [Fact]
    public async Task ClaudeCallsAToolIsToldItsResultAndAnswersWithIt()
    {
        var key = Environment.GetEnvironmentVariable(KeyVariable);
        Assert.SkipWhen(
            string.IsNullOrWhiteSpace(key),
            $"No key of Anthropic's is given in {KeyVariable}. With one, this test asks Claude itself, which is charged to the key's account.");
        using var provider = new ClaudeAgentProvider();
        var request = new AgentRequest
        {
            Model = Environment.GetEnvironmentVariable(ModelVariable) is { Length: > 0 } model ? model : ClaudeAgentProvider.DefaultModel,
            Key = new SqlSecret(key!),
            Instructions = "You answer questions about a data warehouse. You know nothing of its data but what your tools tell you.",
            Messages = [AgentMessage.OfUser("How many rows does the dataset orders have?")],
            Tools = [CountRows],
        };

        // It cannot know, so it asks.
        var looks = await AskAsync(provider, request);
        Assert.Equal(AgentAnswerEnd.CallsTools, looks.End);
        looks.Message!.Check();
        var call = Assert.Single(looks.Message.ToolCalls);
        Assert.Equal("count_rows", call.Tool);
        Assert.Contains("orders", call.Input);
        Assert.NotNull(looks.Message.Origin!.Original);
        Assert.True(looks.Message.Origin.InputTokens > 0 && looks.Message.Origin.OutputTokens > 0);

        // Its answer goes back as it gave it, with the result of its call, and it answers with what it was told.
        var found = new AgentMessage { Role = AgentMessageRole.Tool, Parts = [new AgentToolResult(call.Id, "48213")] };
        var says = await AskAsync(provider, request with { Messages = [.. request.Messages, looks.Message, found] });
        Assert.Equal(AgentAnswerEnd.Finished, says.End);
        says.Message!.Check();
        Assert.Matches("48[,. ]?213", says.Message.Text);
        Assert.Empty(says.Message.ToolCalls);
    }

    private static async Task<AgentAnswered> AskAsync(ClaudeAgentProvider provider, AgentRequest request)
    {
        var events = new List<AgentAnswerEvent>();
        await foreach (var each in provider.AnswerAsync(request))
        {
            events.Add(each);
        }

        var answered = Assert.IsType<AgentAnswered>(events[^1]);

        // What was told piece by piece is the text of the answer, but for the blanks of blocks that hold nothing else.
        var told = string.Concat(events.OfType<AgentAnswerText>().Select(piece => piece.Text));
        Assert.Equal(WithoutBlanks(answered.Message?.Text ?? ""), WithoutBlanks(told));
        return answered;

        static string WithoutBlanks(string text) => string.Concat(text.Where(character => !char.IsWhiteSpace(character)));
    }
}
