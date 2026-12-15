using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// What a deployment calls itself, as its database keeps it: what it says now, every revision
/// of it, and what a database that is not set up says. A deployment has one environment, so
/// each test has a database of its own.
/// </summary>
public abstract class DeploymentEnvironmentContractTests(SqlEngineFixture engine)
{
    private static readonly DeploymentEnvironment Staging = new()
    {
        Name = "Marketing DW", Tag = "staging", Color = DeploymentColor.Orange,
    };

    private static readonly SqlObjectName Table = new("deployment_registry", "environment");

    /// <summary>Runs a test over a database of its own that has been set up, and disposes it afterwards.</summary>
    private async Task WithDatabaseAsync(Func<ISqlDbController, DeploymentEnvironmentController, Task> test)
    {
        var database = await engine.CreateSetUpDatabaseAsync();
        await using var disposal = database as IAsyncDisposable;
        await test(database, new DeploymentEnvironmentController(database));
    }

    [Fact]
    public Task ADeploymentThatWasGivenNothingSaysNothingOfItself() => WithDatabaseAsync(async (_, environments) =>
    {
        Assert.Equal(DeploymentEnvironment.None, await environments.GetAsync());
        Assert.Empty(await environments.GetRevisionsAsync());
    });

    [Fact]
    public Task TheEnvironmentIsWhatItsLatestRevisionSaysAndEveryRevisionIsKept() => WithDatabaseAsync(async (_, environments) =>
    {
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        var production = new DeploymentEnvironment
        {
            Name = "Données – Märkte 市場", Tag = "production", Color = DeploymentColor.Red, ShowsTag = false,
        };

        await environments.SetAsync(Staging, new SqlContext { User = "ada", Comment = "So the tabs can be told apart" });
        Assert.Equal(Staging, await environments.GetAsync());

        await environments.SetAsync(production, new SqlContext { User = "grace" });
        Assert.Equal(production, await environments.GetAsync());

        var revisions = await environments.GetRevisionsAsync();
        Assert.Equal(
            [(2, production, "grace", (string?)null), (1, Staging, "ada", "So the tabs can be told apart")],
            revisions.Select(revision => (revision.Revision, revision.Environment, revision.ChangedBy!, revision.Comment)));
        Assert.All(revisions, revision => Assert.InRange(revision.ChangedAt, before, DateTimeOffset.UtcNow.AddSeconds(5)));
        Assert.True(revisions[0].ChangedAt >= revisions[1].ChangedAt);
    });

    [Fact]
    public Task GivingItWhatItSaysAlreadyIsNoRevision() => WithDatabaseAsync(async (_, environments) =>
    {
        // A deployment that says nothing is given nothing.
        Assert.Empty((await environments.PlanSetAsync(DeploymentEnvironment.None)).Commands);
        await environments.SetAsync(DeploymentEnvironment.None);
        Assert.Empty(await environments.GetRevisionsAsync());

        await environments.SetAsync(Staging);
        Assert.Empty((await environments.PlanSetAsync(Staging with { })).Commands);
        await environments.SetAsync(Staging with { });

        Assert.Equal(1, Assert.Single(await environments.GetRevisionsAsync()).Revision);
    });

    [Fact]
    public Task WhatIsLeftOutIsTakenAwayAndATagCanBeKeptWithoutBeingShown() => WithDatabaseAsync(async (_, environments) =>
    {
        await environments.SetAsync(Staging);

        // All of it is said each time: the name and the colour are not in this one, so they go.
        var hidden = new DeploymentEnvironment { Tag = "staging", ShowsTag = false };
        await environments.SetAsync(hidden);
        Assert.Equal(hidden, await environments.GetAsync());

        await environments.SetAsync(DeploymentEnvironment.None);
        Assert.Equal(DeploymentEnvironment.None, await environments.GetAsync());
        Assert.Equal([3, 2, 1], (await environments.GetRevisionsAsync()).Select(revision => revision.Revision));
    });

    [Fact]
    public Task TheChangeIsOneStepThatAPreviewShowsAndDoesNotMake() => WithDatabaseAsync(async (database, environments) =>
    {
        var plan = await environments.PlanSetAsync(Staging);

        var step = Assert.Single(plan.Commands);
        Assert.Equal("Insert 1 row into table deployment_registry.environment", SqlCommandDescriptions.Describe(step));
        var preview = await database.QueryAsync(new PreviewBatchQuery(plan.Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Equal(DeploymentEnvironment.None, await environments.GetAsync());
    });

    [Fact]
    public Task AnEnvironmentThatBreaksARuleIsNotKept() => WithDatabaseAsync(async (_, environments) =>
    {
        await environments.SetAsync(Staging);

        var refusal = await Assert.ThrowsAsync<ArgumentException>(
            () => environments.SetAsync(Staging with { Tag = new string('t', DeploymentEnvironment.MaxTagLength + 1) }));

        Assert.Equal("The environment tag has 21 characters. The most allowed is 20.", refusal.Message);
        Assert.Equal(Staging, await environments.GetAsync());
        Assert.Single(await environments.GetRevisionsAsync());
    });

    [Fact]
    public Task TwoChangesThatWerePlannedFromTheSameRevisionAreNotBothRecorded() => WithDatabaseAsync(async (database, environments) =>
    {
        var one = await environments.PlanSetAsync(Staging);
        var other = await environments.PlanSetAsync(Staging with { Tag = "dev" });

        await database.ExecuteAsync(one);
        await Assert.ThrowsAsync<SqlBatchException>(() => database.ExecuteAsync(other));

        Assert.Equal(Staging, await environments.GetAsync());
        Assert.Single(await environments.GetRevisionsAsync());
    });

    [Fact]
    public Task AColourThisVersionDoesNotKnowIsReadAsNone() => WithDatabaseAsync(async (database, environments) =>
    {
        await database.ExecuteAsync(new InsertRowsCommand(
            Table,
            [new("revision"), new("name"), new("color"), new("shows_tag"), new("changed_at")],
            [[1, "Marketing DW", "Magenta", true, DateTimeOffset.UtcNow]]));

        Assert.Equal(new DeploymentEnvironment { Name = "Marketing DW" }, await environments.GetAsync());

        // And one it knows is read whatever was kept beside it.
        await environments.SetAsync(new DeploymentEnvironment { Name = "Marketing DW", Color = DeploymentColor.Teal });
        Assert.Equal(DeploymentColor.Teal, (await environments.GetAsync()).Color);
    });

    [Fact]
    public async Task ADatabaseThatIsNotSetUpHasNoEnvironmentToReadOrChange()
    {
        var empty = await engine.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var environments = new DeploymentEnvironmentController(empty);

        var reading = await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => environments.GetAsync());
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => environments.GetRevisionsAsync());
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => environments.SetAsync(Staging));
        Assert.Contains("deployment_registry.environment", reading.Message);

        // Setting the database up is what it takes.
        await new AbcDwDatabase(empty).SetUpAsync();
        await environments.SetAsync(Staging);
        Assert.Equal(Staging, await environments.GetAsync());
    }
}
