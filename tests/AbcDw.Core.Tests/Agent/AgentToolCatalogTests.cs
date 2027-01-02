using System.Text.Json.Nodes;
using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Agent;

/// <summary>
/// The catalogue of the agent's tools: the two tools a provider is sent in the place of all of
/// them, what is listed to a user of a role, and what using a tool takes before it is run.
/// </summary>
public sealed class AgentToolCatalogTests
{
    private static AgentToolEntry Tool(string name, string area, UserRole role, string? schema = null, string? details = null) => new()
    {
        Name = name,
        Area = area,
        Summary = $"Does {name}.",
        Details = details,
        InputSchema = schema ?? """{"type":"object","properties":{"id":{"type":"string"}},"required":["id"],"additionalProperties":false}""",
        Role = role,
    };

    private static readonly AgentToolCatalog Catalog = new(
        [
            new AgentToolArea("reference_data", "Reference data: small tables."),
            new AgentToolArea("administration", "How the deployment is set up."),
        ],
        [
            Tool("reference_list", "reference_data", UserRole.Consumer, """{"type":"object","properties":{},"additionalProperties":false}"""),
            Tool("reference_rows", "reference_data", UserRole.Consumer, details: "A filter is written column:operator:value."),
            Tool("reference_drop", "reference_data", UserRole.Engineer),
            Tool("user_list", "administration", UserRole.Engineer, """{"type":"object","properties":{},"additionalProperties":false}"""),
            Tool("user_add", "administration", UserRole.Administrator),
        ]);

    /// <summary>Keeps what it was asked to run, and answers with it.</summary>
    private sealed class Runner : IAgentToolRunner
    {
        public List<(string Tool, string Input)> Asked { get; } = [];

        /// <summary>Why the agent said each change is made, in the order it was asked.</summary>
        public List<string?> Whys { get; } = [];

        public Task<AgentToolOutcome> RunAsync(
            AgentToolEntry tool, string input, string? why, CancellationToken cancellationToken = default)
        {
            Asked.Add((tool.Name, input));
            Whys.Add(why);
            return Task.FromResult(new AgentToolOutcome($"ran {tool.Name}", IsError: input.Contains("fails")));
        }
    }

    private static AgentToolCall Call(string tool, string input) => new("call_1", tool, input);

    private static async Task<(AgentToolResult Result, Runner Runner)> RunAsync(string tool, string input, UserRole role = UserRole.Engineer)
    {
        var runner = new Runner();
        return (await Catalog.RunAsync(Call(tool, input), role, runner, TestContext.Current.CancellationToken), runner);
    }

    [Fact]
    public void AProviderIsSentTheSameTwoToolsWhateverTheCatalogueHolds()
    {
        Assert.Equal(["list_tools", "use_tool"], AgentToolCatalog.Tools.Select(tool => tool.Name));
        Assert.All(AgentToolCatalog.Tools, tool => tool.Check());
        Assert.Same(AgentToolCatalog.Tools, AgentToolCatalog.Tools);

        // Neither names a tool of any catalogue: what there is, is asked.
        Assert.All(AgentToolCatalog.Tools, tool => Assert.DoesNotContain("reference", tool.Description + tool.InputSchema));
    }

    [Fact]
    public void AUserIsListedTheToolsTheirRoleMayUseByArea()
    {
        Assert.Equal(["reference_list", "reference_rows"], Catalog.For(UserRole.Consumer).Select(tool => tool.Name));
        Assert.Equal(
            ["reference_list", "reference_rows", "reference_drop", "user_list"], Catalog.For(UserRole.Engineer).Select(tool => tool.Name));
        Assert.Equal(5, Catalog.For(UserRole.Administrator).Count);

        // An area in which a user has no tool is not one they are told of.
        Assert.Equal(["reference_data"], Catalog.AreasFor(UserRole.Consumer).Select(area => area.Name));
        Assert.Equal(["reference_data", "administration"], Catalog.AreasFor(UserRole.Engineer).Select(area => area.Name));

        // Without an area the list names each tool with what it does, and says what to do next.
        var all = JsonNode.Parse(Catalog.List(UserRole.Engineer))!;
        Assert.Equal(["reference_data", "administration"], all["areas"]!.AsArray().Select(area => area!["area"]!.GetValue<string>()));
        Assert.Equal("Reference data: small tables.", all["areas"]![0]!["about"]!.GetValue<string>());
        Assert.Equal(
            ["reference_list", "reference_rows", "reference_drop"],
            all["areas"]![0]!["tools"]!.AsArray().Select(tool => tool!["name"]!.GetValue<string>()));
        Assert.Equal("Does reference_rows.", all["areas"]![0]!["tools"]![1]!["does"]!.GetValue<string>());
        Assert.Null(all["areas"]![0]!["tools"]![1]!["input"]);
        Assert.Equal(["user_list"], all["areas"]![1]!["tools"]!.AsArray().Select(tool => tool!["name"]!.GetValue<string>()));
        Assert.Contains("list_tools with an area", all["next"]!.GetValue<string>());
        Assert.DoesNotContain("user_", Catalog.List(UserRole.Consumer));
        Assert.DoesNotContain("reference_drop", Catalog.List(UserRole.Consumer));

        // With an area it says what each of its tools takes, and how.
        var area = JsonNode.Parse(Catalog.List(UserRole.Consumer, "reference_data"))!;
        Assert.Equal("reference_data", area["area"]!.GetValue<string>());
        Assert.Equal(["reference_list", "reference_rows"], area["tools"]!.AsArray().Select(tool => tool!["name"]!.GetValue<string>()));
        Assert.Equal("A filter is written column:operator:value.", area["tools"]![1]!["how"]!.GetValue<string>());
        Assert.Null(area["tools"]![0]!["how"]);
        Assert.Equal("string", area["tools"]![1]!["input"]!["properties"]!["id"]!["type"]!.GetValue<string>());
        Assert.Equal(["id"], area["tools"]![1]!["input"]!["required"]!.AsArray().Select(name => name!.GetValue<string>()));
    }

    [Fact]
    public async Task ListingAnswersTheCallAndAnAreaThereIsNoneOfForTheUserIsSaid()
    {
        var (listed, runner) = await RunAsync("list_tools", "{}", UserRole.Consumer);
        Assert.Equal(new AgentToolResult("call_1", Catalog.List(UserRole.Consumer)), listed);

        var (area, _) = await RunAsync("list_tools", """{"area":"reference_data"}""", UserRole.Consumer);
        Assert.Equal(Catalog.List(UserRole.Consumer, "reference_data"), area.Content);

        // An area is taken as it is meant, however it was written.
        var (meant, _) = await RunAsync("list_tools", """{"area":" Reference Data "}""", UserRole.Consumer);
        Assert.Equal(area, meant);

        // An area that only others have tools in is, to this user's agent, no area.
        foreach (var name in new[] { "administration", "nothing" })
        {
            var (none, _) = await RunAsync("list_tools", $$"""{"area":"{{name}}"}""", UserRole.Consumer);
            Assert.True(none.IsError);
            Assert.Equal($"There is no area '{name}'. The areas are: reference_data.", none.Content);
        }

        Assert.Empty(runner.Asked);
    }

    [Fact]
    public async Task UsingAToolRunsItWithItsInputForAUserWhoseRoleMayUseIt()
    {
        var (used, runner) = await RunAsync("use_tool", """{"tool":"reference_rows","input":{"id":"countries"}}""", UserRole.Consumer);
        Assert.Equal(new AgentToolResult("call_1", "ran reference_rows"), used);
        Assert.Equal([("reference_rows", """{"id":"countries"}""")], runner.Asked);

        // A tool that takes nothing is used without an input, and what a tool says went wrong is the result.
        var (listed, without) = await RunAsync("use_tool", """{"tool":"reference_list"}""");
        Assert.False(listed.IsError);
        Assert.Equal([("reference_list", "{}")], without.Asked);
        var (failed, _) = await RunAsync("use_tool", """{"tool":"reference_rows","input":{"id":"fails"}}""");
        Assert.True(failed.IsError);

        // A tool the user's role may not use is not run, and is not said to be there.
        var (refused, never) = await RunAsync("use_tool", """{"tool":"user_add","input":{"id":"ana"}}""");
        Assert.True(refused.IsError);
        Assert.Equal("There is no tool 'user_add'. Call list_tools for the tools there are.", refused.Content);
        Assert.Empty(never.Asked);
        var (allowed, administrator) = await RunAsync("use_tool", """{"tool":"user_add","input":{"id":"ana"}}""", UserRole.Administrator);
        Assert.False(allowed.IsError);
        Assert.Single(administrator.Asked);

        // A tool that is called by its own name, and not through the tool that uses one, is used all the same.
        var (direct, called) = await RunAsync("reference_rows", """{"id":"countries"}""", UserRole.Consumer);
        Assert.Equal(new AgentToolResult("call_1", "ran reference_rows"), direct);
        Assert.Equal([("reference_rows", """{"id":"countries"}""")], called.Asked);
    }

    [Theory]
    [InlineData("use_tool", "{}", "Say which tool to use, as \"tool\": the name list_tools gives it.")]
    [InlineData("use_tool", """{"tool":7}""", "Say which tool to use")]
    [InlineData("use_tool", """{"tool":"reference_nothing"}""", "There is no tool 'reference_nothing'. Call list_tools for the tools there are.")]
    [InlineData("use_tool", """{"tool":"reference_rows"}""", "The tool 'reference_rows' needs 'id'. It takes: id.")]
    [InlineData("use_tool", """{"tool":"reference_rows","input":{"id":"countries","rows":5}}""", "The tool 'reference_rows' does not take 'rows'. It takes: id.")]
    [InlineData("use_tool", """{"tool":"reference_list","input":{"id":"countries"}}""", "The tool 'reference_list' does not take 'id'. It takes nothing.")]
    [InlineData("use_tool", """{"tool":"reference_rows","input":"countries"}""", "The input of the tool 'reference_rows' is a JSON object.")]
    [InlineData("use_tool", "[]", "The input of a call is a JSON object.")]
    [InlineData("use_tool", "not json", "The input of a call is a JSON object.")]
    [InlineData("reference_nothing", """{"id":"countries"}""", "There is no tool 'reference_nothing'. You have two: list_tools, and use_tool for what it lists.")]
    [InlineData("user_add", """{"id":"ana"}""", "There is no tool 'user_add'. You have two: list_tools, and use_tool for what it lists.")]
    [InlineData("reference_rows", """{"rows":5}""", "The tool 'reference_rows' needs 'id'. It takes: id.")]
    public async Task ACallThatCannotBeAnsweredSaysWhatIsWrongWithItAndRunsNothing(string tool, string input, string says)
    {
        var (result, runner) = await RunAsync(tool, input);

        Assert.True(result.IsError);
        Assert.Equal("call_1", result.CallId);
        Assert.StartsWith(says, result.Content);
        Assert.Empty(runner.Asked);
    }

    [Fact]
    public void ACallIsDescribedByTheToolItUsesAndWhatItGivesIt()
    {
        var use = Catalog.Describe(Call("use_tool", """{"tool":"reference_rows","input":{"id":"countries"}}"""));
        Assert.Equal(("reference_rows", "Does reference_rows.", """{"id":"countries"}"""), (use.Name, use.Tool?.Summary, use.Input));

        // A use of a tool there is none of names what was asked for, and a listing is the listing.
        var unknown = Catalog.Describe(Call("use_tool", """{"tool":"reference_nothing"}"""));
        Assert.Equal(("reference_nothing", null, "{}"), (unknown.Name, unknown.Tool, unknown.Input));
        var listing = Catalog.Describe(Call("list_tools", """{"area":"reference_data"}"""));
        Assert.Equal(("list_tools", null, """{"area":"reference_data"}"""), (listing.Name, listing.Tool, listing.Input));
        Assert.Equal("use_tool", Catalog.Describe(Call("use_tool", "not json")).Name);
        var direct = Catalog.Describe(Call("reference_rows", """{"id":"countries"}"""));
        Assert.Equal(("reference_rows", "Does reference_rows.", """{"id":"countries"}"""), (direct.Name, direct.Tool?.Summary, direct.Input));
    }

    [Fact]
    public void ACatalogueHoldsToolsWithNamesOfTheirOwnEachInAnAreaThereIs()
    {
        AgentToolArea[] areas = [new("reference_data", "Reference data.")];

        Assert.Throws<ArgumentException>(() => new AgentToolCatalog(areas, [Tool("user_list", "administration", UserRole.Engineer)]));
        Assert.Throws<ArgumentException>(() => new AgentToolCatalog(
            areas, [Tool("reference_list", "reference_data", UserRole.Consumer), Tool("reference_list", "reference_data", UserRole.Engineer)]));
        Assert.Throws<ArgumentException>(() => new AgentToolCatalog([.. areas, .. areas], []));
        Assert.Throws<ArgumentException>(() => new AgentToolCatalog(areas, [Tool("Reference List", "reference_data", UserRole.Consumer)]));
        Assert.Throws<ArgumentException>(() => new AgentToolCatalog(areas, [Tool("list_tools", "reference_data", UserRole.Consumer)]));
        Assert.Throws<ArgumentException>(() => new AgentToolCatalog(areas, [Tool("use_tool", "reference_data", UserRole.Consumer)]));
        Assert.Throws<ArgumentException>(() => new AgentToolCatalog(areas, [Tool("reference_list", "reference_data", UserRole.Consumer, "[]")]));
        Assert.Throws<ArgumentException>(() => new AgentToolCatalog(areas, [Tool("reference_list", "reference_data", (UserRole)9)]));
        Assert.Throws<ArgumentException>(() => new AgentToolCatalog([new AgentToolArea("Reference Data", "Reference data.")], []));
        Assert.Empty(new AgentToolCatalog(areas, []).AreasFor(UserRole.Administrator));
    }

    [Fact]
    public async Task WhyAChangeIsMadeIsPassedOnToWhatRunsTheToolAndIsNoPartOfItsInput()
    {
        var (used, runner) = await RunAsync(
            "use_tool", """{"tool":"reference_rows","input":{"id":"countries"},"why":"The person asked for the Nordic countries."}""");

        Assert.False(used.IsError, used.Content);
        Assert.Equal([("reference_rows", """{"id":"countries"}""")], runner.Asked);
        Assert.Equal(["The person asked for the Nordic countries."], runner.Whys);

        // Left out, or said by a tool that is called by its own name, there is none.
        var (_, without) = await RunAsync("use_tool", """{"tool":"reference_rows","input":{"id":"countries"}}""");
        var (_, direct) = await RunAsync("reference_rows", """{"id":"countries"}""");
        Assert.Equal([null], without.Whys);
        Assert.Equal([null], direct.Whys);

        // A provider is told that a use can say why, and what comes of a change in each mode.
        var use = AgentToolCatalog.Tools.Single(tool => tool.Name == AgentToolCatalog.UseTool);
        Assert.Contains("\"why\":{\"type\":\"string\"", use.InputSchema);
        Assert.Contains("the result says whether the change was proposed or made", use.Description);
        var list = AgentToolCatalog.Tools.Single(tool => tool.Name == AgentToolCatalog.ListTool);
        Assert.Contains("In a chat in auto mode it is carried out at once.", list.Description);
    }

    // What a chat read of its tools, and what is listed now

    /// <summary>The catalogue as a later version of AbcDw has it: a tool says more of itself, and there is one more.</summary>
    private static readonly AgentToolCatalog Later = new(
        [
            new AgentToolArea("reference_data", "Reference data: small tables."),
            new AgentToolArea("administration", "How the deployment is set up."),
        ],
        [
            Tool("reference_list", "reference_data", UserRole.Consumer, """{"type":"object","properties":{},"additionalProperties":false}"""),
            Tool("reference_rows", "reference_data", UserRole.Consumer, details: "A filter is written column:operator:value, and several are joined by a comma."),
            Tool("reference_drop", "reference_data", UserRole.Engineer),
            Tool("user_list", "administration", UserRole.Engineer, """{"type":"object","properties":{},"additionalProperties":false}"""),
            Tool("user_add", "administration", UserRole.Administrator),
            Tool("user_remove", "administration", UserRole.Administrator),
        ]);

    /// <summary>An answer of the agent that lists, and the message that answers it, as a chat holds them.</summary>
    private static AgentMessage[] Listed(string id, string input, string answered, bool isWrong = false) =>
    [
        new()
        {
            Role = AgentMessageRole.Agent,
            Parts = [new AgentToolCall(id, AgentToolCatalog.ListTool, input)],
            Origin = new AgentMessageOrigin(AgentProviderKind.Claude, "claude-opus-5-5"),
        },
        new() { Role = AgentMessageRole.Tool, Parts = [new AgentToolResult(id, answered, isWrong)] },
    ];

    [Fact]
    public void AListingAChatHoldsThatIsNoLongerWhatIsListedIsNamed()
    {
        const string data = """{"area":"reference_data"}""";
        const string administration = """{"area":"administration"}""";

        // A chat that listed nothing holds nothing that could have changed, and one that holds what is listed now is as it should be.
        Assert.Empty(Later.ListedOtherwise(UserRole.Engineer, [AgentMessage.OfUser("Which references are there?")]));
        AgentMessage[] current =
        [
            .. Listed("c1", "{}", Later.List(UserRole.Engineer)),
            .. Listed("c2", data, Later.List(UserRole.Engineer, "reference_data")),
        ];
        Assert.Empty(Later.ListedOtherwise(UserRole.Engineer, current));

        // What was listed by the version before: for an engineer the tools there are stayed the same, and one of them says more of itself.
        AgentMessage[] before =
        [
            .. Listed("c1", "{}", Catalog.List(UserRole.Engineer)),
            .. Listed("c2", data, Catalog.List(UserRole.Engineer, "reference_data")),
            .. Listed("c3", administration, Catalog.List(UserRole.Engineer, "administration")),
        ];
        Assert.Equal(["reference_data"], Later.ListedOtherwise(UserRole.Engineer, before));

        // For an administrator there is one more tool: the list of them is another, and so is the area it is in. Null stands for the list.
        AgentMessage[] asAdministrator =
        [
            .. Listed("c1", "{}", Catalog.List(UserRole.Administrator)),
            .. Listed("c2", administration, Catalog.List(UserRole.Administrator, "administration")),
        ];
        Assert.Equal([null, "administration"], Later.ListedOtherwise(UserRole.Administrator, asAdministrator));

        // An area that was only listed by name, in the list of all of them, holds nothing that could have changed.
        Assert.Empty(Later.ListedOtherwise(UserRole.Engineer, Listed("c1", "{}", Catalog.List(UserRole.Engineer))));

        // The last listing of an area is what the chat goes by, however the area was written when it was asked for.
        AgentMessage[] listedAgain = [.. before, .. Listed("c4", """{"area":" Reference Data "}""", Later.List(UserRole.Engineer, "reference_data"))];
        Assert.Empty(Later.ListedOtherwise(UserRole.Engineer, listedAgain));
        AgentMessage[] andBefore = [.. listedAgain, .. Listed("c5", data, Catalog.List(UserRole.Engineer, "reference_data"))];
        Assert.Equal(["reference_data"], Later.ListedOtherwise(UserRole.Engineer, andBefore));

        // A listing that was answered as wrong told the agent nothing of the tools.
        Assert.Empty(Later.ListedOtherwise(UserRole.Engineer, Listed("c1", """{"area":"nothing"}""", "There is no area 'nothing'.", isWrong: true)));

        // An ID a provider gave a listing and then another call: the result of that call is no listing.
        AgentMessage[] sameId =
        [
            .. Listed("c1", data, Later.List(UserRole.Engineer, "reference_data")),
            new()
            {
                Role = AgentMessageRole.Agent,
                Parts = [new AgentToolCall("c1", AgentToolCatalog.UseTool, """{"tool":"reference_list"}""")],
                Origin = new AgentMessageOrigin(AgentProviderKind.Claude, "claude-opus-5-5"),
            },
            new() { Role = AgentMessageRole.Tool, Parts = [new AgentToolResult("c1", """["countries"]""")] },
        ];
        Assert.Empty(Later.ListedOtherwise(UserRole.Engineer, sameId));
    }

    [Fact]
    public void AUserWhoWasGivenAnotherRoleIsListedOtherwiseThanTheirChatRead()
    {
        // The chat listed everything as an engineer. Its user is a consumer now: the list is another, the tools for
        // reference data are fewer, and for how the deployment is set up a consumer has none, so that area is no
        // longer there. The areas there are come in the order they are listed, and those that are gone after them.
        AgentMessage[] asEngineer =
        [
            .. Listed("c1", "{}", Catalog.List(UserRole.Engineer)),
            .. Listed("c2", """{"area":"administration"}""", Catalog.List(UserRole.Engineer, "administration")),
            .. Listed("c3", """{"area":"reference_data"}""", Catalog.List(UserRole.Engineer, "reference_data")),
        ];
        Assert.Empty(Catalog.ListedOtherwise(UserRole.Engineer, asEngineer));
        Assert.Equal([null, "reference_data", "administration"], Catalog.ListedOtherwise(UserRole.Consumer, asEngineer));

        // Given more, they are listed more.
        Assert.Equal([null, "administration"], Catalog.ListedOtherwise(UserRole.Administrator, asEngineer));
    }
}
