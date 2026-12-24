using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// What a deployment says of its agent, as its database keeps it: what it says now, every
/// revision of it, whether an agent is offered, and what a database that does not keep the
/// settings says. A deployment has one agent, so each test has a database of its own.
/// </summary>
public abstract class AgentSettingsContractTests(SqlEngineFixture engine)
{
    private static readonly AgentProviderSetup Claude = new()
    {
        Kind = AgentProviderKind.Claude, Secret = "claude_key", Models = ["claude-opus-5-6", "claude-sonnet-5-6"],
    };

    private static readonly AgentSettings Offered = new()
    {
        IsEnabled = true, Providers = [Claude], Default = new AgentModelChoice(AgentProviderKind.Claude, "claude-opus-5-6"),
    };

    private static readonly SqlObjectName Table = new("agent_registry", "settings_revision");

    /// <summary>Runs a test over a database of its own that has been set up, and disposes it afterwards.</summary>
    private async Task WithDatabaseAsync(Func<ISqlDbController, AgentSettingsController, Task> test)
    {
        var database = await engine.CreateSetUpDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        await test(database, new AgentSettingsController(database));
    }

    [Fact]
    public Task ADeploymentThatWasGivenNoSettingsOffersNoAgent() => WithDatabaseAsync(async (_, agent) =>
    {
        Assert.Equal(AgentSettings.None, await agent.GetAsync());
        Assert.Empty(await agent.GetRevisionsAsync());
        Assert.Null(await agent.FindOfferedAsync());
    });

    [Fact]
    public Task TheSettingsAreWhatTheirLatestRevisionSaysAndEveryRevisionIsKept() => WithDatabaseAsync(async (_, agent) =>
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        var other = Offered with
        {
            Providers = [Claude with { Secret = "another_key", Models = ["claude-sonnet-5-6"] }],
            Default = new AgentModelChoice(AgentProviderKind.Claude, "claude-sonnet-5-6"),
            MaxRounds = 50,
        };

        await agent.SetAsync(Offered, new SqlContext { User = "ada", Comment = "So engineers can try it" });
        Assert.Equal(Offered, await agent.GetAsync());

        await agent.SetAsync(other, new SqlContext { User = "grace" });
        Assert.Equal(other, await agent.GetAsync());

        var revisions = await agent.GetRevisionsAsync();
        Assert.Equal(
            [(2, other, "grace", (string?)null), (1, Offered, "ada", "So engineers can try it")],
            revisions.Select(revision => (revision.Revision, revision.Settings, revision.ChangedBy!, revision.Comment)));
        Assert.All(revisions, revision => Assert.InRange(revision.ChangedAt, before, DateTimeOffset.UtcNow.AddSeconds(5)));
        Assert.True(revisions[0].ChangedAt >= revisions[1].ChangedAt);
    });

    [Fact]
    public Task AnAgentIsOfferedForAsLongAsTheSettingsSaySo() => WithDatabaseAsync(async (_, agent) =>
    {
        await agent.SetAsync(Offered);
        Assert.Equal(Offered, await agent.FindOfferedAsync());

        // What was said of the providers is kept while the agent is not offered, and is there when it is again.
        await agent.SetAsync(Offered with { IsEnabled = false });
        Assert.Null(await agent.FindOfferedAsync());
        Assert.Equal(Offered with { IsEnabled = false }, await agent.GetAsync());

        await agent.SetAsync(Offered);
        Assert.Equal(Offered, await agent.FindOfferedAsync());

        // All of it is said each time: what is left out is taken away.
        await agent.SetAsync(AgentSettings.None);
        Assert.Equal(AgentSettings.None, await agent.GetAsync());
        Assert.Equal([4, 3, 2, 1], (await agent.GetRevisionsAsync()).Select(revision => revision.Revision));
    });

    [Fact]
    public Task GivingItWhatItSaysAlreadyIsNoRevision() => WithDatabaseAsync(async (_, agent) =>
    {
        // A deployment that says nothing is given nothing.
        Assert.Empty((await agent.PlanSetAsync(AgentSettings.None)).Commands);
        await agent.SetAsync(AgentSettings.None);
        Assert.Empty(await agent.GetRevisionsAsync());

        // The same said anew, in lists of its own, is the same.
        var again = new AgentSettings
        {
            IsEnabled = true,
            Providers = [Claude with { Models = [.. Claude.Models] }],
            Default = new AgentModelChoice(AgentProviderKind.Claude, "claude-opus-5-6"),
        };
        await agent.SetAsync(Offered);
        Assert.Empty((await agent.PlanSetAsync(again)).Commands);
        await agent.SetAsync(again);

        Assert.Equal(1, Assert.Single(await agent.GetRevisionsAsync()).Revision);
    });

    [Fact]
    public Task TheChangeIsOneStepThatAPreviewShowsAndDoesNotMake() => WithDatabaseAsync(async (database, agent) =>
    {
        var plan = await agent.PlanSetAsync(Offered);

        var step = Assert.Single(plan.Commands);
        Assert.Equal("Insert 1 row into table agent_registry.settings_revision", SqlCommandDescriptions.Describe(step));
        var preview = await database.QueryAsync(new PreviewBatchQuery(plan.Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(AgentSettings.None, await agent.GetAsync());
    });

    [Fact]
    public Task SettingsThatBreakARuleAreNotKept() => WithDatabaseAsync(async (_, agent) =>
    {
        await agent.SetAsync(Offered);

        var refusal = await Assert.ThrowsAsync<ArgumentException>(
            () => agent.SetAsync(Offered with { Providers = [Claude with { Secret = null }] }));

        Assert.StartsWith("An agent that is offered names, for each provider it allows, the secret", refusal.Message);
        Assert.Equal(Offered, await agent.GetAsync());
        Assert.Single(await agent.GetRevisionsAsync());
    });

    [Fact]
    public Task TwoChangesThatWerePlannedFromTheSameRevisionAreNotBothRecorded() => WithDatabaseAsync(async (database, agent) =>
    {
        var one = await agent.PlanSetAsync(Offered);
        var other = await agent.PlanSetAsync(Offered with { MaxRounds = 50 });

        await database.ExecuteAsync(one);
        await Assert.ThrowsAsync<SqlBatchException>(() => database.ExecuteAsync(other));

        Assert.Equal(Offered, await agent.GetAsync());
        Assert.Single(await agent.GetRevisionsAsync());
    });

    [Fact]
    public Task TheSettingsAreKeptAsOneDocumentThatHoldsTheNameOfTheSecretAndNothingOfAKey() => WithDatabaseAsync(async (database, agent) =>
    {
        await agent.SetAsync(Offered, new SqlContext { User = "ada" });

        var kept = await database.QueryAsync(new GetRowsQuery(Table, 10));
        Assert.Equal(
            ["revision", "settings", "changed_at", "changed_by", "comment"],
            kept.Columns.Select(column => column.Name.Name));
        var row = Assert.Single(kept.Rows);
        Assert.Equal(
            """{"isEnabled":true,"maxRounds":200,"default":{"provider":"Claude","model":"claude-opus-5-6"},"providers":""" +
            """[{"kind":"Claude","secret":"claude_key","models":["claude-opus-5-6","claude-sonnet-5-6"]}]}""",
            row[1]);
    });

    [Fact]
    public Task AProviderThisVersionDoesNotKnowIsLeftOutAndAnAgentWhoseDefaultWasItsIsNotOffered() => WithDatabaseAsync(async (database, agent) =>
    {
        // What a later version kept: a provider this one cannot ask, beside one it can, and more than this one reads.
        const string later =
            """{"isEnabled":true,"region":"eu","default":{"provider":"Oracle","model":"delphi-1"},"providers":""" +
            """[{"kind":"Oracle","secret":"oracle_key","models":["delphi-1"]},""" +
            """{"kind":"Claude","secret":"claude_key","models":["claude-opus-5-6"]}]}""";
        await database.ExecuteAsync(new InsertRowsCommand(
            Table, [new("revision"), new("settings"), new("changed_at")], [[1, later, DateTimeOffset.UtcNow]]));

        var settings = await agent.GetAsync();
        Assert.False(settings.IsEnabled);
        Assert.Null(settings.Default);
        Assert.Equal(
            new AgentProviderSetup { Kind = AgentProviderKind.Claude, Secret = "claude_key", Models = ["claude-opus-5-6"] },
            Assert.Single(settings.Providers));
        Assert.Equal(AgentSettings.UsualMaxRounds, settings.MaxRounds);
        Assert.Null(await agent.FindOfferedAsync());

        // And one it knows takes its place as the next revision.
        await agent.SetAsync(Offered);
        Assert.Equal(Offered, await agent.FindOfferedAsync());
        Assert.Equal(2, (await agent.GetRevisionsAsync())[0].Revision);
    });

    [Fact]
    public async Task ADatabaseThatDoesNotKeepTheSettingsOffersNoAgentAndIsToldToBeSetUpWhereTheyAreRead()
    {
        var database = await engine.CreateEmptyDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        var agent = new AgentSettingsController(database);

        Assert.Null(await agent.FindOfferedAsync());

        var missing = await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => agent.GetAsync());
        Assert.Contains("agent_registry.settings_revision", missing.Message);
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => agent.SetAsync(Offered));
    }
}
