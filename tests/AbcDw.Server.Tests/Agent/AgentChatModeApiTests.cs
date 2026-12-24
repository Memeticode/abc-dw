using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The mode of a chat and the model that answers it, through the API: that a chat set to auto
/// has the changes the agent makes with its tools made at once, as its user, where the
/// deployment allows that; that it is set back to manual from one change to the next; and that
/// a chat is answered by the model its user chose among those the deployment allows.
/// </summary>
[Collection(AgentToolTests.Name)]
public sealed class AgentChatModeApiTests(ApiFixture api) : AgentApiTests(api)
{
    private const string Agent = "/api/agent";
    private const string Settings = "/api/administration/agent";

    /// <summary>Gives the deployment its agent's settings: the models of Claude it allows, the first of which is the default, and whether it allows auto mode.</summary>
    private static async Task SetAsync(HttpClient administrator, bool allowsAuto, params string[] models) =>
        await ReadAsync(
            await administrator.PutAsJsonAsync(
                Settings,
                new
                {
                    isEnabled = true,
                    providers = new[] { new { kind = "Claude", secret = "claude_key", models } },
                    @default = new { provider = "Claude", model = models[0] },
                    allowsAuto,
                }),
            HttpStatusCode.OK);

    private static async Task<Guid> StartChatAsync(HttpClient client, object? says = null) =>
        (await ReadAsync(await client.PostAsJsonAsync(Chats, says ?? new { }), HttpStatusCode.Created))["id"]!.GetValue<Guid>();

    /// <summary>Writes to a chat, and answers with the chat once the agent has answered.</summary>
    private static async Task<JsonNode> SendAsync(HttpClient client, Guid chat, string text)
    {
        await ReadAsync(await client.PostAsJsonAsync($"{Chats}/{chat}/messages", new { text }), HttpStatusCode.Accepted);
        return await ReadOnceAnsweredAsync(client, chat);
    }

    private static Task<HttpResponseMessage> SetModeAsync(HttpClient client, Guid chat, string mode) =>
        client.PutAsJsonAsync($"{Chats}/{chat}/mode", new { mode });

    private static async Task<string?[]> LabelsAsync(HttpClient client) =>
        Column(await ReadAsync(await client.GetAsync("/api/references/countries/rows?sort=code"), HttpStatusCode.OK), "label");

    /// <summary>A use of a tool that says why the change is made.</summary>
    private static AgentToolCall UseBecause(string id, string tool, string input, string why) =>
        new(id, AgentToolCatalog.UseTool, $$"""{"tool":"{{tool}}","input":{{input}},"why":"{{why}}"}""");

    private const string AddFinland = """{"id":"countries","rows":[{"code":"FI","label":"Finland","rank":4}]}""";

    [Fact]
    public async Task InAChatInAutoModeAChangeTheAgentMakesIsMadeAtOnceAsItsUserWithTheAgentsReason()
    {
        var script = Script()
            .Says(
                "I will add Finland and describe the reference.",
                Use("c1", "reference_add_rows", AddFinland),
                UseBecause("c2", "reference_set_description", """{"id":"countries","description":"The countries we sell in."}""", "The person asked for a description."))
            .Says("Both are done. I will drop the reference now, as you asked.", Use("c3", "reference_drop", """{"id":"countries"}"""))
            .Says("Finland was added, the reference described, and then dropped.");
        await using var own = await StartAsync(script);
        await CreateCountriesAsync(own.Client);
        await SetAsync(own.Client, allowsAuto: true, "claude-opus-5-5");

        var id = await StartChatAsync(own.Client, new { mode = "Auto" });
        var chat = await SendAsync(own.Client, id, "Add Finland, describe the reference, and then drop it.");

        // Nothing was put to anyone: the agent went on in one answer, and every change was made, the drop included.
        Assert.Equal("Finland was added, the reference described, and then dropped.", chat["messages"]!.AsArray()[^1]!["text"]!.GetValue<string>());
        Assert.Equal(0, script.Remaining);
        Assert.Equal(HttpStatusCode.NotFound, (await own.Client.GetAsync("/api/references/countries")).StatusCode);

        // The agent was told that the chat is in auto mode, after what its user wrote, and the chat keeps that it was.
        Assert.Equal(
            ["Add Finland, describe the reference, and then drop it.", new AgentModeChange(AgentChatMode.Auto).AsToldToTheAgent()],
            script.Requests[0].Messages.Select(message => message.Text));
        var messages = chat["messages"]!.AsArray();
        Assert.Equal("Auto", messages[1]!["mode"]!.GetValue<string>());
        Assert.Equal(("User", ""), (messages[1]!["role"]!.GetValue<string>(), messages[1]!["text"]!.GetValue<string>()));
        Assert.All(messages.Where(message => message!["number"]!.GetValue<int>() != 2), message => Assert.Null(message!["mode"]));

        // Each result says to the agent that the change was made, with what it did and what the deployment answered.
        var made = Results(script.Requests[1]);
        Assert.All(made, result => Assert.True(result.IsChange && !result.IsProposal && !result.IsError, result.Content));
        Assert.Equal(2, made.Length);
        foreach (var result in made)
        {
            var said = JsonNode.Parse(result.Content)!;
            Assert.True(said["made"]!.GetValue<bool>());
            Assert.NotNull(said["answered"]);
            Assert.StartsWith(
                "This change was made, at once and under the person's name, because the chat is in auto mode.", said["note"]!.GetValue<string>());
        }

        Assert.NotEmpty(JsonNode.Parse(made[1].Content)!["did"]!.AsArray());
        Assert.True(Assert.Single(Results(script.Requests[2])).IsChange);

        // The chat shows them as changes that were made, and holds no proposal.
        var shown = messages[3]!["results"]!.AsArray();
        Assert.Equal([true, true], shown.Select(result => result!["isChange"]!.GetValue<bool>()));
        Assert.All(shown, result => Assert.False(result!["isProposal"]!.GetValue<bool>()));
        await AssertProblemAsync(
            await own.Client.PostAsync($"{Chats}/{id}/proposals/c1", null), HttpStatusCode.NotFound, "The chat holds no such proposal.");
    }

    [Fact]
    public async Task AChangeMadeInAutoModeIsInTheHistoryUnderItsUsersNameAsOneTheAgentMade()
    {
        var script = Script()
            .Says(null, UseBecause("c1", "reference_set_description", """{"id":"countries","description":"The countries we sell in."}""", "  The person asked\\nfor a description. "))
            .Says("Described.", Use("c2", "reference_set_description", """{"id":"countries","description":"Where we sell."}"""))
            .Says("Described again.");
        await using var own = await StartAsync(script);
        await CreateCountriesAsync(own.Client);
        await SetAsync(own.Client, allowsAuto: true, "claude-opus-5-5");

        await SendAsync(own.Client, await StartChatAsync(own.Client, new { mode = "Auto" }), "Describe the reference.");

        // The reason says that the agent made the change, and what the agent said of why, where it said so.
        var history = await ReadAsync(await own.Client.GetAsync("/api/references/countries/definition-changes"), HttpStatusCode.OK);
        Assert.Equal(
            [
                ("DescriptionChanged", ApiFixture.UserName, "Agent, auto mode."),
                ("DescriptionChanged", ApiFixture.UserName, "Agent, auto mode: The person asked for a description."),
            ],
            history.AsArray().Take(2).Select(change => (
                change!["kind"]!.GetValue<string>(), change["changedBy"]!.GetValue<string>(), change["comment"]!.GetValue<string>())));
    }

    [Fact]
    public async Task AChatThatIsSetBackToManualOrThatIsNoLongerAllowedAutoHasItsNextChangeProposed()
    {
        var script = Script()
            .Says("Adding Finland.", Use("c1", "reference_add_rows", AddFinland))
            .Says("Finland is added.")
            .Says("Adding Iceland.", Use("c2", "reference_add_rows", """{"id":"countries","rows":[{"code":"IS","label":"Iceland","rank":5}]}"""))
            .Says("I have proposed Iceland.")
            .Says("Adding Estonia.", Use("c3", "reference_add_rows", """{"id":"countries","rows":[{"code":"EE","label":"Estonia","rank":6}]}"""))
            .Says("I have proposed Estonia.")
            .Says("Adding Latvia.", Use("c4", "reference_add_rows", """{"id":"countries","rows":[{"code":"LV","label":"Latvia","rank":7}]}"""))
            .Says("Latvia is added.");
        await using var own = await StartAsync(script);
        await CreateCountriesAsync(own.Client);
        await SetAsync(own.Client, allowsAuto: true, "claude-opus-5-5");
        var id = await StartChatAsync(own.Client, new { mode = "Auto" });

        await SendAsync(own.Client, id, "Add Finland.");
        Assert.Contains("Finland", await LabelsAsync(own.Client));

        // Set back to manual by its user: the next change is put to them, and nothing is changed.
        Assert.Equal("Manual", (await ReadAsync(await SetModeAsync(own.Client, id, "Manual"), HttpStatusCode.OK))["mode"]!.GetValue<string>());
        var proposed = await SendAsync(own.Client, id, "Add Iceland.");
        Assert.DoesNotContain("Iceland", await LabelsAsync(own.Client));
        Assert.True(Assert.Single(Results(script.Requests[3])).IsProposal);
        Assert.Equal(new AgentModeChange(AgentChatMode.Manual).AsToldToTheAgent(), script.Requests[2].Messages[^1].Text);
        Assert.Equal("I have proposed Iceland.", proposed["messages"]!.AsArray()[^1]!["text"]!.GetValue<string>());

        // Set to auto again, in a deployment that no longer allows it: the chat stays set to auto and is in manual mode.
        await ReadAsync(await SetModeAsync(own.Client, id, "Auto"), HttpStatusCode.OK);
        await SetAsync(own.Client, allowsAuto: false, "claude-opus-5-5");
        var still = await SendAsync(own.Client, id, "Add Estonia.");
        Assert.Equal("Auto", still["mode"]!.GetValue<string>());
        Assert.DoesNotContain("Estonia", await LabelsAsync(own.Client));
        Assert.True(Assert.Single(Results(script.Requests[5])).IsProposal);

        // Allowed again, the chat is in auto mode as it was set, and the agent is told so.
        await SetAsync(own.Client, allowsAuto: true, "claude-opus-5-5");
        await SendAsync(own.Client, id, "Add Latvia.");
        Assert.Contains("Latvia", await LabelsAsync(own.Client));
        Assert.Equal(new AgentModeChange(AgentChatMode.Auto).AsToldToTheAgent(), script.Requests[6].Messages[^1].Text);
        Assert.Equal(0, script.Remaining);
    }

    [Fact]
    public async Task AChatIsSetToAutoOnlyWhereTheDeploymentAllowsItAndByThoseWhoMayChangeSomething()
    {
        await using var own = await StartAsync(Script());
        var engineer = await own.SignedInAsAsync(UserRole.Engineer);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer);
        var hers = await StartChatAsync(engineer);
        var his = await StartChatAsync(consumer);
        async Task<bool> MayAsync(HttpClient client) =>
            (await ReadAsync(await client.GetAsync(Agent), HttpStatusCode.OK))["allowsAuto"]!.GetValue<bool>();

        // A chat starts in manual mode, and a deployment that was not told otherwise allows no other.
        Assert.Equal("Manual", (await ReadAsync(await engineer.GetAsync($"{Chats}/{hers}"), HttpStatusCode.OK))["mode"]!.GetValue<string>());
        Assert.False(await MayAsync(engineer));
        const string notAllowed = "This deployment does not allow auto mode.";
        await AssertProblemAsync(await SetModeAsync(engineer, hers, "Auto"), HttpStatusCode.Conflict, notAllowed);
        await AssertProblemAsync(await engineer.PostAsJsonAsync(Chats, new { mode = "Auto" }), HttpStatusCode.Conflict, notAllowed);

        // Allowed, it is for those whose role changes what the warehouse holds.
        await SetAsync(own.Client, allowsAuto: true, "claude-opus-5-5");
        Assert.True(await MayAsync(engineer));
        Assert.True(await MayAsync(own.Client));
        Assert.False(await MayAsync(consumer));
        const string takesAnEngineer = "Auto mode is for those who may change what the warehouse holds, which takes an engineer.";
        await AssertProblemAsync(await SetModeAsync(consumer, his, "Auto"), HttpStatusCode.Conflict, takesAnEngineer);
        await AssertProblemAsync(await consumer.PostAsJsonAsync(Chats, new { mode = "Auto" }), HttpStatusCode.Conflict, takesAnEngineer);

        var auto = await ReadAsync(await SetModeAsync(engineer, hers, "Auto"), HttpStatusCode.OK);
        Assert.Equal(("Auto", hers), (auto["mode"]!.GetValue<string>(), auto["id"]!.GetValue<Guid>()));
        Assert.Equal(
            "Auto", Assert.Single((await ReadAsync(await engineer.GetAsync(Chats), HttpStatusCode.OK)).AsArray())!["mode"]!.GetValue<string>());

        // Back to manual is anyone's to say of their own chat, and a chat of another is one that is not there.
        Assert.Equal("Manual", (await ReadAsync(await SetModeAsync(consumer, his, "Manual"), HttpStatusCode.OK))["mode"]!.GetValue<string>());
        await AssertProblemAsync(await SetModeAsync(consumer, hers, "Manual"), HttpStatusCode.NotFound, "You have no such chat.");
        await AssertProblemAsync(
            await engineer.PutAsJsonAsync($"{Chats}/{hers}/mode", new { }), HttpStatusCode.BadRequest, "Say which mode the chat is to be in");
        await AssertProblemAsync(await SetModeAsync(engineer, hers, "Sometimes"), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AChatIsAnsweredByTheModelItsUserChoseAmongThoseTheDeploymentAllows()
    {
        var script = Script().Says("One.").Says("Two.").Says("Three.").Says("Four.");
        await using var own = await StartAsync(script);
        await SetAsync(own.Client, allowsAuto: false, "claude-opus-5-5", "claude-sonnet-5-5");
        object Model(string model, string provider = "Claude") => new { provider, model };

        // Everyone who chats is told which model answers where none is chosen, and which can be.
        var agent = await ReadAsync(await (await own.SignedInAsAsync(UserRole.Consumer)).GetAsync(Agent), HttpStatusCode.OK);
        Assert.Equal(["isAvailable", "provider", "default", "models", "allowsAuto"], agent.AsObject().Select(property => property.Key));
        Assert.Equal(("Claude", "claude-opus-5-5"), (agent["default"]!["provider"]!.GetValue<string>(), agent["default"]!["model"]!.GetValue<string>()));
        Assert.Equal(
            ["Claude/claude-opus-5-5", "Claude/claude-sonnet-5-5"],
            agent["models"]!.AsArray().Select(model => $"{model!["provider"]!.GetValue<string>()}/{model["model"]!.GetValue<string>()}"));

        // A chat that names no model is answered by the default, and one that names one by that.
        var usual = await StartChatAsync(own.Client);
        var chosen = await StartChatAsync(own.Client, Model("claude-sonnet-5-5"));
        Assert.Null((await ReadAsync(await own.Client.GetAsync($"{Chats}/{usual}"), HttpStatusCode.OK))["model"]);
        await SendAsync(own.Client, usual, "Hello.");
        var read = await SendAsync(own.Client, chosen, "Hello.");
        Assert.Equal("claude-sonnet-5-5", read["model"]!["model"]!.GetValue<string>());
        Assert.Equal(["claude-opus-5-5", "claude-sonnet-5-5"], script.Requests.Select(request => request.Model));

        // The model is another from the chat's next answer on, and the default again when none is said.
        var set = await ReadAsync(await own.Client.PutAsJsonAsync($"{Chats}/{usual}/model", Model(" claude-sonnet-5-5 ")), HttpStatusCode.OK);
        Assert.Equal(("Claude", "claude-sonnet-5-5"), (set["model"]!["provider"]!.GetValue<string>(), set["model"]!["model"]!.GetValue<string>()));
        await SendAsync(own.Client, usual, "Hello again.");
        Assert.Equal("claude-sonnet-5-5", script.Requests[2].Model);
        Assert.Null((await ReadAsync(await own.Client.PutAsJsonAsync($"{Chats}/{usual}/model", new { }), HttpStatusCode.OK))["model"]);

        // A chat is given only a model the deployment allows, said with its provider.
        foreach (var other in new[] { Model("claude-haiku-5-5"), Model("gpt-6.3-astra", "OpenAI") })
        {
            await AssertProblemAsync(
                await own.Client.PutAsJsonAsync($"{Chats}/{usual}/model", other), HttpStatusCode.Conflict, "is not a model this deployment allows for its agent.");
            await AssertProblemAsync(await own.Client.PostAsJsonAsync(Chats, other), HttpStatusCode.Conflict, "is not a model this deployment allows");
        }

        await AssertProblemAsync(
            await own.Client.PutAsJsonAsync($"{Chats}/{usual}/model", new { model = "claude-sonnet-5-5" }),
            HttpStatusCode.BadRequest,
            "A model is said with its 'provider' and its 'model'");

        // A model the deployment allows no longer answers nobody: the chat says so, is left as it was, and is given another.
        await SetAsync(own.Client, allowsAuto: false, "claude-opus-5-5");
        var before = (await ReadAsync(await own.Client.GetAsync($"{Chats}/{chosen}"), HttpStatusCode.OK))["messages"]!.AsArray().Count;
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync($"{Chats}/{chosen}/messages", new { text = "Are you there?" }),
            HttpStatusCode.Conflict,
            "This chat is answered by the model 'claude-sonnet-5-5' of Claude, which this deployment no longer allows. Choose another model for the chat.");
        Assert.Equal(before, (await ReadAsync(await own.Client.GetAsync($"{Chats}/{chosen}"), HttpStatusCode.OK))["messages"]!.AsArray().Count);
        await ReadAsync(await own.Client.PutAsJsonAsync($"{Chats}/{chosen}/model", new { }), HttpStatusCode.OK);
        await SendAsync(own.Client, chosen, "Are you there?");
        Assert.Equal("claude-opus-5-5", script.Requests[3].Model);
        Assert.Equal(0, script.Remaining);
    }
}
