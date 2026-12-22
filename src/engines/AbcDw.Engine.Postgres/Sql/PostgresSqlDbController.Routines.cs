using static AbcDw.Engine.Postgres.PostgresSqlDialect;

namespace AbcDw.Engine.Postgres;

// Procedures and functions.
public sealed partial class PostgresSqlDbController
{
    private const string ProcedureBodyPrefix = "\nBEGIN\n";
    private const string ProcedureBodySuffix = "\nEND\n";

    private const string InvalidFunctionDefinition = "42P13";

    private string ParameterList(IReadOnlyList<SqlRoutineParameter> parameters) =>
        string.Join(", ", parameters.Select(parameter => $"{Quote(parameter.Name)} {_dialect.TypeName(parameter.DataKind)}"));

    protected override async Task CreateOrReplaceProcedureAsync(SqlProcedure procedure, CancellationToken cancellationToken)
    {
        var statements = procedure.Definition.Trim();
        if (statements.Length > 0 && !statements.EndsWith(';'))
        {
            statements += ";";
        }

        var wrapped = $"{ProcedureBodyPrefix}{statements}{ProcedureBodySuffix}";
        var tag = DollarTag(wrapped);
        var create =
            $"CREATE OR REPLACE PROCEDURE {Quote(procedure.Name)}({ParameterList(procedure.Parameters)}) LANGUAGE plpgsql";
        if (procedure.RunsAs is not { } role)
        {
            // Replacing a procedure gives it what is said here and nothing of what it had, so
            // one that ran as a role and no longer is to runs as its caller again.
            await RunAsync($"{create} AS {tag}{wrapped}{tag}", cancellationToken);
            return;
        }

        var signature =
            $"{Quote(procedure.Name)}({string.Join(", ", procedure.Parameters.Select(parameter => _dialect.TypeName(parameter.DataKind)))})";
        await RunInTransactionAsync(
        [
            $"{create} {RunsAsOwner} AS {tag}{wrapped}{tag}",
            $"ALTER PROCEDURE {signature} OWNER TO {Quote(role)}",

            // Calling it is doing what the role may do, so it is for those who have the role.
            $"REVOKE ALL ON PROCEDURE {signature} FROM PUBLIC",
        ],
        cancellationToken);
    }

    protected override async Task CreateOrReplaceFunctionCoreAsync(SqlFunction function, CancellationToken cancellationToken)
    {
        string returns;
        if (function.ReturnColumns.Count > 0)
        {
            var columns = function.ReturnColumns
                .Select(column => $"{Quote(column.Name)} {_dialect.TypeName(column.DataKind)}");
            returns = $"TABLE ({string.Join(", ", columns)})";
        }
        else if (function.ReturnKind is { } kind)
        {
            returns = _dialect.TypeName(kind);
        }
        else
        {
            throw new ArgumentException($"Function {Label(function.Name)} needs a return kind or return columns.");
        }

        var name = Quote(function.Name);
        var tag = DollarTag(function.Definition);
        var create =
            $"FUNCTION {name}({ParameterList(function.Parameters)}) RETURNS {returns} " +
            $"LANGUAGE sql AS {tag}{function.Definition}{tag}";

        // PostgreSQL cannot change a function's return type in place.
        if (!await TryRunAsync(
                $"CREATE OR REPLACE {create}", e => IsError(e, InvalidFunctionDefinition), cancellationToken))
        {
            await RunInTransactionAsync([$"DROP FUNCTION {name}", $"CREATE {create}"], cancellationToken);
        }
    }

    protected override string ExecuteProcedureSql(SqlObjectName procedure) => $"CALL {Quote(procedure)}()";

    // What the load's own statements refuse, what an expression of a view refused in AbcDw's
    // own words, and what a SQL Server at the other end of a link said, which was heard
    // while the procedure ran.
    protected override string? LoadRefusalOf(Exception exception) => exception switch
    {
        Npgsql.PostgresException { SqlState: LoadRefusedState } refusal => refusal.MessageText,
        Npgsql.PostgresException plain when plain.Data.Contains(SaidPlainly) => plain.MessageText,
        Npgsql.PostgresException carried => PlainReasonOf(carried, []),
        _ => null,
    };

    // A procedure that reads a SQL Server fails with nothing but that the server said
    // something. What it said arrives beside the failure, so it is listened for.
    protected override async Task RunProcedureAsync(string sql, CancellationToken cancellationToken)
    {
        if (BatchConnection is Npgsql.NpgsqlConnection connection)
        {
            await ReadPlainlyAsync(
                connection,
                async () =>
                {
                    await base.RunProcedureAsync(sql, cancellationToken);
                    return true;
                });
            return;
        }

        await base.RunProcedureAsync(sql, cancellationToken);
    }

    // What was said is said for the transaction, so there is something to read only in the
    // batch the procedure was run in. It is emptied as it is read.
    protected override async Task<SqlLoadCounts?> TakeLoadCountsAsync(CancellationToken cancellationToken)
    {
        var said = await ReadAsync(
            $"""
            WITH said AS MATERIALIZED (
                SELECT NULLIF(current_setting('{LoadReadSetting}', true), '') AS rows_read,
                       NULLIF(current_setting('{LoadAddedSetting}', true), '') AS rows_added,
                       NULLIF(current_setting('{LoadChangedSetting}', true), '') AS rows_changed,
                       NULLIF(current_setting('{LoadDeletedSetting}', true), '') AS rows_deleted
            )
            SELECT rows_read::bigint, rows_added::bigint, rows_changed::bigint, rows_deleted::bigint,
                   set_config('{LoadReadSetting}', '', true),
                   set_config('{LoadAddedSetting}', '', true),
                   set_config('{LoadChangedSetting}', '', true),
                   set_config('{LoadDeletedSetting}', '', true)
            FROM said
            """,
            reader => reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2) || reader.IsDBNull(3)
                ? null
                : new SqlLoadCounts(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3)),
            cancellationToken);
        return said[0];
    }

    protected override async Task<SqlProcedure?> GetProcedureAsync(SqlObjectName name, CancellationToken cancellationToken)
    {
        var routine = await GetRoutineAsync(name, "p", cancellationToken);
        if (routine is null)
        {
            return null;
        }

        // Strip the BEGIN/END wrapper that CreateOrReplaceProcedureAsync adds, so the
        // definition reads back as the statements that were passed in.
        var body = routine.Source;
        if (body.StartsWith(ProcedureBodyPrefix, StringComparison.Ordinal)
            && body.EndsWith(ProcedureBodySuffix, StringComparison.Ordinal)
            && body.Length >= ProcedureBodyPrefix.Length + ProcedureBodySuffix.Length)
        {
            body = body[ProcedureBodyPrefix.Length..^ProcedureBodySuffix.Length];
        }

        return new SqlProcedure
        {
            Name = name,
            Parameters = routine.Parameters,
            Definition = body,
            RunsAs = routine.RunsAsOwner ? routine.Owner : null,
        };
    }

    protected override async Task<SqlFunction?> GetFunctionAsync(SqlObjectName name, CancellationToken cancellationToken)
    {
        var routine = await GetRoutineAsync(name, "f", cancellationToken);
        if (routine is null)
        {
            return null;
        }

        var returnsRows = routine.ReturnColumns.Count > 0;
        return new SqlFunction
        {
            Name = name,
            Parameters = routine.Parameters,
            ReturnColumns = routine.ReturnColumns,
            ReturnKind = returnsRows || routine.ReturnType == "void"
                ? null
                : DataKindOf(routine.ReturnType, $"The return value of {name.Schema}.{name.Name}"),
            Definition = routine.Source,
        };
    }

    private sealed record Routine(
        string Source,
        string ReturnType,
        List<SqlRoutineParameter> Parameters,
        List<SqlColumn> ReturnColumns)
    {
        /// <summary>Whether the routine runs with the rights of whom it belongs to, whoever calls it.</summary>
        public bool RunsAsOwner { get; init; }

        /// <summary>The role or the login the routine belongs to.</summary>
        public string Owner { get; init; } = "";
    }

    private async Task<Routine?> GetRoutineAsync(
        SqlObjectName name, string routineKind, CancellationToken cancellationToken)
    {
        var owner = $"{name.Schema}.{name.Name}";
        var routines = await ReadAsync(
            """
            SELECT p.prosrc,
                   rt.typname::text,
                   COALESCE(p.proargnames, ARRAY[]::text[]),
                   COALESCE(p.proargmodes::text[], ARRAY[]::text[]),
                   ARRAY(
                       SELECT t.typname::text
                       FROM unnest(COALESCE(p.proallargtypes, p.proargtypes::oid[]))
                            WITH ORDINALITY AS a (type_oid, position)
                       JOIN pg_type t ON t.oid = a.type_oid
                       ORDER BY a.position),
                   p.prosecdef,
                   pg_get_userbyid(p.proowner)::text
            FROM pg_proc p
            JOIN pg_namespace n ON n.oid = p.pronamespace
            JOIN pg_type rt ON rt.oid = p.prorettype
            WHERE n.nspname = @schema AND p.proname = @name AND p.prokind::text = @kind
              AND p.prorettype <> 'trigger'::regtype
            """,
            reader =>
            {
                var argumentNames = reader.GetFieldValue<string[]>(2);
                var argumentModes = reader.GetFieldValue<string[]>(3);
                var argumentTypes = reader.GetFieldValue<string[]>(4);

                var parameters = new List<SqlRoutineParameter>();
                var returnColumns = new List<SqlColumn>();
                for (var i = 0; i < argumentTypes.Length; i++)
                {
                    var argument = i < argumentNames.Length && argumentNames[i].Length > 0
                        ? argumentNames[i]
                        : $"arg{i + 1}";
                    var kind = DataKindOf(argumentTypes[i], $"Argument {argument} of {owner}");
                    var mode = i < argumentModes.Length ? argumentModes[i] : "i";

                    switch (mode)
                    {
                        case "i":
                            parameters.Add(new SqlRoutineParameter { Name = argument, DataKind = kind });
                            break;
                        case "t":
                            returnColumns.Add(new SqlColumn { Name = new SqlColumnName(argument), DataKind = kind });
                            break;
                        default:
                            throw new NotSupportedException(
                                $"Argument {argument} of {owner} is an OUT, INOUT, or VARIADIC argument, " +
                                "which ABCDw does not support.");
                    }
                }

                return new Routine(reader.GetString(0), reader.GetString(1), parameters, returnColumns)
                {
                    RunsAsOwner = reader.GetBoolean(5),
                    Owner = reader.GetString(6),
                };
            },
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name),
            ("kind", routineKind));

        return routines.Count switch
        {
            0 => null,
            1 => routines[0],
            _ => throw new NotSupportedException(
                $"{owner} has {routines.Count} overloads. ABCDw expects one routine per name."),
        };
    }
}
