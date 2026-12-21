using Microsoft.Data.SqlClient;
using static AbcDw.Engine.SqlServer.SqlServerSqlDialect;

namespace AbcDw.Engine.SqlServer;

// Roles, and running statements as one.
//
// A role belongs to one database. SQL Server runs a statement as a user and never as a role,
// so a role that statements are run as has a user of its own, which nobody signs in as and
// which has the role and nothing else.
//
// What runs as that user is a stored procedure that is declared to. SQL Server ends that
// switch itself when the procedure ends, however it ends. A switch that a statement makes
// for itself lasts until it is undone: an error or a statement that was stopped leaves the
// connection as the user, and it goes back to the pool that way.
//
// Being the user is not enough to hold a view to what the role may read. Where a view and
// what it reads have the same owner, SQL Server does not ask whether whoever reads the view
// may read that. So a view that is read as a role also belongs to the role: see
// CreateOrReplaceViewAsync.
public sealed partial class SqlServerSqlDbController
{
    /// <summary>What the name of a role's user starts with, before the name of the role.</summary>
    private const string RunAsUserPrefix = "run_as_";

    /// <summary>The temporary table the values of a statement are handed to a role's routine in.</summary>
    private const string RunAsArguments = "#abcdw_arguments";

    /// <summary>The user that statements are run as for a role, which <see cref="CreateRunAsRoutineAsync"/> makes.</summary>
    private static string RunAsUser(string role) => $"{RunAsUserPrefix}{role}";

    /// <summary>The role a user of that name runs statements as, or the name itself for any other user.</summary>
    private static string RoleOf(string user) =>
        user.StartsWith(RunAsUserPrefix, StringComparison.Ordinal) ? user[RunAsUserPrefix.Length..] : user;

    protected override async Task<bool> RoleExistsAsync(string role, CancellationToken cancellationToken) =>
        (await ReadAsync(
            "SELECT 1 FROM sys.database_principals WHERE name = @role AND type = 'R'",
            reader => reader.GetInt32(0),
            cancellationToken,
            ("role", role))).Count > 0;

    protected override Task CreateRoleAsync(string role, CancellationToken cancellationToken) =>
        RunAsync($"IF DATABASE_PRINCIPAL_ID(N'{Unquoted(role)}') IS NULL CREATE ROLE {Quote(role)}", cancellationToken);

    protected override Task GrantRoleAsync(GrantRoleCommand command, CancellationToken cancellationToken)
    {
        var role = Quote(command.Role);
        if (command.Member is { } member)
        {
            // Adding a member that is one already does nothing.
            return RunAsync($"ALTER ROLE {role} ADD MEMBER {Quote(member)}", cancellationToken);
        }

        // The login is a user of the database, whose name is not known here. The owner of the
        // database, and a system administrator, who is taken for the owner, may do whatever any
        // role may and cannot be given one. A login that is let in as one of a group has no
        // user of its own to give the role to.
        return RunAsync(
            $"""
            IF USER_NAME() <> N'dbo' AND DATABASE_PRINCIPAL_ID(USER_NAME()) IS NOT NULL AND IS_ROLEMEMBER(N'{Unquoted(command.Role)}') = 0
            BEGIN
                DECLARE @give nvarchar(400) = N'ALTER ROLE {role} ADD MEMBER ' + QUOTENAME(USER_NAME());
                EXEC (@give);
            END
            """,
            cancellationToken);
    }

    protected override Task GrantSchemaAsync(GrantSchemaCommand command, CancellationToken cancellationToken)
    {
        var schema = Quote(command.Schema);
        var role = Quote(command.Role);

        // What is given on a schema holds for what the schema holds now and for what is made
        // in it later.
        return command.Access switch
        {
            SqlSchemaAccess.Read => RunAsync($"GRANT SELECT ON SCHEMA::{schema} TO {role}", cancellationToken),

            // Emptying a table at once is not among them: SQL Server gives that only with
            // the right to change the table itself.
            SqlSchemaAccess.Load => RunAsync($"GRANT INSERT, UPDATE, DELETE ON SCHEMA::{schema} TO {role}", cancellationToken),

            // An object of any schema can be made a role's, without the role being given
            // anything there first.
            _ => Task.CompletedTask,
        };
    }

    protected override async Task CreateRunAsRoutineAsync(SqlRunAs runAs, CancellationToken cancellationToken)
    {
        var user = RunAsUser(runAs.Role);
        var routine = Quote(runAs.Routine);

        // Once links to a SQL Server are enabled, the user is tied to a login nobody signs in
        // with, which a user made anew is too: see SqlServerSqlDbController.Links.
        var login = LoginOf(await DatabaseNameAsync(cancellationToken), runAs.Role);
        await RunInTransactionAsync(
        [
            $"""
            IF DATABASE_PRINCIPAL_ID(N'{Unquoted(user)}') IS NULL
                IF SUSER_ID({Literal(login)}) IS NULL CREATE USER {Quote(user)} WITHOUT LOGIN
                ELSE CREATE USER {Quote(user)} FOR LOGIN {Bracketed(login)}
            """,
            $"ALTER ROLE {Quote(runAs.Role)} ADD MEMBER {Quote(user)}",
            $"CREATE OR ALTER PROCEDURE {routine} @statement nvarchar(max) WITH EXECUTE AS N'{Unquoted(user)}'" +
            $"{BodyStart}EXEC sys.sp_executesql @statement;",
            SignSql(runAs.Routine),

            // Using it is doing what the role may do, so it is for those who have the role.
            $"GRANT EXECUTE ON OBJECT::{routine} TO {Quote(runAs.Role)}",
        ],
        cancellationToken);
    }

    protected override Task<bool> RunAsRoutineExistsAsync(SqlRunAs runAs, CancellationToken cancellationToken) =>
        ObjectExistsAsync(runAs.Routine, ProcedureTypes, cancellationToken);

    // SQL Server asks whoever reads a view about everything the view reads that has another
    // owner than the view, down to a table of another database. Only SQL Server can tell how
    // that comes out, so it is asked: the role's user is made to read no row of the source,
    // for which SQL Server checks everything it would check for a row.
    protected override async Task<string?> GetReadRefusalAsync(
        SqlObjectName source, SqlRunAs runAs, CancellationToken cancellationToken)
    {
        var (sql, values) = ThroughRoutine(runAs, $"SELECT TOP (0) 1 AS nothing FROM {Quote(source)}", []);
        try
        {
            await ReadAsync(sql, _ => 0, cancellationToken, values.Select(value => (value.Name, value.Value)).ToArray());
            return null;
        }
        catch (SqlException refused) when (
            refused.Class <= StatementIsWrongClass && !IsTimeout(refused) && !IsDeadlock(refused))
        {
            // An error of such a class says the statement is at fault, as one is that reads
            // what it may not: above it, the server or the connection is. The first error is
            // the refusal, and more can follow it, about what the refusal ended.
            return refused.Errors[0].Message;
        }
    }

    /// <summary>
    /// The statement that runs another through the routine of a role, and the values to send
    /// with it: those the other names, and the other itself.
    /// </summary>
    /// <remarks>
    /// The routine takes a statement and nothing else, so the values the statement names are
    /// handed over in a temporary table, which the statement finds because the routine runs on
    /// the same connection. There each value keeps the type it was sent with, and the
    /// statement takes it back as a variable of the name it had, so the statement itself is
    /// run as it was written.
    /// </remarks>
    private (string Sql, IReadOnlyList<SqlParameterValue> Values) ThroughRoutine(
        SqlRunAs runAs, string statement, IReadOnlyList<SqlParameterValue> values)
    {
        const string statementParameter = "abcdw_statement";
        var run = $"EXEC {Quote(runAs.Routine)} @statement = @{statementParameter};";
        if (values.Count == 0)
        {
            return (run, [new SqlParameterValue(statementParameter, SqlDataKind.String, statement)]);
        }

        var handed = string.Join(", ", values.Select(value => $"@{value.Name} AS {Quote(value.Name)}"));
        var declared = string.Join(", ", values.Select(value => $"@{value.Name} {VariableType(value)}"));
        var taken = string.Join(", ", values.Select(value => $"@{value.Name} = {Quote(value.Name)}"));

        // A table that an earlier statement left behind, because it failed, is dropped first.
        return (
            $"""
            DROP TABLE IF EXISTS {RunAsArguments};
            SELECT {handed} INTO {RunAsArguments};
            {run}
            DROP TABLE {RunAsArguments};
            """,
            [
                .. values,
                new SqlParameterValue(
                    statementParameter,
                    SqlDataKind.String,
                    $"DECLARE {declared};\nSELECT {taken} FROM {RunAsArguments};\n{statement}"),
            ]);
    }

    /// <summary>The type of the variable a statement takes a value back as, which loses nothing of the value.</summary>
    private static string VariableType(SqlParameterValue value) => value switch
    {
        // A number is sent with the decimal places it has, however many.
        { Kind: SqlDataKind.Decimal, Value: decimal number } => $"decimal(38, {number.Scale})",

        // JSON is sent as text, and so is a shape.
        { Kind: SqlDataKind.JSON or SqlDataKind.Geography or SqlDataKind.Geometry } => TypeName(SqlDataKind.String),
        _ => TypeName(value.Kind),
    };
}
