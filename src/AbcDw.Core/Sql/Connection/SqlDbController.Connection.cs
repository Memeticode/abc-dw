namespace AbcDw;

// What the controller connects to, and what the server says about itself.
public abstract partial class SqlDbController
{
    public abstract SqlConnectionInfo Connection { get; }

    /// <summary>The server's version in its own words, without the engine's name.</summary>
    protected abstract Task<string> GetServerVersionAsync(CancellationToken cancellationToken);
}
