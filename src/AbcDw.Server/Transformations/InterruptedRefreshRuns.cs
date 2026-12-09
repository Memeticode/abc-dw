using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AbcDw.Server;

/// <summary>
/// As the host starts, records as interrupted the refresh runs that a host left unfinished
/// when it stopped, so that they are not shown as running until the next run starts.
/// </summary>
/// <remarks>
/// The host does not wait for this, and starts whatever comes of it. A database that cannot
/// be reached, or is not set up, says so where it is asked, and has no runs to look for.
/// </remarks>
internal sealed class InterruptedRefreshRuns(ISqlDbController sql, ILogger<InterruptedRefreshRuns> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var ended = await new DataRefreshController(sql).EndInterruptedRunsAsync(cancellationToken: stoppingToken);
            if (ended > 0)
            {
                logger.LogWarning(
                    "Recorded {Count} refresh run(s) as interrupted: a host stopped before they ended.", ended);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogInformation(
                "Refresh runs that were left unfinished were not looked for as the host started: {Reason}", error.Message);
        }
    }
}
