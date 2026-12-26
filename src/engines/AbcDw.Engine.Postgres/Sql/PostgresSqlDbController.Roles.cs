using static AbcDw.Engine.Postgres.PostgresSqlDialect;

namespace AbcDw.Engine.Postgres;

// Roles, and running statements as one.
//
// A role belongs to the whole server, not to one database, so two databases on a server
// share it, and the statements that make one and give one away are written to do nothing
// when another database on the server got there first.
public sealed partial class PostgresSqlDbController
{
    /// <summary>The settings of a routine that runs as the role it belongs to.</summary>
    /// <remarks>
    /// Whoever calls it, it has the rights of its owner, and it finds the names it uses in
    /// the server's own schema first, so that nobody can put something of the same name in
    /// its way.
    /// </remarks>
    private const string RunsAsOwner = "SECURITY DEFINER SET search_path = pg_catalog, pg_temp";

    protected override async Task<bool> RoleExistsAsync(string role, CancellationToken cancellationToken) =>
        (await ReadAsync(
            "SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @role)",
            reader => reader.GetBoolean(0),
            cancellationToken,
            ("role", role)))[0];

    protected override Task CreateRoleAsync(string role, CancellationToken cancellationToken) =>
        RunAsync(
            $"""
            DO $role$
            BEGIN
              IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = {NameAsText(role)}) THEN
                CREATE ROLE {Quote(role)} NOLOGIN;
              END IF;
            EXCEPTION WHEN duplicate_object OR unique_violation THEN
              NULL; -- Made in the meantime, from another database of the server.
            END
            $role$
            """,
            cancellationToken);

    protected override Task GrantRoleAsync(GrantRoleCommand command, CancellationToken cancellationToken)
    {
        // Asked is whether the member may do what the role may, not whether it is counted
        // among the role's members: a login that made a role is counted among them from the
        // start, on PostgreSQL 16 and later, without being able to do anything the role may.
        // A superuser may do what every role may, and is given none.
        var member = command.Member is null ? "CURRENT_USER" : Quote(command.Member);
        var has = command.Member is null ? "current_user" : NameAsText(command.Member);
        return RunAsync(
            $"""
            DO $role$
            BEGIN
              IF NOT pg_has_role({has}, {NameAsText(command.Role)}, 'USAGE') THEN
                GRANT {Quote(command.Role)} TO {member};
              END IF;
            EXCEPTION WHEN unique_violation THEN
              NULL; -- Given in the meantime, from another database of the server.
            END
            $role$
            """,
            cancellationToken);
    }

    protected override Task GrantSchemaAsync(GrantSchemaCommand command, CancellationToken cancellationToken)
    {
        var schema = Quote(command.Schema);
        var role = Quote(command.Role);

        // What the login makes in the schema later is given as what is there now is, so
        // that nothing has to remember to give it.
        string[] Tables(string rights) =>
        [
            $"GRANT USAGE ON SCHEMA {schema} TO {role}",
            $"GRANT {rights} ON ALL TABLES IN SCHEMA {schema} TO {role}",
            $"ALTER DEFAULT PRIVILEGES IN SCHEMA {schema} GRANT {rights} ON TABLES TO {role}",
        ];

        return RunInTransactionAsync(
            command.Access switch
            {
                SqlSchemaAccess.Read => Tables("SELECT"),
                SqlSchemaAccess.Load => Tables("INSERT, UPDATE, DELETE, TRUNCATE"),
                _ => [$"GRANT USAGE, CREATE ON SCHEMA {schema} TO {role}"],
            },
            cancellationToken);
    }

    protected override Task CreateRunAsRoutineAsync(SqlRunAs runAs, CancellationToken cancellationToken)
    {
        var routine = $"{Quote(runAs.Routine)}(statement text, arguments text[])";
        var signature = $"{Quote(runAs.Routine)}(text, text[])";
        return RunInTransactionAsync(
        [
            $"CREATE OR REPLACE FUNCTION {routine} RETURNS SETOF record LANGUAGE plpgsql {RunsAsOwner} " +
            "AS $run$ BEGIN RETURN QUERY EXECUTE statement USING arguments; END $run$",
            // PostgreSQL makes a function a role's only where the role may make objects, which
            // a role that only reads may not. Such a role is let to for the moment it takes,
            // so that it stays a role that makes nothing.
            $"""
            DO $own$ BEGIN
                IF has_schema_privilege({NameAsText(runAs.Role)}, (SELECT oid FROM pg_namespace WHERE nspname = {NameAsText(runAs.Routine.Schema)}), 'CREATE') THEN
                    ALTER FUNCTION {signature} OWNER TO {Quote(runAs.Role)};
                ELSE
                    GRANT CREATE ON SCHEMA {Quote(runAs.Routine.Schema)} TO {Quote(runAs.Role)};
                    ALTER FUNCTION {signature} OWNER TO {Quote(runAs.Role)};
                    REVOKE CREATE ON SCHEMA {Quote(runAs.Routine.Schema)} FROM {Quote(runAs.Role)};
                END IF;
            END $own$
            """,

            // Using it is doing what the role may do, so it is for those who have the role.
            $"REVOKE ALL ON FUNCTION {signature} FROM PUBLIC",
        ],
        cancellationToken);
    }

    protected override Task<bool> RunAsRoutineExistsAsync(SqlRunAs runAs, CancellationToken cancellationToken) =>
        ObjectExistsAsync(runAs.Routine, SqlObjectKind.Function, cancellationToken);

    // PostgreSQL asks whoever reads a view only whether they may read the view: what the view
    // reads is asked of whom the view belongs to. So what the role was given of the relation
    // itself tells, and nothing is run, which for a view over a table of another server would
    // mean going there.
    protected override async Task<string?> GetReadRefusalAsync(
        SqlObjectName source, SqlRunAs runAs, CancellationToken cancellationToken)
    {
        var given = await ReadAsync(
            """
            SELECT has_schema_privilege(@role::name, n.oid, 'USAGE'), has_table_privilege(@role::name, c.oid, 'SELECT')
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema AND c.relname = @name
            """,
            reader => (Schema: reader.GetBoolean(0), Relation: reader.GetBoolean(1)),
            cancellationToken,
            ("role", runAs.Role),
            ("schema", source.Schema),
            ("name", source.Name));
        return given switch
        {
            [] => $"{Label(source)} does not exist.",
            [{ Schema: false }] => $"Role {runAs.Role} has not been let into schema {source.Schema}.",
            [{ Relation: false }] => $"Role {runAs.Role} has not been given {Label(source)} to read.",
            _ => null,
        };
    }

    /// <summary>
    /// The statement that runs another through the routine of a role, with the values the
    /// other names sent as they are and handed on as text.
    /// </summary>
    /// <param name="runAs">The role, and its routine.</param>
    /// <param name="statementParameter">The name of the parameter that holds the statement to run.</param>
    /// <param name="values">The values the statement names, in the order it numbers them.</param>
    /// <param name="returns">What the statement returns, as the columns of a table.</param>
    private string RunAsSql(
        SqlRunAs runAs, string statementParameter, IReadOnlyList<SqlParameterValue> values, string returns)
    {
        var arguments = string.Join(", ", values.Select(value => $"@{value.Name}::text"));
        return $"SELECT * FROM {Quote(runAs.Routine)}(@{statementParameter}, ARRAY[{arguments}]::text[]) AS read ({returns})";
    }

    /// <summary>
    /// A statement as it is run through the routine of a role: each value it names is the
    /// element of the routine's arguments that holds it, read back as the kind of value it is.
    /// </summary>
    private string ThroughRoutine(string statement, IReadOnlyList<SqlParameterValue> values)
    {
        for (var at = values.Count - 1; at >= 0; at--)
        {
            // From the last to the first, so that the name of one is never the start of another's.
            statement = statement.Replace(
                $"@{values[at].Name}",
                $"($1)[{at + 1}]::{_dialect.TypeName(values[at].Kind)}",
                StringComparison.Ordinal);
        }

        return statement;
    }

    /// <summary>A name as text in a statement. A name the model accepts holds nothing that ends the text.</summary>
    private string NameAsText(string name)
    {
        _ = Quote(name);
        return $"'{name}'";
    }
}
