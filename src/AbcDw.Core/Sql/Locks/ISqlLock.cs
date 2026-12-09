namespace AbcDw;

/// <summary>
/// A lock on a name that the database holds for one holder alone, from when
/// <see cref="ISqlDbController.TryLockAsync"/> returned it until it is disposed.
/// </summary>
/// <remarks>
/// The lock is held on a connection of its own. When that connection is lost, as when the
/// host stops, the database lets the lock go, so it never outlives the one who took it.
/// </remarks>
public interface ISqlLock : IAsyncDisposable
{
    /// <summary>The name the lock is on.</summary>
    string Name { get; }
}
