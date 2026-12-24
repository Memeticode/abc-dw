using System.Net;
using System.Text.Json;
using Xunit;

namespace AbcDw.Agent.OpenAI.Tests;

/// <summary>
/// Asking OpenAI for the agent's answers: what is sent to it for a request, what its stream
/// of events is told as, and what each way a request can fail is said to be. OpenAI is stood
/// in for, so no test asks it anything.
/// </summary>
public sealed class OpenAIAgentProviderTests
{
    private const string Key = "sk-proj-test-0123456789-not-a-real-key";

    private const string Model = "gpt-6.3-astra";

    private static readonly AgentTool ReadColumns = new()
    {
        Name = "read_columns",
        Description = "Reads the columns of a dataset.",
        InputSchema = """{"type":"object","properties":{"dataset":{"type":"string"}},"required":["dataset"],"additionalProperties":false}""",
    };

    private static readonly AgentMessage Question = AgentMessage.OfUser("Which columns do orders have?");

    private static AgentRequest Request(params AgentMessage[] messages) => new()
    {
        Model = Model, Key = new SqlSecret(Key), Messages = messages,
    };

    /// <summary>Everything that comes of a request, in order.</summary>
    private static async Task<List<AgentAnswerEvent>> AskAsync(
        OpenAIAgentProvider provider, AgentRequest request, CancellationToken stopped = default)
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
        var openAI = new FakeOpenAI().Streams(
            OpenAIStream.Begins().Text("id, ", "placed_at ", "and total.").Ends(inputTokens: 25, outputTokens: 12));
        using var provider = openAI.Provider();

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
        Assert.Equal(AgentProviderKind.OpenAI, message.Origin!.Provider);
        Assert.Equal(Model, message.Origin.Model);
        Assert.Equal((25L, 12L), (message.Origin.InputTokens, message.Origin.OutputTokens));
        Assert.Equal(
            """[{"id":"msg_1","type":"message","status":"completed","role":"assistant","content":[{"type":"output_text","text":"id, placed_at and total.","annotations":[],"logprobs":[]}]}]""",
            message.Origin.Original);
    }

    [Fact]
    public async Task AnAnswerThatCallsToolsHoldsItsCallsAndIsKeptAsOpenAIGaveIt()
    {
        var openAI = new FakeOpenAI().Streams(OpenAIStream
            .Begins()
            .Reasoning("gAAAAABzZWFsZWQ=")
            .Text("Let me ", "look.")
            .Calls("call_01", "read_columns", ["{\"data", "set\": \"or", "ders\"}"])
            .Calls("call_02", "count_rows", ["{}"])
            .Ends());
        using var provider = openAI.Provider();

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
                new AgentToolCall("call_01", "read_columns", """{"dataset":"orders"}"""),
                new AgentToolCall("call_02", "count_rows", "{}"),
            ],
            message.Parts);

        // What the model sealed is in what is kept of the answer, and nowhere in its parts.
        using var kept = JsonDocument.Parse(message.Origin!.Original!);
        Assert.Equal(
            ["reasoning", "message", "function_call", "function_call"],
            kept.RootElement.EnumerateArray().Select(item => item.GetProperty("type").GetString()));
        Assert.Equal("gAAAAABzZWFsZWQ=", kept.RootElement[0].GetProperty("encrypted_content").GetString());

        // A call is kept as OpenAI wrote it, to the blank.
        Assert.Equal("""{"dataset": "orders"}""", kept.RootElement[2].GetProperty("arguments").GetString());
    }

    [Fact]
    public async Task WhatOpenAIRememberedOfTheChatIsAmongWhatItCountsAsSentToIt()
    {
        var openAI = new FakeOpenAI().Streams(
            OpenAIStream.Begins("gpt-6.3-astra-2026-11-17").Text("Yes.").Ends(inputTokens: 9740, remembered: 9000, outputTokens: 3));
        using var provider = openAI.Provider();

        var origin = Answered(await AskAsync(provider, Request(Question))).Message!.Origin!;

        Assert.Equal((9740L, 3L), (origin.InputTokens, origin.OutputTokens));

        // The model is the one OpenAI says wrote the answer, which can say more than the name that was asked for.
        Assert.Equal("gpt-6.3-astra-2026-11-17", origin.Model);
    }

    [Fact]
    public async Task AnAnswerThatIsCutOffInTheMiddleOfACallHasNoCallAndIsNotKeptAsGiven()
    {
        var openAI = new FakeOpenAI().Streams(OpenAIStream
            .Begins()
            .Text("I will register it.")
            .Calls("call_01", "register_transformation", ["{\"sql\": \"SELECT id, pla"], ends: false)
            .Ends("max_output_tokens"));
        using var provider = openAI.Provider();

        var answered = Answered(await AskAsync(provider, Request(Question)));

        Assert.Equal(AgentAnswerEnd.CutOff, answered.End);
        Assert.Equal([new AgentText("I will register it.")], answered.Message!.Parts);
        Assert.Null(answered.Message.Origin!.Original);
        answered.Message.Check();
    }

    [Fact]
    public async Task AnAnswerThatIsCutOffInItsTextIsKeptAsFarAsItGot()
    {
        var openAI = new FakeOpenAI().Streams(OpenAIStream.Begins().Text("The columns are id, pla").Ends("max_output_tokens"));
        using var provider = openAI.Provider();

        var answered = Answered(await AskAsync(provider, Request(Question)));

        Assert.Equal(AgentAnswerEnd.CutOff, answered.End);
        Assert.Equal("The columns are id, pla", answered.Message!.Text);
        Assert.NotNull(answered.Message.Origin!.Original);
    }

    [Fact]
    public async Task AnAnswerThatWasDeclinedBeforeAnythingWasWrittenIsNoMessageAndSaysWhy()
    {
        var openAI = new FakeOpenAI().Streams(OpenAIStream.Begins().Declines("I can't ", "help with that.").Ends(outputTokens: 8));
        using var provider = openAI.Provider();

        var events = await AskAsync(provider, Request(Question));

        // What OpenAI says of declining is no text of the answer, so none of it is told as it is written.
        var answered = Assert.IsType<AgentAnswered>(Assert.Single(events));
        Assert.Equal(AgentAnswerEnd.Declined, answered.End);
        Assert.Null(answered.Message);
        Assert.Equal("I can't help with that.", answered.Explanation);
    }

    [Fact]
    public async Task AnAnswerThatWasDeclinedPartWayHasWhatWasWrittenAndNeedNotSayWhy()
    {
        var openAI = new FakeOpenAI().Streams(OpenAIStream.Begins().Text("The first step is").Ends("content_filter"));
        using var provider = openAI.Provider();

        var answered = Answered(await AskAsync(provider, Request(Question)));

        Assert.Equal(AgentAnswerEnd.Declined, answered.End);
        Assert.Equal("The first step is", answered.Message!.Text);
        Assert.Null(answered.Explanation);
    }

    [Fact]
    public async Task AnAnswerThatWasDeclinedAfterSomeTextHasTheTextAndSaysWhyAndMakesNoCall()
    {
        var openAI = new FakeOpenAI().Streams(OpenAIStream
            .Begins().Text("The first step is").Declines("I can't go on with this.").Calls("call_01", "read_columns", ["{}"]).Ends());
        using var provider = openAI.Provider();

        var answered = Answered(await AskAsync(provider, Request(Question)));

        Assert.Equal(AgentAnswerEnd.Declined, answered.End);
        Assert.Equal([new AgentText("The first step is")], answered.Message!.Parts);
        Assert.Equal("I can't go on with this.", answered.Explanation);
        Assert.Null(answered.Message.Origin!.Original);
    }

    [Fact]
    public async Task ATextOfBlanksAloneIsNoPartOfAnAnswer()
    {
        var openAI = new FakeOpenAI().Streams(OpenAIStream
            .Begins().Text("\n\n").Calls("call_01", "read_columns", ["{}"]).Ends());
        using var provider = openAI.Provider();

        var message = Answered(await AskAsync(provider, Request(Question))).Message!;

        Assert.Equal([new AgentToolCall("call_01", "read_columns", "{}")], message.Parts);
        message.Check();
    }

    [Fact]
    public async Task AnAnswerWhoseEndDoesNotSayItsItemsAgainIsReadFromTheItemsAsTheyWereDone()
    {
        var openAI = new FakeOpenAI().Streams(OpenAIStream
            .Begins()
            .Reasoning("gAAAAABzZWFsZWQ=")
            .Text("Let me look.")
            .Calls("call_01", "read_columns", ["{\"dataset\":\"orders\"}"])
            .Ends(holdsItems: false));
        using var provider = openAI.Provider();

        var answered = Answered(await AskAsync(provider, Request(Question)));

        Assert.Equal(AgentAnswerEnd.CallsTools, answered.End);
        Assert.Equal(
            [new AgentText("Let me look."), new AgentToolCall("call_01", "read_columns", """{"dataset":"orders"}""")],
            answered.Message!.Parts);
        using var kept = JsonDocument.Parse(answered.Message.Origin!.Original!);
        Assert.Equal(
            ["reasoning", "message", "function_call"],
            kept.RootElement.EnumerateArray().Select(item => item.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task AnAnswerThatCallsAToolWithWhatIsNoObjectIsAFailureAndNoAnswer()
    {
        var openAI = new FakeOpenAI().Streams(OpenAIStream.Begins().Calls("call_01", "read_columns", ["[\"orders\"]"]).Ends());
        using var provider = openAI.Provider();

        var failure = await Assert.ThrowsAsync<AgentProviderException>(() => AskAsync(provider, Request(Question)));

        Assert.Equal("OpenAI's answer could not be read: What it calls the tool 'read_columns' with is not a JSON object.", failure.Message);
    }

    // What is sent

    [Fact]
    public async Task ARequestGoesToOpenAIWithTheKeyTheModelTheInstructionsAndTheTools()
    {
        var openAI = new FakeOpenAI().Streams(OpenAIStream.Begins().Text("Yes.").Ends());
        using var provider = openAI.Provider();

        await AskAsync(provider, Request(Question) with
        {
            Model = "gpt-6.2-sol",
            Instructions = "You help with the warehouse.",
            Tools = [ReadColumns],
        });

        var sent = Assert.Single(openAI.Requests);
        Assert.Equal(("POST", "https://api.openai.com/v1/responses"), (sent.Method, sent.Address.GetLeftPart(UriPartial.Path)));
        Assert.Equal($"Bearer {Key}", sent.Headers["Authorization"]);

        // The key says whose it is. No organisation and no project is named with it.
        Assert.DoesNotContain(sent.Headers.Keys, name => name.StartsWith("OpenAI-", StringComparison.OrdinalIgnoreCase));

        var body = sent.Body;
        Assert.Equal("gpt-6.2-sol", body.GetProperty("model").GetString());
        Assert.True(body.GetProperty("stream").GetBoolean());
        Assert.Equal("You help with the warehouse.", body.GetProperty("instructions").GetString());
        Assert.Equal(
            """[{"type":"message","role":"user","content":"Which columns do orders have?"}]""",
            body.GetProperty("input").GetRawText());

        // OpenAI keeps nothing of the request, and gives what a model sealed with the answer.
        Assert.False(body.GetProperty("store").GetBoolean());
        Assert.Equal("""["reasoning.encrypted_content"]""", body.GetProperty("include").GetRawText());

        // A tool goes with its schema as it was written, and is not held to a stricter reading of it.
        var tool = Assert.Single(body.GetProperty("tools").EnumerateArray());
        Assert.Equal("function", tool.GetProperty("type").GetString());
        Assert.Equal("read_columns", tool.GetProperty("name").GetString());
        Assert.Equal("Reads the columns of a dataset.", tool.GetProperty("description").GetString());
        Assert.Equal(ReadColumns.InputSchema, tool.GetProperty("parameters").GetRawText());
        Assert.False(tool.GetProperty("strict").GetBoolean());

        // Nothing that only some models take, and nothing that has OpenAI keep the chat.
        foreach (var left in new[]
                 {
                     "reasoning", "temperature", "top_p", "max_output_tokens", "tool_choice", "parallel_tool_calls", "text",
                     "truncation", "service_tier", "previous_response_id", "conversation", "background", "metadata", "user",
                 })
        {
            Assert.False(body.TryGetProperty(left, out _), $"The request says '{left}'.");
        }
    }

    [Fact]
    public async Task AnAgentThatIsToldNothingAndHasNoToolsIsSentNeither()
    {
        var openAI = new FakeOpenAI().Streams(OpenAIStream.Begins().Text("Yes.").Ends());
        using var provider = openAI.Provider();

        await AskAsync(provider, Request(Question));

        Assert.False(openAI.Sent.TryGetProperty("instructions", out _));
        Assert.False(openAI.Sent.TryGetProperty("tools", out _));
    }

    [Fact]
    public async Task AnAnswerOfOpenAIGoesBackAsOpenAIGaveItAndTheResultOfEachOfItsCallsAsAnItem()
    {
        var first = new FakeOpenAI().Streams(OpenAIStream
            .Begins()
            .Reasoning("gAAAAABzZWFsZWQ=")
            .Text("Let me look.")
            .Calls("call_01", "read_columns", ["{\"dataset\": \"orders\"}"])
            .Calls("call_02", "read_columns", ["{\"dataset\": \"lines\"}"])
            .Ends());
        using var asked = first.Provider();
        var looks = Answered(await AskAsync(asked, Request(Question) with { Tools = [ReadColumns] })).Message!;
        var found = new AgentMessage
        {
            Role = AgentMessageRole.Tool,
            Parts =
            [
                new AgentToolResult("call_01", "id, placed_at, total"),
                new AgentToolResult("call_02", "You may not read this dataset.", IsError: true),
            ],
        };

        var second = new FakeOpenAI().Streams(OpenAIStream.Begins().Text("Orders have three.").Ends());
        using var provider = second.Provider();
        await AskAsync(provider, Request(Question, looks, found) with { Tools = [ReadColumns] });

        var items = second.Sent.GetProperty("input").EnumerateArray().ToArray();
        Assert.Equal(
            ["message", "reasoning", "message", "function_call", "function_call", "function_call_output", "function_call_output"],
            items.Select(item => item.GetProperty("type").GetString()));

        // Item for item what OpenAI wrote, character for character, what the model sealed included.
        Assert.Equal(looks.Origin!.Original, $"[{string.Join(',', items[1..5].Select(item => item.GetRawText()))}]");
        Assert.Equal("gAAAAABzZWFsZWQ=", items[1].GetProperty("encrypted_content").GetString());

        // OpenAI has no word for a call that was not carried out, so its result says so.
        Assert.Equal(
            [
                """{"type":"function_call_output","call_id":"call_01","output":"id, placed_at, total"}""",
                """{"type":"function_call_output","call_id":"call_02","output":"The call was not carried out: You may not read this dataset."}""",
            ],
            items[5..].Select(item => item.GetRawText()));
    }

    [Fact]
    public async Task AnAnswerThatIsNotKeptAsOpenAIGaveItGoesBackAsItsTextAndItsCalls()
    {
        // As an answer is that another provider wrote, whatever is kept of it in that provider's form.
        var looks = new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts =
            [
                new AgentText("Let me look."),
                new AgentToolCall("toolu_01A09q90qw90lq917835lq9", "read_columns", """{"dataset": "orders"}"""),
            ],
            Origin = new AgentMessageOrigin(AgentProviderKind.Claude, "claude-opus-5-5")
            {
                Original =
                    """[{"type":"thinking","thinking":"","signature":"c2ln"},{"type":"text","text":"Let me look."},""" +
                    """{"type":"tool_use","id":"toolu_01A09q90qw90lq917835lq9","name":"read_columns","input":{"dataset":"orders"}}]""",
            },
        };
        var found = new AgentMessage { Role = AgentMessageRole.Tool, Parts = [new AgentToolResult("toolu_01A09q90qw90lq917835lq9", "id, total")] };

        // Or one of OpenAI's that was kept without its own form.
        var says = new AgentMessage
        {
            Role = AgentMessageRole.Agent, Parts = [new AgentText("Two.")], Origin = new AgentMessageOrigin(AgentProviderKind.OpenAI, Model),
        };
        var openAI = new FakeOpenAI().Streams(OpenAIStream.Begins().Text("Three.").Ends());
        using var provider = openAI.Provider();

        await AskAsync(provider, Request(Question, looks, found, says, AgentMessage.OfUser("And lines?")));

        // A call goes by the ID it has in the chat, which another provider made up.
        Assert.Equal(
            [
                """{"type":"message","role":"user","content":"Which columns do orders have?"}""",
                """{"type":"message","role":"assistant","content":"Let me look."}""",
                """{"type":"function_call","call_id":"toolu_01A09q90qw90lq917835lq9","name":"read_columns","arguments":"{\"dataset\": \"orders\"}"}""",
                """{"type":"function_call_output","call_id":"toolu_01A09q90qw90lq917835lq9","output":"id, total"}""",
                """{"type":"message","role":"assistant","content":"Two."}""",
                """{"type":"message","role":"user","content":"And lines?"}""",
            ],
            openAI.Sent.GetProperty("input").EnumerateArray().Select(item => item.GetRawText()));
        Assert.Equal(
            """{"dataset": "orders"}""",
            openAI.Sent.GetProperty("input")[2].GetProperty("arguments").GetString());
    }

    [Fact]
    public async Task WhatTheUserWroteAfterResultsOrAfterAnotherMessageOfTheirsIsAnItemOfItsOwnInTheOrderOfTheChat()
    {
        var looks = new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts = [new AgentToolCall("call_01", "read_columns", "{}")],
            Origin = new AgentMessageOrigin(AgentProviderKind.OpenAI, Model),
        };
        var found = new AgentMessage { Role = AgentMessageRole.Tool, Parts = [new AgentToolResult("call_01", "id, total")] };
        var openAI = new FakeOpenAI().Streams(OpenAIStream.Begins().Text("Yes.").Ends());
        using var provider = openAI.Provider();

        // The answer to the results was stopped, and the user wrote twice more.
        await AskAsync(provider, Request(Question, looks, found, AgentMessage.OfUser("Never mind."), AgentMessage.OfUser("And lines?")));

        // OpenAI reads a list of items, and none has to follow another of a kind.
        var items = openAI.Sent.GetProperty("input");
        Assert.Equal(
            ["message", "function_call", "function_call_output", "message", "message"],
            items.EnumerateArray().Select(item => item.GetProperty("type").GetString()));
        Assert.Equal(
            [("user", "Never mind."), ("user", "And lines?")],
            items.EnumerateArray().Skip(3).Select(item => (item.GetProperty("role").GetString()!, item.GetProperty("content").GetString()!)));
    }

    [Fact]
    public async Task TheSameChatIsWrittenTheSameWayEachTimeItIsSent()
    {
        var first = new FakeOpenAI().Streams(OpenAIStream
            .Begins().Reasoning("gAAAAABzZWFs").Calls("call_01", "read_columns", ["{\"dataset\": \"orders\"}"]).Ends());
        using var asked = first.Provider();
        var looks = Answered(await AskAsync(asked, Request(Question) with { Tools = [ReadColumns] })).Message!;
        var found = new AgentMessage { Role = AgentMessageRole.Tool, Parts = [new AgentToolResult("call_01", "id, total")] };
        var says = new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts = [new AgentText("Two.")],
            Origin = looks.Origin! with
            {
                Original = """[{"id":"msg_3","type":"message","status":"completed","role":"assistant","content":[{"type":"output_text","text":"Two.","annotations":[],"logprobs":[]}]}]""",
            },
        };

        var openAI = new FakeOpenAI()
            .Streams(OpenAIStream.Begins().Text("Two.").Ends())
            .Streams(OpenAIStream.Begins().Text("Three.").Ends());
        using var provider = openAI.Provider();
        var instructed = Request(Question, looks, found) with { Tools = [ReadColumns], Instructions = "You help with the warehouse." };
        await AskAsync(provider, instructed);
        await AskAsync(provider, instructed with { Messages = [Question, looks, found, says, AgentMessage.OfUser("And lines?")] });

        // What the second request has of the first is the first, character for character.
        var (one, two) = (openAI.Requests[0].Body, openAI.Requests[1].Body);
        Assert.Equal(one.GetProperty("instructions").GetRawText(), two.GetProperty("instructions").GetRawText());
        Assert.Equal(one.GetProperty("tools").GetRawText(), two.GetProperty("tools").GetRawText());
        var before = one.GetProperty("input").GetRawText();
        Assert.StartsWith(before[..^1], two.GetProperty("input").GetRawText());
    }

    // A chat that OpenAI does not take back as it gave it

    [Fact]
    public async Task ARequestThatIsRefusedWithEarlierAnswersAsGivenIsAskedOnceMoreWithTheirTextAndCallsAlone()
    {
        var looks = new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts = [new AgentText("Let me look."), new AgentToolCall("call_01", "read_columns", """{"dataset":"orders"}""")],
            Origin = new AgentMessageOrigin(AgentProviderKind.OpenAI, Model)
            {
                Original =
                    """[{"id":"rs_1","type":"reasoning","summary":[],"encrypted_content":"gAAAAABzZWFs"},""" +
                    """{"id":"msg_2","type":"message","status":"completed","role":"assistant","content":[{"type":"output_text","text":"Let me look.","annotations":[],"logprobs":[]}]},""" +
                    """{"id":"fc_3","type":"function_call","status":"completed","arguments":"{\"dataset\":\"orders\"}","call_id":"call_01","name":"read_columns"}]""",
            },
        };
        var found = new AgentMessage { Role = AgentMessageRole.Tool, Parts = [new AgentToolResult("call_01", "id, total")] };
        var openAI = new FakeOpenAI()
            .Refuses(
                HttpStatusCode.BadRequest,
                "invalid_request_error",
                "invalid_encrypted_content",
                "The encrypted content gAAA...ZWFs could not be verified.")
            .Streams(OpenAIStream.Begins().Text("Two.").Ends());
        using var provider = openAI.Provider();

        var events = await AskAsync(provider, Request(Question, looks, found));

        Assert.Equal("Two.", Answered(events).Message!.Text);
        Assert.Equal(2, openAI.Requests.Count);
        Assert.Equal(
            ["message", "reasoning", "message", "function_call", "function_call_output"],
            openAI.Requests[0].Body.GetProperty("input").EnumerateArray().Select(item => item.GetProperty("type").GetString()));
        Assert.Equal(
            [
                """{"type":"message","role":"user","content":"Which columns do orders have?"}""",
                """{"type":"message","role":"assistant","content":"Let me look."}""",
                """{"type":"function_call","call_id":"call_01","name":"read_columns","arguments":"{\"dataset\":\"orders\"}"}""",
                """{"type":"function_call_output","call_id":"call_01","output":"id, total"}""",
            ],
            openAI.Requests[1].Body.GetProperty("input").EnumerateArray().Select(item => item.GetRawText()));
    }

    [Fact]
    public async Task ARequestThatIsRefusedAgainOrHadNothingToLeaveOutIsAFailureThatSaysWhatOpenAISaid()
    {
        var kept = new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts = [new AgentText("Two.")],
            Origin = new AgentMessageOrigin(AgentProviderKind.OpenAI, Model)
            {
                Original = """[{"id":"msg_1","type":"message","status":"completed","role":"assistant","content":[{"type":"output_text","text":"Two.","annotations":[],"logprobs":[]}]}]""",
            },
        };
        var openAI = new FakeOpenAI()
            .Refuses(HttpStatusCode.BadRequest, "invalid_request_error", "unsupported_parameter", "Unsupported parameter: 'include' is not supported with this model.")
            .Refuses(HttpStatusCode.BadRequest, "invalid_request_error", "unsupported_parameter", "Unsupported parameter: 'include' is not supported with this model.")
            .Refuses(HttpStatusCode.BadRequest, "invalid_request_error", null, "Invalid 'input[0].content': empty string.");
        using var provider = openAI.Provider();

        var twice = await Assert.ThrowsAsync<AgentProviderException>(
            () => AskAsync(provider, Request(Question, kept, AgentMessage.OfUser("And lines?"))));
        var once = await Assert.ThrowsAsync<AgentProviderException>(() => AskAsync(provider, Request(Question)));

        Assert.Equal(
            "OpenAI refused the request as not valid: Unsupported parameter: 'include' is not supported with this model.",
            twice.Message);
        Assert.Equal("OpenAI refused the request as not valid: Invalid 'input[0].content': empty string.", once.Message);
        Assert.Equal(3, openAI.Requests.Count);
    }

    [Fact]
    public async Task AChatThatHasGrownTooLongIsReadAndFoundTooLongSoItIsNotAskedOnceMore()
    {
        var kept = new AgentMessage
        {
            Role = AgentMessageRole.Agent,
            Parts = [new AgentText("Two.")],
            Origin = new AgentMessageOrigin(AgentProviderKind.OpenAI, Model)
            {
                Original = """[{"id":"msg_1","type":"message","status":"completed","role":"assistant","content":[{"type":"output_text","text":"Two.","annotations":[],"logprobs":[]}]}]""",
            },
        };
        var openAI = new FakeOpenAI().Refuses(
            HttpStatusCode.BadRequest,
            "invalid_request_error",
            "context_length_exceeded",
            "Your input exceeds the context window of this model. Please adjust your input and try again.");
        using var provider = openAI.Provider();

        var failure = await Assert.ThrowsAsync<AgentProviderException>(
            () => AskAsync(provider, Request(Question, kept, AgentMessage.OfUser("And lines?"))));

        Assert.Equal("The chat has grown longer than the model reads in one request.", failure.Message);
        Assert.Single(openAI.Requests);
    }

    // When OpenAI does not answer

    [Theory]
    [InlineData(401, "invalid_request_error", "invalid_api_key", "Incorrect API key provided: sk-proj-********************-key. You can find your API key at https://platform.openai.com/account/api-keys.",
        "OpenAI did not let the deployment in: it refused the key that the agent's secret holds.")]
    [InlineData(403, "invalid_request_error", "model_not_found", "Project `proj_test` does not have access to model `gpt-6.3-astra`.",
        "OpenAI does not let the key that the agent's secret holds ask the model 'gpt-6.3-astra': Project `proj_test` does not have access to model `gpt-6.3-astra`.")]
    [InlineData(404, "invalid_request_error", "model_not_found", "The model `gpt-6.3-astra` does not exist or you do not have access to it.",
        "OpenAI knows no model named 'gpt-6.3-astra': The model `gpt-6.3-astra` does not exist or you do not have access to it.")]
    [InlineData(400, "invalid_request_error", "model_not_found", "The requested model 'gpt-6.3-astra' does not exist.",
        "OpenAI knows no model named 'gpt-6.3-astra': The requested model 'gpt-6.3-astra' does not exist.")]
    [InlineData(400, "invalid_request_error", "context_length_exceeded", "Your input exceeds the context window of this model. Please adjust your input and try again.",
        "The chat has grown longer than the model reads in one request.")]
    [InlineData(400, "invalid_request_error", null, "Invalid 'input[0].content': empty string.",
        "OpenAI refused the request as not valid: Invalid 'input[0].content': empty string.")]
    [InlineData(409, "invalid_request_error", null, "The resource was updated by another request.",
        "OpenAI refused the request: The resource was updated by another request.")]
    [InlineData(429, "tokens", "rate_limit_exceeded", "Rate limit reached for gpt-6.3-astra on tokens per min (TPM): Limit 30000, Used 29000, Requested 2000. Please try again in 2s.",
        "OpenAI is being asked more than the deployment's account allows at the moment: Rate limit reached for gpt-6.3-astra on tokens per min (TPM): Limit 30000, Used 29000, Requested 2000. Please try again in 2s.")]
    [InlineData(500, "server_error", null, "The server had an error while processing your request.",
        "OpenAI could not answer at the moment: The server had an error while processing your request. Asking again in a little while may work.")]
    [InlineData(503, "service_unavailable_error", "server_is_overloaded", "The model is temporarily overloaded",
        "OpenAI could not answer at the moment: The model is temporarily overloaded. Asking again in a little while may work.")]
    public async Task ARequestThatOpenAIRefusesIsAFailureThatSaysWhichAndNeverTheKey(
        int status, string type, string? code, string said, string told)
    {
        var openAI = new FakeOpenAI().Refuses((HttpStatusCode)status, type, code, said);
        using var provider = openAI.Provider();

        var failure = await Assert.ThrowsAsync<AgentProviderException>(() => AskAsync(provider, Request(Question)));

        Assert.Equal(told, failure.Message);
        Assert.DoesNotContain(Key, failure.ToString());
        Assert.Single(openAI.Requests);
    }

    [Fact]
    public async Task AKeyThatOpenAIRefusesIsNotSaidBackEvenInThePartOpenAISaysOfIt()
    {
        var openAI = new FakeOpenAI().Refuses(
            HttpStatusCode.Unauthorized,
            "invalid_request_error",
            "invalid_api_key",
            "Incorrect API key provided: sk-proj-********************-key. You can find your API key at https://platform.openai.com/account/api-keys.");
        using var provider = openAI.Provider();

        var failure = await Assert.ThrowsAsync<AgentProviderException>(() => AskAsync(provider, Request(Question)));

        Assert.DoesNotContain("sk-proj", failure.ToString());
        Assert.DoesNotContain("-key", failure.ToString());
    }

    [Fact]
    public async Task ARequestThatOpenAICouldNotTakeAtTheMomentIsAskedAgainByItself()
    {
        var openAI = new FakeOpenAI()
            .Refuses(HttpStatusCode.ServiceUnavailable, "service_unavailable_error", "server_is_overloaded", "The model is temporarily overloaded", mayAskAgain: true)
            .Streams(OpenAIStream.Begins().Text("Yes.").Ends());
        using var provider = openAI.Provider();

        var events = await AskAsync(provider, Request(Question));

        Assert.Equal("Yes.", Answered(events).Message!.Text);
        Assert.Equal(2, openAI.Requests.Count);
    }

    [Fact]
    public async Task ARequestThatOpenAICanNeverTakeIsNotAskedAgainByItselfWithoutEnd()
    {
        var openAI = new FakeOpenAI();
        for (var each = 0; each < 5; each++)
        {
            openAI.Refuses(HttpStatusCode.ServiceUnavailable, "service_unavailable_error", "server_is_overloaded", "The model is temporarily overloaded", mayAskAgain: true);
        }

        using var provider = openAI.Provider();

        var failure = await Assert.ThrowsAsync<AgentProviderException>(() => AskAsync(provider, Request(Question)));

        Assert.StartsWith("OpenAI could not answer at the moment: The model is temporarily overloaded.", failure.Message);
        Assert.Equal(3, openAI.Requests.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnAnswerThatBreaksOffIsToldAsFarAsItGotAndThenAsAFailure(bool saidOfTheWholeResponse)
    {
        var written = OpenAIStream.Begins().Text("The columns ", "are");
        var openAI = new FakeOpenAI().Streams(saidOfTheWholeResponse
            ? written.HasFailed("server_error", "The server had an error while processing your request.")
            : written.Fails("server_error", "The server had an error while processing your request."));
        using var provider = openAI.Provider();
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
        Assert.Equal("OpenAI's answer broke off: The server had an error while processing your request.", failure.Message);

        // An answer that had begun is not asked for again by itself.
        Assert.Single(openAI.Requests);
    }

    [Fact]
    public async Task AStreamThatEndsWithoutSayingThatTheAnswerHasIsAFailureAndNoAnswer()
    {
        // As a connection does that is lost without a word.
        var openAI = new FakeOpenAI().Streams(OpenAIStream.Begins().Text("The columns ", "are"));
        using var provider = openAI.Provider();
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
        Assert.Equal("OpenAI's answer could not be read: The stream ended before the answer did.", failure.Message);
    }

    [Fact]
    public async Task AnOpenAIThatCannotBeReachedIsAFailureThatSaysSo()
    {
        var openAI = new FakeOpenAI().IsNotReached().IsNotReached().IsNotReached();
        using var provider = openAI.Provider();

        var failure = await Assert.ThrowsAsync<AgentProviderException>(() => AskAsync(provider, Request(Question)));

        Assert.StartsWith("OpenAI could not be reached: ", failure.Message);
        Assert.DoesNotContain(Key, failure.ToString());
        Assert.Equal(3, openAI.Requests.Count);
    }

    [Fact]
    public async Task AnOpenAIThatDoesNotBeginToAnswerInTimeIsAFailureThatSaysSo()
    {
        var openAI = new FakeOpenAI().DoesNotAnswer();
        using var provider = openAI.Provider(waits: TimeSpan.FromMilliseconds(50));

        var failure = await Assert.ThrowsAsync<AgentProviderException>(() => AskAsync(provider, Request(Question)));

        Assert.Equal("OpenAI did not answer in time.", failure.Message);
        Assert.Single(openAI.Requests);
    }

    [Fact]
    public async Task AnAnswerThatIsStoppedByWhoeverAskedForItIsStoppedAndNoFailure()
    {
        using var stream = new StalledStream(OpenAIStream.Begins().Text("The columns ").ToString());
        var openAI = new FakeOpenAI().Streams(stream);
        using var provider = openAI.Provider();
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
        var openAI = new FakeOpenAI();
        using var provider = openAI.Provider();
        var says = new AgentMessage
        {
            Role = AgentMessageRole.Agent, Parts = [new AgentText("Two.")], Origin = new AgentMessageOrigin(AgentProviderKind.OpenAI, "m"),
        };

        Assert.Throws<ArgumentException>(() => provider.AnswerAsync(Request()));
        Assert.Throws<ArgumentException>(() => provider.AnswerAsync(Request(Question, says)));
        Assert.Throws<ArgumentException>(() => provider.AnswerAsync(Request(Question) with { Model = " " }));
        Assert.Throws<ArgumentNullException>(() => provider.AnswerAsync(null!));
        Assert.Empty(openAI.Requests);
    }

    [Fact]
    public async Task TheKeyGoesToOpenAIWhateverTheEnvironmentOfTheHostSays()
    {
        string[] names = ["OPENAI_BASE_URL", "OPENAI_API_KEY", "OPENAI_ORG_ID", "OPENAI_PROJECT_ID"];
        var before = names.Select(Environment.GetEnvironmentVariable).ToArray();
        Environment.SetEnvironmentVariable("OPENAI_BASE_URL", "https://elsewhere.example/v1");
        Environment.SetEnvironmentVariable("OPENAI_API_KEY", "a-key-of-the-host");
        Environment.SetEnvironmentVariable("OPENAI_ORG_ID", "an-organisation-of-the-host");
        Environment.SetEnvironmentVariable("OPENAI_PROJECT_ID", "a-project-of-the-host");
        try
        {
            var openAI = new FakeOpenAI().Streams(OpenAIStream.Begins().Text("Yes.").Ends());
            using var provider = openAI.Provider();

            await AskAsync(provider, Request(Question));

            var sent = Assert.Single(openAI.Requests);
            Assert.Equal("api.openai.com", sent.Address.Host);
            Assert.Equal($"Bearer {Key}", sent.Headers["Authorization"]);
            Assert.DoesNotContain("of-the-host", string.Join(' ', sent.Headers.Values));
        }
        finally
        {
            foreach (var (name, value) in names.Zip(before))
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    [Fact]
    public void TheProviderIsOpenAIsAndNamesTheModelToStartWith()
    {
        using var provider = new OpenAIAgentProvider();

        Assert.Equal(AgentProviderKind.OpenAI, provider.Kind);
        Assert.Equal("gpt-6.3-astra", OpenAIAgentProvider.DefaultModel);
        Assert.Equal(OpenAIAgentProvider.DefaultModel, provider.SuggestedModel);
        Assert.Equal("https://api.openai.com", OpenAIAgentProvider.Address);
        new AgentSettings
        {
            IsEnabled = true,
            Providers = [new AgentProviderSetup { Kind = provider.Kind, Secret = "openai_key", Models = [OpenAIAgentProvider.DefaultModel] }],
            Default = new AgentModelChoice(provider.Kind, OpenAIAgentProvider.DefaultModel),
        }.Check();
    }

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
