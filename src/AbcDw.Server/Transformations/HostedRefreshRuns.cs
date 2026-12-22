using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AbcDw.Server;

/// <summary>
/// What the host does with refresh runs beside answering requests: it brings the runs it
/// started to their end after the request that asked for them has been answered, and as it
/// starts it records as interrupted the runs that a host left unfinished when it stopped.
/// </summary>
/// <remarks>
/// <para>
/// A run that the host is at when it is told to stop is cancelled, and recorded as cancelled
/// before the host is gone. A host that is ended without being told leaves its run to be
/// recorded as interrupted.
/// </para>
/// <para>
/// Which run is going on, and whether one may start, is the database's to say, not this
/// class's: another host, or any other process that refreshes, is held to the same lock.
/// </para>
/// </remarks>
internal sealed class HostedRefreshRuns(ISqlDbController sql, ILogger<HostedRefreshRuns> logger) : IHostedService
{
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentDictionary<Guid, Task> _running = new();

    /// <summary>
    /// Starts a run and returns it as it was recorded, with every execution waiting. The
    /// run goes on after this has returned.
    /// </summary>
    /// <param name="start">Starts the run, and throws when it cannot start.</param>
    public async Task<DataRefreshRun> StartAsync(Func<DataRefreshController, Task<StartedDataRefresh>> start) =>
        Complete(await start(new DataRefreshController(sql)));

    /// <summary>
    /// Brings a run that was started to its end, in its own time, and returns it as it was
    /// recorded when it started. It is how a run that a schedule started is the host's like
    /// one that a request asked for.
    /// </summary>
    public DataRefreshRun Complete(StartedDataRefresh started)
    {
        var id = started.Run.Id;
        _running[id] = Task.Run(async () =>
        {
            try
            {
                await started.CompleteAsync(_stopping.Token);
            }
            catch (Exception error)
            {
                // It stays recorded as running, and is recorded as interrupted when the next run or host starts.
                logger.LogError(error, "Refresh run {Run} could not be brought to its end.", id);
            }
            finally
            {
                await started.DisposeAsync();
                _running.TryRemove(id, out _);
            }
        });
        return started.Run;
    }

    // The host does not wait for this, and starts whatever comes of it. A database that
    // cannot be reached, or is not set up, says so where it is asked, and has no runs to look for.
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var ended = await new DataRefreshController(sql).EndInterruptedRunsAsync(cancellationToken: _stopping.Token);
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
        });
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping.Cancel();
        await Task.WhenAll(_running.Values).WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
