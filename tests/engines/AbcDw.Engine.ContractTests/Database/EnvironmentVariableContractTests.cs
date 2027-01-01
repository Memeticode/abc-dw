using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The deployment's environment variables, as its database keeps them: what there is now,
/// every change to each, and what a database that is not set up says.
/// </summary>
public abstract class EnvironmentVariableContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private EnvironmentVariableController Variables => new(Controller);

    private static EnvironmentVariable Variable(
        string name, EnvironmentVariableKind kind, string value, string? description = null) =>
        new() { Name = name, Kind = kind, Value = value, Description = description };

    /// <summary>The variables of a test among all there are: those whose names it made.</summary>
    private async Task<EnvironmentVariable[]> ListAsync(params string[] names) =>
        (await Variables.ListAsync())
        .Where(latest => names.Contains(latest.Name))
        .Select(latest => latest.Variable!)
        .ToArray();

    [Fact]
    public async Task VariableOfEachKindIsKeptAsItIsWrittenAndReadBackAsWhatItIs()
    {
        var days = Variable(Unique("retention_days"), EnvironmentVariableKind.Integer, " 365 ", "How long orders are kept.");
        var rate = Variable(Unique("vat_rate"), EnvironmentVariableKind.Decimal, "0.210");
        var start = Variable(Unique("fiscal_start"), EnvironmentVariableKind.Date, "2026-07-01");
        var strict = Variable(Unique("strict"), EnvironmentVariableKind.Boolean, "TRUE");
        var landing = Variable(Unique("landing"), EnvironmentVariableKind.Text, " finance/landing – Märkte 市場 ");
        var nothing = Variable(Unique("suffix"), EnvironmentVariableKind.Text, "");

        foreach (var variable in new[] { days, rate, start, strict, landing, nothing })
        {
            await Variables.SetAsync(variable);
        }

        // A number, a date, and true or false are kept the one way they are written. Text is kept with every space it has.
        Assert.Equal("365", (await Variables.GetAsync(days.Name))!.Variable!.Value);
        Assert.Equal("0.210", (await Variables.GetAsync(rate.Name))!.Variable!.Value);
        Assert.Equal("2026-07-01", (await Variables.GetAsync(start.Name))!.Variable!.Value);
        Assert.Equal("true", (await Variables.GetAsync(strict.Name))!.Variable!.Value);
        Assert.Equal(landing, (await Variables.GetAsync(landing.Name))!.Variable);
        Assert.Equal(nothing, (await Variables.GetAsync(nothing.Name))!.Variable);

        Assert.Equal(365L, (await Variables.GetAsync(days.Name))!.Variable!.Read());
        Assert.Equal(0.21m, (await Variables.GetAsync(rate.Name))!.Variable!.Read());
        Assert.Equal(new DateOnly(2026, 7, 1), (await Variables.GetAsync(start.Name))!.Variable!.Read());
        Assert.Equal(true, (await Variables.GetAsync(strict.Name))!.Variable!.Read());
        Assert.Equal("How long orders are kept.", (await Variables.GetAsync(days.Name))!.Variable!.Description);

        // They are listed by name, whatever order they were set in.
        var names = new[] { days.Name, rate.Name, start.Name, strict.Name, landing.Name, nothing.Name };
        Assert.Equal(
            names.Order(StringComparer.Ordinal), (await ListAsync(names)).Select(variable => variable.Name));
    }

    [Fact]
    public async Task VariableIsWhatItsLatestChangeSaysAndEveryChangeIsKeptWithWhoMadeItAndWhy()
    {
        var name = Unique("retention_days");
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);

        await Variables.SetAsync(
            Variable(name, EnvironmentVariableKind.Integer, "30"), new SqlContext { User = "ada", Comment = "A month to start with" });
        await Variables.SetAsync(
            Variable(name, EnvironmentVariableKind.Integer, "365", "How long orders are kept."), new SqlContext { User = "grace" });

        var latest = (await Variables.GetAsync(name))!;
        Assert.Equal((2, "365", "How long orders are kept.", "grace"), (
            latest.Revision, latest.Variable!.Value, latest.Variable.Description, latest.ChangedBy));

        // It can become another kind of value, which is a change like any other.
        await Variables.SetAsync(Variable(name, EnvironmentVariableKind.Text, "a year"));

        var changes = (await Variables.GetChangesAsync()).Where(change => change.Name == name).ToArray();
        Assert.Equal(
            [
                (3, EnvironmentVariableKind.Text, "a year", (string?)null, (string?)null),
                (2, EnvironmentVariableKind.Integer, "365", "grace", null),
                (1, EnvironmentVariableKind.Integer, "30", "ada", "A month to start with"),
            ],
            changes.Select(change => (
                change.Revision, change.Variable!.Kind, change.Variable.Value, change.ChangedBy, change.Comment)));
        Assert.All(changes, change => Assert.InRange(change.ChangedAt, before, DateTimeOffset.UtcNow.AddSeconds(5)));
    }

    [Fact]
    public async Task SettingAVariableToWhatItIsAlreadyIsNoChange()
    {
        var variable = Variable(Unique("vat_rate"), EnvironmentVariableKind.Decimal, "0.21", "The rate of the tax.");
        await Variables.SetAsync(variable);

        // Written another way that says the same, it is the same.
        Assert.Empty((await Variables.PlanSetAsync(variable with { Value = " 0.21 " })).Commands);
        Assert.Empty((await Variables.PlanSetAsync(variable with { })).Commands);
        await Variables.SetAsync(variable with { });

        Assert.Equal(1, (await Variables.GetAsync(variable.Name))!.Revision);

        // What is left out is taken away, which is a change.
        await Variables.SetAsync(variable with { Description = null });
        Assert.Null((await Variables.GetAsync(variable.Name))!.Variable!.Description);
        Assert.Equal(2, (await Variables.GetAsync(variable.Name))!.Revision);
    }

    [Fact]
    public async Task RemovedVariableIsNoneAndWhatItWasStaysAmongTheChangesAndItsNameCanBeSetAgain()
    {
        var name = Unique("landing");
        await Variables.SetAsync(Variable(name, EnvironmentVariableKind.Text, "exports"));

        await Variables.RemoveAsync(name, new SqlContext { User = "ada", Comment = "No longer used" });

        Assert.Null(await Variables.GetAsync(name));
        Assert.Empty(await ListAsync(name));
        var changes = (await Variables.GetChangesAsync()).Where(change => change.Name == name).ToArray();
        Assert.Equal([2, 1], changes.Select(change => change.Revision));
        Assert.Null(changes[0].Variable);
        Assert.Equal(("ada", "No longer used"), (changes[0].ChangedBy, changes[0].Comment));
        Assert.Equal("exports", changes[1].Variable!.Value);

        var gone = await Assert.ThrowsAsync<InvalidOperationException>(() => Variables.RemoveAsync(name));
        Assert.Equal($"There is no environment variable '{name}'.", gone.Message);

        await Variables.SetAsync(Variable(name, EnvironmentVariableKind.Text, "landing"));
        Assert.Equal((3, "landing"), ((await Variables.GetAsync(name))!.Revision, (await Variables.GetAsync(name))!.Variable!.Value));
    }

    [Fact]
    public async Task ChangeIsOneStepThatAPreviewShowsAndDoesNotMake()
    {
        var name = Unique("retention_days");

        var plan = await Variables.PlanSetAsync(Variable(name, EnvironmentVariableKind.Integer, "30"));

        var step = Assert.Single(plan.Commands);
        Assert.Equal("Insert 1 row into table deployment_registry.environment_variable", SqlCommandDescriptions.Describe(step));
        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));
        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        Assert.Null(await Variables.GetAsync(name));
    }

    [Fact]
    public async Task VariableThatBreaksARuleIsNotKept()
    {
        var name = Unique("retention_days");
        await Variables.SetAsync(Variable(name, EnvironmentVariableKind.Integer, "30"));

        var notANumber = await Assert.ThrowsAsync<ArgumentException>(
            () => Variables.SetAsync(Variable(name, EnvironmentVariableKind.Integer, "a month")));
        await Assert.ThrowsAsync<ArgumentException>(
            () => Variables.SetAsync(Variable("Retention Days", EnvironmentVariableKind.Integer, "30")));

        Assert.Equal(
            $"'a month' is not a value environment variable '{name}' can have. An integer is written as digits, with a " +
            "minus sign in front of a negative one, such as 30.",
            notANumber.Message);
        Assert.Equal((1, "30"), ((await Variables.GetAsync(name))!.Revision, (await Variables.GetAsync(name))!.Variable!.Value));
    }

    [Fact]
    public async Task TwoChangesThatWerePlannedFromTheSameRevisionAreNotBothRecorded()
    {
        var name = Unique("retention_days");
        var one = await Variables.PlanSetAsync(Variable(name, EnvironmentVariableKind.Integer, "30"));
        var other = await Variables.PlanSetAsync(Variable(name, EnvironmentVariableKind.Integer, "365"));

        await Controller.ExecuteAsync(one);
        await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(other));

        Assert.Equal("30", (await Variables.GetAsync(name))!.Variable!.Value);
    }

    [Fact]
    public async Task DatabaseThatIsNotSetUpHasNoVariablesToReadOrSet()
    {
        var empty = await Engine.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var variables = new EnvironmentVariableController(empty);
        var days = Variable("retention_days", EnvironmentVariableKind.Integer, "30");

        var reading = await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => variables.ListAsync());
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => variables.GetChangesAsync());
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => variables.SetAsync(days));
        Assert.Contains("deployment_registry.environment_variable", reading.Message);

        // Setting the database up is what it takes.
        await new AbcDwDatabase(empty).SetUpAsync();
        await variables.SetAsync(days);
        Assert.Equal(days, Assert.Single(await variables.ListAsync()).Variable);
    }
}
