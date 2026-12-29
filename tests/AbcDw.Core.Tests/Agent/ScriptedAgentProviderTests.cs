using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Agent;

/// <summary>
/// The provider that answers from a script: that it tells an answer the way every provider
/// does, holds a request to the same rules, and answers in the order it was told to.
/// </summary>
public sealed class ScriptedAgentProviderTests
{
    private static readonly AgentToolCall ReadColumns = new("call_1", "read_columns", """{"dataset":"orders"}""");

    private static AgentRequest Request(string text = "Which columns do orders have?", string model = "a-model") => new()
    {
        Model = model, Key = new SqlSecret("no key at all"), Messages = [AgentMessage.OfUser(text)],
    };

    private static async Task<List<AgentAnswerEvent>> AskAsync(
        ScriptedAgentProvider provider, AgentRequest request, CancellationToken stopped = default)
    {
        var events = new List<AgentAnswerEvent>();
        await foreach (var each in provider.AnswerAsync(request, stopped))
        {
            events.Add(each);
        }

        return events;
    }

    [Fact]
    public async Task AnAnswerIsToldAWordAtATimeAndThenWhole()
    {
        var provider = new ScriptedAgentProvider(AgentProviderKind.Claude).Says("id, placed_at and total.");

        var events = await AskAsync(provider, Request(model: "claude-opus-5-5"));

        Assert.Equal(
            ["id, ", "placed_at ", "and ", "total."],
            events.Take(4).Select(piece => Assert.IsType<AgentAnswerText>(piece).Text));
        var answered = Assert.IsType<AgentAnswered>(events[4]);
        Assert.Equal(5, events.Count);
        Assert.Equal(AgentAnswerEnd.Finished, answered.End);
        Assert.Equal(
            new AgentMessage
            {
                Role = AgentMessageRole.Agent,
                Parts = [new AgentText("id, placed_at and total.")],
                Origin = new AgentMessageOrigin(AgentProviderKind.Claude, "claude-opus-5-5"),
            },
            answered.Message);
        answered.Message!.Check();
    }

    [Fact]
    public async Task AnAnswerWithCallsEndsToCallThemWithOrWithoutText()
    {
        var provider = new ScriptedAgentProvider(AgentProviderKind.Claude)
            .Says("Let me look.", ReadColumns)
            .Says(null, ReadColumns, ReadColumns with { Id = "call_2" });

        var first = Assert.IsType<AgentAnswered>((await AskAsync(provider, Request()))[^1]);
        var second = Assert.IsType<AgentAnswered>(Assert.Single(await AskAsync(provider, Request())));

        Assert.Equal(AgentAnswerEnd.CallsTools, first.End);
        Assert.Equal([new AgentText("Let me look."), ReadColumns], first.Message!.Parts);
        Assert.Equal(AgentAnswerEnd.CallsTools, second.End);
        Assert.Equal(["call_1", "call_2"], second.Message!.ToolCalls.Select(call => call.Id));
        second.Message.Check();
    }

    [Fact]
    public async Task TheAnswersComeInTheOrderOfTheScriptWhateverIsAskedAndWhatWasAskedIsKept()
    {
        var provider = new ScriptedAgentProvider(AgentProviderKind.Claude).Says("One.").Says("Two.");
        Assert.Equal(2, provider.Remaining);

        var one = await AskAsync(provider, Request("First?"));
        var two = await AskAsync(provider, Request("Second?"));

        Assert.Equal("One.", Assert.IsType<AgentAnswered>(one[^1]).Message!.Text);
        Assert.Equal("Two.", Assert.IsType<AgentAnswered>(two[^1]).Message!.Text);
        Assert.Equal(["First?", "Second?"], provider.Requests.Select(request => request.Messages[0].Text));
        Assert.Equal(0, provider.Remaining);

        var none = await Assert.ThrowsAsync<AgentProviderException>(() => AskAsync(provider, Request("Third?")));
        Assert.Equal("The script has no answer left for this request.", none.Message);
        Assert.Equal(3, provider.Requests.Count);
    }

    [Fact]
    public async Task AnAnswerCanBeCutOffOrDeclinedAtOnceOrPartWay()
    {
        var provider = new ScriptedAgentProvider(AgentProviderKind.Claude)
            .IsCutOff("The columns are id, pla")
            .Declines("This request was declined.")
            .Declines(text: "The first step is");

        var cutOff = Assert.IsType<AgentAnswered>((await AskAsync(provider, Request()))[^1]);
        var declined = Assert.IsType<AgentAnswered>(Assert.Single(await AskAsync(provider, Request())));
        var partWay = Assert.IsType<AgentAnswered>((await AskAsync(provider, Request()))[^1]);

        Assert.Equal((AgentAnswerEnd.CutOff, "The columns are id, pla"), (cutOff.End, cutOff.Message!.Text));
        Assert.Equal((AgentAnswerEnd.Declined, null, "This request was declined."), (declined.End, declined.Message, declined.Explanation));
        Assert.Equal((AgentAnswerEnd.Declined, "The first step is", null), (partWay.End, partWay.Message!.Text, partWay.Explanation));
    }

    [Fact]
    public async Task ARequestCanFailAtOnceOrAfterAnAnswerHadBegun()
    {
        var provider = new ScriptedAgentProvider(AgentProviderKind.Claude)
            .Fails("The provider did not let the deployment in.")
            .Fails("The answer broke off.", text: "The columns are");
        var told = new List<AgentAnswerEvent>();

        var atOnce = await Assert.ThrowsAsync<AgentProviderException>(() => AskAsync(provider, Request()));
        var partWay = await Assert.ThrowsAsync<AgentProviderException>(async () =>
        {
            await foreach (var each in provider.AnswerAsync(Request()))
            {
                told.Add(each);
            }
        });

        Assert.Equal("The provider did not let the deployment in.", atOnce.Message);
        Assert.Equal("The answer broke off.", partWay.Message);
        Assert.Equal(["The ", "columns ", "are"], told.Select(piece => Assert.IsType<AgentAnswerText>(piece).Text));
    }

    [Fact]
    public async Task ARequestIsHeldToTheRulesEveryProviderHoldsOneTo()
    {
        var provider = new ScriptedAgentProvider(AgentProviderKind.Claude).Says("One.");

        Assert.Throws<ArgumentException>(() => provider.AnswerAsync(Request() with { Messages = [] }));
        Assert.Throws<ArgumentException>(() => provider.AnswerAsync(Request() with { Model = " " }));
        Assert.Throws<ArgumentNullException>(() => provider.AnswerAsync(null!));

        // A request that was refused was not asked, and used no answer of the script.
        Assert.Empty(provider.Requests);
        Assert.Equal(1, provider.Remaining);
        Assert.Equal("One.", Assert.IsType<AgentAnswered>((await AskAsync(provider, Request()))[^1]).Message!.Text);
    }

    [Fact]
    public async Task AnAnswerThatIsStoppedIsNotToldToItsEnd()
    {
        var provider = new ScriptedAgentProvider(AgentProviderKind.Claude).Says("One two three four.");
        using var stopped = new CancellationTokenSource();
        var told = new List<AgentAnswerEvent>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var each in provider.AnswerAsync(Request(), stopped.Token))
            {
                told.Add(each);
                stopped.Cancel();
            }
        });

        Assert.Equal(["One "], told.Select(piece => Assert.IsType<AgentAnswerText>(piece).Text));
    }

    [Fact]
    public async Task AnAnswerCanWaitPartWayUntilItIsLetGoOnOrIsStoppedThere()
    {
        var let = new TaskCompletionSource();
        var never = new TaskCompletionSource();
        var provider = new ScriptedAgentProvider(AgentProviderKind.Claude)
            .Waits("Counting the", let.Task, " rows: 3.")
            .Waits("Counting", never.Task, " on.");

        // It is told as far as it goes, and no further until it is let.
        var told = new List<AgentAnswerEvent>();
        var reached = new TaskCompletionSource();
        var answering = Task.Run(async () =>
        {
            await foreach (var each in provider.AnswerAsync(Request()))
            {
                told.Add(each);
                if (told.Count == 2)
                {
                    reached.SetResult();
                }
            }
        });
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(2, told.Count);
        Assert.False(answering.IsCompleted);

        let.SetResult();
        await answering.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        var answered = Assert.IsType<AgentAnswered>(told[^1]);
        Assert.Equal("Counting the rows: 3.", answered.Message!.Text);
        Assert.Equal(AgentAnswerEnd.Finished, answered.End);
        Assert.Equal("Counting the rows: 3.", string.Concat(told.OfType<AgentAnswerText>().Select(piece => piece.Text)));

        // Stopped while it waits, it ends there, and is not told whole.
        using var stopped = new CancellationTokenSource();
        var pieces = new List<AgentAnswerEvent>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var each in provider.AnswerAsync(Request(), stopped.Token))
            {
                pieces.Add(each);
                stopped.Cancel();
            }
        });
        Assert.Equal(["Counting"], pieces.Select(piece => Assert.IsType<AgentAnswerText>(piece).Text));
        // An answer can also wait for a time, which begins when it has told what comes before.
        provider.Waits("After a", TimeSpan.FromMilliseconds(50), " moment.");
        await Task.Delay(100, TestContext.Current.CancellationToken);
        var started = DateTime.UtcNow;
        var later = await AskAsync(provider, Request());
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(40), "The answer did not wait.");
        Assert.Equal("After a moment.", Assert.IsType<AgentAnswered>(later[^1]).Message!.Text);
        Assert.Throws<ArgumentException>(() => provider.Waits(" ", never.Task, "on"));
        Assert.Throws<ArgumentException>(() => provider.Waits("Counting", never.Task, " "));
        Assert.Equal(0, provider.Remaining);
    }

    [Fact]
    public async Task ARequestForTheNameOfAChatIsAnsweredWithANameAndTakesNoAnswerOfTheScript()
    {
        var provider = new ScriptedAgentProvider(AgentProviderKind.OpenAI).Says("id, placed_at and total.").Names("Columns of orders");
        var naming = Request() with { Instructions = AgentChatNamer.Instructions };

        // The name is told as a model tells it: as text, then whole, and as said to its end.
        var events = await AskAsync(provider, naming);
        Assert.Equal("Columns of orders", Assert.IsType<AgentAnswerText>(events[0]).Text);
        var named = Assert.IsType<AgentAnswered>(events[^1]);
        Assert.Equal(AgentAnswerEnd.Finished, named.End);
        Assert.Equal("Columns of orders", named.Message!.Text);
        Assert.Equal(new AgentMessageOrigin(AgentProviderKind.OpenAI, "a-model"), named.Message.Origin);

        // The answer of the script is still there for the request that asks for one, and each kind of request is kept apart.
        Assert.Equal(1, provider.Remaining);
        Assert.Equal([naming], provider.NamingRequests);
        Assert.Empty(provider.Requests);
        var answered = await AskAsync(provider, Request());
        Assert.Equal("id, placed_at and total.", Assert.IsType<AgentAnswered>(answered[^1]).Message!.Text);
        Assert.Single(provider.Requests);

        // A script that was given no name, or no more of them, fails a request for one, and holds it to the rules of any request.
        var none = await Assert.ThrowsAsync<AgentProviderException>(() => AskAsync(provider, naming));
        Assert.Equal("The script has no name for this chat.", none.Message);
        Assert.Equal(2, provider.NamingRequests.Count);
        Assert.Throws<ArgumentException>(() => provider.AnswerAsync(naming with { Model = " " }));
        Assert.Throws<ArgumentException>(() => provider.Names(" "));
    }

    [Fact]
    public void AnAnswerOfTheScriptSaysSomethingAndItsCallsAreCalls()
    {
        var provider = new ScriptedAgentProvider(AgentProviderKind.Claude);

        Assert.Equal(
            "An answer of the script says something: text, calls of tools, or both.",
            Assert.Throws<ArgumentException>(() => provider.Says(" ")).Message);
        Assert.Throws<ArgumentException>(() => provider.IsCutOff(""));
        Assert.Throws<ArgumentException>(() => provider.Says("Look.", ReadColumns with { Tool = "Read Columns" }));
        Assert.Throws<ArgumentException>(() => provider.Says("Look.", ReadColumns, ReadColumns));
        Assert.Throws<ArgumentException>(() => provider.Fails(" "));
        Assert.Equal(0, provider.Remaining);
        Assert.Equal(AgentProviderKind.Claude, provider.Kind);
    }
}
