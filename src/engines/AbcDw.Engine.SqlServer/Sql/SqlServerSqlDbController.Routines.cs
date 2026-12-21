using Microsoft.Data.SqlClient;
using static AbcDw.Engine.SqlServer.SqlServerSqlDialect;

namespace AbcDw.Engine.SqlServer;

// Procedures and functions.
public sealed partial class SqlServerSqlDbController
{
    /// <summary>The object exists but with a type that ALTER cannot convert, such as scalar to table function.</summary>
    private const int IncompatibleObjectType = 2010;

    private string ParameterList(IReadOnlyList<SqlRoutineParameter> parameters) => string.Join(
        ", ", parameters.Select(parameter => $"@{Unquoted(parameter.Name)} {TypeName(parameter.DataKind)}"));

    protected override Task CreateOrReplaceProcedureAsync(SqlProcedure procedure, CancellationToken cancellationToken)
    {
        var name = Quote(procedure.Name);
        var header = $"CREATE OR ALTER PROCEDURE {name} {ParameterList(procedure.Parameters)}";
        var body = $"{BodyStart}{ProcedureOpen}{procedure.Definition.Trim()}{ProcedureClose}";
        if (procedure.RunsAs is not { } role)
        {
            // A procedure that is altered runs as what is said here, so one that ran as a
            // role and no longer is to runs as its caller again.
            return RunAsync($"{header}{body}", cancellationToken);
        }

        // It runs as the user of the role, whoever calls it, until it ends.
        return RunInTransactionAsync(
        [
            $"{header} WITH EXECUTE AS N'{Unquoted(RunAsUser(role))}'{body}",

            // Making it took away a signature it had, which reading through a linked server needs.
            SignSql(procedure.Name),

            // Calling it is doing what the role may do, so it is for those who have the role.
            $"GRANT EXECUTE ON OBJECT::{name} TO {Quote(role)}",
        ],
        cancellationToken);
    }

    protected override async Task CreateOrReplaceFunctionCoreAsync(SqlFunction function, CancellationToken cancellationToken)
    {
        string returns, open, close;
        if (function.ReturnColumns.Count > 0)
        {
            // An inline table function. SQL Server takes the column names and types from the query.
            (returns, open, close) = ("TABLE", TableFunctionOpen, TableFunctionClose);
        }
        else if (function.ReturnKind is { } kind)
        {
            (returns, open, close) = (TypeName(kind), ScalarFunctionOpen, ScalarFunctionClose);
        }
        else
        {
            throw new ArgumentException($"Function {Label(function.Name)} needs a return kind or return columns.");
        }

        var name = Quote(function.Name);
        var create =
            $"FUNCTION {name} ({ParameterList(function.Parameters)}) RETURNS {returns}" +
            $"{BodyStart}{open}{function.Definition.Trim()}{close}";

        // SQL Server cannot turn a scalar function into a table function in place, or back.
        if (!await TryRunAsync(
                $"CREATE OR ALTER {create}",
                e => e is SqlException { Number: IncompatibleObjectType },
                cancellationToken))
        {
            await RunInTransactionAsync([$"DROP FUNCTION {name}", $"CREATE {create}"], cancellationToken);
        }
    }

    protected override string ExecuteProcedureSql(SqlObjectName procedure) => $"EXEC {Quote(procedure)}";

    // The first error is the refusal. SQL Server can add more behind it, about the
    // transaction the refusal ended.
    protected override string? LoadRefusalOf(Exception exception) =>
        exception is SqlException { Number: LoadRefusedNumber } refusal ? refusal.Errors[0].Message : null;

    // The context of a session lasts as long as the session, so what was said is taken out
    // of it as it is read.
    protected override async Task<SqlLoadCounts?> TakeLoadCountsAsync(CancellationToken cancellationToken)
    {
        var said = await ReadAsync(
            $"""
            DECLARE @read bigint = CAST(SESSION_CONTEXT(N'{LoadReadKey}') AS bigint),
                    @added bigint = CAST(SESSION_CONTEXT(N'{LoadAddedKey}') AS bigint),
                    @changed bigint = CAST(SESSION_CONTEXT(N'{LoadChangedKey}') AS bigint),
                    @deleted bigint = CAST(SESSION_CONTEXT(N'{LoadDeletedKey}') AS bigint);
            EXEC sys.sp_set_session_context @key = N'{LoadReadKey}', @value = NULL;
            EXEC sys.sp_set_session_context @key = N'{LoadAddedKey}', @value = NULL;
            EXEC sys.sp_set_session_context @key = N'{LoadChangedKey}', @value = NULL;
            EXEC sys.sp_set_session_context @key = N'{LoadDeletedKey}', @value = NULL;
            SELECT @read, @added, @changed, @deleted;
            """,
            reader => reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2) || reader.IsDBNull(3)
                ? null
                : new SqlLoadCounts(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3)),
            cancellationToken);
        return said[0];
    }

    protected override async Task<SqlProcedure?> GetProcedureAsync(SqlObjectName name, CancellationToken cancellationToken)
    {
        var definition = await GetDefinitionAsync(name, ProcedureTypes, cancellationToken);
        if (definition is null)
        {
            return null;
        }

        return new SqlProcedure
        {
            Name = name,
            Parameters = await GetParametersAsync(name, cancellationToken),
            Definition = Body(definition, ProcedureOpen, ProcedureClose),
            RunsAs = await GetRunsAsAsync(name, cancellationToken),
        };
    }

    /// <summary>The role a procedure runs as, or null for one that runs as its caller.</summary>
    private async Task<string?> GetRunsAsAsync(SqlObjectName procedure, CancellationToken cancellationToken)
    {
        var users = await ReadAsync(
            $"""
            SELECT USER_NAME(m.execute_as_principal_id)
            FROM sys.sql_modules m
            JOIN sys.objects o ON o.object_id = m.object_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE s.name = @schema AND o.name = @name AND o.type IN ({InTypes(ProcedureTypes)})
            """,
            reader => reader.IsDBNull(0) ? null : reader.GetString(0),
            cancellationToken,
            ("schema", procedure.Schema),
            ("name", procedure.Name));
        return users.FirstOrDefault() is { } user ? RoleOf(user) : null;
    }

    protected override async Task<SqlFunction?> GetFunctionAsync(SqlObjectName name, CancellationToken cancellationToken)
    {
        var definition = await GetDefinitionAsync(name, FunctionTypes, cancellationToken);
        if (definition is null)
        {
            return null;
        }

        var parameters = await GetParametersAsync(name, cancellationToken);
        if (await ObjectExistsAsync(name, TableFunctionTypes, cancellationToken))
        {
            return new SqlFunction
            {
                Name = name,
                Parameters = parameters,
                ReturnColumns = await GetColumnsAsync(name, TableFunctionTypes, cancellationToken),
                Definition = Body(definition, TableFunctionOpen, TableFunctionClose),
            };
        }

        // A scalar function's return value is recorded as parameter 0.
        var returnTypes = await ReadAsync(
            RoutineParametersSql + " AND p.parameter_id = 0",
            reader => reader.GetString(1),
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name));

        return new SqlFunction
        {
            Name = name,
            Parameters = parameters,
            ReturnKind = DataKindOf(returnTypes.Single(), $"The return value of {name.Schema}.{name.Name}"),
            Definition = Body(definition, ScalarFunctionOpen, ScalarFunctionClose),
        };
    }

    private const string RoutineParametersSql =
        """
        SELECT p.name, TYPE_NAME(p.system_type_id), p.is_output, p.parameter_id
        FROM sys.parameters p
        JOIN sys.objects o ON o.object_id = p.object_id
        JOIN sys.schemas s ON s.schema_id = o.schema_id
        WHERE s.name = @schema AND o.name = @name
        """;

    private async Task<List<SqlRoutineParameter>> GetParametersAsync(
        SqlObjectName name, CancellationToken cancellationToken)
    {
        var owner = $"{name.Schema}.{name.Name}";
        return await ReadAsync(
            RoutineParametersSql + " AND p.parameter_id > 0 ORDER BY p.parameter_id",
            reader =>
            {
                var parameter = reader.GetString(0).TrimStart('@');
                if (reader.GetBoolean(2))
                {
                    throw new NotSupportedException(
                        $"Parameter {parameter} of {owner} is an OUTPUT parameter, which ABCDw does not support.");
                }

                return new SqlRoutineParameter
                {
                    Name = parameter,
                    DataKind = DataKindOf(reader.GetString(1), $"Parameter {parameter} of {owner}"),
                };
            },
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name));
    }
}
