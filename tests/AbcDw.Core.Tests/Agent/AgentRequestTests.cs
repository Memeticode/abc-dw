using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Agent;

/// <summary>
/// What a provider can be asked with: a chat that waits for an answer, and tools that can be
/// told apart. And what a tool must say of itself.
/// </summary>
public sealed class AgentRequestTests
{
    private static readonly AgentMessageOrigin Claude = new(AgentProviderKind.Claude, "claude-opus-5-5");

    private static readonly AgentTool ReadColumns = new()
    {
        Name = "read_columns",
        Description = "Reads the columns of a dataset.",
        InputSchema = """{"type": "object", "properties": {"dataset": {"type": "string"}}, "required": ["dataset"]}""",
    };

    private static readonly AgentMessage Question = AgentMessage.OfUser("Which columns do orders have?");

    private static readonly AgentMessage Looks = new()
    {
        Role = AgentMessageRole.Agent,
        Parts = [new AgentToolCall("call_1", "read_columns", """{"dataset":"orders"}"""), new AgentToolCall("call_2", "read_columns", """{"dataset":"lines"}""")],
        Origin = Claude,
    };

    private static readonly AgentMessage Found = new()
    {
        Role = AgentMessageRole.Tool,
        Parts = [new AgentToolResult("call_2", "order_id, sku"), new AgentToolResult("call_1", "id, placed_at")],
    };

    private static readonly AgentMessage Says = new()
    {
        Role = AgentMessageRole.Agent, Parts = [new AgentText("id and placed_at.")], Origin = Claude,
    };

    private static AgentRequest Request(params AgentMessage[] messages) => new()
    {
        Model = "claude-opus-5-5", Key = new SqlSecret("a key"), Messages = messages, Tools = [ReadColumns],
    };

    [Fact]
    public void AChatThatEndsWithTheUserOrWithResultsWaitsForAnAnswer()
    {
        Request(Question).Check();
        Request(Question, Looks, Found).Check();
        Request(Question, Looks, Found, Says, AgentMessage.OfUser("And lines?")).Check();

        // An agent that can only talk has no tools, and is told nothing before the chat.
        (Request(Question) with { Tools = [] }).Check();
        Assert.Null(Request(Question).Instructions);
    }

    [Fact]
    public void AChatBeginsWithWhatTheUserWrote()
    {
        foreach (var request in new[] { Request(), Request(Says, Question), Request(Found) })
        {
            Assert.Equal(
                "A chat begins with what the user wrote.", Assert.Throws<ArgumentException>(request.Check).Message);
        }
    }

    [Fact]
    public void AChatThatEndsWithAnAnswerHasNothingToAnswer()
    {
        var refusal = Assert.Throws<ArgumentException>(Request(Question, Looks, Found, Says).Check);

        Assert.StartsWith("The chat ends with an answer of the agent, so there is nothing to answer", refusal.Message);
    }

    [Fact]
    public void AnAnswerThatCallsToolsIsFollowedByOneResultForEachCallAndNothingElseIs()
    {
        const string follow = "An answer that calls tools is followed by the results of its calls.";
        const string each = "The results of calls follow the answer that made the calls, one result for each call of it.";
        var half = Found with { Parts = [new AgentToolResult("call_1", "id, placed_at")] };
        var other = Found with { Parts = [new AgentToolResult("call_1", "a"), new AgentToolResult("call_9", "b")] };

        Assert.Equal(follow, Assert.Throws<ArgumentException>(Request(Question, Looks, Question).Check).Message);
        Assert.Equal(follow, Assert.Throws<ArgumentException>(Request(Question, Looks).Check).Message);
        Assert.Equal(each, Assert.Throws<ArgumentException>(Request(Question, Looks, half).Check).Message);
        Assert.Equal(each, Assert.Throws<ArgumentException>(Request(Question, Looks, other).Check).Message);
        Assert.Equal(each, Assert.Throws<ArgumentException>(Request(Question, Found).Check).Message);
        Assert.Equal(each, Assert.Throws<ArgumentException>(Request(Question, Says, Found).Check).Message);
        Assert.Equal(each, Assert.Throws<ArgumentException>(Request(Question, Looks, Found, Found).Check).Message);
    }

    [Fact]
    public void AMessageThatBreaksARuleOfItsOwnIsRefusedWithTheRequest()
    {
        Assert.Equal(
            "What a user writes is text, and what they decide is of a proposal.",
            Assert.Throws<ArgumentException>(Request(Question with { Parts = [new AgentToolResult("call_1", "ok")] }).Check).Message);

        // What a user decided of a proposal, the mode they set the chat to, and the page they had
        // open are a provider's to read in words, not as they are kept.
        var decided = new AgentProposalOutcome("call_1", "reference_add_rows", AgentProposalDecision.Dismissed);
        var page = new AgentOpenPage("/reference-data/countries", "countries · Reference Data");
        foreach (var kept in new AgentPart[][] { [decided], [new AgentModeChange(AgentChatMode.Auto)], [new AgentText("Why?"), page] })
        {
            Assert.Equal(
                "What a user decided of a proposal, the mode they set a chat to, and the page they had open are told to a " +
                "provider in words. A request holds them as text.",
                Assert.Throws<ArgumentException>(Request(Question with { Parts = kept }).Check).Message);
        }
    }

    [Fact]
    public void ARequestNamesAModelAndToolsThatCanBeToldApart()
    {
        Assert.Equal(
            "A request names the model that is to answer.",
            Assert.Throws<ArgumentException>((Request(Question) with { Model = " " }).Check).Message);
        Assert.Equal(
            "Two tools are named 'read_columns'. Each tool has a name of its own.",
            Assert.Throws<ArgumentException>(
                (Request(Question) with { Tools = [ReadColumns, ReadColumns with { Description = "Another." }] }).Check).Message);
    }

    [Fact]
    public void TheKeyOfARequestIsNotShownWithIt()
    {
        var request = Request(Question) with { Key = new SqlSecret("sk-ant-very-secret") };

        Assert.DoesNotContain("very-secret", request.ToString());
    }

    // Tools

    [Theory]
    [InlineData("read_columns")]
    [InlineData("a")]
    [InlineData("list_2_datasets")]
    public void AToolIsNamedInLowerCaseLettersDigitsAndUnderscores(string name)
    {
        (ReadColumns with { Name = name }).Check();
        (ReadColumns with { Name = new string('a', AgentTool.MaxNameLength) }).Check();
    }

    [Theory]
    [InlineData("")]
    [InlineData("ReadColumns")]
    [InlineData("read-columns")]
    [InlineData("read columns")]
    [InlineData("_read")]
    [InlineData("2_read")]
    [InlineData("read_columns\n")]
    public void AToolOfAnotherNameIsRefused(string name)
    {
        var refusal = Assert.Throws<ArgumentException>((ReadColumns with { Name = name }).Check);

        Assert.Equal(
            $"The name '{name}' of a tool must be 1 to 64 characters, start with a lower-case letter, and contain only " +
            "lower-case ASCII letters, digits, and underscores.",
            refusal.Message);
        Assert.Throws<ArgumentException>((ReadColumns with { Name = new string('a', AgentTool.MaxNameLength + 1) }).Check);
    }

    [Fact]
    public void AToolSaysWhatItIsForAndWhatItIsCalledWith()
    {
        Assert.Equal(
            "Tool 'read_columns' says nothing of what it is for.",
            Assert.Throws<ArgumentException>((ReadColumns with { Description = " " }).Check).Message);

        foreach (var schema in new[] { "", "[]", "\"object\"", "{\"type\": " })
        {
            Assert.Equal(
                "What tool 'read_columns' is called with is described by a JSON Schema of an object.",
                Assert.Throws<ArgumentException>((ReadColumns with { InputSchema = schema }).Check).Message);
        }
    }
}
