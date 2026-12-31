namespace AbcDw;

/// <summary>
/// Makes, drops, and reads connections to directories. A connection is a record in the
/// registry and nothing else: the directory is the host's to read, and nothing is made in it
/// or changed.
/// </summary>
/// <remarks>
/// The registry's own tables are not created here. They are created when the database is set
/// up, and every method fails with <see cref="DatabaseNotSetUpException"/> until then.
/// </remarks>
/// <param name="sql">The controller that reaches the database.</param>
/// <param name="directories">Which directories of the host may be read.</param>
public sealed class DirectoryConnectionController(ISqlDbController sql, AllowedDirectories directories)
{
    /// <summary>The connections, in order of their IDs.</summary>
    public async Task<IReadOnlyList<DirectoryConnection>> ListAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await FileSourceRegistry.RequireAsync(sql, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(sql, FileSourceRegistry.Connections, [], [], context, cancellationToken);
        return rows.Select(FileSourceRegistry.ToConnection).OrderBy(connection => connection.Id, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Reads a connection, or null when there is none of that ID.</summary>
    public async Task<DirectoryConnection?> GetAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataConnection.CheckId(id);
        await FileSourceRegistry.RequireAsync(sql, context, cancellationToken);
        return await FileSourceRegistry.FindConnectionAsync(sql, id, context, cancellationToken);
    }

    /// <summary>
    /// Makes a connection to a directory, which is what lets the directory be read. The
    /// directory is not looked into, so a connection to one that is not there yet is made all
    /// the same, and <see cref="GetStateAsync"/> says whether it can be read.
    /// </summary>
    /// <exception cref="ArgumentException">The ID or the path breaks a rule of <see cref="DirectoryConnection"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// There is a connection of that ID already, to a directory or to a server, or the
    /// directory is one <see cref="AllowedDirectories"/> refuses: a folder of the host's own,
    /// one outside the deployment's limit, or a link.
    /// </exception>
    public async Task CreateAsync(
        DirectoryConnection connection, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanCreateAsync(connection, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that make the connection.</summary>
    public async Task<BatchCommand> PlanCreateAsync(
        DirectoryConnection connection, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        connection.Check();
        if (await GetAsync(connection.Id, context, cancellationToken) is not null)
        {
            throw new InvalidOperationException($"Connection '{connection.Id}' already exists.");
        }

        // A connection to a server and one to a directory never share an ID.
        var toServers = await RegistryRow.ReadAllAsync(
            sql, DataSourceRegistry.Connections, DataSourceRegistry.ConnectionIs(connection.Id), [], context, cancellationToken);
        if (toServers.Count > 0)
        {
            throw new InvalidOperationException($"Connection '{connection.Id}' already exists, as a connection to a server.");
        }

        directories.Resolve(connection);
        return new BatchCommand([FileSourceRegistry.Insert(connection, context)]);
    }

    /// <summary>
    /// Changes which directory a connection goes to. Every data source that is a directory of
    /// it is then the directory of the same path under the new one, and what its datasets
    /// hold stays as it is until they are loaded again.
    /// </summary>
    /// <param name="connection">The connection as it is to be. It is found by its ID.</param>
    /// <param name="context">Who is changing the connection and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">The path breaks a rule of <see cref="DirectoryConnection"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The connection does not exist, or the directory is one <see cref="AllowedDirectories"/> refuses.
    /// </exception>
    public async Task ChangeAsync(
        DirectoryConnection connection, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanChangeAsync(connection, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that change the connection.</summary>
    public async Task<BatchCommand> PlanChangeAsync(
        DirectoryConnection connection, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        connection.Check();
        if (await GetAsync(connection.Id, context, cancellationToken) is null)
        {
            throw new InvalidOperationException($"Connection '{connection.Id}' does not exist.");
        }

        directories.Resolve(connection);
        return new BatchCommand([FileSourceRegistry.Update(connection)]);
    }

    /// <summary>
    /// Looks into the directory a connection would go to and reports what it found, without
    /// making the connection. A directory that cannot be read, or that no connection can go
    /// to, is no error: the state says so, with the reason.
    /// </summary>
    /// <exception cref="ArgumentException">The path breaks a rule of <see cref="DirectoryConnection"/>.</exception>
    public DirectoryConnectionState Test(DirectoryConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        // Only the path is held to the rules: a connection that is tried needs no ID yet.
        new DirectoryConnection { Id = "tried", Path = connection.Path }.Check();
        return Look(connection);
    }

    /// <summary>Drops a connection. The directory, and every file in it, is left as it is.</summary>
    /// <exception cref="InvalidOperationException">The connection does not exist, or a data source is still a directory of it.</exception>
    public async Task DropAsync(string id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanDropAsync(id, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that drop the connection.</summary>
    public async Task<BatchCommand> PlanDropAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        if (await GetAsync(id, context, cancellationToken) is null)
        {
            throw new InvalidOperationException($"Connection '{id}' does not exist.");
        }

        var sources = (await RegistryRow.ReadAllAsync(
                sql, FileSourceRegistry.SourceDirectories, FileSourceRegistry.OnConnection(id), [], context, cancellationToken))
            .Select(row => FileSourceRegistry.ToSourceDirectory(row).SourceId)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (sources.Length > 0)
        {
            var names = string.Join(", ", sources.Select(source => $"'{source}'"));
            throw new InvalidOperationException(
                $"Connection '{id}' is still used by data {(sources.Length == 1 ? "source" : "sources")} {names}. " +
                $"Drop {(sources.Length == 1 ? "it" : "them")} first.");
        }

        return new BatchCommand([FileSourceRegistry.DeleteConnection(id)]);
    }

    /// <summary>
    /// Looks into the directory of a connection and reports what it found. Nothing is changed.
    /// A directory that cannot be read is no error: the state says so, with the reason.
    /// </summary>
    /// <exception cref="InvalidOperationException">The connection does not exist.</exception>
    public async Task<DirectoryConnectionState> GetStateAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var connection = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Connection '{id}' does not exist.");
        return Look(connection);
    }

    private DirectoryConnectionState Look(DirectoryConnection connection)
    {
        try
        {
            var directory = directories.Resolve(connection);
            return new DirectoryConnectionState(
                null, AllowedDirectories.DirectoriesIn(directory), AllowedDirectories.FilesIn(directory).Count);
        }
        catch (Exception unread) when (unread is IOException or InvalidOperationException)
        {
            return new DirectoryConnectionState(unread.Message, [], 0);
        }
    }
}
