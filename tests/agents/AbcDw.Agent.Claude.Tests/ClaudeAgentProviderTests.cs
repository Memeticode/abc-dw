using System.Net;
using System.Text.Json;
using Xunit;

namespace AbcDw.Agent.Claude.Tests;

/// <summary>
/// Asking Claude for the agent's answers: what is sent to Anthropic for a request, what its
/// stream of events is told as, and what each way a request can fail is said to be. Anthropic
/// is stood in for, so no test asks it anything.
/// </summary>
public sealed class ClaudeAgentProviderTests
{
    private const string Key = "sk-ant-test-0123456789-not-a-real-key";

    private static readonly AgentTool ReadColumns = new()
    {
        Name = "read_columns",
        Description = "Reads the columns of a dataset.",
        InputSchema = """{"type":"object","properties":{"dataset":{"type":"string"}},"required":["dataset"],"additionalProperties":false}""",
    };

    private static readonly AgentMessage Question = AgentMessage.OfUser("Which columns do orders have?");

    private static AgentRequest Request(params AgentMessage[] messages) => new()
    {
        Model = "claude-opus-5-5", Key = new SqlSecret(Key), Messages = messages,
    };

    /// <summary>Everything that comes of a request, in order.</summary>
    private static async Task<List<AgentAnswerEvent>> AskAsync(
        ClaudeAgentProvider provider, AgentRequest request, CancellationToken stopped = default)
    {
        var events = new List<AgentAnswerEvent>();
        await foreach (var each in provider.AnswerAsync(request, stopped))
        {
            events.Add(each);
        }

        return events;
    }

    /// <summary>The answer a request ends with, which is its last event and its only one of the kind.</summary>
    private static AgentAnswered Answered(List<AgentAnswerEvent> events)
    {
        var answered = Assert.IsType<AgentAnswered>(events[^1]);
        Assert.Single(events.OfType<AgentAnswered>());
        return answered;
    }

    private static string Texts(List<AgentAnswerEvent> events) =>
        string.Concat(events.OfType<AgentAnswerText>().Select(piece => piece.Text));

    // What an answer is told as

    [Fact]
    public async Task AnAnswerIsToldPieceByPieceAsItIsWrittenAndThenWhole()
    {
        var anthropic = new FakeAnthropic().Streams(
            ClaudeStream.Begins(inputTokens: 25).Text("id, ", "placed_at ", "and total.").Ends(outputTokens: 12));
        using var provider = anthropic.Provider();

        var events = await AskAsync(provider, Request(Question));

        Assert.Equal(
            ["id, ", "placed_at ", "and total."],
            events.Take(3).Select(piece => Assert.IsType<AgentAnswerText>(piece).Text));
        var answered = Answered(events);
        Assert.Equal(4, events.Count);
        Assert.Equal(AgentAnswerEnd.Finished, answered.End);
        Assert.Null(answered.Explanation);

        var message = answered.Message!;
        message.Check();
        Assert.Equal(AgentMessageRole.Agent, message.Role);
        Assert.Equal([new AgentText("id, placed_at and total.")], message.Parts);
        Assert.Equal(AgentProviderKind.Claude, message.Origin!.Provider);
        Assert.Equal("claude-opus-5-5", message.Origin.Model);
        Assert.Equal((25L, 12L), (message.Origin.InputTokens, message.Origin.OutputTokens));
        Assert.Equal("""[{"type":"text","text":"id, placed_at and total."}]""", Blocks(message));
    }

    [Fact]
    public async Task AnAnswerThatCallsToolsHoldsItsCallsAndIsKeptAsClaudeGaveIt()
    {
        var anthropic = new FakeAnthropic().Streams(ClaudeStream
            .Begins()
            .Thinking("", "c2lnbmF0dXJl")
            .Text("Let me ", "look.")
            .ToolUse("toolu_01", "read_columns", ["{\"data", "set\": \"or", "ders\"}"])
            .ToolUse("toolu_02", "count_rows", [])
            .Ends("tool_use"));
        using var provider = anthropic.Provider();

        var events = await AskAsync(provider, Request(Question) with { Tools = [ReadColumns] });

        // Only what the agent says is told as it is written. A call is told with the whole answer.
        Assert.Equal("Let me look.", Texts(events));
        var answered = Answered(events);
        Assert.Equal(AgentAnswerEnd.CallsTools, answered.End);
        var message = answered.Message!;
        message.Check();
        Assert.Equal(
            [
                new AgentText("Let me look."),
                new AgentToolCall("toolu_01", "read_columns", """{"dataset":"orders"}"""),
                new AgentToolCall("toolu_02", "count_rows", "{}"),
            ],
            message.Parts);

        // What Claude sealed is in what is kept of the answer, and nowhere in its parts.
        using var kept = JsonDocument.Parse(message.Origin!.Original!);
        Assert.Equal(
            ["thinking", "text", "tool_use", "tool_use"],
            kept.RootElement.EnumerateArray().Select(block => block.GetProperty("type").GetString()));
        Assert.Equal("c2lnbmF0dXJl", kept.RootElement[0].GetProperty("signature").GetString());
        Assert.Equal("orders", kept.RootElement[2].GetProperty("input").GetProperty("dataset").GetString());
    }

    [Fact]
    public async Task WhatAnthropicRememberedOfTheChatCountsAsSentToIt()
    {
        var anthropic = new FakeAnthropic().Streams(
            ClaudeStream.Begins("claude-opus-5-5-20270101", inputTokens: 40, cacheRead: 9000, cacheCreated: 700).Text("Yes.").Ends(outputTokens: 3));
        using var provider = anthropic.Provider();

        var origin = Answered(await AskAsync(provider, Request(Question))).Message!.Origin!;

        Assert.Equal((9740L, 3L), (origin.InputTokens, origin.OutputTokens));

        // The model is the one Anthropic says wrote the answer, which can say more than the name that was asked for.
        Assert.Equal("claude-opus-5-5-20270101", origin.Model);
    }

    [Fact]
    public async Task AnAnswerThatIsCutOffInTheMiddleOfACallHasNoCallAndIsNotKeptAsGiven()
    {
        var anthropic = new FakeAnthropic().Streams(ClaudeStream
            .Begins()
            .Text("I will register it.")
            .ToolUse("toolu_01", "register_transformation", ["{\"sql\": \"SELECT id, pla"], ends: false)
            .Ends("max_tokens"));
        using var provider = anthropic.Provider();

        var answered = Answered(await AskAsync(provider, Request(Question)));

        Assert.Equal(AgentAnswerEnd.CutOff, answered.End);
        Assert.Equal([new AgentText("I will register it.")], answered.Message!.Parts);
        Assert.Null(answered.Message.Origin!.Original);
        answered.Message.Check();
    }

    [Fact]
    public async Task AnAnswerThatIsCutOffInItsTextIsKeptAsFarAsItGot()
    {
        var anthropic = new FakeAnthropic().Streams(ClaudeStream.Begins().Text("The columns are id, pla").Ends("max_tokens"));
        using var provider = anthropic.Provider();

        var answered = Answered(await AskAsync(provider, Request(Question)));

        Assert.Equal(AgentAnswerEnd.CutOff, answered.End);
        Assert.Equal("The columns are id, pla", answered.Message!.Text);
        Assert.NotNull(answered.Message.Origin!.Original);
    }

    [Fact]
    public async Task AnAnswerThatWasDeclinedBeforeAnythingWasWrittenIsNoMessageAndSaysWhy()
    {
        var anthropic = new FakeAnthropic().Streams(ClaudeStream.Begins().Ends(
            "refusal",
            outputTokens: 0,
            stopDetails: new { type = "refusal", category = "cyber", explanation = "This request was declined under the usage policy." }));
        using var provider = anthropic.Provider();

        var events = await AskAsync(provider, Request(Question));

        var answered = Assert.IsType<AgentAnswered>(Assert.Single(events));
        Assert.Equal(AgentAnswerEnd.Declined, answered.End);
        Assert.Null(answered.Message);
        Assert.Equal("This request was declined under the usage policy.", answered.Explanation);
    }

    [Fact]
    public async Task AnAnswerThatWasDeclinedPartWayHasWhatWasWrittenAndNeedNotSayWhy()
    {
        var anthropic = new FakeAnthropic().Streams(ClaudeStream.Begins().Text("The first step is").Ends("refusal"));
        using var provider = anthropic.Provider();

        var answered = Answered(await AskAsync(provider, Request(Question)));

        Assert.Equal(AgentAnswerEnd.Declined, answered.End);
        Assert.Equal("The first step is", answered.Message!.Text);
        Assert.Null(answered.Explanation);
    }

    [Fact]
    public async Task ABlockOfBlanksAloneIsNoPartOfAnAnswer()
    {
        var anthropic = new FakeAnthropic().Streams(ClaudeStream
            .Begins().Text("\n\n").ToolUse("toolu_01", "read_columns", ["{}"]).Ends("tool_use"));
        using var provider = anthropic.Provider();

        var message = Answered(await AskAsync(provider, Request(Question))).Message!;

        Assert.Equal([new AgentToolCall("toolu_01", "read_columns", "{}")], message.Parts);
        message.Check();
    }

    // What is sent

    [Fact]
    public async Task ARequestGoesToAnthropicWithTheKeyTheModelTheInstructionsAndTheTools()
    {
        var anthropic = new FakeAnthropic().Streams(ClaudeStream.Begins().Text("Yes.").Ends());
        using var provider = anthropic.Provider();

        await AskAsync(provider, Request(Question) with
        {
            Model = "claude-sonnet-5-5",
            Instructions = "You help with the warehouse.",
            Tools = [ReadColumns],
        });

        var sent = Assert.Single(anthropic.Requests);
        Assert.Equal(("POST", "https://api.anthropic.com/v1/messages"), (sent.Method, sent.Address.GetLeftPart(UriPartial.Path)));
        Assert.Equal($"Bearer {Key}", sent.Headers["Authorization"]);
        Assert.True(sent.Headers.ContainsKey("anthropic-version"));
        Assert.False(sent.Headers.ContainsKey("anthropic-beta"));

        var body = sent.Body;
        Assert.Equal("claude-sonnet-5-5", body.GetProperty("model").GetString());
        Assert.Equal(64000, body.GetProperty("max_tokens").GetInt64());
        Assert.True(body.GetProperty("stream").GetBoolean());
        Assert.Equal("You help with the warehouse.", body.GetProperty("system").GetString());
        Assert.Equal("""{"type":"ephemeral"}""", body.GetProperty("cache_control").GetRawText());
        Assert.Equal(
            """[{"role":"user","content":[{"type":"text","text":"Which columns do orders have?"}]}]""",
            Compact(body.GetProperty("messages")));

        // A tool goes with its schema as it was written.
        var tool = Assert.Single(body.GetProperty("tools").EnumerateArray());
        Assert.Equal("read_columns", tool.GetProperty("name").GetString());
        Assert.Equal("Reads the columns of a dataset.", tool.GetProperty("description").GetString());
        Assert.Equal(Compact(ReadColumns.InputSchema), Compact(tool.GetProperty("input_schema")));

        // Nothing that only some models take.
        foreach (var left in new[] { "thinking", "output_config", "temperature", "tool_choice", "betas" })
        {
            Assert.False(body.TryGetProperty(left, out _), $"The request says '{left}'.");
        }
    }

    [Fact]
    public async Task AnAgentThatIsToldNothingAndHasNoToolsIsSentNeither()
    {
        var anthropic = new FakeAnthropic().Streams(ClaudeStream.Begins().Text("Yes.").Ends());
        using var provider = anthropic.Provider();

        await AskAsync(provider, Request(Question));

        Assert.False(anthropic.Sent.TryGetProperty("system", out _));
        Assert.False(anthropic.Sent.TryGetProperty("tools", out _));
    }

    [Fact]
    public async Task AnAnswerOfClaudeGoesBackAsClaudeGaveItAndTheResultsOfItsCallsAsOneTurn()
    {
        var first = new FakeAnthropic().Streams(ClaudeStream
            .Begins()
            .Thinking("", "c2lnbmF0dXJl")
            .Text("Let me look.")
            .ToolUse("toolu_01", "read_columns", ["{\"dataset\": \"orders\"}"])
            .ToolUse("toolu_02", "read_columns", ["{\"dataset\": \"lines\"}"])
            .Ends("tool_use"));
        using var asked = first.Provider();
        var looks = Answered(await AskAsync(asked, Request(Question) with { Tools = [ReadColumns] })).Message!;
        var found = new AgentMessage
        {
            Role = AgentMessageRole.Tool,
            Parts =
            [
                new AgentToolResult("toolu_01", "id, placed_at, total"),
                new AgentToolResult("toolu_02", "You may not read this dataset.", IsError: true),
            ],
        };

        var second = new FakeAnthropic().Streams(ClaudeStream.Begins().Text("Orders have three.").Ends());
        using var provider = second.Provider();
        await AskAsync(provider, Request(Question, looks, found) with { Tools = [ReadColumns] });

        var turns = second.Sent.GetProperty("messages");
        Assert.Equal(["user", "assistant", "user"], turns.EnumerateArray().Select(turn => turn.GetProperty("role").GetString()));

        // Block for block what Claude wrote, what it sealed included.
        Assert.Equal(Compact(looks.Origin!.Original!), Compact(turns[1].GetProperty("content")));
        Assert.Equal("c2lnbmF0dXJl", turns[1].GetProperty("content")[0].GetProperty("signature").GetString());
        Assert.Equal(
            [
                ("tool_result", "toolu_01", "id, placed_at, total", false),
                ("tool_result", "toolu_02", "You may not read this dataset.", true),
            ],
            turns[2].GetProperty("content").EnumerateArray().Select(block => (
                block.GetProperty("type").GetString()!,
                block.GetProperty("tool_use_id").GetString()!,
                block.GetProperty("content").GetString()!,
                block.GetProperty("is_error").GetBoolean())));
    }

    [Fact]
    public async Task AnAnswerThatIsNotKeptAsClaudeGaveItGoesBackAsItsTextAndItsCalls()
    {
        // As an answer is that another provider wrote, or one of Claude's that was kept without its own form.
        var looks = new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts = [new AgentText("Let me look."), new AgentToolCall("call_abc", "read_columns", """{"dataset": "orders"}""")],
            Origin = new AgentMessageOrigin(AgentProviderKind.Claude, "claude-opus-5-5"),
        };
        var found = new AgentMessage { Role = AgentMessageRole.Tool, Parts = [new AgentToolResult("call_abc", "id, total")] };
        var anthropic = new FakeAnthropic().Streams(ClaudeStream.Begins().Text("Two.").Ends());
        using var provider = anthropic.Provider();

        await AskAsync(provider, Request(Question, looks, found));

        Assert.Equal(
            """[{"type":"text","text":"Let me look."},{"type":"tool_use","id":"call_abc","name":"read_columns","input":{"dataset":"orders"}}]""",
            Compact(anthropic.Sent.GetProperty("messages")[1].GetProperty("content")));
    }

    [Fact]
    public async Task WhatTheUserWroteRightAfterResultsOrAfterAnotherMessageOfTheirsIsOneTurnWithThem()
    {
        var looks = new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts = [new AgentToolCall("toolu_01", "read_columns", "{}")],
            Origin = new AgentMessageOrigin(AgentProviderKind.Claude, "claude-opus-5-5"),
        };
        var found = new AgentMessage { Role = AgentMessageRole.Tool, Parts = [new AgentToolResult("toolu_01", "id, total")] };
        var anthropic = new FakeAnthropic().Streams(ClaudeStream.Begins().Text("Yes.").Ends());
        using var provider = anthropic.Provider();

        // The answer to the results was stopped, and the user wrote twice more.
        await AskAsync(provider, Request(Question, looks, found, AgentMessage.OfUser("Never mind."), AgentMessage.OfUser("And lines?")));

        var turns = anthropic.Sent.GetProperty("messages");
        Assert.Equal(["user", "assistant", "user"], turns.EnumerateArray().Select(turn => turn.GetProperty("role").GetString()));
        Assert.Equal(
            ["tool_result", "text", "text"],
            turns[2].GetProperty("content").EnumerateArray().Select(block => block.GetProperty("type").GetString()));
        Assert.Equal("And lines?", turns[2].GetProperty("content")[2].GetProperty("text").GetString());
    }

    [Fact]
    public async Task TheSameChatIsWrittenTheSameWayEachTimeItIsSent()
    {
        var first = new FakeAnthropic().Streams(ClaudeStream
            .Begins().Thinking("", "c2ln").ToolUse("toolu_01", "read_columns", ["{\"dataset\": \"orders\"}"]).Ends("tool_use"));
        using var asked = first.Provider();
        var looks = Answered(await AskAsync(asked, Request(Question) with { Tools = [ReadColumns] })).Message!;
        var found = new AgentMessage { Role = AgentMessageRole.Tool, Parts = [new AgentToolResult("toolu_01", "id, total")] };
        var says = new AgentMessage
        {
            Role = AgentMessageRole.Agent, Parts = [new AgentText("Two.")], Origin = looks.Origin! with { Original = """[{"type":"text","text":"Two."}]""" },
        };

        var anthropic = new FakeAnthropic()
            .Streams(ClaudeStream.Begins().Text("Two.").Ends())
            .Streams(ClaudeStream.Begins().Text("Three.").Ends());
        using var provider = anthropic.Provider();
        var instructed = Request(Question, looks, found) with { Tools = [ReadColumns], Instructions = "You help with the warehouse." };
        await AskAsync(provider, instructed);
        await AskAsync(provider, instructed with { Messages = [Question, looks, found, says, AgentMessage.OfUser("And lines?")] });

        // What the second request has of the first is the first, character for character.
        var (one, two) = (anthropic.Requests[0].Body, anthropic.Requests[1].Body);
        Assert.Equal(one.GetProperty("system").GetRawText(), two.GetProperty("system").GetRawText());
        Assert.Equal(one.GetProperty("tools").GetRawText(), two.GetProperty("tools").GetRawText());
        var before = one.GetProperty("messages").GetRawText();
        Assert.StartsWith(before[..^1], two.GetProperty("messages").GetRawText());
    }

    // A chat that changed under what Claude sealed

    [Fact]
    public async Task ARequestThatIsRefusedWithEarlierAnswersAsGivenIsAskedOnceMoreWithTheirTextAndCallsAlone()
    {
        var looks = new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts = [new AgentText("Let me look."), new AgentToolCall("toolu_01", "read_columns", """{"dataset":"orders"}""")],
            Origin = new AgentMessageOrigin(AgentProviderKind.Claude, "claude-opus-5-5")
            {
                Original =
                    """[{"type":"thinking","thinking":"","signature":"c2ln"},{"type":"text","text":"Let me look."},""" +
                    """{"type":"tool_use","id":"toolu_01","name":"read_columns","input":{"dataset":"orders"}}]""",
            },
        };
        var found = new AgentMessage { Role = AgentMessageRole.Tool, Parts = [new AgentToolResult("toolu_01", "id, total")] };
        var anthropic = new FakeAnthropic()
            .Refuses(
                HttpStatusCode.BadRequest,
                "invalid_request_error",
                "messages.1.content.0: Invalid `signature` in `thinking` block. The block is bound to a different conversation.")
            .Streams(ClaudeStream.Begins().Text("Two.").Ends());
        using var provider = anthropic.Provider();

        var events = await AskAsync(provider, Request(Question, looks, found));

        Assert.Equal("Two.", Answered(events).Message!.Text);
        Assert.Equal(2, anthropic.Requests.Count);
        Assert.Equal(
            ["thinking", "text", "tool_use"],
            anthropic.Requests[0].Body.GetProperty("messages")[1].GetProperty("content").EnumerateArray()
                .Select(block => block.GetProperty("type").GetString()));
        Assert.Equal(
            ["text", "tool_use"],
            anthropic.Requests[1].Body.GetProperty("messages")[1].GetProperty("content").EnumerateArray()
                .Select(block => block.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task ARequestThatIsRefusedAgainOrHadNothingToLeaveOutIsAFailureThatSaysWhatAnthropicSaid()
    {
        var kept = new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts = [new AgentText("Two.")],
            Origin = new AgentMessageOrigin(AgentProviderKind.Claude, "claude-opus-5-5") { Original = """[{"type":"text","text":"Two."}]""" },
        };
        var anthropic = new FakeAnthropic()
            .Refuses(HttpStatusCode.BadRequest, "invalid_request_error", "max_tokens: 64000 > 32000, which is the maximum allowed for this model.")
            .Refuses(HttpStatusCode.BadRequest, "invalid_request_error", "max_tokens: 64000 > 32000, which is the maximum allowed for this model.")
            .Refuses(HttpStatusCode.BadRequest, "invalid_request_error", "messages: text content blocks must be non-empty");
        using var provider = anthropic.Provider();

        var twice = await Assert.ThrowsAsync<AgentProviderException>(
            () => AskAsync(provider, Request(Question, kept, AgentMessage.OfUser("And lines?"))));
        var once = await Assert.ThrowsAsync<AgentProviderException>(() => AskAsync(provider, Request(Question)));

        Assert.Equal(
            "Anthropic refused the request as not valid: max_tokens: 64000 > 32000, which is the maximum allowed for this model.",
            twice.Message);
        Assert.Equal("Anthropic refused the request as not valid: messages: text content blocks must be non-empty.", once.Message);
        Assert.Equal(3, anthropic.Requests.Count);
    }

    // When Claude does not answer

    [Theory]
    [InlineData(401, "authentication_error", "invalid x-api-key",
        "Claude did not let the deployment in: Anthropic refused the key that the agent's secret holds.")]
    [InlineData(403, "permission_error", "Your API key does not have permission to use the specified resource.",
        "Anthropic does not let the key that the agent's secret holds ask the model 'claude-opus-5-5': Your API key does not have permission to use the specified resource.")]
    [InlineData(404, "not_found_error", "model: claude-opus-5-5",
        "Anthropic knows no model named 'claude-opus-5-5': model: claude-opus-5-5.")]
    [InlineData(413, "request_too_large", "Request exceeds the maximum allowed number of bytes.",
        "The chat has grown longer than Claude reads in one request.")]
    [InlineData(429, "rate_limit_error", "This request would exceed your organization's rate limit of 30,000 input tokens per minute.",
        "Anthropic is being asked more than the deployment's account allows at the moment: This request would exceed your organization's rate limit of 30,000 input tokens per minute.")]
    [InlineData(500, "api_error", "Internal server error",
        "Anthropic could not answer at the moment: Internal server error. Asking again in a little while may work.")]
    [InlineData(529, "overloaded_error", "Overloaded",
        "Anthropic could not answer at the moment: Overloaded. Asking again in a little while may work.")]
    public async Task ARequestThatAnthropicRefusesIsAFailureThatSaysWhichAndNeverTheKey(
        int status, string type, string said, string told)
    {
        var anthropic = new FakeAnthropic().Refuses((HttpStatusCode)status, type, said);
        using var provider = anthropic.Provider();

        var failure = await Assert.ThrowsAsync<AgentProviderException>(() => AskAsync(provider, Request(Question)));

        Assert.Equal(told, failure.Message);
        Assert.DoesNotContain(Key, failure.ToString());
        Assert.Single(anthropic.Requests);
    }

    [Fact]
    public async Task ARequestThatAnthropicCouldNotTakeAtTheMomentIsAskedAgainByItself()
    {
        var anthropic = new FakeAnthropic()
            .Refuses((HttpStatusCode)529, "overloaded_error", "Overloaded", mayAskAgain: true)
            .Streams(ClaudeStream.Begins().Text("Yes.").Ends());
        using var provider = anthropic.Provider();

        var events = await AskAsync(provider, Request(Question));

        Assert.Equal("Yes.", Answered(events).Message!.Text);
        Assert.Equal(2, anthropic.Requests.Count);
    }

    [Fact]
    public async Task AnAnswerThatBreaksOffIsToldAsFarAsItGotAndThenAsAFailure()
    {
        var anthropic = new FakeAnthropic().Streams(
            ClaudeStream.Begins().Text("The columns ", "are").Fails("overloaded_error", "Overloaded"));
        using var provider = anthropic.Provider();
        var told = new List<AgentAnswerEvent>();

        var failure = await Assert.ThrowsAsync<AgentProviderException>(async () =>
        {
            await foreach (var each in provider.AnswerAsync(Request(Question)))
            {
                told.Add(each);
            }
        });

        Assert.Equal("The columns are", Texts(told));
        Assert.Empty(told.OfType<AgentAnswered>());
        Assert.StartsWith("Claude's answer broke off", failure.Message);
        Assert.Contains("Overloaded", failure.Message);

        // An answer that had begun is not asked for again by itself.
        Assert.Single(anthropic.Requests);
    }

    [Fact]
    public async Task AStreamThatEndsWithoutSayingThatTheAnswerHasIsAFailureAndNoAnswer()
    {
        // As a connection does that is lost without a word.
        var anthropic = new FakeAnthropic().Streams(ClaudeStream.Begins().Text("The columns ", "are"));
        using var provider = anthropic.Provider();
        var told = new List<AgentAnswerEvent>();

        var failure = await Assert.ThrowsAsync<AgentProviderException>(async () =>
        {
            await foreach (var each in provider.AnswerAsync(Request(Question)))
            {
                told.Add(each);
            }
        });

        Assert.Equal("The columns are", Texts(told));
        Assert.Empty(told.OfType<AgentAnswered>());
        Assert.StartsWith("Claude's answer could not be read: ", failure.Message);
    }

    [Fact]
    public async Task AnAnthropicThatCannotBeReachedIsAFailureThatSaysSo()
    {
        var anthropic = new FakeAnthropic().IsNotReached().IsNotReached().IsNotReached();
        using var provider = anthropic.Provider();

        var failure = await Assert.ThrowsAsync<AgentProviderException>(() => AskAsync(provider, Request(Question)));

        Assert.StartsWith("Anthropic could not be reached: ", failure.Message);
        Assert.DoesNotContain(Key, failure.ToString());
    }

    [Fact]
    public async Task AnAnswerThatIsStoppedByWhoeverAskedForItIsStoppedAndNoFailure()
    {
        using var stream = new StalledStream(ClaudeStream.Begins().Text("The columns ").ToString());
        var anthropic = new FakeAnthropic().Streams(stream);
        using var provider = anthropic.Provider();
        using var stopped = new CancellationTokenSource();
        var told = new List<AgentAnswerEvent>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var each in provider.AnswerAsync(Request(Question), stopped.Token))
            {
                told.Add(each);
                stopped.Cancel();
            }
        });

        Assert.Equal("The columns ", Texts(told));
    }

    [Fact]
    public void ARequestThatBreaksARuleIsRefusedWhereItIsMadeAndNothingIsSent()
    {
        var anthropic = new FakeAnthropic();
        using var provider = anthropic.Provider();
        var says = new AgentMessage
        {
            Role = AgentMessageRole.Agent, Parts = [new AgentText("Two.")], Origin = new AgentMessageOrigin(AgentProviderKind.Claude, "m"),
        };

        Assert.Throws<ArgumentException>(() => provider.AnswerAsync(Request()));
        Assert.Throws<ArgumentException>(() => provider.AnswerAsync(Request(Question, says)));
        Assert.Throws<ArgumentException>(() => provider.AnswerAsync(Request(Question) with { Model = " " }));
        Assert.Throws<ArgumentNullException>(() => provider.AnswerAsync(null!));
        Assert.Empty(anthropic.Requests);
    }

    [Fact]
    public async Task TheKeyGoesToAnthropicWhateverTheEnvironmentOfTheHostSays()
    {
        var before = (Environment.GetEnvironmentVariable("ANTHROPIC_BASE_URL"), Environment.GetEnvironmentVariable("ANTHROPIC_AUTH_TOKEN"));
        Environment.SetEnvironmentVariable("ANTHROPIC_BASE_URL", "https://elsewhere.example");
        Environment.SetEnvironmentVariable("ANTHROPIC_AUTH_TOKEN", "a-token-of-the-host");
        try
        {
            var anthropic = new FakeAnthropic().Streams(ClaudeStream.Begins().Text("Yes.").Ends());
            using var provider = anthropic.Provider();

            await AskAsync(provider, Request(Question));

            var sent = Assert.Single(anthropic.Requests);
            Assert.Equal("api.anthropic.com", sent.Address.Host);
            Assert.Equal($"Bearer {Key}", sent.Headers["Authorization"]);
            Assert.DoesNotContain("a-token-of-the-host", string.Join(' ', sent.Headers.Values));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_BASE_URL", before.Item1);
            Environment.SetEnvironmentVariable("ANTHROPIC_AUTH_TOKEN", before.Item2);
        }
    }

    [Fact]
    public void TheProviderIsClaudesAndNamesTheModelToStartWith()
    {
        using var provider = new ClaudeAgentProvider();

        Assert.Equal(AgentProviderKind.Claude, provider.Kind);
        Assert.Equal("claude-opus-5-5", ClaudeAgentProvider.DefaultModel);
        new AgentSettings
        {
            IsEnabled = true,
            Providers = [new AgentProviderSetup { Kind = provider.Kind, Secret = "claude_key", Models = [ClaudeAgentProvider.DefaultModel] }],
            Default = new AgentModelChoice(provider.Kind, ClaudeAgentProvider.DefaultModel),
        }.Check();
    }

    /// <summary>What is kept of an answer as Claude gave it, without the blanks JSON may have.</summary>
    private static string Blocks(AgentMessage message) => Compact(message.Origin!.Original!);

    private static string Compact(string json)
    {
        using var document = JsonDocument.Parse(json);
        return JsonSerializer.Serialize(document.RootElement);
    }

    private static string Compact(JsonElement json) => JsonSerializer.Serialize(json);

    /// <summary>A stream that gives what it has and then waits, as an answer does that is still being written.</summary>
    private sealed class StalledStream(string written) : Stream
    {
        private readonly MemoryStream _written = new(System.Text.Encoding.UTF8.GetBytes(written));
        private readonly TaskCompletionSource _never = new();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = _written.Read(buffer.Span);
            if (read > 0)
            {
                return read;
            }

            await _never.Task.WaitAsync(cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => _written.Read(buffer, offset, count);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
