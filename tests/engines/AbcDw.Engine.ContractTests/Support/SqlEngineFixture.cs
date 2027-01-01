using System.Collections.Concurrent;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// What an engine's test project supplies so the contract tests can run against that engine:
/// a running database that has been set up as <see cref="AbcDwDatabase"/> sets one up, the
/// controller under test, and the few setup steps that cannot be written in engine-neutral
/// SQL. Rows are set up through the controller's own row commands.
/// </summary>
public abstract class SqlEngineFixture : IAsyncLifetime
{
    /// <summary>
    /// How long a connection of the tests waits to be let in, in seconds. A whole run keeps the
    /// machine busy, and on a busy machine a connection is now and then accepted and then not
    /// answered for longer than the fifteen seconds a client waits when nobody says. The test
    /// that asked for it then failed, and where the connection was to make the database of a
    /// class, every test of the class with it. With a minute, such a test waits and goes on.
    /// A minute proved too short where Docker runs in a machine of its own that gives its
    /// memory back every few minutes: for a minute or two after that a new connection is not
    /// answered. Measured on whole runs of the PostgreSQL suite: 73 tests failed that way with
    /// one minute, and 6 and 12 with three, not counting the tests of a class whose database
    /// one of them was to make. Each of those was a connection closed from the other end a
    /// minute and a half after it was asked for, before the server was reached, so waiting
    /// longer than that gains nothing, and no setting of a test or of the server reaches it.
    /// The cure is on the machine: where Docker runs under WSL, <c>autoMemoryReclaim=disabled</c>
    /// under <c>[experimental]</c> in <c>.wslconfig</c> ended it, and the same suite then ran
    /// without one such failure in a third of the time.
    /// </summary>
    protected const int SecondsToConnect = 180;

    /// <summary>The setting of a SQL Server container that says how much memory the server takes at most, in megabytes.</summary>
    protected const string SqlServerMemoryLimit = "MSSQL_MEMORY_LIMIT_MB";

    /// <summary>
    /// The most memory a SQL Server takes that a test starts beside the server under test, in
    /// megabytes. Left to itself a SQL Server takes up to four fifths of the memory it finds,
    /// and more the longer it works, which a machine that runs two of them beside everything
    /// else does not have.
    /// </summary>
    protected const string SecondSqlServerMegabytes = "2048";

    /// <summary>The controller under test.</summary>
    public abstract ISqlDbController Controller { get; }

    public abstract ValueTask InitializeAsync();

    public abstract ValueTask DisposeAsync();

    /// <summary>
    /// Adds rows to an existing table in one statement, with an <see cref="InsertRowsCommand"/>.
    /// Each value is null or the .NET type listed on <see cref="SqlRowSet"/> for its column.
    /// </summary>
    public Task InsertRowsAsync(SqlObjectName table, IReadOnlyList<string> columns, params object?[][] rows) =>
        Controller.ExecuteAsync(new InsertRowsCommand(
            table, columns.Select(column => new SqlColumnName(column)).ToArray(), rows));

    /// <summary>
    /// Sets a text column to one value in every row of a table in one statement, with an
    /// <see cref="UpdateRowsCommand"/>.
    /// </summary>
    public Task SetColumnAsync(SqlObjectName table, string column, string value) =>
        Controller.ExecuteAsync(
            new UpdateRowsCommand(table, [new SqlColumnValue(new SqlColumnName(column), value)]) { AllRows = true });

    /// <summary>Deletes every row of a table, with a <see cref="DeleteRowsCommand"/>.</summary>
    public Task DeleteRowsAsync(SqlObjectName table) =>
        Controller.ExecuteAsync(new DeleteRowsCommand(table) { AllRows = true });

    /// <summary>
    /// The data kinds the engine holds, in the order of <see cref="SqlDataKind"/>: every one,
    /// unless an engine says otherwise.
    /// </summary>
    public virtual IReadOnlyList<SqlDataKind> DataKinds { get; } = Enum.GetValues<SqlDataKind>();

    /// <summary>
    /// Creates a table with an <c>id</c> column (<see cref="SqlDataKind.Int64"/>) and an
    /// <c>outline</c> column of a type that no <see cref="SqlDataKind"/> represents,
    /// holding one row whose <c>id</c> is 7.
    /// </summary>
    public abstract Task CreateTableWithUnsupportedColumnAsync(SqlObjectName table);

    /// <summary>
    /// Gives a column of a table or a view the comment the database keeps with it, as another
    /// tool would, whatever its type. A table's column the model can use can also be given one
    /// with the controller's own commands.
    /// </summary>
    public abstract Task CommentOnColumnAsync(SqlObjectName relation, string column, string comment);

    /// <summary>
    /// Gives a table or view itself a comment directly in the database, as a tool other than
    /// AbcDw would, for the tests of comments the source keeps.
    /// </summary>
    public abstract Task CommentOnRelationAsync(SqlObjectName relation, string comment);

    /// <summary>
    /// Runs SQL directly in a database, as the administrator of the container, for what the
    /// model does not make: a column of a fixed width, a row that breaks a key no table of
    /// AbcDw's would let in. The SQL is written so that both engines take it.
    /// </summary>
    public abstract Task RunSqlAsync(ISqlDbController database, string sql);

    /// <summary>
    /// Creates a database of its own on the same server, with nothing of AbcDw's in it, and
    /// returns a controller that reaches it. The caller disposes the controller.
    /// </summary>
    public abstract Task<ISqlDbController> CreateEmptyDatabaseAsync();

    /// <summary>
    /// A database of its own on the same server for the tests of one class, set up as
    /// <see cref="AbcDwDatabase"/> sets one up. It is made the first time it is asked for and
    /// is the same one each time after that.
    /// </summary>
    /// <param name="owner">What tells the class from the others, such as its name.</param>
    /// <remarks>
    /// For tests of what a database allows one of at a time, such as a refresh run. In the
    /// database that every class shares, such a test and the tests of other classes would
    /// stand in each other's way.
    /// </remarks>
    public Task<ISqlDbController> GetOwnDatabaseAsync(string owner) =>
        _ownDatabases.GetOrAdd(owner, _ => new Lazy<Task<ISqlDbController>>(CreateSetUpDatabaseAsync)).Value;

    private readonly ConcurrentDictionary<string, Lazy<Task<ISqlDbController>>> _ownDatabases = new();

    /// <summary>Disposes the controllers of the databases that <see cref="GetOwnDatabaseAsync"/> made, for an engine to call as it is disposed.</summary>
    protected async ValueTask DisposeOwnDatabasesAsync()
    {
        foreach (var made in _ownDatabases.Values.Where(made => made.IsValueCreated && made.Value.IsCompletedSuccessfully))
        {
            if (await made.Value is IAsyncDisposable disposable)
            {
                await disposable.DisposeAsync();
            }
        }
    }

    /// <summary>Creates a database of its own on the same server and sets it up. The caller disposes the controller.</summary>
    public async Task<ISqlDbController> CreateSetUpDatabaseAsync()
    {
        var database = await CreateEmptyDatabaseAsync();
        await new AbcDwDatabase(database).SetUpAsync();
        return database;
    }

    /// <summary>
    /// Creates a controller of this engine whose settings name a server that is not there, and
    /// that gives up within a few seconds. The caller disposes it.
    /// </summary>
    public abstract ISqlDbController CreateUnreachableController();

    /// <summary>
    /// Creates a login that the server holds to its rules, which is no superuser, and returns
    /// a controller that is signed in as it to the fixture's database. The caller disposes it.
    /// </summary>
    public abstract Task<ISqlDbController> CreateControllerOfLimitedLoginAsync();

    /// <summary>
    /// Some tables and views the engine keeps for itself, in each of the schemas it keeps them
    /// in: what describes the server, its logins among it, which no source is pointed at.
    /// </summary>
    public abstract IReadOnlyList<SqlObjectName> CatalogRelations { get; }

    /// <summary>
    /// Whether a view that is made again with other columns, and is not said to be anyone's,
    /// is its maker's from then on. It is where a view can be given other columns only by
    /// dropping it and making it anew, and it stays whose it was where the view is altered.
    /// </summary>
    public abstract bool GivesAViewMadeWithOtherColumnsToItsMaker { get; }

    /// <summary>How a routine body refers to one of its parameters, for example <c>@name</c>.</summary>
    public abstract string ParameterReference(string parameterName);

    /// <summary>The statement, for the body of a procedure, that does nothing for a number of seconds.</summary>
    public abstract string WaitSql(int seconds);

    /// <summary>The SQL that drops the routine statements are run through as a role, as a database has it that was set up before there was one.</summary>
    public abstract string DropRunAsRoutineSql(SqlRunAs runAs);

    /// <summary>
    /// The SQL after which a role no longer reads one relation, however it came to read it:
    /// by leave given for the relation, or by leave to read everything of its schema.
    /// </summary>
    public abstract string RefuseReadSql(SqlObjectName relation, string role);

    /// <summary>Returns a lowercase name that no other test uses, so tests can share one database.</summary>
    public static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}";
}
