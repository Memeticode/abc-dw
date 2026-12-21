using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace AbcDw.Engine.SqlServer;

/// <summary>Runs SQL commands and queries against one SQL Server database.</summary>
/// <remarks>
/// <para>Requires SQL Server 2025 or later, for the native <c>json</c> column type.</para>
/// <para>
/// <see cref="SqlDbController"/> decides what each operation does and checks it. This class
/// supplies the SQL Server part: the connection, the SQL text, and the system catalog queries.
/// Its parts are in one file per subject, named like the folders of the SQL model.
/// </para>
/// </remarks>
public sealed partial class SqlServerSqlDbController : SqlDbController
{
    // Routine and view definitions are stored by SQL Server as the full CREATE statement.
    // These markers let the engine recover the body that was passed in.
    private const string BodyStart = "\nAS\n";
    private const string ProcedureOpen = "BEGIN\n";
    private const string ProcedureClose = "\nEND\n";
    private const string TableFunctionOpen = "RETURN (\n";
    private const string TableFunctionClose = "\n)\n";
    private const string ScalarFunctionOpen = "BEGIN\nRETURN (\n";
    private const string ScalarFunctionClose = "\n)\nEND\n";

    private readonly string _connectionString;

    public SqlServerSqlDbController(string connectionString)
    {
        _connectionString = connectionString;
        Connection = Describe(new SqlConnectionStringBuilder(connectionString));
    }

    public override string EngineName => "SQL Server";

    public override ISqlDialect Dialect { get; } = new SqlServerSqlDialect();

    /// <summary>Checks the identifier and returns it without brackets, for use inside a string literal.</summary>
    private string Unquoted(string identifier) => Quote(identifier)[1..^1];

    protected override async Task<DbConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    // SQL Server clears the session's context when a connection is taken from the pool again.
    protected override async Task SetContextAsync(
        DbConnection connection, SqlContext context, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"EXEC sys.sp_set_session_context @key = N'{SqlServerSqlDialect.ContextUserKey}', @value = @user;\n" +
            $"EXEC sys.sp_set_session_context @key = N'{SqlServerSqlDialect.ContextCommentKey}', @value = @comment;",
            (SqlConnection)connection);
        command.Parameters.Add(new SqlParameter("@user", SqlDbType.NVarChar, SqlContext.MaxUserLength)
        {
            Value = (object?)context.User ?? DBNull.Value,
        });
        command.Parameters.Add(new SqlParameter("@comment", SqlDbType.NVarChar, SqlContext.MaxCommentLength)
        {
            Value = (object?)context.Comment ?? DBNull.Value,
        });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    protected override DbParameter CreateParameter(SqlParameterValue value) => SqlShapeText.IsShape(value.Kind)
        ? ShapeParameter(value)
        : new SqlParameter($"@{value.Name}", DbType(value.Kind)) { Value = value.Value };

    private static SqlDbType DbType(SqlDataKind kind) => kind switch
    {
        SqlDataKind.Boolean => SqlDbType.Bit,
        SqlDataKind.Int16 => SqlDbType.SmallInt,
        SqlDataKind.Int32 => SqlDbType.Int,
        SqlDataKind.Int64 => SqlDbType.BigInt,
        SqlDataKind.Float32 => SqlDbType.Real,
        SqlDataKind.Float64 => SqlDbType.Float,
        SqlDataKind.Decimal => SqlDbType.Decimal,
        SqlDataKind.String => SqlDbType.NVarChar,
        SqlDataKind.Uuid => SqlDbType.UniqueIdentifier,
        SqlDataKind.Binary => SqlDbType.VarBinary,
        SqlDataKind.Date => SqlDbType.Date,
        SqlDataKind.Time => SqlDbType.Time,
        SqlDataKind.DateTime => SqlDbType.DateTime2,
        SqlDataKind.DateTimeOffset => SqlDbType.DateTimeOffset,
        // JSON text is sent as a string and converted by the json column.
        SqlDataKind.JSON => SqlDbType.NVarChar,
        _ => throw new NotSupportedException($"SQL Server has no parameter type mapped for data kind '{kind}'."),
    };

    protected override Task SaveAsync(DbTransaction transaction, string savepoint, CancellationToken cancellationToken)
    {
        ((SqlTransaction)transaction).Save(savepoint);
        return Task.CompletedTask;
    }

    // SQL Server has no step to forget a savepoint, so ReleaseAsync keeps its default.
    protected override Task RollbackToAsync(
        DbTransaction transaction, string savepoint, CancellationToken cancellationToken)
    {
        ((SqlTransaction)transaction).Rollback(savepoint);
        return Task.CompletedTask;
    }

    // Error 1205: the statement was chosen as the victim of a deadlock.
    protected override bool IsDeadlock(Exception exception) => exception is SqlException { Number: 1205 };

    // Error -2: the driver stopped waiting for the statement.
    protected override bool IsTimeout(Exception exception) => exception is SqlException { Number: -2 };

    /// <summary>The SQL for a list of object type codes. The codes are constants in this class, never input.</summary>
    private static string InTypes(string[] types) => string.Join(", ", types.Select(type => $"'{type}'"));

    /// <summary>The full CREATE statement SQL Server stored for a view or routine, or null when it does not exist.</summary>
    private async Task<string?> GetDefinitionAsync(
        SqlObjectName name, string[] types, CancellationToken cancellationToken)
    {
        var definitions = await ReadAsync(
            $"""
            SELECT m.definition
            FROM sys.sql_modules m
            JOIN sys.objects o ON o.object_id = m.object_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE s.name = @schema AND o.name = @name AND o.type IN ({InTypes(types)})
            """,
            reader => reader.GetString(0),
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name));
        return definitions.Count > 0 ? definitions[0] : null;
    }

    /// <summary>
    /// Recovers the body from a stored CREATE statement by removing the header and wrapper this
    /// engine adds. A definition created some other way is returned whole.
    /// </summary>
    private static string Body(string definition, string open, string close)
    {
        var start = definition.IndexOf(BodyStart, StringComparison.Ordinal);
        if (start < 0)
        {
            return definition;
        }

        var body = definition[(start + BodyStart.Length)..];
        return body.StartsWith(open, StringComparison.Ordinal)
            && body.EndsWith(close, StringComparison.Ordinal)
            && body.Length >= open.Length + close.Length
                ? body[open.Length..^close.Length]
                : definition;
    }
}
