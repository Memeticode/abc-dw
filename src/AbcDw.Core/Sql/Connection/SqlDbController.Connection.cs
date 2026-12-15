namespace AbcDw;

// What the controller connects to, and what the server says about itself.
public abstract partial class SqlDbController
{
    public abstract SqlConnectionInfo Connection { get; }

    /// <summary>The server's version in its own words, without the engine's name.</summary>
    protected abstract Task<string> GetServerVersionAsync(CancellationToken cancellationToken);

    /// <summary>The login the controller is signed in as, and whether the server holds it to no rule.</summary>
    protected abstract Task<SqlLogin> GetLoginAsync(CancellationToken cancellationToken);
}
