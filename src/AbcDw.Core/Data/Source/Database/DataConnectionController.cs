namespace AbcDw;

/// <summary>
/// Creates, changes, drops, reads, and tries connections. A connection is a record in the
/// registry and a link in the database, managed as one.
/// </summary>
/// <remarks>
/// <para>
/// Every change is one <see cref="BatchCommand"/>: the record and the link are made, changed,
/// or removed together, or not at all. The <c>Plan</c> methods return that batch without
/// running it, for use with <see cref="PreviewBatchQuery"/>.
/// </para>
/// <para>
/// A password is handed to the database with the link and kept there. It is never recorded,
/// never read back, and in no statement, description, or message, as <see cref="SqlSecret"/>
/// and <see cref="CreateLinkCommand"/> describe.
/// </para>
/// <para>
/// Which kinds of connection can be made is for the database to say: ask it with
/// <see cref="GetLinkKindsQuery"/>. The registry's own tables are not created here. They are
/// created when the database is set up, and every method fails with
/// <see cref="DatabaseNotSetUpException"/> until then.
/// </para>
/// </remarks>
public sealed class DataConnectionController(ISqlDbController sql)
{
    /// <summary>The connections, in order of their IDs.</summary>
    public async Task<IReadOnlyList<DataConnection>> ListAsync(
        SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await DataSourceRegistry.RequireAsync(sql, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql, DataSourceRegistry.Connections, [], [], context, cancellationToken);

        // The order is worked out here, because the engines do not agree on where an
        // underscore or a digit comes among letters.
        return rows
            .Select(DataSourceRegistry.ToConnection)
            .OrderBy(connection => connection.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Reads a connection as it was recorded, or null when there is none of that ID.</summary>
    public async Task<DataConnection?> GetAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        DataConnection.CheckId(id);
        await DataSourceRegistry.RequireAsync(sql, context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql, DataSourceRegistry.Connections, DataSourceRegistry.ConnectionIs(id), [], context, cancellationToken);
        return rows.Count == 0 ? null : DataSourceRegistry.ToConnection(rows[0]);
    }

    /// <summary>
    /// Makes a connection: records it, and makes its link with the password. The server is
    /// not asked anything, so a connection that does not reach is made all the same.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The ID is not valid, or where the connection goes or the password breaks a rule of
    /// <see cref="SqlLinkRules"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// There is a connection of that ID already, or a link of the name its link would have.
    /// </exception>
    /// <exception cref="SqlBatchException">
    /// The database cannot make a link of the kind, or cannot keep the password out of its log.
    /// </exception>
    public async Task CreateAsync(
        DataConnection connection,
        SqlSecret password,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanCreateAsync(connection, password, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that make the connection.</summary>
    public async Task<BatchCommand> PlanCreateAsync(
        DataConnection connection,
        SqlSecret password,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        connection.Check();
        SqlLinkRules.CheckPassword(password);
        if (await GetAsync(connection.Id, context, cancellationToken) is not null)
        {
            throw new InvalidOperationException($"Connection '{connection.Id}' already exists.");
        }

        // A connection to a server and one to a directory never share an ID.
        if (await FileSourceRegistry.FindConnectionAsync(sql, connection.Id, context, cancellationToken) is not null)
        {
            throw new InvalidOperationException(
                $"Connection '{connection.Id}' already exists, as a connection to a directory.");
        }

        // A link that is there already is someone else's, and is not taken over.
        if (await sql.QueryAsync(new GetLinkQuery(connection.Link), context, cancellationToken) is not null)
        {
            throw new InvalidOperationException(
                $"Connection '{connection.Id}' cannot be created because the database already has a link " +
                $"named {connection.Link}.");
        }

        return new BatchCommand(
        [
            DataSourceRegistry.Insert(connection, context),
            new CreateLinkCommand(connection.ToLink(), password),
        ]);
    }

    /// <summary>
    /// Changes where a connection goes and the login it signs in with, and its password when
    /// one is given. Everything that reads through the connection follows.
    /// </summary>
    /// <param name="connection">The connection as it is to be. It is found by its ID.</param>
    /// <param name="password">The new password, or null to keep the one the database has.</param>
    /// <param name="context">Who is changing the connection and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <exception cref="ArgumentException">Where the connection is to go, or the password, breaks a rule.</exception>
    /// <exception cref="InvalidOperationException">
    /// The connection does not exist, or it is to go to a server where a database that one of
    /// its sources would read is a data source already, through another connection.
    /// </exception>
    public async Task ChangeAsync(
        DataConnection connection,
        SqlSecret? password = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanChangeAsync(connection, password, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that change the connection.</summary>
    public async Task<BatchCommand> PlanChangeAsync(
        DataConnection connection,
        SqlSecret? password = null,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        connection.Check();
        if (password is not null)
        {
            SqlLinkRules.CheckPassword(password);
        }

        var current = await GetAsync(connection.Id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Connection '{connection.Id}' does not exist.");

        // Each source on the connection has a link of its own, to its own database. It
        // follows the connection's link, and takes the password from it inside the database.
        var sources = await GetSourceDatabasesAsync(connection.Id, context, cancellationToken);

        // The sources go along to the other server, where each database can be a source once.
        if (!connection.IsToSameServerAs(current))
        {
            var there = await new DatabaseSourceController(sql).ListOnServerAsync(connection, context, cancellationToken);
            foreach (var source in sources)
            {
                if (there.FirstOrDefault(other => other.Database == source.Database) is { } other)
                {
                    var ids = new[] { source.SourceId, other.Id }.Order(StringComparer.Ordinal).ToArray();
                    throw new InvalidOperationException(
                        $"Connection '{connection.Id}' cannot go to {connection.Server}:{connection.Port}, because data " +
                        $"sources '{ids[0]}' and '{ids[1]}' would then both read database {source.Database} there.");
                }
            }
        }

        return new BatchCommand(
        [
            DataSourceRegistry.Update(connection),
            new AlterLinkCommand(connection.ToLink(), password),
            .. sources.Select(source =>
                new CopyLinkCommand(connection.Link, DataSource.LinkOf(source.SourceId), source.Database)),
        ]);
    }

    /// <summary>
    /// Hands the value of a secret to the database for every connection that names the
    /// secret, as the password each signs in with from now on, and to the links of the
    /// sources on those connections. Where a connection goes and the rest of what was
    /// recorded of it stay as they are.
    /// </summary>
    /// <param name="secret">The name of the secret.</param>
    /// <param name="value">The value the secret has now.</param>
    /// <param name="context">Who is making the change and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <remarks>
    /// It is how a secret that was given another value reaches the connections that sign in
    /// with it: in one batch with the secret itself when it is kept by AbcDw, so that the two
    /// never differ, and when asked for one that the deployment is given from outside, which
    /// AbcDw does not see change.
    /// </remarks>
    /// <exception cref="ArgumentException">The name could not be the name of a secret, or the value could not be a password.</exception>
    public async Task ApplySecretAsync(
        string secret, SqlSecret value, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(
            await PlanApplySecretAsync(secret, value, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that hand the value to every connection that names the secret. None when no connection does.</summary>
    public async Task<BatchCommand> PlanApplySecretAsync(
        string secret, SqlSecret value, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        SecretRules.CheckName(secret);
        var connections = (await ListAsync(context, cancellationToken))
            .Where(connection => connection.PasswordSecret == secret)
            .ToArray();
        if (connections.Length == 0)
        {
            return new BatchCommand([]);
        }

        SqlLinkRules.CheckPassword(value);
        var commands = new List<ISqlCommand>();
        foreach (var connection in connections)
        {
            var sources = await GetSourceDatabasesAsync(connection.Id, context, cancellationToken);
            commands.Add(new AlterLinkCommand(connection.ToLink(), value));
            commands.AddRange(sources.Select(source =>
                new CopyLinkCommand(connection.Link, DataSource.LinkOf(source.SourceId), source.Database)));
        }

        return new BatchCommand(commands);
    }

    /// <summary>Drops a connection: its link, with the password the database kept, and its record.</summary>
    /// <exception cref="InvalidOperationException">
    /// The connection does not exist, a data source is still read through it, or something
    /// else in the database still reads through its link.
    /// </exception>
    public async Task DropAsync(string id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        await sql.ExecuteAsync(await PlanDropAsync(id, context, cancellationToken), context, cancellationToken);

    /// <summary>The commands that drop the connection.</summary>
    public async Task<BatchCommand> PlanDropAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var connection = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Connection '{id}' does not exist.");
        var sources = await GetSourceDatabasesAsync(id, context, cancellationToken);
        if (sources.Count > 0)
        {
            var names = string.Join(", ", sources.Select(source => $"'{source.SourceId}'"));
            throw new InvalidOperationException(
                $"Connection '{id}' is still used by data {(sources.Count == 1 ? "source" : "sources")} {names}. " +
                $"Drop {(sources.Count == 1 ? "it" : "them")} first.");
        }

        return new BatchCommand(
        [
            new DropLinkCommand(connection.Link),
            DataSourceRegistry.DeleteConnection(id),
        ]);
    }

    /// <summary>
    /// Reaches through a connection and reports what it found, and compares the connection
    /// as it was recorded with its link as the database has it. Nothing is changed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The connection does not exist.</exception>
    public async Task<DataConnectionState> GetStateAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var connection = await GetAsync(id, context, cancellationToken)
            ?? throw new InvalidOperationException($"Connection '{id}' does not exist.");
        var link = await sql.QueryAsync(new GetLinkQuery(connection.Link), context, cancellationToken);
        if (link is null)
        {
            return new DataConnectionState(
                null,
                [],
                "The connection could not be tried, because its link is missing.",
                [$"Its link, {connection.Link}, is missing from the database."]);
        }

        var recorded = connection.ToLink();
        string[] problems = link == recorded
            ? []
            : [$"Its link goes to {DataConnection.Describe(link)}. The connection was recorded as going to " +
               $"{DataConnection.Describe(recorded)}."];
        var test = await sql.QueryAsync(new TestLinkQuery(connection.Link), context, cancellationToken);
        return new DataConnectionState(test.Version, test.Databases, test.Error, problems);
    }

    /// <summary>
    /// Tries where a connection would go and the password it would use, without making the
    /// connection. Nothing is kept: the link it is tried with is undone. The connection's ID
    /// plays no part, so it can be tried before it has one.
    /// </summary>
    /// <exception cref="ArgumentException">Where the connection goes, or the password, breaks a rule.</exception>
    /// <exception cref="InvalidOperationException">
    /// The database cannot make a link of the kind, or cannot keep the password out of its log.
    /// </exception>
    public async Task<SqlLinkTest> TestAsync(
        DataConnection connection,
        SqlSecret password,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        // A name no connection's link can have, so that trying never meets one that exists.
        // Making the link checks where it goes and the password.
        var link = connection.ToLink() with { Name = $"abcdw_trial_{Guid.NewGuid():N}" };
        await using var batch = await sql.BeginBatchAsync(context, cancellationToken: cancellationToken);
        await batch.ExecuteAsync(new CreateLinkCommand(link, password), cancellationToken);
        return await batch.QueryAsync(new TestLinkQuery(link.Name), cancellationToken);
    }

    /// <summary>The sources that are read through a connection, with the database each reads, in order of their IDs.</summary>
    private async Task<IReadOnlyList<(string SourceId, string Database)>> GetSourceDatabasesAsync(
        string connectionId, SqlContext? context, CancellationToken cancellationToken)
    {
        var rows = await RegistryRow.ReadAllAsync(
            sql,
            DataSourceRegistry.SourceDatabases,
            DataSourceRegistry.OnConnection(connectionId),
            [],
            context,
            cancellationToken);
        return rows
            .Select(DataSourceRegistry.ToSourceDatabase)
            .OrderBy(source => source.SourceId, StringComparer.Ordinal)
            .ToArray();
    }
}
