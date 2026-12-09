namespace AbcDw;

/// <summary>
/// A refresh run that has been recorded as started and has yet to be brought to its end. It
/// holds the lock that keeps other runs from starting.
/// </summary>
/// <remarks>
/// Disposing it lets the lock go. A run that is disposed without having been completed stays
/// recorded as running, and is recorded as interrupted when the next run or host starts.
/// </remarks>
public sealed class StartedDataRefresh : IAsyncDisposable
{
    private readonly ISqlLock _held;
    private Func<CancellationToken, Task<DataRefreshRun>>? _complete;

    internal StartedDataRefresh(DataRefreshRun run, ISqlLock held, Func<CancellationToken, Task<DataRefreshRun>> complete)
    {
        Run = run;
        _held = held;
        _complete = complete;
    }

    /// <summary>The run as it was recorded when it started: running, with every execution waiting.</summary>
    public DataRefreshRun Run { get; }

    /// <summary>
    /// Refreshes the transformations of the run one after another, records how the run
    /// ended, lets the lock go, and returns the run as it is recorded then.
    /// </summary>
    /// <param name="cancellationToken">
    /// Stops the run: the load it is at is undone, and it and the executions whose turn had
    /// not come are recorded as cancelled. A request recorded with
    /// <see cref="DataRefreshController.RequestCancelAsync"/> does the same from any process.
    /// </param>
    /// <exception cref="InvalidOperationException">The run has been completed already.</exception>
    public async Task<DataRefreshRun> CompleteAsync(CancellationToken cancellationToken = default)
    {
        var complete = Interlocked.Exchange(ref _complete, null)
            ?? throw new InvalidOperationException($"Run {Run.Id} has been completed already.");
        try
        {
            return await complete(cancellationToken);
        }
        finally
        {
            await _held.DisposeAsync();
        }
    }

    public ValueTask DisposeAsync() => _held.DisposeAsync();
}
