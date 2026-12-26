using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace AbcDw.Engine.SqlServer;

// What the controller connects to, and the server's version.
public sealed partial class SqlServerSqlDbController
{
    /// <summary>What SQL Server puts in front of its version, which is the engine's name and so is left out.</summary>
    private const string ProductPrefix = "Microsoft SQL Server ";

    public override SqlConnectionInfo Connection { get; }

    /// <summary>The parts of the settings that say which database it is. The password is not one of them.</summary>
    private static SqlConnectionInfo Describe(SqlConnectionStringBuilder settings) => new(
        Text(settings.DataSource),
        Text(settings.InitialCatalog),
        // With integrated security the server recognizes the account the application runs under.
        settings.IntegratedSecurity ? null : Text(settings.UserID));

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // A member of sysadmin is held to no rule of the server, as a superuser is elsewhere.
    protected override async Task<SqlLogin> GetLoginAsync(CancellationToken cancellationToken) =>
        (await ReadAsync(
            "SELECT SUSER_SNAME(), CAST(COALESCE(IS_SRVROLEMEMBER('sysadmin'), 0) AS bit)",
            reader => new SqlLogin(reader.GetString(0), reader.GetBoolean(1)),
            cancellationToken))[0];

    // The first line of @@VERSION, for example "2025 (RTM-CU11) (KB5129223) - 17.0.5065.9 (X64)".
    protected override async Task<string> GetServerVersionAsync(CancellationToken cancellationToken)
    {
        var version = (await ReadAsync("SELECT @@VERSION", reader => reader.GetString(0), cancellationToken))[0];
        var firstLine = version.Split('\n', 2)[0].Trim();
        return firstLine.StartsWith(ProductPrefix, StringComparison.Ordinal)
            ? firstLine[ProductPrefix.Length..]
            : firstLine;
    }

    // SQL Server gives a statement one view of the data only where the database is set to
    // keep the rows as they were for the statements that still read them. Without the
    // setting a statement waits for whoever changes a row and then reads what was put there,
    // so what it read first and what it reads last can be of two moments.
    protected override async Task<bool> GetSnapshotReadsAsync(CancellationToken cancellationToken) =>
        (await ReadAsync(
            "SELECT is_read_committed_snapshot_on FROM sys.databases WHERE database_id = DB_ID()",
            reader => reader.GetBoolean(0),
            cancellationToken))[0];

    // NO_WAIT makes the statement fail at once where it would otherwise wait for every other
    // connection to go, for as long as that takes.
    protected override string SnapshotReadsSql => "ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT ON WITH NO_WAIT";

    /// <summary>
    /// How long, in seconds, the setting waits for the database to be free of everything
    /// else. A connection of AbcDw's own that was let go is gone from the server a moment
    /// later, which this is long enough for.
    /// </summary>
    private const int SnapshotReadsWaitSeconds = 5;

    protected override async Task TurnSnapshotReadsOnAsync(DbConnection? open, CancellationToken cancellationToken)
    {
        await using var own = open is null ? new SqlConnection(_connectionString) : null;
        var connection = (SqlConnection)(open ?? own!);
        var database = await DatabaseNameAsync(cancellationToken);
        var byHand =
            $"An administrator of the server can run this while nothing else uses the database: " +
            $"ALTER DATABASE {Bracketed(database)} SET READ_COMMITTED_SNAPSHOT ON";

        // The database takes the setting only while nothing else is connected to it, and a
        // connection of AbcDw's own that waits to be used again is connected. Those are let
        // go. One that is in use is left to end what it does, and so is anyone else's.
        SqlConnection.ClearPool(connection);
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        // NO_WAIT ends the statement at once where another connection is in a transaction.
        // Where one is merely connected, SQL Server waits some twenty seconds for it to go,
        // whatever the connection is set to wait for a lock. The statement is given less time
        // than that, and is taken back when it runs out, which changes nothing.
        try
        {
            await using var command = new SqlCommand(SnapshotReadsSql, connection) { CommandTimeout = SnapshotReadsWaitSeconds };
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (SqlException busy) when (
            IsTimeout(busy) || busy.Errors.Cast<SqlError>().Any(error => error.Number is OthersUseTheDatabase or LockWaitEnded))
        {
            throw new InvalidOperationException(
                $"Database {database} is in use by another connection, and it can be made to give each statement one " +
                "view of the data only while nothing else is connected to it. AbcDw ends no connection, so nothing " +
                $"was changed. Try again when nothing else uses the database. {byHand}",
                busy);
        }
        catch (SqlException refused)
        {
            throw new InvalidOperationException(
                $"Database {database} did not take the setting that gives each statement one view of the data: " +
                $"{refused.Errors[0].Message} {byHand}",
                refused);
        }
    }

    /// <summary>The number of the error that says a database's state cannot be changed while others use it.</summary>
    private const int OthersUseTheDatabase = 5070;

    /// <summary>The number of the error that says a wait for a lock ended because it took longer than it was given, which SQL Server says when its own wait runs out.</summary>
    private const int LockWaitEnded = 1222;
}
