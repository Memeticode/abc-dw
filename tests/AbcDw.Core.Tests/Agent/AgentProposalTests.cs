using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Agent;

/// <summary>
/// The changes the agent proposes in a chat, and what becomes of each: open until its user
/// decides it or writes something else, and then made, refused, dismissed, or lapsed.
/// </summary>
public sealed class AgentProposalTests
{
    private static readonly AgentMessageOrigin Claude = new(AgentProviderKind.Claude, "claude-opus-5-5");

    private static readonly AgentToolCatalog Catalog = new(
        [new AgentToolArea("reference_data", "Reference data.")],
        [
            new AgentToolEntry
            {
                Name = "reference_add_rows",
                Area = "reference_data",
                Summary = "Adds rows.",
                InputSchema = """{"type":"object","properties":{"id":{"type":"string"}},"required":["id"]}""",
                Role = UserRole.Engineer,
                Changes = true,
            },
        ]);

    private static AgentToolCall Use(string id) =>
        new(id, AgentToolCatalog.UseTool, """{"tool":"reference_add_rows","input":{"id":"countries"}}""");

    private static AgentMessage Agent(string? text, params AgentToolCall[] calls) => new()
    {
        Role = AgentMessageRole.Agent,
        Parts = [.. text is null ? [] : new AgentPart[] { new AgentText(text) }, .. calls],
        Origin = Claude,
    };

    private static AgentMessage Found(params AgentToolResult[] results) => new() { Role = AgentMessageRole.Tool, Parts = results };

    private static AgentToolResult Proposed(string id) => new(id, """{"proposed":true}""") { IsProposal = true };

    private static AgentMessage Decided(params AgentProposalOutcome[] outcomes) => new() { Role = AgentMessageRole.User, Parts = outcomes };

    private static IReadOnlyList<AgentChatMessage> Chat(params AgentMessage[] messages) =>
        messages.Select((message, at) => new AgentChatMessage(at + 1, message, DateTimeOffset.UnixEpoch)).ToArray();

    private static (string CallId, AgentProposalState State)[] States(params AgentMessage[] messages) =>
        AgentProposal.Of(Chat(messages), Catalog).Select(proposal => (proposal.CallId, proposal.State)).ToArray();

    [Fact]
    public void AUseOfAToolThatWasAnsweredAsAProposalIsOpenUntilItsUserDecidesIt()
    {
        AgentMessage[] proposed =
        [
            AgentMessage.OfUser("Add Finland and Iceland."),
            Agent("I will.", Use("c1"), Use("c2"), new AgentToolCall("c3", AgentToolCatalog.ListTool, "{}")),
            Found(Proposed("c1"), Proposed("c2"), new AgentToolResult("c3", "{}")),
            Agent("I have proposed both."),
        ];

        // A call that was run, such as a listing, is no proposal.
        var open = AgentProposal.Of(Chat(proposed), Catalog);
        Assert.Equal([("c1", AgentProposalState.Open), ("c2", AgentProposalState.Open)], open.Select(each => (each.CallId, each.State)));
        Assert.Equal((2, "reference_add_rows", """{"id":"countries"}"""), (open[0].Number, open[0].Use.Name, open[0].Use.Input));
        Assert.Equal("Adds rows.", open[0].Use.Tool!.Summary);
        Assert.Null(open[0].Outcome);

        // Decided, each says what was decided and what came of it. The other stays open, also while the agent goes on.
        var made = new AgentProposalOutcome("c1", "reference_add_rows", AgentProposalDecision.Confirmed, """{"rows":1}""");
        Assert.Equal(
            [("c1", AgentProposalState.Made), ("c2", AgentProposalState.Open)],
            States([.. proposed, Decided(made), Agent("Finland is in.")]));
        Assert.Equal(made, AgentProposal.Of(Chat([.. proposed, Decided(made)]), Catalog)[0].Outcome);
        Assert.Equal(
            [("c1", AgentProposalState.Refused), ("c2", AgentProposalState.Dismissed)],
            States(
            [
                .. proposed,
                Decided(new AgentProposalOutcome("c1", "reference_add_rows", AgentProposalDecision.Confirmed, "The key is there.", IsError: true)),
                Agent("That was refused."),
                Decided(new AgentProposalOutcome("c2", "reference_add_rows", AgentProposalDecision.Dismissed)),
            ]));
    }

    [Fact]
    public void AProposalIsFoundByItsCallAndDecidedOnlyWhileItIsOpen()
    {
        AgentMessage[] proposed =
        [
            AgentMessage.OfUser("Add Finland, Iceland, Estonia, and Latvia."),
            Agent("I will.", Use("c1"), Use("c2"), Use("c3"), Use("c4"), Use("c5")),
            Found(Proposed("c1"), Proposed("c2"), Proposed("c3"), Proposed("c4"), Proposed("c5")),
        ];
        var open = AgentProposal.Find(Chat(proposed), Catalog, "c2")!;
        Assert.Equal(("c2", AgentProposalState.Open), (open.CallId, open.State));
        Assert.Same(open, open.RequireOpen());
        Assert.Null(AgentProposal.Find(Chat(proposed), Catalog, "c9"));

        // What its user decides is a message of theirs that holds the decision, and nothing they wrote.
        var made = open.Decided(AgentProposalDecision.Confirmed, """{"rows":1}""");
        Assert.Equal((AgentMessageRole.User, true, ""), (made.Role, made.IsDecision, made.Text));
        Assert.Equal(
            new AgentProposalOutcome("c2", "reference_add_rows", AgentProposalDecision.Confirmed, """{"rows":1}"""), Assert.Single(made.Parts));
        var first = AgentProposal.Find(Chat(proposed), Catalog, "c1")!;
        var third = AgentProposal.Find(Chat(proposed), Catalog, "c3")!;

        // Once decided, or once its user wrote something else, a proposal is decided no more, and says what became of it.
        var later = Chat(
        [
            .. proposed,
            first.Decided(AgentProposalDecision.Confirmed, "Done."),
            open.Decided(AgentProposalDecision.Confirmed, "It is there already.", isError: true),
            third.Decided(AgentProposalDecision.Dismissed),
            AgentMessage.OfUser("Leave the rest."),
        ]);
        string WhyNot(string call) =>
            Assert.Throws<InvalidOperationException>(() => AgentProposal.Find(later, Catalog, call)!.RequireOpen()).Message;

        Assert.Equal("This change was confirmed already, and made.", WhyNot("c1"));
        Assert.Equal(
            "This change was confirmed already, and the deployment refused to make it. Ask the agent to propose it again.", WhyNot("c2"));
        Assert.Equal("This proposal was dismissed. Ask the agent to propose the change again.", WhyNot("c3"));
        Assert.Equal(
            "This proposal has lapsed, since something else was written in the chat after it. Ask the agent to propose the change again.",
            WhyNot("c4"));
    }

    [Fact]
    public void AProposalItsUserWritesPastHasLapsedAndOneMadeAfterwardsIsOpen()
    {
        Assert.Equal(
            [("c1", AgentProposalState.Lapsed), ("c2", AgentProposalState.Made), ("c4", AgentProposalState.Open)],
            States(
            [
                AgentMessage.OfUser("Add Finland and Iceland."),
                Agent(null, Use("c1"), Use("c2")),
                Found(Proposed("c1"), Proposed("c2")),
                Agent("I have proposed both."),
                Decided(new AgentProposalOutcome("c2", "reference_add_rows", AgentProposalDecision.Confirmed, "{}")),
                Agent("Iceland is in."),
                AgentMessage.OfUser("Now add Greenland."),
                Agent(null, Use("c4")),
                Found(Proposed("c4")),
            ]));

        // What was decided of a proposal there is none of changes nothing, and a chat with no proposal has none.
        Assert.Empty(States(
        [
            AgentMessage.OfUser("Hello."),
            Agent("Hello."),
            Decided(new AgentProposalOutcome("c9", "reference_add_rows", AgentProposalDecision.Dismissed)),
        ]));
        Assert.Empty(States());
    }

    [Fact]
    public void WhatAUserDecidedIsAMessageOfTheirsThatIsNothingTheyWroteAndIsToldToTheAgentInWords()
    {
        var made = new AgentProposalOutcome("c1", "reference_add_rows", AgentProposalDecision.Confirmed, """{"rows":1}""");
        var refused = made with { Content = "The key is there.", IsError = true };
        var dismissed = new AgentProposalOutcome("c1", "reference_add_rows", AgentProposalDecision.Dismissed);

        var decision = Decided(made);
        decision.Check();
        Assert.True(decision.IsDecision);
        Assert.Equal("", decision.Text);
        Assert.False(AgentMessage.OfUser("Add Finland.").IsDecision);

        Assert.Equal(
            """[The person confirmed the change you proposed with reference_add_rows (call c1), and it was made. The deployment answered: {"rows":1}]""",
            made.AsToldToTheAgent());
        Assert.Equal(
            "[The person confirmed the change you proposed with reference_add_rows (call c1), and the deployment refused to make it: The key is there.]",
            refused.AsToldToTheAgent());
        Assert.Equal(
            "[The person dismissed the change you proposed with reference_add_rows (call c1). It was not made. Do not propose it again unless they ask.]",
            dismissed.AsToldToTheAgent());

        // It is the user's, is not mixed with what they wrote, and says what it is about.
        Assert.Throws<ArgumentException>(() => (Decided(made) with { Role = AgentMessageRole.Agent, Origin = Claude }).Check());
        Assert.Throws<ArgumentException>(() => (Decided(made) with { Role = AgentMessageRole.Tool }).Check());
        Assert.Throws<ArgumentException>(
            () => new AgentMessage { Role = AgentMessageRole.User, Parts = [new AgentText("And Iceland."), made] }.Check());
        Assert.Throws<ArgumentException>(() => Decided(made with { CallId = " " }).Check());
        Assert.Throws<ArgumentException>(() => Decided(made with { Tool = "Add Rows" }).Check());
        Assert.Throws<ArgumentException>(() => Decided(made with { Decision = (AgentProposalDecision)7 }).Check());
        Assert.Throws<ArgumentException>(() => Decided(dismissed with { IsError = true }).Check());
    }

    [Fact]
    public void WhatTheAgentIsToldOfTheChatsModeLeavesAProposalOpenAndAChangeThatWasMadeIsNoProposal()
    {
        AgentMessage[] chat =
        [
            AgentMessage.OfUser("Add Finland and Iceland."),
            Agent("I will.", Use("c1")),
            Found(Proposed("c1")),
            Agent("I have proposed it."),
            AgentMessage.OfMode(AgentChatMode.Auto),
        ];

        // Its user set the chat to auto, which is nothing they wrote: what was proposed before stays theirs to decide.
        Assert.Equal([("c1", AgentProposalState.Open)], States(chat));

        // In auto mode the change is made, and what was made is not put to anyone.
        Assert.Equal(
            [("c1", AgentProposalState.Lapsed)],
            States(
            [
                .. chat,
                AgentMessage.OfUser("And Norway."),
                Agent(null, Use("c2")),
                Found(new AgentToolResult("c2", """{"made":true}""") { IsChange = true }),
            ]));
    }
}
