using System.Net;
using System.Text.Json;
using Xunit;

namespace AbcDw.Agent.OpenAI.Tests;

/// <summary>
/// Asking OpenAI itself, which the other tests of the provider never do: that a request as
/// the provider writes it is one OpenAI takes, that an answer goes back as OpenAI gave it and
/// is read again, what a model sealed in it included, and that OpenAI goes on with an answer
/// another provider wrote.
/// </summary>
/// <remarks>
/// They run only where a key is given, in the variable <see cref="KeyVariable"/>, and are
/// skipped everywhere else, since they are sent to OpenAI's servers and are charged to the
/// account of the key: a few thousand tokens for a run, which each test says in what it
/// writes out. <see cref="ModelVariable"/> names another model than the one the provider
/// starts with.
/// </remarks>
public sealed class OpenAILiveTests(ITestOutputHelper output)
{
    /// <summary>The variable of the environment that holds a key of OpenAI's for these tests.</summary>
    public const string KeyVariable = "ABCDW_TEST_OPENAI_KEY";

    /// <summary>The variable of the environment that names the model to ask, when it is not the provider's own.</summary>
    public const string ModelVariable = "ABCDW_TEST_OPENAI_MODEL";

    private static readonly AgentTool CountRows = new()
    {
        Name = "count_rows",
        Description = "Counts the rows of a dataset of the warehouse. Call it whenever you are asked how many rows a dataset has.",
        InputSchema =
            """{"type":"object","properties":{"dataset":{"type":"string","description":"The name of the dataset."}},"required":["dataset"],"additionalProperties":false}""",
    };

    [Fact]
    public async Task OpenAICallsAToolIsToldItsResultAndAnswersWithIt()
    {
        using var sent = new SentRequests();
        using var http = new HttpClient(sent);
        using var provider = new OpenAIAgentProvider(http);
        var request = Request(AgentMessage.OfUser("How many rows does the dataset orders have?"));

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

        // OpenAI took its answer back as it gave it: nothing was asked once more with its text and calls alone.
        Assert.True(sent.Count == 2, sent.ToString());
    }

    [Fact]
    public async Task OpenAITakesBackAnAnswerWithWhatTheModelSealedInIt()
    {
        using var sent = new SentRequests();
        using var http = new HttpClient(sent);
        using var provider = new OpenAIAgentProvider(http);

        // A question that takes working out before the call, which a model that reasons seals with its answer.
        var request = Request(AgentMessage.OfUser(
            "Six datasets are named lines, orders, customers, returns, shipments and payments. Take the one whose name " +
            "comes third when the six names are put in alphabetical order, and tell me how many rows it has."));
        var looks = await AskAsync(provider, request);
        Assert.Equal(AgentAnswerEnd.CallsTools, looks.End);
        looks.Message!.Check();

        // How much a model reasons is the model's to say, and one that sealed nothing proves nothing here.
        Assert.SkipUnless(
            KindsOf(looks.Message.Origin!.Original).Contains("(sealed)"),
            "The model sealed nothing in its answer to this question, so nothing was sent back that could be refused.");

        var found = new AgentMessage
        {
            Role = AgentMessageRole.Tool,
            Parts = [.. looks.Message.ToolCalls.Select(call => new AgentToolResult(call.Id, "48213"))],
        };
        var says = await AskAsync(provider, request with { Messages = [.. request.Messages, looks.Message, found] });
        Assert.Contains(says.End, new[] { AgentAnswerEnd.Finished, AgentAnswerEnd.CallsTools });
        says.Message!.Check();

        // Asked once for each answer: what the model sealed was taken back, and not refused.
        Assert.True(sent.Count == 2, sent.ToString());
    }

    [Fact]
    public async Task OpenAIGoesOnWithAnAnswerAnotherProviderWroteAndTheCallItMade()
    {
        using var provider = new OpenAIAgentProvider();

        // The call has an ID as Claude makes one up, and the answer is kept as Claude gave it.
        const string CallId = "toolu_01A09q90qw90lq917835lq9";
        var looks = new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts = [new AgentText("Let me count them."), new AgentToolCall(CallId, "count_rows", """{"dataset":"orders"}""")],
            Origin = new AgentMessageOrigin(AgentProviderKind.Claude, "claude-opus-5-5")
            {
                Original =
                    """[{"type":"text","text":"Let me count them."},""" +
                    """{"type":"tool_use","id":"toolu_01A09q90qw90lq917835lq9","name":"count_rows","input":{"dataset":"orders"}}]""",
            },
        };
        var found = new AgentMessage { Role = AgentMessageRole.Tool, Parts = [new AgentToolResult(CallId, "48213")] };

        var says = await AskAsync(
            provider, Request(AgentMessage.OfUser("How many rows does the dataset orders have?"), looks, found));

        Assert.Equal(AgentAnswerEnd.Finished, says.End);
        says.Message!.Check();
        Assert.Equal(AgentProviderKind.OpenAI, says.Message.Origin!.Provider);
        Assert.Matches("48[,. ]?213", says.Message.Text);
        Assert.Empty(says.Message.ToolCalls);
    }

    /// <summary>A request of the tests, or none where no key is given, which skips the test.</summary>
    private static AgentRequest Request(params AgentMessage[] messages)
    {
        var key = Environment.GetEnvironmentVariable(KeyVariable);
        Assert.SkipWhen(
            string.IsNullOrWhiteSpace(key),
            $"No key of OpenAI's is given in {KeyVariable}. With one, this test asks OpenAI itself, which is charged to the key's account.");
        return new AgentRequest
        {
            Model = Environment.GetEnvironmentVariable(ModelVariable) is { Length: > 0 } model ? model : OpenAIAgentProvider.DefaultModel,
            Key = new SqlSecret(key!),
            Instructions = "You answer questions about a data warehouse. You know nothing of its data but what your tools tell you.",
            Messages = messages,
            Tools = [CountRows],
        };
    }

    private async Task<AgentAnswered> AskAsync(OpenAIAgentProvider provider, AgentRequest request)
    {
        var events = new List<AgentAnswerEvent>();
        await foreach (var each in provider.AnswerAsync(request))
        {
            events.Add(each);
        }

        var answered = Assert.IsType<AgentAnswered>(events[^1]);
        var origin = answered.Message?.Origin;
        output.WriteLine(
            $"{origin?.Model} was sent {origin?.InputTokens} tokens and wrote {origin?.OutputTokens}. " +
            $"The answer ended as {answered.End} and is kept as the items {KindsOf(origin?.Original)}.");

        // What was told piece by piece is the text of the answer, but for the blanks of texts that hold nothing else.
        var told = string.Concat(events.OfType<AgentAnswerText>().Select(piece => piece.Text));
        Assert.Equal(WithoutBlanks(answered.Message?.Text ?? ""), WithoutBlanks(told));
        return answered;

        static string WithoutBlanks(string text) => string.Concat(text.Where(character => !char.IsWhiteSpace(character)));
    }

    /// <summary>The kinds of the items an answer is kept as, in order, with whether what a model reasoned is sealed in one.</summary>
    private static string KindsOf(string? original)
    {
        if (original is null)
        {
            return "(none)";
        }

        using var kept = JsonDocument.Parse(original);
        return string.Join(", ", kept.RootElement.EnumerateArray().Select(item =>
            item.GetProperty("type").GetString() +
            (item.TryGetProperty("encrypted_content", out var sealedAs) && sealedAs.ValueKind == JsonValueKind.String ? " (sealed)" : "")));
    }

    /// <summary>
    /// Sends each request on to OpenAI, and keeps how many there were and what OpenAI said of
    /// those it refused as not valid, which the provider asks once more and says nothing of.
    /// </summary>
    private sealed class SentRequests() : DelegatingHandler(new HttpClientHandler())
    {
        private readonly List<string> _refused = [];

        /// <summary>How many requests were sent.</summary>
        public int Count { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            var response = await base.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                // Read here and kept with the response, so that the provider reads it too.
                await response.Content.LoadIntoBufferAsync(cancellationToken);
                _refused.Add(await response.Content.ReadAsStringAsync(cancellationToken));
            }

            return response;
        }

        public override string ToString() =>
            $"OpenAI was sent {Count} requests." + (_refused.Count > 0 ? $" It refused as not valid: {string.Join(' ', _refused)}" : "");
    }
}
