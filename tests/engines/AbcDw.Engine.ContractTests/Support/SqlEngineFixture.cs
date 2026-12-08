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
    /// Creates a table with an <c>id</c> column (<see cref="SqlDataKind.Int64"/>) and an
    /// <c>outline</c> column of a type that no <see cref="SqlDataKind"/> represents,
    /// holding one row whose <c>id</c> is 7.
    /// </summary>
    public abstract Task CreateTableWithUnsupportedColumnAsync(SqlObjectName table);

    /// <summary>
    /// Creates a database of its own on the same server, with nothing of AbcDw's in it, and
    /// returns a controller that reaches it. The caller disposes the controller.
    /// </summary>
    public abstract Task<ISqlDbController> CreateEmptyDatabaseAsync();

    /// <summary>
    /// Creates a controller of this engine whose settings name a server that is not there, and
    /// that gives up within a few seconds. The caller disposes it.
    /// </summary>
    public abstract ISqlDbController CreateUnreachableController();

    /// <summary>How a routine body refers to one of its parameters, for example <c>@name</c>.</summary>
    public abstract string ParameterReference(string parameterName);

    /// <summary>The statement, for the body of a procedure, that does nothing for a number of seconds.</summary>
    public abstract string WaitSql(int seconds);

    /// <summary>Returns a lowercase name that no other test uses, so tests can share one database.</summary>
    public static string Unique(string prefix) => $"{prefix}_{Guid.NewGuid():N}";
}
