using System.Data.Common;
using Npgsql;
using NpgsqlTypes;

namespace AbcDw.Engine.Postgres;

/// <summary>Runs SQL commands and queries against one PostgreSQL database.</summary>
/// <remarks>
/// <see cref="SqlDbController"/> decides what each operation does and checks it. This class
/// supplies the PostgreSQL part: the connection, the SQL text, and the system catalog queries.
/// Its parts are in one file per subject, named like the folders of the SQL model.
/// </remarks>
public sealed partial class PostgresSqlDbController : SqlDbController, IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly PostgresSqlDialect _dialect;

    public PostgresSqlDbController(string connectionString)
    {
        // A connection that goes back to the pool must forget the context it was told about,
        // so the reset that does this is never turned off.
        var settings = new NpgsqlConnectionStringBuilder(connectionString) { NoResetOnClose = false };
        _dataSource = NpgsqlDataSource.Create(settings.ConnectionString);
        _dialect = new PostgresSqlDialect(ShapeSchema);
        Connection = Describe(settings);
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    public override string EngineName => "PostgreSQL";

    public override ISqlDialect Dialect => _dialect;

    protected override async Task<DbConnection> OpenConnectionAsync(CancellationToken cancellationToken) =>
        await _dataSource.OpenConnectionAsync(cancellationToken);

    // A setting cannot hold null, so nothing given is stored as empty text.
    protected override async Task SetContextAsync(
        DbConnection connection, SqlContext context, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT set_config('{PostgresSqlDialect.ContextUserSetting}', @user, false), " +
            $"set_config('{PostgresSqlDialect.ContextCommentSetting}', @comment, false)",
            (NpgsqlConnection)connection);
        command.Parameters.Add(new NpgsqlParameter("user", NpgsqlDbType.Text) { Value = context.User ?? "" });
        command.Parameters.Add(new NpgsqlParameter("comment", NpgsqlDbType.Text) { Value = context.Comment ?? "" });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    protected override DbParameter CreateParameter(SqlParameterValue value) => SqlShapeText.IsShape(value.Kind)
        ? ShapeParameter(value)
        : new NpgsqlParameter(value.Name, DbType(value.Kind)) { Value = value.Value };

    private static NpgsqlDbType DbType(SqlDataKind kind) => kind switch
    {
        SqlDataKind.Boolean => NpgsqlDbType.Boolean,
        SqlDataKind.Int16 => NpgsqlDbType.Smallint,
        SqlDataKind.Int32 => NpgsqlDbType.Integer,
        SqlDataKind.Int64 => NpgsqlDbType.Bigint,
        SqlDataKind.Float32 => NpgsqlDbType.Real,
        SqlDataKind.Float64 => NpgsqlDbType.Double,
        SqlDataKind.Decimal => NpgsqlDbType.Numeric,
        SqlDataKind.String => NpgsqlDbType.Text,
        SqlDataKind.Uuid => NpgsqlDbType.Uuid,
        SqlDataKind.Binary => NpgsqlDbType.Bytea,
        SqlDataKind.Date => NpgsqlDbType.Date,
        SqlDataKind.Time => NpgsqlDbType.Time,
        SqlDataKind.DateTime => NpgsqlDbType.Timestamp,
        SqlDataKind.DateTimeOffset => NpgsqlDbType.TimestampTz,
        SqlDataKind.JSON => NpgsqlDbType.Jsonb,
        _ => throw new NotSupportedException($"PostgreSQL has no parameter type mapped for data kind '{kind}'."),
    };

    // PostgreSQL refuses further statements in a transaction after an error, so an attempt
    // that may fail is wrapped in a savepoint that can be rolled back on its own.
    protected override Task SaveAsync(DbTransaction transaction, string savepoint, CancellationToken cancellationToken) =>
        transaction.SaveAsync(savepoint, cancellationToken);

    protected override Task RollbackToAsync(
        DbTransaction transaction, string savepoint, CancellationToken cancellationToken) =>
        transaction.RollbackAsync(savepoint, cancellationToken);

    protected override Task ReleaseAsync(DbTransaction transaction, string savepoint, CancellationToken cancellationToken) =>
        transaction.ReleaseAsync(savepoint, cancellationToken);

    protected override bool IsDeadlock(Exception exception) => IsError(exception, PostgresErrorCodes.DeadlockDetected);

    // The driver stops waiting for the answer, and says what it was doing when it did.
    protected override bool IsTimeout(Exception exception) =>
        exception is NpgsqlException { InnerException: TimeoutException };

    /// <summary>Whether an exception is PostgreSQL reporting the error with the given code.</summary>
    private static bool IsError(Exception exception, string sqlState) =>
        exception is PostgresException error && error.SqlState == sqlState;
}
