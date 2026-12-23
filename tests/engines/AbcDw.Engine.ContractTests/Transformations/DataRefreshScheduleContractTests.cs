using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The schedules of refreshes, as the database keeps them: a schedule with who owns it, what
/// was done to it, and what came of the moments it was due.
/// </summary>
/// <remarks>
/// The tests have a database of their own, since some register transformations. Each test has
/// schedules of its own IDs in it.
/// </remarks>
public abstract class DataRefreshScheduleContractTests(SqlEngineFixture engine) : TransformationContractTests(engine), IAsyncLifetime
{
    private static readonly SqlContext Ada = new() { User = "ada", Comment = "So the mornings have fresh figures" };
    private static readonly SqlContext Grace = new() { User = "grace", Comment = "An hour later, after the tills close" };

    private ISqlDbController? _database;

    protected override ISqlDbController Controller =>
        _database ?? throw new InvalidOperationException("The test has not been initialized.");

    public async ValueTask InitializeAsync() => _database = await Engine.GetOwnDatabaseAsync(GetType().Name);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private DataRefreshScheduleController Schedules => new(Controller);

    private static DataRefreshSchedule Everything(string id) => new()
    {
        Id = id, Description = "Every morning before work.", Cron = "0 6 * * MON-FRI", TimeZone = "Europe/Oslo", All = true,
    };

    [Fact]
    public async Task AScheduleSaysHowItRefreshesAndOneThatWasKeptBeforeItCouldRefreshesIncrementally()
    {
        var nightly = Everything(Unique("nightly")) with { Type = DataRefreshType.Reload };
        var untold = Everything(Unique("untold"));

        await Schedules.CreateAsync(nightly, Ada);
        await Schedules.CreateAsync(untold, Ada);
        await Schedules.ChangeAsync(nightly with { Type = DataRefreshType.Incremental }, Grace);

        // The type is kept with what the schedule refreshes, now and for each time something was done to it.
        Assert.Equal(DataRefreshType.Incremental, (await Schedules.FindAsync(nightly.Id))!.Type);
        Assert.Equal(DataRefreshType.Incremental, (await Schedules.FindAsync(untold.Id))!.Type);
        Assert.Equal(
            [DataRefreshType.Incremental, DataRefreshType.Reload],
            (await Schedules.GetChangesAsync(nightly.Id)).Select(change => change.Schedule.Type));
        Assert.False(nightly.SaysWhat(nightly with { Type = DataRefreshType.Incremental }));
        Assert.Throws<ArgumentException>(() => (nightly with { Type = (DataRefreshType)7 }).Check());

        // A schedule that was kept before schedules said how they refresh says nothing of it.
        await Controller.ExecuteAsync(new UpdateRowsCommand(
            new SqlObjectName("transformation_registry", "refresh_schedule"),
            [new SqlColumnValue(new("refreshes"), """{"all":true}""")])
        {
            Filters = [new SqlFilter(new("id"), SqlFilterOperator.Equal, untold.Id)],
        });
        Assert.Equal((true, DataRefreshType.Incremental), ((await Schedules.FindAsync(untold.Id))!.All, (await Schedules.FindAsync(untold.Id))!.Type));
    }

    [Fact]
    public async Task ACreatedScheduleIsReadBackOwnedByWhoeverCreatedItAndListed()
    {
        var (_, sales) = await RegisterSalesAsync();
        var mornings = Everything("mornings") with { Cron = "  0   6 * * MON-FRI ", Owner = "someone else" };
        var named = new DataRefreshSchedule
        {
            Id = "sales_hourly", Cron = "0 * * * *", TimeZone = "UTC", TransformationIds = [sales.Id], WithUpstream = true,
            WithDownstream = true, IsEnabled = false,
        };
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);

        await Schedules.CreateAsync(mornings, Ada);
        await Schedules.CreateAsync(named, Grace);

        // It is kept as it was given, its expression with one space between its fields, and is whoever created it's.
        var kept = await Schedules.FindAsync("mornings");
        Assert.Equal(Everything("mornings") with { Owner = "ada", TransformationIds = kept!.TransformationIds }, kept);
        Assert.Empty(kept.TransformationIds);
        Assert.Equal("Monday to Friday at 06:00 (Europe/Oslo)", kept.Describe());

        // One that names transformations keeps which, and what to take along.
        var hourly = (await Schedules.FindAsync("sales_hourly"))!;
        Assert.Equal([sales.Id], hourly.TransformationIds);
        Assert.Equal((false, true, true, false, "grace", (string?)null), (
            hourly.All, hourly.WithUpstream, hourly.WithDownstream, hourly.IsEnabled, hourly.Owner, hourly.Description));
        Assert.Equal(["mornings", "sales_hourly"], (await Schedules.ListAsync()).Select(each => each.Id).Where(id => id is "mornings" or "sales_hourly"));

        // That it was created is the first entry of what was done to it, with who, when, and why.
        var created = Assert.Single(await Schedules.GetChangesAsync("mornings"));
        Assert.Equal((1, DataRefreshScheduleChangeKind.Created, "ada", "So the mornings have fresh figures"), (
            created.Sequence, created.Kind, created.ChangedBy, created.Comment));
        Assert.True(created.Schedule.SaysWhat(kept));
        Assert.Equal("ada", created.Schedule.Owner);
        Assert.InRange(created.ChangedAt, before, DateTimeOffset.UtcNow.AddSeconds(5));

        // An ID is one schedule's, and what a schedule names has to be there.
        var taken = await Assert.ThrowsAsync<InvalidOperationException>(() => Schedules.CreateAsync(Everything("mornings"), Grace));
        Assert.Equal("Schedule 'mornings' already exists.", taken.Message);
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Schedules.CreateAsync(named with { Id = "nothing_hourly", TransformationIds = ["nothing"] }));
        Assert.Equal("There is no transformation 'nothing'.", missing.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => Schedules.CreateAsync(Everything("broken") with { Cron = "0 6 * *" }));
        await Assert.ThrowsAsync<ArgumentException>(() => Schedules.CreateAsync(Everything("broken") with { Description = "   " }));
        Assert.Null(await Schedules.FindAsync("nothing_hourly"));
        Assert.Null(await Schedules.FindAsync("broken"));
        Assert.Equal("ada", (await Schedules.FindAsync("mornings"))!.Owner);
    }

    [Fact]
    public async Task AChangeIsKeptWithWhoMadeItWhoOwnsTheScheduleFromThenOnAndSavingItAsItIsChangesNothing()
    {
        await Schedules.CreateAsync(Everything("evenings"), Ada);
        var later = Everything("evenings") with { Cron = "0 19 * * *", IsEnabled = false, Description = null };

        await Schedules.ChangeAsync(later, Grace);

        var kept = (await Schedules.FindAsync("evenings"))!;
        Assert.True(kept.SaysWhat(later));
        Assert.Equal("grace", kept.Owner);
        var changes = await Schedules.GetChangesAsync("evenings");
        Assert.Equal(
            [(2, DataRefreshScheduleChangeKind.Changed, "grace", "An hour later, after the tills close"),
             (1, DataRefreshScheduleChangeKind.Created, "ada", "So the mornings have fresh figures")],
            changes.Select(change => (change.Sequence, change.Kind, change.ChangedBy!, change.Comment!)));

        // Each entry has the schedule as it was from then on, with who owned it.
        Assert.Equal(("0 19 * * *", false, "grace"), (changes[0].Schedule.Cron, changes[0].Schedule.IsEnabled, changes[0].Schedule.Owner));
        Assert.Equal(("0 6 * * MON-FRI", true, "ada"), (changes[1].Schedule.Cron, changes[1].Schedule.IsEnabled, changes[1].Schedule.Owner));
        Assert.Equal("Every morning before work.", changes[1].Schedule.Description);

        // Saved as it is, by someone else, it is not changed and not theirs.
        Assert.Empty((await Schedules.PlanChangeAsync(later, Ada)).Commands);
        await Schedules.ChangeAsync(later with { Owner = "ada" }, Ada);
        Assert.Equal("grace", (await Schedules.FindAsync("evenings"))!.Owner);
        Assert.Equal(2, (await Schedules.GetChangesAsync("evenings")).Count);

        // What is no schedule is not changed, and one is not changed into what breaks a rule or names what is not there.
        var none = await Assert.ThrowsAsync<InvalidOperationException>(() => Schedules.ChangeAsync(Everything("never_made"), Ada));
        Assert.Equal("There is no schedule 'never_made'.", none.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => Schedules.ChangeAsync(later with { TimeZone = "Nowhere/Land" }, Ada));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Schedules.ChangeAsync(later with { All = false, TransformationIds = ["nothing"] }, Ada));
        Assert.True((await Schedules.FindAsync("evenings"))!.SaysWhat(later));
    }

    [Fact]
    public async Task WhatCameOfAMomentAScheduleWasDueIsRecordedOnceAndGoesWithTheSchedule()
    {
        await Schedules.CreateAsync(Everything("weekly") with { Cron = "0 6 * * MON" }, Ada);
        var monday = new DateTimeOffset(2026, 1, 5, 5, 0, 0, TimeSpan.Zero);
        var recorded = new DateTimeOffset(2026, 1, 5, 5, 0, 2, TimeSpan.Zero);
        var run = Guid.NewGuid();
        Assert.Empty(await Schedules.ListOccurrencesAsync("weekly"));

        // A moment waits for the refresh that is going on, and is then what came of it.
        await Schedules.RecordAsync(new DataRefreshScheduleOccurrence(
            "weekly", monday, DataRefreshScheduleOutcome.Waiting, null, "Run 1 was going on.", recorded));
        await Schedules.RecordAsync(new DataRefreshScheduleOccurrence(
            "weekly", monday.AddDays(7), DataRefreshScheduleOutcome.Started, run, null, recorded.AddDays(7)));
        await Schedules.ChangeAsync(new DataRefreshScheduleOccurrence(
            "weekly", monday, DataRefreshScheduleOutcome.StartedLate, run, "Started 4 minutes late, after run 1 ended.", recorded.AddMinutes(4)));

        // The latest moment first, and no more than is asked for.
        var came = await Schedules.ListOccurrencesAsync("weekly");
        Assert.Equal(
            [new DataRefreshScheduleOccurrence("weekly", monday.AddDays(7), DataRefreshScheduleOutcome.Started, run, null, recorded.AddDays(7)),
             new DataRefreshScheduleOccurrence(
                 "weekly", monday, DataRefreshScheduleOutcome.StartedLate, run, "Started 4 minutes late, after run 1 ended.", recorded.AddMinutes(4))],
            came);
        Assert.Equal(monday.AddDays(7), Assert.Single(await Schedules.ListOccurrencesAsync("weekly", limit: 1)).DueAt);

        // What no longer waits is what it is: nothing more is made of it.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Schedules.ChangeAsync(new DataRefreshScheduleOccurrence(
            "weekly", monday, DataRefreshScheduleOutcome.Skipped, null, "Too late.", recorded.AddMinutes(9))));
        Assert.Equal(came, await Schedules.ListOccurrencesAsync("weekly"));

        // A moment is recorded once: whoever records it second is refused, and what is recorded stays.
        await Assert.ThrowsAnyAsync<Exception>(() => Schedules.RecordAsync(new DataRefreshScheduleOccurrence(
            "weekly", monday, DataRefreshScheduleOutcome.Started, Guid.NewGuid(), null, recorded)));
        Assert.Equal(came, await Schedules.ListOccurrencesAsync("weekly"));

        // Removed, the schedule is gone with what was done to it and what came of its moments.
        await Schedules.RemoveAsync("weekly", Grace);
        Assert.Null(await Schedules.FindAsync("weekly"));
        Assert.Empty(await Schedules.GetChangesAsync("weekly"));
        Assert.Empty(await Schedules.ListOccurrencesAsync("weekly"));
        Assert.DoesNotContain("weekly", (await Schedules.ListAsync()).Select(each => each.Id));
        var gone = await Assert.ThrowsAsync<InvalidOperationException>(() => Schedules.RemoveAsync("weekly", Grace));
        Assert.Equal("There is no schedule 'weekly'.", gone.Message);
    }
}
