using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The refreshes that schedules say are due, as <see cref="DataRefreshScheduler"/> starts
/// them: when one is started, as whom, what it waits for, and what is recorded of a moment
/// that nothing is started for.
/// </summary>
/// <remarks>
/// The tests have a database of their own, since one run runs at a time in a database, and a
/// look goes through every schedule there is. So each test begins with none, and the time is
/// what the test says it is.
/// </remarks>
public abstract class DataRefreshSchedulerContractTests(SqlEngineFixture engine) : TransformationContractTests(engine), IAsyncLifetime
{
    private static readonly SqlContext Ada = new() { User = "ada" };
    private static readonly SqlContext Grace = new() { User = "grace", Comment = "Mine from now on" };

    private readonly Clock _clock = new() { Now = At("2026-01-05T05:00Z") };
    private ISqlDbController? _database;

    protected override ISqlDbController Controller =>
        _database ?? throw new InvalidOperationException("The test has not been initialized.");

    private DataRefreshScheduleController Schedules => new(Controller, _clock);

    private DataRefreshController Refreshes => new(Controller);

    private UserController Users => new(Controller);

    public async ValueTask InitializeAsync()
    {
        _database = await Engine.GetOwnDatabaseAsync(GetType().Name);
        foreach (var left in await Schedules.ListAsync())
        {
            await Schedules.RemoveAsync(left.Id);
        }

        foreach (var name in new[] { "ada", "grace" })
        {
            if (await Users.FindAsync(name) is null)
            {
                await Users.AddAsync(name, UserRole.Engineer);
            }
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>A scheduler as a host has one: it remembers what it has watched wait for as long as the host is up.</summary>
    private DataRefreshScheduler NewHost() => new(Controller, _clock);

    private static DateTimeOffset At(string moment) => DateTimeOffset.Parse(moment, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Creates a schedule that refreshes one transformation, in UTC unless a time zone is given.</summary>
    private async Task<string> ScheduleAsync(DataTransformation refreshes, string cron, SqlContext? by = null, string timeZone = "UTC")
    {
        var id = Unique("schedule");
        await Schedules.CreateAsync(
            new DataRefreshSchedule { Id = id, Cron = cron, TimeZone = timeZone, TransformationIds = [refreshes.Id] }, by ?? Ada);
        return id;
    }

    /// <summary>Looks at a time, and brings the run that was started to its end.</summary>
    private async Task<DataRefreshRun?> LookAsync(DataRefreshScheduler host, string at)
    {
        _clock.Now = At(at);
        if (await host.LookAsync() is not { } started)
        {
            return null;
        }

        await using (started)
        {
            return await started.CompleteAsync();
        }
    }

    private async Task<(string Due, DataRefreshScheduleOutcome Outcome, string? Note)[]> CameOfAsync(string scheduleId) =>
        (await Schedules.ListOccurrencesAsync(scheduleId))
            .Select(came => (came.DueAt.UtcDateTime.ToString("dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), came.Outcome, came.Note))
            .ToArray();

    [Fact]
    public async Task ARunIsStartedWhenAScheduleIsDueAsItsOwnerAndSaysWhichScheduleStartedIt()
    {
        var (_, sales) = await RegisterSalesAsync();
        var id = await ScheduleAsync(sales, "0 7 * * *", timeZone: "Europe/Oslo");
        var host = NewHost();

        // Before it is due nothing is started, and nothing is recorded.
        Assert.Null(await LookAsync(host, "2026-01-05T05:59:50Z"));
        Assert.Empty(await CameOfAsync(id));

        // Seven in the morning in Oslo is six in UTC in January.
        var run = await LookAsync(host, "2026-01-05T06:00:10Z");

        Assert.NotNull(run);
        Assert.Equal(
            (DataRefreshStatus.Succeeded, "ada", $"Started by schedule '{id}', due at 07:00 on 2026-01-05 (Europe/Oslo)."),
            (run.Status, run.RequestedBy, run.Comment));
        Assert.Equal([sales.Id], run.Executions.Select(execution => execution.TransformationId));
        var came = Assert.Single(await Schedules.ListOccurrencesAsync(id));
        Assert.Equal(
            (At("2026-01-05T06:00Z"), DataRefreshScheduleOutcome.Started, (Guid?)run.Id, (string?)null),
            (came.DueAt, came.Outcome, came.RunId, came.Note));

        // A moment is started once, and the next one is another run.
        Assert.Null(await LookAsync(host, "2026-01-05T06:00:40Z"));
        var next = await LookAsync(host, "2026-01-06T06:00:10Z");
        Assert.NotNull(next);
        Assert.NotEqual(run.Id, next.Id);
        Assert.Equal(
            [("06 06:00", DataRefreshScheduleOutcome.Started, null), ("05 06:00", DataRefreshScheduleOutcome.Started, null)],
            await CameOfAsync(id));
    }

    [Fact]
    public async Task TheRunAScheduleStartsIsOfTheTypeTheScheduleSays()
    {
        var (_, sales) = await RegisterSalesAsync();
        var hourly = await ScheduleAsync(sales, "0 * * * *");
        var nightly = Unique("nightly");
        await Schedules.CreateAsync(
            new DataRefreshSchedule
            {
                Id = nightly, Cron = "30 2 * * *", TimeZone = "UTC", TransformationIds = [sales.Id], Type = DataRefreshType.Reload,
            },
            Ada);
        var host = NewHost();

        // A schedule that does not say refreshes incrementally, as a run does that is asked for by hand.
        var incremental = await LookAsync(host, "2026-01-05T06:00:10Z");

        // The hourly one goes, so that the next look has one moment to start a run for.
        await Schedules.RemoveAsync(hourly);
        var reload = await LookAsync(host, "2026-01-06T02:30:10Z");

        Assert.NotNull(incremental);
        Assert.NotNull(reload);
        Assert.Contains(hourly, incremental.Comment);
        Assert.Equal(DataRefreshType.Incremental, incremental.Type);
        Assert.Contains(nightly, reload.Comment);
        Assert.Equal(DataRefreshType.Reload, reload.Type);
        Assert.Equal((DataRefreshType.Reload, null), (reload.Executions[0].Load, reload.Executions[0].ReloadReason));
    }

    [Fact]
    public async Task AMomentWaitsForTheRefreshThatIsGoingOnAndIsStartedLateWhenItHasEnded()
    {
        var (_, sales) = await RegisterSalesAsync();
        var id = await ScheduleAsync(sales, "0 6 * * *");
        var host = NewHost();
        var byHand = await Refreshes.StartAsync(sales.Id);
        try
        {
            Assert.Null(await LookAsync(host, "2026-01-05T06:00:10Z"));
            Assert.Equal(
                [("05 06:00", DataRefreshScheduleOutcome.Waiting, "It waits for another refresh to end.")], await CameOfAsync(id));

            // It waits for as long as the refresh takes, also beyond the hour, while its host watches it wait.
            Assert.Null(await LookAsync(host, "2026-01-05T07:30:00Z"));
            Assert.Equal(DataRefreshScheduleOutcome.Waiting, Assert.Single(await CameOfAsync(id)).Outcome);
            await byHand.CompleteAsync();
        }
        finally
        {
            await byHand.DisposeAsync();
        }

        var run = await LookAsync(host, "2026-01-05T07:30:20Z");

        const string late = "Started 90 minutes late: it waited for another refresh to end.";
        Assert.NotNull(run);
        Assert.Equal(("ada", $"Started by schedule '{id}', due at 06:00 on 2026-01-05 (UTC). {late}"), (run.RequestedBy, run.Comment));
        var came = Assert.Single(await Schedules.ListOccurrencesAsync(id));
        Assert.Equal((DataRefreshScheduleOutcome.StartedLate, (Guid?)run.Id, late), (came.Outcome, came.RunId, came.Note));
    }

    [Fact]
    public async Task AMomentThatStillWaitsWhenTheNextOneComesIsSkipped()
    {
        var (_, sales) = await RegisterSalesAsync();
        var id = await ScheduleAsync(sales, "*/5 * * * *");
        var host = NewHost();
        var byHand = await Refreshes.StartAsync(sales.Id);
        try
        {
            Assert.Null(await LookAsync(host, "2026-01-05T05:05:10Z"));
            Assert.Null(await LookAsync(host, "2026-01-05T05:10:10Z"));
            Assert.Null(await LookAsync(host, "2026-01-05T05:15:10Z"));
            await byHand.CompleteAsync();
        }
        finally
        {
            await byHand.DisposeAsync();
        }

        // The refresh took three of its moments. The last of them is started, within its minute, and the two before it are not.
        var run = await LookAsync(host, "2026-01-05T05:15:40Z");

        const string passed = "Its next moment came while it waited for another refresh to end.";
        Assert.NotNull(run);
        Assert.Equal($"Started by schedule '{id}', due at 05:15 on 2026-01-05 (UTC).", run.Comment);
        Assert.Equal(
            [("05 05:15", DataRefreshScheduleOutcome.Started, null),
             ("05 05:10", DataRefreshScheduleOutcome.Skipped, passed),
             ("05 05:05", DataRefreshScheduleOutcome.Skipped, passed)],
            await CameOfAsync(id));
    }

    [Fact]
    public async Task AMomentNobodyWasLookingForIsStartedWithinTheHourAndSkippedAfterItAndOnlyTheLatestCounts()
    {
        var (_, sales) = await RegisterSalesAsync();
        var id = await ScheduleAsync(sales, "0 6 * * *");

        // A host that comes up half an hour after it was due starts it, and says how late.
        var run = await LookAsync(NewHost(), "2026-01-05T06:30:00Z");

        const string late = "Started 30 minutes late: no host was looking when it was due.";
        Assert.NotNull(run);
        Assert.Equal($"Started by schedule '{id}', due at 06:00 on 2026-01-05 (UTC). {late}", run.Comment);
        Assert.Equal([("05 06:00", DataRefreshScheduleOutcome.StartedLate, late)], await CameOfAsync(id));

        // One that comes up days later starts nothing: of the moments that passed, the latest is recorded, as skipped.
        Assert.Null(await LookAsync(NewHost(), "2026-01-09T09:00:00Z"));
        Assert.Equal(
            [("09 06:00", DataRefreshScheduleOutcome.Skipped, "It was found 3 hours late: no host was looking when it was due."),
             ("05 06:00", DataRefreshScheduleOutcome.StartedLate, late)],
            await CameOfAsync(id));

        // And the next moment is started as any other.
        Assert.NotNull(await LookAsync(NewHost(), "2026-01-10T06:00:05Z"));
        Assert.Equal(("10 06:00", DataRefreshScheduleOutcome.Started, null), (await CameOfAsync(id))[0]);
    }

    [Fact]
    public async Task AMomentThatWaitedWhenItsHostWentAwayIsFoundLateLikeAnyOther()
    {
        var (_, sales) = await RegisterSalesAsync();
        var early = await ScheduleAsync(sales, "0 6 * * *");
        var later = await ScheduleAsync(sales, "30 7 * * *");
        var byHand = await Refreshes.StartAsync(sales.Id);
        try
        {
            var host = NewHost();
            Assert.Null(await LookAsync(host, "2026-01-05T06:00:10Z"));
            Assert.Null(await LookAsync(host, "2026-01-05T07:30:10Z"));
            await byHand.CompleteAsync();
        }
        finally
        {
            await byHand.DisposeAsync();
        }

        // Another host comes up just before eight. What waited since six is more than an hour late, and what waited
        // since half past seven is not. A look ends with the run it starts, so the other schedule is looked at next time.
        var another = NewHost();
        var run = await LookAsync(another, "2026-01-05T07:59:00Z");
        Assert.Null(await LookAsync(another, "2026-01-05T07:59:30Z"));

        Assert.NotNull(run);
        Assert.StartsWith($"Started by schedule '{later}'", run.Comment);
        Assert.Equal(
            [("05 06:00", DataRefreshScheduleOutcome.Skipped,
                "It was found 119 minutes late: the host that watched it wait for another refresh had gone.")],
            await CameOfAsync(early));
        Assert.Equal(
            [("05 07:30", DataRefreshScheduleOutcome.StartedLate, "Started 29 minutes late: it waited for another refresh to end.")],
            await CameOfAsync(later));
    }

    [Fact]
    public async Task NothingIsStartedForAnOwnerWhoMayNoLongerRefreshUntilSomeoneElseSavesTheSchedule()
    {
        var (_, sales) = await RegisterSalesAsync();
        var owner = Unique("cy");
        await Users.AddAsync(owner, UserRole.Engineer);
        var id = await ScheduleAsync(sales, "0 * * * *", new SqlContext { User = owner });
        var host = NewHost();
        const string takeOver = "Whoever saves the schedule takes it over.";

        // Made a consumer, kept from signing in, and taken away: each time it is due, it says why nothing was started.
        await Users.ChangeAsync(owner, UserRole.Consumer, isEnabled: true);
        Assert.Null(await LookAsync(host, "2026-01-05T06:00:10Z"));
        await Users.ChangeAsync(owner, UserRole.Engineer, isEnabled: false);
        Assert.Null(await LookAsync(host, "2026-01-05T07:00:10Z"));
        await Users.RemoveAsync(owner);
        Assert.Null(await LookAsync(host, "2026-01-05T08:00:10Z"));
        Assert.Equal(
            [("05 08:00", DataRefreshScheduleOutcome.NotStarted, $"Its owner, {owner}, is no longer a user. {takeOver}"),
             ("05 07:00", DataRefreshScheduleOutcome.NotStarted, $"Its owner, {owner}, may no longer sign in. {takeOver}"),
             ("05 06:00", DataRefreshScheduleOutcome.NotStarted, $"Its owner, {owner}, may no longer refresh. {takeOver}")],
            await CameOfAsync(id));

        // Someone who may refresh saves it, and the next moment is started as theirs.
        _clock.Now = At("2026-01-05T08:30:00Z");
        await Schedules.ChangeAsync((await Schedules.FindAsync(id))! with { Description = "Every hour." }, Grace);
        var run = await LookAsync(host, "2026-01-05T09:00:10Z");
        Assert.NotNull(run);
        Assert.Equal("grace", run.RequestedBy);
    }

    [Fact]
    public async Task NothingIsStartedForAScheduleThatNamesWhatIsNoLongerThere()
    {
        var (_, sales) = await RegisterSalesAsync();
        var id = await ScheduleAsync(sales, "0 6 * * *");
        await Transformations.RemoveAsync(sales.Id);

        Assert.Null(await LookAsync(NewHost(), "2026-01-05T06:00:10Z"));

        Assert.Equal(
            [("05 06:00", DataRefreshScheduleOutcome.NotStarted, $"Transformation '{sales.Id}' is not registered.")],
            await CameOfAsync(id));
    }

    [Fact]
    public async Task SavingAScheduleDropsTheMomentThatWaitedAndNoneBeforeItIsMadeUpFor()
    {
        var (_, sales) = await RegisterSalesAsync();
        var id = await ScheduleAsync(sales, "0 6 * * *");
        var host = NewHost();
        var byHand = await Refreshes.StartAsync(sales.Id);
        try
        {
            Assert.Null(await LookAsync(host, "2026-01-05T06:00:10Z"));

            // Saved while its moment waits: whoever saved it said what it does from then on, not at six.
            _clock.Now = At("2026-01-05T06:20:00Z");
            await Schedules.ChangeAsync((await Schedules.FindAsync(id))! with { Description = "Every morning." }, Grace);
            await byHand.CompleteAsync();
        }
        finally
        {
            await byHand.DisposeAsync();
        }

        Assert.Null(await LookAsync(host, "2026-01-05T06:20:30Z"));
        var dropped = new[] { ("05 06:00", DataRefreshScheduleOutcome.Skipped, (string?)"The schedule was saved while it waited.") };
        Assert.Equal(dropped, await CameOfAsync(id));

        // Switched off it is never due, and switched on again it is not due for the morning that has passed.
        _clock.Now = At("2026-01-05T07:00:00Z");
        await Schedules.ChangeAsync((await Schedules.FindAsync(id))! with { IsEnabled = false }, Grace);
        Assert.Null(await LookAsync(host, "2026-01-06T06:00:10Z"));
        _clock.Now = At("2026-01-06T06:10:00Z");
        await Schedules.ChangeAsync((await Schedules.FindAsync(id))! with { IsEnabled = true }, Grace);
        Assert.Null(await LookAsync(host, "2026-01-06T06:10:30Z"));
        Assert.Equal(dropped, await CameOfAsync(id));

        // The morning after, it is.
        var run = await LookAsync(host, "2026-01-07T06:00:10Z");
        Assert.NotNull(run);
        Assert.Equal("grace", run.RequestedBy);
    }

    [Fact]
    public async Task TwoHostsThatLookAtTheSameMomentStartOneRun()
    {
        var (_, sales) = await RegisterSalesAsync();
        var id = await ScheduleAsync(sales, "0 6 * * *");
        _clock.Now = At("2026-01-05T06:00:10Z");

        var looks = await Task.WhenAll(NewHost().LookAsync(), NewHost().LookAsync());

        var started = Assert.Single(looks, look => look is not null)!;
        DataRefreshRun run;
        await using (started)
        {
            run = await started.CompleteAsync();
        }

        var came = Assert.Single(await Schedules.ListOccurrencesAsync(id));
        Assert.Equal((DataRefreshScheduleOutcome.Started, (Guid?)run.Id), (came.Outcome, came.RunId));
        var runs = await Refreshes.ListRunsAsync(50);
        Assert.Single(runs.Items, each => each.Comment?.Contains($"'{id}'", StringComparison.Ordinal) == true);

        // And what either makes of the moment afterwards changes nothing: it no longer waits.
        Assert.Null(await LookAsync(NewHost(), "2026-01-05T06:00:40Z"));
        Assert.Single(await Schedules.ListOccurrencesAsync(id));
    }

    [Fact]
    public async Task OnlyTheLatestMomentsOfAScheduleAreKept()
    {
        var (_, sales) = await RegisterSalesAsync();
        var id = await ScheduleAsync(sales, "0 6 * * *");
        await Transformations.RemoveAsync(sales.Id);

        // As many moments as are kept, a minute apart, long before the schedule is next due.
        var first = At("2025-06-01T00:00Z");
        await InsertRowsAsync(
            new SqlObjectName("transformation_registry", "refresh_schedule_occurrence"),
            ["schedule_id", "due_at", "outcome", "run_id", "note", "recorded_at"],
            Enumerable.Range(0, DataRefreshScheduler.MomentsKept)
                .Select(minute => new object?[] { id, first.AddMinutes(minute), "Skipped", null, null, first })
                .ToArray());

        Assert.Null(await LookAsync(NewHost(), "2026-01-05T06:00:10Z"));

        // The new one took the place of the oldest.
        var kept = await Schedules.ListOccurrencesAsync(id, limit: DataRefreshScheduler.MomentsKept + 100);
        Assert.Equal(DataRefreshScheduler.MomentsKept, kept.Count);
        Assert.Equal((At("2026-01-05T06:00Z"), first.AddMinutes(1)), (kept[0].DueAt, kept[^1].DueAt));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
