using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AbcDw.Server;

/// <summary>
/// Whether a host starts the refreshes that schedules say are due, and how often it looks
/// whether one is.
/// </summary>
/// <param name="IsEnabled">
/// False for a host that starts none, such as one that is pointed at a copy of another
/// deployment's database, whose schedules are not its to run.
/// </param>
/// <param name="LookEvery">How long the host lets go by between one look and the next.</param>
public sealed record RefreshScheduleSettings(bool IsEnabled, TimeSpan LookEvery)
{
    /// <summary>The setting that says whether the host starts the refreshes that schedules say are due: true or false.</summary>
    public const string EnabledSetting = "AbcDw:Schedules:Enabled";

    /// <summary>What a host that is told nothing does: it looks every half minute.</summary>
    public static RefreshScheduleSettings Default { get; } = new(true, TimeSpan.FromSeconds(30));

    /// <summary>A host that starts no refresh for a schedule.</summary>
    public static RefreshScheduleSettings Off { get; } = Default with { IsEnabled = false };

    /// <summary>Reads what the configuration says, which is nothing, true, or false.</summary>
    /// <exception cref="InvalidOperationException">The setting is neither true nor false.</exception>
    public static RefreshScheduleSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration[EnabledSetting] switch
        {
            null or "" => Default,
            var said when bool.TryParse(said, out var isEnabled) => Default with { IsEnabled = isEnabled },
            var said => throw new InvalidOperationException(
                $"The setting '{EnabledSetting}' is '{said}'. It says whether this host starts the refreshes that schedules " +
                "say are due, and is true or false."),
        };
    }
}

/// <summary>
/// Has the host start the refreshes that schedules say are due: it looks through the schedules
/// as it starts and every <see cref="RefreshScheduleSettings.LookEvery"/> from then on, and
/// hands a run that was started to <see cref="HostedRefreshRuns"/>, which brings it to its end
/// like one that a request asked for.
/// </summary>
/// <remarks>
/// What is due, and what comes of it, is <see cref="DataRefreshScheduler"/>'s to say. A look
/// that fails, as when the database cannot be reached or is not set up, is one look missed:
/// the next is as good, and what was due meanwhile is found then.
/// </remarks>
internal sealed class HostedRefreshSchedules(
    ISqlDbController sql,
    TimeProvider clock,
    HostedRefreshRuns runs,
    RefreshScheduleSettings settings,
    ILogger<HostedRefreshSchedules> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.IsEnabled)
        {
            logger.LogInformation(
                "This host starts no refresh for a schedule: the setting '{Setting}' is false.",
                RefreshScheduleSettings.EnabledSetting);
            return;
        }

        // The host has started before the first look, whatever the look finds.
        await Task.Yield();
        var scheduler = new DataRefreshScheduler(sql, clock);
        string? lastFailure = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await scheduler.LookAsync(stoppingToken) is { } started)
                {
                    var run = runs.Complete(started);
                    logger.LogInformation("Refresh run {Run} was started for a schedule. {Comment}", run.Id, run.Comment);
                }

                lastFailure = null;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception failure)
            {
                // Said once for as long as it stays the same, so that a database that is not set up does not fill the log.
                if (failure.Message != lastFailure)
                {
                    logger.LogInformation(
                        "The schedules of refreshes could not be looked through, and are looked through again in {Seconds} seconds: {Reason}",
                        (int)settings.LookEvery.TotalSeconds,
                        failure.Message);
                    lastFailure = failure.Message;
                }
            }

            try
            {
                await Task.Delay(settings.LookEvery, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
