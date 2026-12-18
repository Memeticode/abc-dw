namespace AbcDw.Server;

/// <summary>
/// Holds back whoever keeps typing a wrong password for a name at a directory, so that the
/// page that signs in is no way of finding a password of the directory's by trying, and no
/// easy way of having the directory hold an account back, which it does of its own accord
/// after its own number of wrong passwords.
/// </summary>
/// <remarks>
/// <para>
/// After <see cref="MaxFailedAttempts"/> wrong passwords in a row for a name at a method, the
/// directory is not asked about that name for <see cref="Duration"/>: as with a password
/// AbcDw keeps, not even the right one is taken then. A name is one name however it is
/// written: <c>ana</c>, <c>CONTOSO\ana</c>, and <c>ana@contoso.local</c> are counted
/// together, and so is every way of writing the account that a domain controller takes for
/// the same, in capitals or with accents, which <see cref="DirectoryName.CountedAs"/> knows.
/// One question at a time is asked about a name, so that the count cannot be outrun by
/// asking many at once.
/// </para>
/// <para>
/// One account can still be counted under two names, where its account name and the name
/// before the <c>@</c> of its other name are not the same. Which names an account has is
/// the directory's to know, and it is not asked before a password is right.
/// </para>
/// <para>
/// What is counted is kept in the memory of the host and nowhere else: nothing is written to
/// the database for someone who is not signed in, and a host that starts again starts
/// counting again. With several hosts each counts for itself. The directory's own count is
/// what holds in the end.
/// </para>
/// </remarks>
/// <param name="clock">What tells the time.</param>
internal sealed class DirectoryHoldBack(TimeProvider clock)
{
    /// <summary>How many wrong passwords in a row hold a name back.</summary>
    public const int MaxFailedAttempts = PasswordSignIn.MaxFailedAttempts;

    /// <summary>How long a name is held back for.</summary>
    public static readonly TimeSpan Duration = PasswordSignIn.LockDuration;

    /// <summary>How many names are remembered at most, so that making names up fills no memory.</summary>
    private const int MaxRemembered = 50_000;

    private readonly Dictionary<string, State> _names = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>
    /// Begins asking a directory about a name, when that may be done now. The answer is told
    /// to what is returned, which is let go of once the asking is over.
    /// </summary>
    /// <param name="methodId">The method whose directory is asked.</param>
    /// <param name="typedName">The name as it was typed.</param>
    /// <returns>The attempt, or null when the name is held back or is being asked about already.</returns>
    public Attempt? Begin(string methodId, string? typedName)
    {
        var key = $"{methodId}\n{DirectoryName.CountedAs(typedName)}";
        var now = clock.GetUtcNow();
        lock (_gate)
        {
            if (_names.Count >= MaxRemembered)
            {
                Forget(now);
            }

            if (!_names.TryGetValue(key, out var state))
            {
                _names[key] = state = new State();
            }

            if (state.IsAsked || state.HeldUntil > now)
            {
                return null;
            }

            state.IsAsked = true;
            state.At = now;
            return new Attempt(this, key);
        }
    }

    private void End(string key, bool? wasRight)
    {
        var now = clock.GetUtcNow();
        lock (_gate)
        {
            if (!_names.TryGetValue(key, out var state))
            {
                return;
            }

            state.IsAsked = false;
            if (wasRight == true)
            {
                _names.Remove(key);
                return;
            }

            if (wasRight == false)
            {
                // Wrong passwords from before the name was last held back are not counted again.
                state.Failures = (state.HeldUntil is null ? state.Failures : 0) + 1;
                state.HeldUntil = null;
                if (state.Failures >= MaxFailedAttempts)
                {
                    state.Failures = 0;
                    state.HeldUntil = now + Duration;
                }
            }
            else if (state.Failures == 0 && state.HeldUntil is null)
            {
                // The directory was not asked after all, and nothing is known of the name.
                _names.Remove(key);
            }
        }
    }

    /// <summary>Lets go of what no longer holds anyone back: first what is old, and then, when names are still being made up, every count.</summary>
    private void Forget(DateTimeOffset now)
    {
        foreach (var name in _names.Where(each => !each.Value.IsAsked && !(each.Value.HeldUntil > now) && now - each.Value.At >= Duration).Select(each => each.Key).ToArray())
        {
            _names.Remove(name);
        }

        if (_names.Count >= MaxRemembered)
        {
            foreach (var name in _names.Where(each => !each.Value.IsAsked && !(each.Value.HeldUntil > now)).Select(each => each.Key).ToArray())
            {
                _names.Remove(name);
            }
        }
    }

    private sealed class State
    {
        public int Failures { get; set; }

        public DateTimeOffset? HeldUntil { get; set; }

        public bool IsAsked { get; set; }

        public DateTimeOffset At { get; set; }
    }

    /// <summary>
    /// One asking of a directory about a name. It is told how the asking went, and let go of
    /// when the asking is over: an attempt that was told nothing counts for nothing, as when
    /// the directory did not answer.
    /// </summary>
    public sealed class Attempt : IDisposable
    {
        private readonly DirectoryHoldBack _holdBack;
        private readonly string _key;
        private bool _isOver;

        internal Attempt(DirectoryHoldBack holdBack, string key)
        {
            _holdBack = holdBack;
            _key = key;
        }

        /// <summary>The directory took the password: what was counted against the name is forgotten.</summary>
        public void WasRight() => Over(true);

        /// <summary>The directory did not take the name and the password: it is counted against the name.</summary>
        public void WasWrong() => Over(false);

        public void Dispose() => Over(null);

        private void Over(bool? wasRight)
        {
            if (!_isOver)
            {
                _isOver = true;
                _holdBack.End(_key, wasRight);
            }
        }
    }
}
