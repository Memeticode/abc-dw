using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Reading and changing through the API whether a deployment offers its users an agent and
/// which provider answers for it, and trying a provider. A deployment has one agent, so each
/// test runs an API over a database of its own. What answers is a script: nobody is asked
/// over the network.
/// </summary>
public sealed class AgentSettingsApiTests(ApiFixture api) : ApiTests(api), IDisposable
{
    private const string Path = "/api/administration/agent";
    private const string Secrets = "/api/administration/secrets";

    /// <summary>The key the deployment keeps for its provider. No answer of the API may show it.</summary>
    private const string Key = "sk-ant-not-for-showing";

    private readonly string _folder = Directory.CreateTempSubdirectory("abcdw-agent-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");

    /// <summary>
    /// An API over a database of its own that has been set up, which keeps secrets and is
    /// given those of the folder, with what answers for its agent.
    /// </summary>
    /// <param name="agent">What answers, or null for a host that can ask no provider.</param>
    /// <param name="keeps">Whether the deployment keeps the key under the name <c>claude_key</c> from the start.</param>
    private async Task<TestApi> StartAsync(IAgentProvider? agent, bool keeps = true)
    {
        var own = await Api.StartApiAsync(
            await Api.CreateDatabaseAsync(),
            new SecretStoreSettings { Key = SecretKey.Create(), Provided = new ProvidedSecrets(_folder) },
            agent: agent);
        await ReadAsync(await own.Client.PostAsync("/api/administration/database/setup", null), HttpStatusCode.OK);
        if (keeps)
        {
            await ReadAsync(await own.Client.PutAsJsonAsync($"{Secrets}/claude_key", new { value = Key }), HttpStatusCode.OK);
        }

        return own;
    }

    private static ScriptedAgentProvider Script() => new(AgentProviderKind.Claude);

    /// <summary>What an answer says of the agent: whether it is offered, its provider, the model, and the secret.</summary>
    private static (bool IsEnabled, string? Provider, string? Model, string? Secret) Says(JsonNode settings) => (
        settings["isEnabled"]!.GetValue<bool>(),
        settings["provider"]?.GetValue<string>(),
        settings["model"]?.GetValue<string>(),
        settings["secret"]?.GetValue<string>());

    private static readonly object Offered = new
    {
        isEnabled = true, provider = "Claude", model = "claude-opus-5-5", secret = "claude_key",
    };

    [Fact]
    public async Task ADeploymentThatWasGivenNothingOffersNoAgentAndSaysWhichProvidersItsHostCanAsk()
    {
        await using var own = await StartAsync(Script(), keeps: false);
        await using var bare = await StartAsync(null, keeps: false);

        var settings = await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK);

        Assert.Equal(
            ["isEnabled", "provider", "model", "secret", "changedAt", "changedBy", "providers"],
            settings.AsObject().Select(property => property.Key));
        Assert.Equal((false, null, null, null), Says(settings));
        Assert.Null(settings["changedAt"]);
        Assert.Null(settings["changedBy"]);
        var provider = Assert.Single(settings["providers"]!.AsArray());
        Assert.Equal("Claude", provider!["kind"]!.GetValue<string>());
        Assert.Equal(ScriptedAgentProvider.Model, provider["suggestedModel"]!.GetValue<string>());

        // A host that was told of no provider has none to offer.
        Assert.Empty((await ReadAsync(await bare.Client.GetAsync(Path), HttpStatusCode.OK))["providers"]!.AsArray());
    }

    [Fact]
    public async Task TheSettingsAreGivenAllAtOnceAndReadBackWithWhoChangedThemAndWhen()
    {
        var script = Script();
        await using var own = await StartAsync(script);
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);

        // The spaces around what was typed are not part of it.
        var set = await own.Client.PutAsJsonAsync(
            Path,
            new { isEnabled = true, provider = "Claude", model = " claude-opus-5-5 ", secret = " claude_key", comment = "For the pilot" });

        var said = await ReadAsync(set, HttpStatusCode.OK);
        Assert.Equal((true, "Claude", "claude-opus-5-5", "claude_key"), Says(said));
        var read = await own.Client.GetAsync(Path);
        var kept = await ReadAsync(read, HttpStatusCode.OK);
        Assert.Equal((true, "Claude", "claude-opus-5-5", "claude_key"), Says(kept));
        Assert.Equal(ApiFixture.UserName, kept["changedBy"]!.GetValue<string>());
        Assert.InRange(kept["changedAt"]!.GetValue<DateTimeOffset>(), before, DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.Single(kept["providers"]!.AsArray());
        Assert.NotNull(await new AgentSettingsController(own.Sql).FindOfferedAsync());

        // Only the name of the secret is kept and answered, never the key.
        foreach (var answer in new[] { set, read })
        {
            Assert.DoesNotContain(Key, await answer.Content.ReadAsStringAsync());
        }

        // An agent that is no longer offered keeps what it says of its provider.
        var withheld = await ReadAsync(
            await own.Client.PutAsJsonAsync(Path, new { provider = "Claude", model = "claude-opus-5-5", secret = "claude_key" }),
            HttpStatusCode.OK);
        Assert.Equal((false, "Claude", "claude-opus-5-5", "claude_key"), Says(withheld));
        Assert.Null(await new AgentSettingsController(own.Sql).FindOfferedAsync());

        // What a request leaves out is taken away.
        var cleared = await ReadAsync(await own.Client.PutAsync(Path, Json("{}")), HttpStatusCode.OK);
        Assert.Equal((false, null, null, null), Says(cleared));

        // Each of the three was a revision, with why the first was made. Nobody was asked for an answer.
        var revisions = await new AgentSettingsController(own.Sql).GetRevisionsAsync();
        Assert.Equal([3, 2, 1], revisions.Select(revision => revision.Revision));
        Assert.Equal("For the pilot", revisions[2].Comment);
        Assert.Empty(script.Requests);
    }

    [Fact]
    public async Task ThePreviewShowsTheOneStepAndChangesNothingAndTheSameAgainIsNoStep()
    {
        await using var own = await StartAsync(Script());

        var preview = await ReadAsync(await own.Client.PutAsJsonAsync($"{Path}?preview=true", Offered), HttpStatusCode.OK);

        Assert.True(preview["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            ["Insert 1 row into table agent_registry.settings_revision"],
            preview["steps"]!.AsArray().Select(step => step!["description"]!.GetValue<string>()));
        Assert.DoesNotContain(Key, preview.ToJsonString());
        Assert.Equal((false, null, null, null), Says(await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK)));

        await ReadAsync(await own.Client.PutAsJsonAsync(Path, Offered), HttpStatusCode.OK);
        var again = await ReadAsync(await own.Client.PutAsJsonAsync($"{Path}?preview=true", Offered), HttpStatusCode.OK);
        Assert.Empty(again["steps"]!.AsArray());
        await ReadAsync(await own.Client.PutAsJsonAsync(Path, Offered), HttpStatusCode.OK);
        Assert.Single(await new AgentSettingsController(own.Sql).GetRevisionsAsync());
    }

    [Theory]
    [InlineData("""{ "isEnabled": true }""", "An agent that is offered names its provider, the model that answers, and the secret")]
    [InlineData("""{ "isEnabled": true, "provider": "Claude", "model": "claude-opus-5-5" }""", "An agent that is offered names its provider")]
    [InlineData("""{ "model": "claude-opus-5-5" }""", "A model and the secret that holds a key are those of a provider.")]
    [InlineData("""{ "secret": "claude_key" }""", "A model and the secret that holds a key are those of a provider.")]
    [InlineData("""{ "provider": "Claude", "model": "claude opus" }""", "The name of a model is 1 to 100 characters with no blank among them")]
    [InlineData("""{ "provider": "Claude", "secret": "Not A Name" }""", null)]
    [InlineData("""{ "provider": "Gemini" }""", null)]
    [InlineData("""{ "provider": 7 }""", null)]
    public async Task SettingsThatBreakARuleAreABadRequestAndAreNotKept(string body, string? detailContains)
    {
        await using var own = await StartAsync(Script());
        await ReadAsync(await own.Client.PutAsJsonAsync(Path, Offered), HttpStatusCode.OK);

        foreach (var path in new[] { $"{Path}?preview=true", Path })
        {
            await AssertProblemAsync(await own.Client.PutAsync(path, Json(body)), HttpStatusCode.BadRequest, detailContains);
        }

        Assert.Equal(
            (true, "Claude", "claude-opus-5-5", "claude_key"), Says(await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK)));
    }

    [Fact]
    public async Task ASecretThatIsNotThereIsNotNamedButOneThatWentMissingCanStayWithAnAgentThatIsNotOffered()
    {
        await using var own = await StartAsync(Script(), keeps: false);
        object Named(string secret, bool isEnabled, string model = "claude-opus-5-5") =>
            new { isEnabled, provider = "Claude", model, secret };

        foreach (var path in new[] { $"{Path}?preview=true", Path })
        {
            await AssertProblemAsync(
                await own.Client.PutAsJsonAsync(path, Named("no_such_key", isEnabled: false)),
                HttpStatusCode.Conflict,
                "There is no secret named 'no_such_key'. The key the provider gave is kept under Secrets first");
        }

        Assert.Empty(await new AgentSettingsController(own.Sql).GetRevisionsAsync());

        // A key the deployment is given from outside is named the same way.
        var file = System.IO.Path.Combine(_folder, "given_key");
        File.WriteAllText(file, Key);
        await ReadAsync(await own.Client.PutAsJsonAsync(Path, Named("given_key", isEnabled: true)), HttpStatusCode.OK);

        // It goes missing. The agent can be kept from the users and changed otherwise while it
        // goes on naming the secret, and is not offered again until the secret is there.
        File.Delete(file);
        await ReadAsync(await own.Client.PutAsJsonAsync(Path, Named("given_key", isEnabled: false)), HttpStatusCode.OK);
        await ReadAsync(
            await own.Client.PutAsJsonAsync(Path, Named("given_key", isEnabled: false, model: "claude-sonnet-5-5")), HttpStatusCode.OK);
        await AssertProblemAsync(
            await own.Client.PutAsJsonAsync(Path, Named("given_key", isEnabled: true)),
            HttpStatusCode.Conflict,
            "There is no secret named 'given_key'.");
        File.WriteAllText(file, Key);
        await ReadAsync(await own.Client.PutAsJsonAsync(Path, Named("given_key", isEnabled: true)), HttpStatusCode.OK);
    }

    [Fact]
    public async Task AProviderTheHostCannotAskIsNeitherNamedNorTried()
    {
        await using var own = await StartAsync(null);

        foreach (var answer in new[]
                 {
                     await own.Client.PutAsJsonAsync($"{Path}?preview=true", Offered),
                     await own.Client.PutAsJsonAsync(Path, Offered),
                     await own.Client.PostAsJsonAsync($"{Path}/try", Offered),
                 })
        {
            await AssertProblemAsync(answer, HttpStatusCode.Conflict, "This host has no way to ask the provider Claude.");
        }

        Assert.Empty(await new AgentSettingsController(own.Sql).GetRevisionsAsync());
    }

    [Fact]
    public async Task TryingAsksTheProviderOnceWithWhatWasSentAndKeepsNothing()
    {
        var script = Script().Says("Hello from the script.");
        await using var own = await StartAsync(script);

        // Nothing is kept of the agent yet: what is tried is what was sent.
        var tried = await own.Client.PostAsJsonAsync(
            $"{Path}/try", new { provider = "Claude", model = " a-model-to-try ", secret = "claude_key" });

        var trial = await ReadAsync(tried, HttpStatusCode.OK);
        Assert.Equal(
            ["text", "end", "explanation", "model", "inputTokens", "outputTokens"], trial.AsObject().Select(property => property.Key));
        Assert.Equal("Hello from the script.", trial["text"]!.GetValue<string>());
        Assert.Equal("Finished", trial["end"]!.GetValue<string>());
        Assert.Null(trial["explanation"]);
        Assert.Equal("a-model-to-try", trial["model"]!.GetValue<string>());
        Assert.DoesNotContain(Key, await tried.Content.ReadAsStringAsync());

        // The provider was asked once, with the key the secret holds, one sentence, and nothing of the deployment.
        var asked = Assert.Single(script.Requests);
        Assert.Equal("a-model-to-try", asked.Model);
        Assert.Equal(Key, asked.Key.Reveal());
        Assert.Null(asked.Instructions);
        Assert.Empty(asked.Tools);
        Assert.Equal([AgentMessage.OfUser("Say hello in one short sentence.")], asked.Messages);

        // Nothing came of it but the answer: no settings, and no chat.
        Assert.Empty(await new AgentSettingsController(own.Sql).GetRevisionsAsync());
        Assert.Equal((false, null, null, null), Says(await ReadAsync(await own.Client.GetAsync(Path), HttpStatusCode.OK)));
        Assert.Empty(await new AgentChatController(own.Sql).ListAsync(ApiFixture.UserName));
    }

    [Fact]
    public async Task ATrialSaysWhatTheProviderSaidWhenItFailsDeclinesOrIsCutOff()
    {
        const string refused = "Claude did not let the deployment in: Anthropic refused the key that the agent's secret holds.";
        var script = Script()
            .Fails(refused)
            .Fails("Claude's answer broke off.", text: "Hello, I")
            .Declines("It is against the provider's policy.")
            .IsCutOff("Hello, and");
        await using var own = await StartAsync(script);
        Task<HttpResponseMessage> TryAsync() => own.Client.PostAsJsonAsync($"{Path}/try", Offered);

        // A failure is said in the provider's words, at once or after some of an answer.
        await AssertProblemAsync(await TryAsync(), HttpStatusCode.Conflict, refused);
        await AssertProblemAsync(await TryAsync(), HttpStatusCode.Conflict, "Claude's answer broke off.");

        var declined = await ReadAsync(await TryAsync(), HttpStatusCode.OK);
        Assert.Equal("Declined", declined["end"]!.GetValue<string>());
        Assert.Equal("It is against the provider's policy.", declined["explanation"]!.GetValue<string>());
        Assert.Null(declined["text"]);
        Assert.Equal("claude-opus-5-5", declined["model"]!.GetValue<string>());

        var cutOff = await ReadAsync(await TryAsync(), HttpStatusCode.OK);
        Assert.Equal("CutOff", cutOff["end"]!.GetValue<string>());
        Assert.Equal("Hello, and", cutOff["text"]!.GetValue<string>());
        Assert.Equal(4, script.Requests.Count);
    }

    [Theory]
    [InlineData("""{ }""", HttpStatusCode.BadRequest, "To try the agent, name its provider, the model that is to answer, and the secret that holds the key.")]
    [InlineData("""{ "provider": "Claude", "model": "claude-opus-5-5" }""", HttpStatusCode.BadRequest, "To try the agent, name its provider")]
    [InlineData("""{ "provider": "Claude", "secret": "claude_key" }""", HttpStatusCode.BadRequest, "To try the agent, name its provider")]
    [InlineData("""{ "model": "claude-opus-5-5", "secret": "claude_key" }""", HttpStatusCode.BadRequest, "Name the provider too")]
    [InlineData("""{ "provider": "Claude", "model": "claude opus", "secret": "claude_key" }""", HttpStatusCode.BadRequest, "The name of a model")]
    [InlineData("""{ "provider": "Gemini", "model": "gemini", "secret": "claude_key" }""", HttpStatusCode.BadRequest, null)]
    [InlineData("""{ "provider": "Claude", "model": "claude-opus-5-5", "secret": "no_such_key" }""", HttpStatusCode.Conflict, "There is no secret named 'no_such_key'.")]
    public async Task ATrialThatNamesTooLittleOrWhatIsNotThereAsksNobody(string body, HttpStatusCode status, string? detailContains)
    {
        var script = Script().Says("Never said.");
        await using var own = await StartAsync(script);

        await AssertProblemAsync(await own.Client.PostAsync($"{Path}/try", Json(body)), status, detailContains);

        Assert.Empty(script.Requests);
    }

    [Fact]
    public async Task AProviderThatIsStillSilentWhenTheTimeIsUpIsSaidNotToHaveAnswered()
    {
        await using var own = await StartAsync(new SilentProvider());

        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync($"{Path}/try", Offered), HttpStatusCode.Conflict, "Claude did not answer within 60 seconds.");
    }

    [Fact]
    public async Task OnlyAnAdministratorChangesTheSettingsOrTriesAndAnEngineerReadsThem()
    {
        var script = Script().Says("Never said.");
        await using var own = await StartAsync(script);
        var engineer = await own.SignedInAsAsync(UserRole.Engineer);
        var consumer = await own.SignedInAsAsync(UserRole.Consumer);

        await ReadAsync(await engineer.GetAsync(Path), HttpStatusCode.OK);
        await AssertProblemAsync(await consumer.GetAsync(Path), HttpStatusCode.Forbidden);
        foreach (var client in new[] { engineer, consumer })
        {
            await AssertProblemAsync(await client.PutAsJsonAsync(Path, Offered), HttpStatusCode.Forbidden);
            await AssertProblemAsync(await client.PostAsJsonAsync($"{Path}/try", Offered), HttpStatusCode.Forbidden);
        }

        // A trial is charged to the account of the key, so nobody else has the provider asked.
        Assert.Empty(script.Requests);
        Assert.Empty(await new AgentSettingsController(own.Sql).GetRevisionsAsync());
    }

    [Fact]
    public async Task ADatabaseThatIsNotSetUpSaysSoWhenTheSettingsAreReadChangedOrTried()
    {
        var script = Script().Says("Never said.");
        await using var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync(), agent: script);

        foreach (var answer in new[]
                 {
                     await own.Client.GetAsync(Path),
                     await own.Client.PutAsJsonAsync($"{Path}?preview=true", Offered),
                     await own.Client.PutAsJsonAsync(Path, Offered),
                     await own.Client.PostAsJsonAsync($"{Path}/try", Offered),
                 })
        {
            var problem = await ReadAsync(answer, HttpStatusCode.Conflict);
            Assert.Equal("database-not-set-up", problem["code"]!.GetValue<string>());
        }

        Assert.Empty(script.Requests);
    }

    /// <summary>A provider that gives up waiting by itself, as one does whose request ran out of time, without the caller having stopped it.</summary>
    private sealed class SilentProvider : IAgentProvider
    {
        public AgentProviderKind Kind => AgentProviderKind.Claude;

        public string SuggestedModel => "a-model";

        public async IAsyncEnumerable<AgentAnswerEvent> AnswerAsync(
            AgentRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (!cancellationToken.IsCancellationRequested)
            {
                throw new TaskCanceledException();
            }

            yield break;
        }
    }
}
