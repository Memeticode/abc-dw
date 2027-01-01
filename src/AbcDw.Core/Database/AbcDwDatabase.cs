namespace AbcDw;

/// <summary>
/// The one database of a deployment, as a whole: the schemas and tables AbcDw keeps in it,
/// whether it answers, which of them it lacks, and creating those.
/// </summary>
/// <remarks>
/// <para>
/// A deployment keeps everything in one database. A change that touches both what describes
/// the data and the data itself, such as registering a dataset, which writes a record and
/// creates a view, is then one transaction, and one backup holds the whole in one state. The
/// schemas fall into the groups of <see cref="AbcDwSchemaGroup"/>.
/// </para>
/// <para>
/// Setting up is the one place where AbcDw's own schemas and tables come into being. An
/// operation that needs one of them does not create it on the way: it fails with
/// <see cref="DatabaseNotSetUpException"/> until the database has been set up.
/// </para>
/// <para>
/// Setting up is also where the procedures of the transformations are brought in line with
/// the version of AbcDw that runs: the procedures are generated, and a later version can
/// generate them differently, as it did when a load began to delete the rows its input no
/// longer returns. A table of AbcDw's own that is there is still never changed.
/// </para>
/// </remarks>
public sealed class AbcDwDatabase
{
    /// <summary>The name of the database's connection string in the settings.</summary>
    public const string ConnectionStringName = "AbcDw";

    /// <summary>The schemas AbcDw keeps in its database, those of the warehouse first.</summary>
    public static IReadOnlyList<AbcDwSchema> OwnSchemas { get; } =
    [
        new(DataTransformationInternalDefinition.InputSchema, AbcDwSchemaGroup.Warehouse,
            "Native SQL input views, and the procedures that create, load, and delete their outputs."),
        new(DataTransformationInternalDefinition.OutputSchema, AbcDwSchemaGroup.Warehouse,
            "Persisted transformation outputs."),
        new(ReferenceData.Schema, AbcDwSchemaGroup.Warehouse, "Shared, managed reference tables, such as currencies."),
        new(DataValidationView.Schema, AbcDwSchemaGroup.Warehouse,
            "The views of the validations: each returns what fails one check."),
        new(DataSourceRegistry.Schema, AbcDwSchemaGroup.Catalog,
            "The connections to other servers and to directories, and the data sources with their datasets and " +
            "the columns of each, with every revision of the comments users gave those columns, and for datasets " +
            "of files how the files are read and what each load copied."),
        new(DataTransformationRegistry.Schema, AbcDwSchemaGroup.Catalog,
            "The transformations: the SQL of each revision, the columns of each one's table, what each one reads, " +
            "and what refreshing them did."),
        new(DataValidationRegistry.Schema, AbcDwSchemaGroup.Catalog,
            "The validations: what each one checks, its SQL, and what checking it found."),
        new(ReferenceDataRegistry.Schema, AbcDwSchemaGroup.Catalog,
            "What was done to the definition of each reference, with who did it, when, and why, and the columns " +
            "and the description it had after each change, and the condition of each check it was given."),
        new(Semantic.SemanticRegistry.Schema, AbcDwSchemaGroup.Catalog,
            "The semantic layer: its populations and their mappings to datasets, each with every " +
            "revision of it."),
        new(Reporting.ReportRegistry.Schema, AbcDwSchemaGroup.Catalog,
            "The reports: what each one asks of the semantic layer and how it shows the answers, with every revision of it."),
        new(DeploymentRegistry.Schema, AbcDwSchemaGroup.Deployment,
            "What the deployment calls itself: every revision of its name, its environment tag, and its colour."),
        new(AccessRegistry.Schema, AbcDwSchemaGroup.Deployment,
            "Who may sign in: the users and the role of each, what a user signs in with, kept as a hash that " +
            "cannot be signed in with, the sessions of those who are signed in, the ways of signing in besides " +
            "a password, who a user is to the provider of one, and the rules that hold for signing in as a whole."),
        new(AgentRegistry.Schema, AbcDwSchemaGroup.Deployment,
            "The agent users chat with: every revision of whether it is offered and which provider answers for " +
            "it, and the chats of each user with their messages."),
    ];

    /// <summary>
    /// The tables of AbcDw's own that it keeps in those schemas, each after the ones its
    /// foreign keys refer to. A table that users define, such as a reference, is not one of them.
    /// </summary>
    public static IReadOnlyList<SqlTable> OwnTables { get; } =
    [
        .. DataSourceRegistry.Tables,
        .. FileSourceRegistry.Tables,
        .. FileSourceRegistry.RejectionTables,
        .. FileSourceRegistry.FolderTables,
        .. DataTransformationRegistry.Tables,
        .. DataRefreshRegistry.Tables,
        .. DataRefreshRegistry.VariableTables,
        .. DataRefreshScheduleRegistry.Tables,
        .. DataTransformationTagRegistry.Tables,
        .. DataValidationRegistry.Tables,
        .. ReferenceDataRegistry.Tables,
        .. Semantic.SemanticRegistry.Tables,
        .. Reporting.ReportRegistry.Tables,
        .. DeploymentRegistry.Tables,
        .. AccessRegistry.Tables,
        .. AgentRegistry.Tables,
    ];

    private readonly ISqlDbController _sql;

    /// <param name="sql">The controller that reaches the database.</param>
    public AbcDwDatabase(ISqlDbController sql)
        : this(sql, OwnSchemas, OwnTables)
    {
    }

    /// <param name="sql">The controller that reaches the database.</param>
    /// <param name="schemas">The schemas the database is to hold, in the order they are listed.</param>
    /// <param name="tables">
    /// The tables the database is to hold in those schemas, each after the ones its foreign keys refer to.
    /// </param>
    public AbcDwDatabase(ISqlDbController sql, IReadOnlyList<AbcDwSchema> schemas, IReadOnlyList<SqlTable> tables)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(schemas);
        ArgumentNullException.ThrowIfNull(tables);
        _sql = sql;
        Schemas = schemas;
        Tables = tables;
    }

    /// <summary>The schemas the database is to hold.</summary>
    public IReadOnlyList<AbcDwSchema> Schemas { get; }

    /// <summary>The tables the database is to hold.</summary>
    public IReadOnlyList<SqlTable> Tables { get; }

    /// <summary>
    /// Looks at the database as it is now. A database that does not answer is not an error:
    /// the state says so, with the reason.
    /// </summary>
    public async Task<AbcDwDatabaseState> GetStateAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var version = await _sql.QueryAsync(new GetServerVersionQuery(), cancellationToken: cancellationToken);
            return new AbcDwDatabaseState(
                version,
                null,
                await GetMissingSchemasAsync(cancellationToken),
                await GetMissingTablesAsync(cancellationToken))
            {
                Login = await _sql.QueryAsync(new GetLoginQuery(), cancellationToken: cancellationToken),
                MissingRoles = (await GetRolesStateAsync(cancellationToken)).Missing,
                SnapshotReads = await _sql.QueryAsync(new GetSnapshotReadsQuery(), cancellationToken: cancellationToken),
                OutdatedProcedures = await GetOutdatedProcedureNamesAsync(cancellationToken),
            };
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return new AbcDwDatabaseState(null, error.Message, [], []);
        }
    }

    /// <summary>
    /// Works out the commands that create what the database lacks: the schemas first, then
    /// the tables, then the roles of <see cref="AbcDwRoles"/> with what each is given. Last
    /// come the procedures of the transformations that are not the ones AbcDw generates, each
    /// made again. The batch is empty when the database lacks nothing and every procedure is
    /// the generated one.
    /// </summary>
    /// <remarks>
    /// A procedure is made again whenever it differs from what is generated for what is
    /// registered: because it was made by a version of AbcDw that wrote it differently,
    /// because it was changed by hand, or because it is missing. Nothing is made again while a
    /// refresh runs: running the batch is then refused, and nothing of it is done.
    /// </remarks>
    public async Task<BatchCommand> PlanSetUpAsync(CancellationToken cancellationToken = default)
    {
        var schemas = await GetMissingSchemasAsync(cancellationToken);
        var tables = await GetMissingTablesAsync(cancellationToken);
        var roles = await PlanRolesAsync(tables, cancellationToken);

        // Giving the engineer what it is to have makes the procedures that load a table again already.
        var madeAgain = roles.OfType<CreateOrReplaceProcedureCommand>().Select(command => command.Procedure.Name).ToHashSet();
        var outdated = (await GetOutdatedProceduresAsync(cancellationToken))
            .Where(procedure => !madeAgain.Contains(procedure.Name))
            .ToArray();
        return new BatchCommand(
        [
            .. schemas.Select(schema => new CreateSchemaCommand(schema.Name)),
            .. tables.Select(table => new CreateTableCommand(table)),
            .. roles,
            .. outdated.Length > 0 ? [ProceduresLock] : Array.Empty<ISqlCommand>(),
            .. outdated.Select(procedure => new CreateOrReplaceProcedureCommand(procedure)),
        ]);
    }

    /// <summary>What keeps the procedures from being made again while a refresh runs them.</summary>
    private static readonly ShareLockCommand ProceduresLock = new(
        DataRefreshRegistry.Lock,
        "A refresh is running. The procedures of the transformations cannot be made again until it has ended.");

    /// <summary>
    /// The names of the procedures that are to be made again, for the state of the database.
    /// None when the transformations cannot be read: that is no reason to say the database
    /// does not answer, and what is wrong with them is said where they are shown.
    /// </summary>
    private async Task<IReadOnlyList<SqlObjectName>> GetOutdatedProcedureNamesAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await GetOutdatedProceduresAsync(cancellationToken)).Select(procedure => procedure.Name).ToArray();
        }
        catch (Exception unreadable) when (unreadable is not OperationCanceledException)
        {
            return [];
        }
    }

    /// <summary>
    /// The procedures of the registered transformations that are not the ones AbcDw generates,
    /// each as it is to be. None for a database that is not to hold transformations, and for
    /// one that lacks the tables that record them, which has none.
    /// </summary>
    private async Task<IReadOnlyList<SqlProcedure>> GetOutdatedProceduresAsync(CancellationToken cancellationToken)
    {
        if (Schemas.All(schema => schema.Name != DataTransformationInternalDefinition.InputSchema))
        {
            return [];
        }

        try
        {
            return await new DataTransformationController(_sql).GetOutdatedProceduresAsync(cancellationToken);
        }
        catch (DatabaseNotSetUpException)
        {
            return [];
        }
    }

    /// <summary>
    /// The commands that make the roles the database lacks, and give all three what they are
    /// to have: none when it lacks no role. A database that was set up before there were
    /// roles has sources and transformations already, so what those need of the roles is
    /// part of it.
    /// </summary>
    private async Task<IReadOnlyList<ISqlCommand>> PlanRolesAsync(
        IReadOnlyList<SqlTable> missingTables, CancellationToken cancellationToken)
    {
        var (missing, lacksOnlyConsumerReads) = await GetRolesStateAsync(cancellationToken);
        if (missing.Count == 0)
        {
            return [];
        }

        if (lacksOnlyConsumerReads)
        {
            // A database that was set up before queries were read as the consumer has the
            // roles with all they were given, and lacks the one routine.
            return [new CreateRunAsRoutineCommand(AbcDwRoles.ConsumerReads)];
        }

        var warehouse = Schemas.Where(schema => schema.Group == AbcDwSchemaGroup.Warehouse).Select(schema => schema.Name);

        // What was registered before, in a database that has the tables that say so.
        var wasSetUp = missingTables.Count == 0;
        var sources = new List<string>();
        if (wasSetUp)
        {
            // A source has a schema once it has a dataset.
            foreach (var source in await new DataSourceController(_sql).ListAsync(cancellationToken: cancellationToken))
            {
                if (await _sql.QueryAsync(new SchemaExistsQuery(source.Schema), cancellationToken: cancellationToken))
                {
                    sources.Add(source.Schema);
                }
            }
        }

        return
        [
            .. missing.Select(role => new CreateRoleCommand(role)),
            new GrantRoleCommand(AbcDwRoles.Consumer, AbcDwRoles.Engineer),
            new GrantRoleCommand(AbcDwRoles.Engineer, AbcDwRoles.Administrator),
            new GrantRoleCommand(AbcDwRoles.Administrator, null),

            // A consumer reads the data sources and the warehouse, and an engineer loads the warehouse's tables.
            .. warehouse.Concat(sources).Select(schema => new GrantSchemaCommand(schema, AbcDwRoles.Consumer, SqlSchemaAccess.Read)),
            new GrantSchemaCommand(DataTransformationInternalDefinition.OutputSchema, AbcDwRoles.Engineer, SqlSchemaAccess.Load),

            // The views that hold SQL users wrote, and what loads a table from one, belong to the engineer.
            new GrantSchemaCommand(DataTransformationInternalDefinition.InputSchema, AbcDwRoles.Engineer, SqlSchemaAccess.Own),
            new GrantSchemaCommand(DataValidationView.Schema, AbcDwRoles.Engineer, SqlSchemaAccess.Own),
            new CreateRunAsRoutineCommand(AbcDwRoles.ConsumerReads),
            new CreateRunAsRoutineCommand(AbcDwRoles.UserSql),
            .. wasSetUp ? await new DataTransformationController(_sql).PlanRunAsEngineerAsync(cancellationToken) : [],
        ];
    }

    /// <summary>
    /// Creates the schemas, tables, and roles the database lacks, and makes the procedures of
    /// the transformations that are not the generated ones again, all of it or none. Every
    /// table it already has is left as it is.
    /// </summary>
    /// <remarks>
    /// A database that has none of AbcDw's tables yet is new to AbcDw, and is also made to give
    /// each statement one view of the data, where that is a setting: see
    /// <see cref="GetSnapshotReadsQuery"/>. That is tried and not insisted on, since the
    /// database takes the setting only while nothing else is connected to it:
    /// <see cref="AbcDwDatabaseState.SnapshotReads"/> says how it came out. A database that
    /// had tables of AbcDw's already is left as it is set, and
    /// <see cref="EnableSnapshotReadsAsync"/> changes it when its administrator says so.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A procedure is to be made again and a refresh is running.</exception>
    public async Task SetUpAsync(SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        var isNew = Tables.Count > 0 && (await GetMissingTablesAsync(cancellationToken)).Count == Tables.Count;
        await _sql.ExecuteAsync(await PlanSetUpAsync(cancellationToken), context, cancellationToken);
        if (isNew)
        {
            try
            {
                await _sql.ExecuteAsync(new EnableSnapshotReadsCommand(), context, cancellationToken);
            }
            catch (InvalidOperationException)
            {
                // The database is in use, or the login may not change it. The state says the
                // setting is off, and what needs it says what to do.
            }
        }
    }

    /// <summary>
    /// Makes the database give each statement one view of the data, where that is a setting
    /// and is off. No connection is ended for it.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The database did not take the setting, because something else is connected to it or
    /// because the login may not change it. The message says what can be done.
    /// </exception>
    public Task EnableSnapshotReadsAsync(SqlContext? context = null, CancellationToken cancellationToken = default) =>
        _sql.ExecuteAsync(new EnableSnapshotReadsCommand(), context, cancellationToken);

    /// <summary>Checks that the database has a schema that setting it up creates.</summary>
    /// <exception cref="DatabaseNotSetUpException">The schema is missing.</exception>
    public static async Task RequireSchemaAsync(
        ISqlDbController sql, string schema, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        if (!await sql.QueryAsync(new SchemaExistsQuery(schema), context, cancellationToken))
        {
            throw new DatabaseNotSetUpException($"schema '{schema}'");
        }
    }

    /// <summary>Checks that the database has tables that setting it up creates.</summary>
    /// <remarks>
    /// Each table is asked after by its name, one question for each. Listing the tables of a
    /// schema in one question would be fewer, and was tried: on SQL Server such a list waits
    /// for every table another transaction is in the middle of making or changing, anywhere
    /// in the database, so everything that begins with this check waited for as long as a
    /// change to any table's definition was still open. A question about one table waits for
    /// that table alone.
    /// </remarks>
    /// <exception cref="DatabaseNotSetUpException">One of the tables is missing. The first of them, in the order given, is named.</exception>
    public static async Task RequireTablesAsync(
        ISqlDbController sql,
        IEnumerable<SqlObjectName> tables,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        foreach (var table in tables)
        {
            if (!await sql.QueryAsync(new ObjectExistsQuery(table, SqlObjectKind.Table), context, cancellationToken))
            {
                throw new DatabaseNotSetUpException($"table '{table.Schema}.{table.Name}'");
            }
        }
    }

    /// <summary>
    /// The roles the database is to have and lacks. None on an engine that has no such
    /// roles, and none for a database that is not to hold the schema they work in.
    /// </summary>
    /// <remarks>
    /// A role can belong to the whole server, and be there because another database on the
    /// server made it. What it is given is given in one database. So a role this database
    /// has given nothing counts as one it lacks, which the routine SQL is run through tells:
    /// it is the last thing setting the roles up makes. The consumer's role also counts as
    /// lacking while the routine that queries are read through is not there, which a database
    /// set up by an earlier version of AbcDw does not have: that alone is told apart, since
    /// such a database needs the routine and nothing else made again.
    /// </remarks>
    private async Task<(IReadOnlyList<string> Missing, bool LacksOnlyConsumerReads)> GetRolesStateAsync(
        CancellationToken cancellationToken)
    {
        var missing = new List<string>();
        if (!_sql.Dialect.RunsAsRoles || Schemas.All(schema => schema.Name != AbcDwRoles.UserSql.Routine.Schema))
        {
            return (missing, false);
        }

        var isSetUpHere = await _sql.QueryAsync(
            new RunAsRoutineExistsQuery(AbcDwRoles.UserSql), cancellationToken: cancellationToken);
        foreach (var role in AbcDwRoles.All)
        {
            if (!isSetUpHere || !await _sql.QueryAsync(new RoleExistsQuery(role.Name), cancellationToken: cancellationToken))
            {
                missing.Add(role.Name);
            }
        }

        if (missing.Count == 0
            && !await _sql.QueryAsync(new RunAsRoutineExistsQuery(AbcDwRoles.ConsumerReads), cancellationToken: cancellationToken))
        {
            return ([AbcDwRoles.Consumer], true);
        }

        return (missing, false);
    }

    private async Task<IReadOnlyList<AbcDwSchema>> GetMissingSchemasAsync(CancellationToken cancellationToken)
    {
        var missing = new List<AbcDwSchema>();
        foreach (var schema in Schemas)
        {
            if (!await _sql.QueryAsync(new SchemaExistsQuery(schema.Name), cancellationToken: cancellationToken))
            {
                missing.Add(schema);
            }
        }

        return missing;
    }

    private async Task<IReadOnlyList<SqlTable>> GetMissingTablesAsync(CancellationToken cancellationToken)
    {
        var missing = new List<SqlTable>();
        foreach (var table in Tables)
        {
            var exists = await _sql.QueryAsync(
                new ObjectExistsQuery(table.Name, SqlObjectKind.Table), cancellationToken: cancellationToken);
            if (!exists)
            {
                missing.Add(table);
            }
        }

        return missing;
    }
}

/// <summary>A schema AbcDw keeps in its database.</summary>
/// <param name="Name">The schema's name.</param>
/// <param name="Group">Which of the groups the schema belongs to.</param>
/// <param name="Holds">What the schema holds, in a sentence.</param>
public sealed record AbcDwSchema(string Name, AbcDwSchemaGroup Group, string Holds);

/// <summary>The groups the schemas of the database fall into.</summary>
public enum AbcDwSchemaGroup
{
    /// <summary>The data of the warehouse, and the views that shape it.</summary>
    Warehouse,

    /// <summary>What describes the data: its business meaning, and where it comes from.</summary>
    Catalog,

    /// <summary>What the deployment itself is set to, which is about no data in particular.</summary>
    Deployment,
}

/// <summary>What the database looks like at the moment it was asked.</summary>
/// <param name="Version">The server's version in its own words, or null when the database did not answer.</param>
/// <param name="Error">
/// Why the database could not be read, in the words of the engine or its driver, or null when it answered.
/// </param>
/// <param name="MissingSchemas">The schemas the database is to hold and does not have.</param>
/// <param name="MissingTables">
/// The tables the database is to hold and does not have. A table whose schema is missing is
/// missing too.
/// </param>
/// <remarks>
/// Both lists are empty when the database did not answer, because nothing is known about it then.
/// </remarks>
public sealed record AbcDwDatabaseState(
    string? Version, string? Error, IReadOnlyList<AbcDwSchema> MissingSchemas, IReadOnlyList<SqlTable> MissingTables)
{
    /// <summary>
    /// The login AbcDw is signed in as, and whether the server holds it to no rule, or null
    /// when the database did not answer. What AbcDw does itself it does as this login. SQL
    /// that users write runs as the engineer's role of <see cref="AbcDwRoles"/>, and only on
    /// an engine that has no such roles as this login, where one that is a superuser lets
    /// such SQL read the server's files and every database on the server.
    /// </summary>
    public SqlLogin? Login { get; init; }

    /// <summary>
    /// The roles of <see cref="AbcDwRoles"/> the database is to have and lacks. Empty on an
    /// engine that has no such roles, and when the database did not answer.
    /// </summary>
    public IReadOnlyList<string> MissingRoles { get; init; } = [];

    /// <summary>
    /// The procedures of the registered transformations that are not the ones this version of
    /// AbcDw generates for what is registered: made by a version that wrote them differently,
    /// changed by hand, or missing. Setting the database up makes them again. Empty when the
    /// database did not answer.
    /// </summary>
    public IReadOnlyList<SqlObjectName> OutdatedProcedures { get; init; } = [];

    /// <summary>
    /// Whether each statement sees the data as it was at one moment: see
    /// <see cref="GetSnapshotReadsQuery"/>. A query of the semantic layer is answered only
    /// where it is so. False when the database did not answer.
    /// </summary>
    public bool SnapshotReads { get; init; }

    /// <summary>True when the database answered.</summary>
    public bool Answers => Error is null;

    /// <summary>
    /// True when the database answered and lacks nothing. The procedures that are to be made
    /// again are told apart, by <see cref="OutdatedProcedures"/>: with them the database has
    /// everything, and what a refresh runs is behind the version of AbcDw.
    /// </summary>
    public bool IsSetUp => Answers && MissingSchemas.Count == 0 && MissingTables.Count == 0 && MissingRoles.Count == 0;
}
