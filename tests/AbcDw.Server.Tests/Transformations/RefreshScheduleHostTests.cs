using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// What the host does with the schedules of refreshes by itself: it starts the run of one
/// that is due, unless it was told to start none. What is due, and what comes of it, is tested
/// with the core, on both engines.
/// </summary>
public sealed class RefreshScheduleHostTests(ApiFixture api) : ApiTests(api)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task AHostStartsTheRunOfAScheduleThatIsDueUnlessItWasToldToStartNone()
    {
        var database = await Api.CreateSetUpDatabaseAsync();
        var clock = new MovableClock();
        var often = new RefreshScheduleSettings(true, TimeSpan.FromMilliseconds(200));

        // A host that was told to start none: it says so as it starts, and a schedule that comes due starts nothing.
        var schedule = new DataRefreshSchedule { Id = "every_minute", Cron = "* * * * *", TimeZone = "UTC", All = true };
        await using (var idle = await Api.StartApiAsync(database, clock: clock, schedules: often with { IsEnabled = false }))
        {
            await new DataTransformationController(idle.Sql).RegisterAsync(new DataTransformation
            {
                Id = "one",
                InputSql = "SELECT 1 AS n",
                Columns = [new SqlColumn { Name = new("n"), DataKind = SqlDataKind.Int32, IsNullable = false }],
                MergeKeyColumns = [new("n")],
            });
            await new DataRefreshScheduleController(idle.Sql, clock).CreateAsync(schedule, new SqlContext { User = ApiFixture.UserName });
            clock.Advance(schedule.NextAfter(clock.GetUtcNow())!.Value - clock.GetUtcNow() + TimeSpan.FromSeconds(5));
            await Task.Delay(TimeSpan.FromSeconds(1));

            Assert.Equal(0, (await ReadAsync(await idle.Client.GetAsync("/api/refreshes"), HttpStatusCode.OK))["totalCount"]!.GetValue<long>());
            Assert.False(
                (await ReadAsync(await idle.Client.GetAsync("/api/refresh-schedules"), HttpStatusCode.OK))["hostStartsSchedules"]!.GetValue<bool>());
            Assert.Contains(idle.Log.Messages, message => message.Contains("This host starts no refresh for a schedule"));
        }

        // A host that looks finds it due, starts the run as the schedule's owner, and brings it to its end.
        await using var own = await Api.StartApiAsync(database, clock: clock, schedules: often);
        JsonNode? run = null;
        for (var began = DateTime.UtcNow; run is null || run["status"]!.GetValue<string>() == "Running"; await Task.Delay(100))
        {
            Assert.True(DateTime.UtcNow - began < Patience, "The host had not started and ended the run after half a minute.");
            run = (await ReadAsync(await own.Client.GetAsync("/api/refreshes"), HttpStatusCode.OK))["items"]!.AsArray().FirstOrDefault();
        }

        Assert.Equal(
            ("Succeeded", ApiFixture.UserName, "All"),
            (run["status"]!.GetValue<string>(), run["requestedBy"]!.GetValue<string>(), run["scope"]!.GetValue<string>()));
        Assert.StartsWith("Started by schedule 'every_minute', due at ", run["comment"]!.GetValue<string>());
        var came = Assert.Single(await new DataRefreshScheduleController(own.Sql).ListOccurrencesAsync("every_minute"));
        Assert.Equal((DataRefreshScheduleOutcome.Started, run["id"]!.GetValue<string>()), (came.Outcome, came.RunId.ToString()));
        Assert.Contains(own.Log.Messages, message => message.Contains($"Refresh run {came.RunId} was started for a schedule."));

        // And the list of schedules says that this host starts them, with what came of the moment.
        var listed = await ReadAsync(await own.Client.GetAsync("/api/refresh-schedules"), HttpStatusCode.OK);
        Assert.True(listed["hostStartsSchedules"]!.GetValue<bool>());
        Assert.Equal(run["id"]!.GetValue<string>(), listed["schedules"]![0]!["latestMoment"]!["runId"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("true", true)]
    [InlineData("False", false)]
    public void AHostStartsScheduledRefreshesUnlessItsSettingSaysNot(string? setting, bool starts)
    {
        var settings = RefreshScheduleSettings.Read(Configured(setting));

        Assert.Equal((starts, TimeSpan.FromSeconds(30)), (settings.IsEnabled, settings.LookEvery));
    }

    [Fact]
    public void ASettingThatIsNeitherTrueNorFalseStopsTheHostAndSaysWhatItIs()
    {
        var mistake = Assert.Throws<InvalidOperationException>(() => RefreshScheduleSettings.Read(Configured("sometimes")));

        Assert.Equal(
            "The setting 'AbcDw:Schedules:Enabled' is 'sometimes'. It says whether this host starts the refreshes that " +
            "schedules say are due, and is true or false.",
            mistake.Message);
    }

    private static IConfiguration Configured(string? setting) => new ConfigurationBuilder()
        .AddInMemoryCollection([new(RefreshScheduleSettings.EnabledSetting, setting)])
        .Build();
}
