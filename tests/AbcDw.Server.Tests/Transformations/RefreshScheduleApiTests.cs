using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The schedules of refreshes through the API: one is created, said in words, listed, changed,
/// and removed, each with what the change would do first, and what is no schedule is refused
/// in words. That a host starts the runs is tested apart, and what is due when with the core.
/// </summary>
public sealed class RefreshScheduleApiTests(ApiFixture api) : ApiTests(api)
{
    private const string Schedules = "/api/refresh-schedules";

    private static string Text(JsonNode? node) => node!.GetValue<string>();

    private static async Task<JsonNode> GetAsync(HttpClient client, string path) =>
        await ReadAsync(await client.GetAsync(path), HttpStatusCode.OK);

    [Fact]
    public async Task AScheduleRefreshesIncrementallyUnlessItSaysAReload()
    {
        await using var own = await Api.StartApiAsync(await Api.CreateSetUpDatabaseAsync());
        var client = own.Client;

        var untold = await ReadAsync(
            await client.PostAsJsonAsync(Schedules, new { id = "hourly", cron = "0 * * * *", all = true }), HttpStatusCode.Created);
        var nightly = await ReadAsync(
            await client.PostAsJsonAsync(Schedules, new { id = "nightly", cron = "30 2 * * *", all = true, type = "Reload" }),
            HttpStatusCode.Created);

        // A change says everything again, so one that leaves the type out makes it incremental.
        var changed = await ReadAsync(
            await client.PutAsJsonAsync($"{Schedules}/nightly", new { cron = "30 2 * * *", all = true }), HttpStatusCode.OK);
        var detail = await GetAsync(client, $"{Schedules}/nightly");

        Assert.Equal("Incremental", Text(untold["type"]));
        Assert.Equal("Reload", Text(nightly["type"]));
        Assert.Equal("Incremental", Text(changed["type"]));
        Assert.Equal(
            ["Incremental", "Reload"], detail["changes"]!.AsArray().Select(change => Text(change!["schedule"]!["type"])));
    }

    [Fact]
    public async Task AScheduleIsCreatedSaidInWordsListedChangedAndRemoved()
    {
        var clock = new MovableClock();
        await using var own = await Api.StartApiAsync(await Api.CreateSetUpDatabaseAsync(), clock: clock);
        var client = own.Client;
        await new DataTransformationController(own.Sql).RegisterAsync(new DataTransformation
        {
            Id = "one",
            InputSql = "SELECT 1 AS n",
            Columns = [new SqlColumn { Name = new("n"), DataKind = SqlDataKind.Int32, IsNullable = false }],
            MergeKeyColumns = [new("n")],
        });
        var mornings = new
        {
            id = "mornings",
            description = "Before work.",
            cron = "0   6 * * mon-fri",
            timeZone = "Europe/Oslo",
            all = true,
            comment = "So the mornings have fresh figures",
        };

        // There is none to begin with, and a host that was told to start none says so.
        var none = await GetAsync(client, Schedules);
        Assert.Equal((false, 0), (none["hostStartsSchedules"]!.GetValue<bool>(), none["schedules"]!.AsArray().Count));

        // What creating one would do is said first, and creates nothing.
        var would = await ReadAsync(await client.PostAsJsonAsync($"{Schedules}?preview=true", mornings), HttpStatusCode.OK);
        Assert.True(would["wouldSucceed"]!.GetValue<bool>());
        Assert.NotEmpty(would["steps"]!.AsArray());
        Assert.Empty((await GetAsync(client, Schedules))["schedules"]!.AsArray());

        // Created, it is whoever created it's, and says when it is due in words and as a moment.
        var created = await ReadAsync(await client.PostAsJsonAsync(Schedules, mornings), HttpStatusCode.Created);
        Assert.Equal(
            ("mornings", "Before work.", "0 6 * * mon-fri", "Europe/Oslo", "Monday to Friday at 06:00 (Europe/Oslo)", ApiFixture.UserName),
            (Text(created["id"]), Text(created["description"]), Text(created["cron"]), Text(created["timeZone"]), Text(created["says"]),
                Text(created["owner"])));
        Assert.Equal((true, true), (created["all"]!.GetValue<bool>(), created["isEnabled"]!.GetValue<bool>()));
        Assert.Null(created["problem"]);
        Assert.Null(created["latestMoment"]);
        Assert.True(created["nextDueAt"]!.GetValue<DateTimeOffset>() > clock.GetUtcNow());

        // Read by itself, it has the next moments it is due at, the soonest first, and what was done to it.
        var read = await GetAsync(client, $"{Schedules}/mornings");
        var next = read["nextDueAt"]!.AsArray().Select(each => each!.GetValue<DateTimeOffset>()).ToArray();
        Assert.Equal(5, next.Length);
        Assert.Equal(next.Order(), next);
        Assert.Equal(created["nextDueAt"]!.GetValue<DateTimeOffset>(), next[0]);
        Assert.All(next, moment => Assert.NotEqual(DayOfWeek.Sunday, moment.ToOffset(TimeSpan.FromHours(1)).DayOfWeek));
        Assert.Empty(read["moments"]!.AsArray());
        var first = Assert.Single(read["changes"]!.AsArray())!;
        Assert.Equal(
            (1, "Created", ApiFixture.UserName, "So the mornings have fresh figures", "Monday to Friday at 06:00 (Europe/Oslo)"),
            (first["sequence"]!.GetValue<int>(), Text(first["kind"]), Text(first["changedBy"]), Text(first["comment"]),
                Text(first["schedule"]!["says"])));

        // An engineer changes it, whole, and owns it from then on. Switched off, it is never due.
        var engineer = await own.SignedInAsAsync(UserRole.Engineer);
        var later = new
        {
            cron = "30 7 * * *",
            timeZone = "UTC",
            transformationIds = new[] { "one" },
            withUpstream = true,
            isEnabled = false,
            comment = "After the tills close",
        };
        Assert.True(
            (await ReadAsync(await engineer.PutAsJsonAsync($"{Schedules}/mornings?preview=true", later), HttpStatusCode.OK))["wouldSucceed"]!
                .GetValue<bool>());
        Assert.Equal("0 6 * * mon-fri", Text((await GetAsync(client, $"{Schedules}/mornings"))["schedule"]!["cron"]));
        var changed = await ReadAsync(await engineer.PutAsJsonAsync($"{Schedules}/mornings", later), HttpStatusCode.OK);
        Assert.Equal(
            ("Every day at 07:30 (UTC)", "test_engineer", false, false, true, false),
            (Text(changed["says"]), Text(changed["owner"]), changed["all"]!.GetValue<bool>(), changed["isEnabled"]!.GetValue<bool>(),
                changed["withUpstream"]!.GetValue<bool>(), changed["withDownstream"]!.GetValue<bool>()));
        Assert.Equal(["one"], changed["transformationIds"]!.AsArray().Select(Text));
        Assert.Null(changed["description"]);
        Assert.Null(changed["nextDueAt"]);
        var after = await GetAsync(client, $"{Schedules}/mornings");
        Assert.Empty(after["nextDueAt"]!.AsArray());
        Assert.Equal(
            [(2, "Changed", "test_engineer", "After the tills close", "Every day at 07:30 (UTC)"),
             (1, "Created", ApiFixture.UserName, "So the mornings have fresh figures", "Monday to Friday at 06:00 (Europe/Oslo)")],
            after["changes"]!.AsArray().Select(each => (
                each!["sequence"]!.GetValue<int>(), Text(each["kind"]), Text(each["changedBy"]), Text(each["comment"]),
                Text(each["schedule"]!["says"]))));

        // What came of the moments it was due is said with it, the latest first, and the latest in the list.
        var due = new DateTimeOffset(2026, 1, 5, 7, 30, 0, TimeSpan.Zero);
        var run = Guid.NewGuid();
        var kept = new DataRefreshScheduleController(own.Sql);
        await kept.RecordAsync(new DataRefreshScheduleOccurrence("mornings", due, DataRefreshScheduleOutcome.Started, run, null, due));
        await kept.RecordAsync(new DataRefreshScheduleOccurrence(
            "mornings", due.AddDays(1), DataRefreshScheduleOutcome.NotStarted, null, "Its owner may no longer refresh.", due.AddDays(1)));
        var moments = (await GetAsync(client, $"{Schedules}/mornings"))["moments"]!.AsArray();
        Assert.Equal(
            [("NotStarted", (string?)null, "Its owner may no longer refresh."), ("Started", run.ToString(), null)],
            moments.Select(each => (Text(each!["outcome"]), each["runId"]?.GetValue<string>(), each["note"]?.GetValue<string>())));
        var listed = Assert.Single((await GetAsync(client, Schedules))["schedules"]!.AsArray())!;
        Assert.Equal(("mornings", "NotStarted"), (Text(listed["id"]), Text(listed["latestMoment"]!["outcome"])));

        // A consumer reads the schedules and changes none.
        var consumer = await own.SignedInAsAsync(UserRole.Consumer);
        await GetAsync(consumer, Schedules);
        await GetAsync(consumer, $"{Schedules}/mornings");
        await AssertProblemAsync(await consumer.PutAsJsonAsync($"{Schedules}/mornings", later), HttpStatusCode.Forbidden);
        await AssertProblemAsync(await consumer.DeleteAsync($"{Schedules}/mornings"), HttpStatusCode.Forbidden);

        // Removed, once what that would do was said, it is gone.
        Assert.True(
            (await ReadAsync(await client.DeleteAsync($"{Schedules}/mornings?preview=true"), HttpStatusCode.OK))["wouldSucceed"]!.GetValue<bool>());
        Assert.Single((await GetAsync(client, Schedules))["schedules"]!.AsArray());
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Schedules}/mornings")).StatusCode);
        Assert.Empty((await GetAsync(client, Schedules))["schedules"]!.AsArray());
        await AssertProblemAsync(await client.GetAsync($"{Schedules}/mornings"), HttpStatusCode.NotFound, "There is no schedule 'mornings'.");
        await AssertProblemAsync(await client.PutAsJsonAsync($"{Schedules}/mornings", later), HttpStatusCode.NotFound);
        await AssertProblemAsync(await client.DeleteAsync($"{Schedules}/mornings"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task WhatIsNoScheduleIsRefusedInWordsAndAnExpressionIsSaidWithoutKeepingAnything()
    {
        await using var own = await Api.StartApiAsync(await Api.CreateSetUpDatabaseAsync());
        var client = own.Client;
        object Schedule(string id = "nightly", string cron = "0 2 * * *", string? timeZone = null, bool all = true, string[]? names = null) =>
            new { id, cron, timeZone, all, transformationIds = names };

        await AssertProblemAsync(
            await client.PostAsJsonAsync(Schedules, Schedule(cron: "0 2 * *")), HttpStatusCode.BadRequest, "A cron expression has five fields");
        await AssertProblemAsync(
            await client.PostAsJsonAsync(Schedules, Schedule(cron: "0 25 * * *")), HttpStatusCode.BadRequest, "'25' is not what the hour");
        await AssertProblemAsync(
            await client.PostAsJsonAsync(Schedules, Schedule(timeZone: "Nowhere/Land")),
            HttpStatusCode.BadRequest,
            "'Nowhere/Land' is not a time zone");
        await AssertProblemAsync(
            await client.PostAsJsonAsync(Schedules, Schedule(id: "Nightly Run")), HttpStatusCode.BadRequest, "The schedule ID 'Nightly Run'");
        await AssertProblemAsync(
            await client.PostAsJsonAsync(Schedules, Schedule(all: false)), HttpStatusCode.BadRequest, "names no transformation");
        await AssertProblemAsync(
            await client.PostAsJsonAsync(Schedules, Schedule(names: ["one"])), HttpStatusCode.BadRequest, "It has to say one of the two");
        await AssertProblemAsync(
            await client.PostAsJsonAsync(Schedules, Schedule(all: false, names: ["nothing_there"])),
            HttpStatusCode.Conflict,
            "There is no transformation 'nothing_there'.");
        Assert.Empty((await GetAsync(client, Schedules))["schedules"]!.AsArray());

        // Left out, the time zone is UTC. An ID is one schedule's, and a schedule keeps its ID.
        var created = await ReadAsync(await client.PostAsJsonAsync(Schedules, Schedule()), HttpStatusCode.Created);
        Assert.Equal(("UTC", "Every day at 02:00 (UTC)"), (Text(created["timeZone"]), Text(created["says"])));
        await AssertProblemAsync(
            await client.PostAsJsonAsync(Schedules, Schedule()), HttpStatusCode.Conflict, "Schedule 'nightly' already exists.");
        await AssertProblemAsync(
            await client.PutAsJsonAsync($"{Schedules}/nightly", Schedule(id: "weekly")), HttpStatusCode.BadRequest, "A schedule keeps its ID.");
        await AssertProblemAsync(
            await client.PutAsJsonAsync($"{Schedules}/nightly", Schedule(cron: "every night")), HttpStatusCode.BadRequest);
        Assert.Equal("0 2 * * *", Text((await GetAsync(client, $"{Schedules}/nightly"))["schedule"]!["cron"]));

        // An expression is said in words, and as the next moments it is due at, for whoever is writing one.
        var times = await GetAsync(client, "/api/refresh-schedule-times?cron=*/30%208-17%20*%20*%20*&timeZone=Europe/Oslo");
        Assert.Equal(
            ("*/30 8-17 * * *", "Europe/Oslo", "Every 30 minutes from 08:00 to 17:59 (Europe/Oslo)", 5),
            (Text(times["cron"]), Text(times["timeZone"]), Text(times["says"]), times["nextDueAt"]!.AsArray().Count));
        Assert.Equal("Every day at 06:00 (UTC)", Text((await GetAsync(client, "/api/refresh-schedule-times?cron=0%206%20*%20*%20*"))["says"]));
        await AssertProblemAsync(
            await client.GetAsync("/api/refresh-schedule-times?cron=0%206%20*%20*"), HttpStatusCode.BadRequest, "A cron expression has five fields");
        await AssertProblemAsync(await client.GetAsync("/api/refresh-schedule-times"), HttpStatusCode.BadRequest, "A cron expression has five fields");
        await AssertProblemAsync(
            await client.GetAsync("/api/refresh-schedule-times?cron=0%206%20*%20*%20*&timeZone=Mars/Olympus"),
            HttpStatusCode.BadRequest,
            "'Mars/Olympus' is not a time zone");
        Assert.Single((await GetAsync(client, Schedules))["schedules"]!.AsArray());
    }
}
