using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints for the schedules of refreshes: what is refreshed by itself, and when.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /refresh-schedules</term><description>Lists the schedules, each with when it is due in words, when it is next due, who owns it, and what came of the latest moment it was due, and says whether this host starts the runs that are due.</description></item>
/// <item><term>POST /refresh-schedules</term><description>Creates a schedule, which whoever creates it owns. With <c>?preview=true</c>, says what that would do.</description></item>
/// <item><term>GET /refresh-schedules/{id}</term><description>Reads a schedule with the next moments it is due at, what came of the latest ones, and what was done to it.</description></item>
/// <item><term>PUT /refresh-schedules/{id}</term><description>Changes a schedule: it becomes what is given, whole, and whoever changes it owns it from then on. With <c>?preview=true</c>, says what that would do.</description></item>
/// <item><term>DELETE /refresh-schedules/{id}</term><description>Removes a schedule, with what was done to it and what came of its moments. The runs it started stay. With <c>?preview=true</c>, says what that would do.</description></item>
/// <item><term>GET /refresh-schedule-times</term><description>Says a cron expression (<c>cron</c>) in the time of a time zone (<c>timeZone</c>) in words, and as the next moments it is due at. What is no expression, or no time zone, is answered 400 with what is wrong, in words.</description></item>
/// </list>
/// <para>
/// A schedule is read by everyone who is signed in and changed by an engineer, as a refresh
/// is started by one. Whoever saves a schedule becomes its owner, as whom the runs it starts
/// are started: <see cref="DataRefreshScheduler"/> describes when a run is started, and for whom not.
/// </para>
/// <para>
/// The words and the moments come from the one place that reads a cron expression,
/// <see cref="CronExpression"/>, so that the form, the agent, and what starts the runs never
/// read one differently.
/// </para>
/// </remarks>
internal static class RefreshScheduleEndpoints
{
    /// <summary>How many of the next moments a schedule is due at are said.</summary>
    private const int NextTimes = 5;

    /// <summary>How many of the latest moments a schedule was due at are said with it.</summary>
    private const int Moments = 20;

    public static void MapRefreshScheduleEndpoints(this IEndpointRouteBuilder api)
    {
        var schedules = api.MapGroup("/refresh-schedules");
        schedules.MapGet("/", ListAsync);
        schedules.MapPost("/", CreateAsync);
        schedules.MapGet("/{id}", GetAsync);
        schedules.MapPut("/{id}", ChangeAsync);
        schedules.MapDelete("/{id}", RemoveAsync);

        // Not under /refresh-schedules, where the word after it is the ID of one.
        api.MapGet("/refresh-schedule-times", SayTimes);
    }

    private static async Task<IResult> ListAsync(
        HttpContext http, ISqlDbController sql, TimeProvider clock, RefreshScheduleSettings settings, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var controller = new DataRefreshScheduleController(sql, clock);
        var now = clock.GetUtcNow();
        var schedules = new List<RefreshScheduleDto>();
        foreach (var schedule in await controller.ListAsync(context, cancellationToken))
        {
            var latest = await controller.ListOccurrencesAsync(schedule.Id, 1, context, cancellationToken);
            schedules.Add(RefreshScheduleDto.From(schedule, now, latest.FirstOrDefault()));
        }

        return Results.Ok(new RefreshScheduleListDto(settings.IsEnabled, schedules));
    }

    private static async Task<IResult> GetAsync(
        string id, HttpContext http, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var controller = new DataRefreshScheduleController(sql, clock);
        if (await controller.FindAsync(id, context, cancellationToken) is not { } schedule)
        {
            return NoSuchSchedule(id);
        }

        var now = clock.GetUtcNow();
        var moments = await controller.ListOccurrencesAsync(id, Moments, context, cancellationToken);
        var described = RefreshScheduleDto.From(schedule, now, moments.FirstOrDefault());
        return Results.Ok(new RefreshScheduleDetailDto(
            described,
            described.NextDueAt is null ? [] : NextOf(schedule, now),
            moments.Select(moment => RefreshScheduleMomentDto.From(moment)!).ToArray(),
            (await controller.GetChangesAsync(id, context, cancellationToken)).Select(RefreshScheduleChangeDto.From).ToArray()));
    }

    private static async Task<IResult> CreateAsync(
        RefreshScheduleRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http, request.Comment);
        var controller = new DataRefreshScheduleController(sql, clock);
        var schedule = request.ToSchedule();
        if (preview == true)
        {
            var plan = await controller.PlanCreateAsync(schedule, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await controller.CreateAsync(schedule, context, cancellationToken);
        return Results.Created(
            $"{AbcDwApi.BasePath}/refresh-schedules/{schedule.Id}",
            await DescribeAsync(controller, schedule.Id, clock, context, cancellationToken));
    }

    private static async Task<IResult> ChangeAsync(
        string id,
        RefreshScheduleRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http, request.Comment);
        var controller = new DataRefreshScheduleController(sql, clock);
        if (await controller.FindAsync(id, context, cancellationToken) is null)
        {
            return NoSuchSchedule(id);
        }

        if (request.Id is { Length: > 0 } other && other != id)
        {
            return ApiErrors.BadRequest($"The request is sent to schedule '{id}' and says it is '{other}'. A schedule keeps its ID.");
        }

        var schedule = request.ToSchedule(id);
        if (preview == true)
        {
            var plan = await controller.PlanChangeAsync(schedule, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await controller.ChangeAsync(schedule, context, cancellationToken);
        return Results.Ok(await DescribeAsync(controller, id, clock, context, cancellationToken));
    }

    private static async Task<IResult> RemoveAsync(
        string id, bool? preview, HttpContext http, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var controller = new DataRefreshScheduleController(sql, clock);
        if (await controller.FindAsync(id, context, cancellationToken) is null)
        {
            return NoSuchSchedule(id);
        }

        if (preview == true)
        {
            var plan = await controller.PlanRemoveAsync(id, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await controller.RemoveAsync(id, context, cancellationToken);
        return Results.NoContent();
    }

    private static IResult SayTimes(string? cron, string? timeZone, TimeProvider clock)
    {
        var zone = string.IsNullOrWhiteSpace(timeZone) ? "UTC" : timeZone.Trim();
        var schedule = new DataRefreshSchedule { Id = "any", Cron = CronExpression.Parse(cron).Text, TimeZone = zone, All = true };
        DataRefreshSchedule.ZoneOf(zone);
        return Results.Ok(new RefreshScheduleTimesDto(schedule.Cron, zone, schedule.Describe(), NextOf(schedule, clock.GetUtcNow())));
    }

    /// <summary>The next moments a schedule is due at after one, the soonest first.</summary>
    private static List<DateTimeOffset> NextOf(DataRefreshSchedule schedule, DateTimeOffset after)
    {
        var moments = new List<DateTimeOffset>();
        for (var next = schedule.NextAfter(after); next is not null && moments.Count < NextTimes; next = schedule.NextAfter(next.Value))
        {
            moments.Add(next.Value);
        }

        return moments;
    }

    private static async Task<RefreshScheduleDto> DescribeAsync(
        DataRefreshScheduleController controller, string id, TimeProvider clock, SqlContext context, CancellationToken cancellationToken)
    {
        var schedule = await controller.FindAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"There is no schedule '{id}'.");
        var latest = await controller.ListOccurrencesAsync(id, 1, context, cancellationToken);
        return RefreshScheduleDto.From(schedule, clock.GetUtcNow(), latest.FirstOrDefault());
    }

    private static IResult NoSuchSchedule(string id) => ApiErrors.NotFound($"There is no schedule '{id}'.");
}
