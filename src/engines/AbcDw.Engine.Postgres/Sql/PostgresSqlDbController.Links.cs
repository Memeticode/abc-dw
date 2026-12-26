using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace AbcDw.Engine.Postgres;

// Links to other servers. A link to a PostgreSQL server is a foreign server of the extension
// postgres_fdw, with a user mapping for the login this controller connects as. Rows are read
// through it. What the other database says of itself in its own SQL, such as how a constraint
// is written, is asked through the same link with the extension dblink.
public sealed partial class PostgresSqlDbController
{
    protected override async Task<SqlLinkKindState> GetLinkKindStateAsync(
        SqlLinkKind kind, CancellationToken cancellationToken)
    {
        if (kind == SqlLinkKind.SqlServer)
        {
            return await GetSqlServerLinkKindStateAsync(cancellationToken);
        }

        // dblink is found by the schema it was installed in, which is where its functions are.
        var facts = (await ReadAsync(
            """
            SELECT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'postgres_fdw'),
                   EXISTS (SELECT 1 FROM pg_available_extensions WHERE name = 'postgres_fdw'),
                   COALESCE((SELECT bool_or(trusted) FROM pg_available_extension_versions
                              WHERE name = 'postgres_fdw'), false),
                   COALESCE((SELECT has_foreign_data_wrapper_privilege(oid, 'USAGE') FROM pg_foreign_data_wrapper
                              WHERE fdwname = 'postgres_fdw'), false),
                   (SELECT rolsuper FROM pg_roles WHERE rolname = current_user),
                   has_database_privilege(current_database(), 'CREATE'),
                   current_user::text,
                   quote_ident(current_user),
                   (SELECT quote_ident(n.nspname) FROM pg_extension e
                      JOIN pg_namespace n ON n.oid = e.extnamespace WHERE e.extname = 'dblink'),
                   EXISTS (SELECT 1 FROM pg_available_extensions WHERE name = 'dblink'),
                   COALESCE((SELECT bool_or(trusted) FROM pg_available_extension_versions
                              WHERE name = 'dblink'), false),
                   COALESCE((SELECT has_schema_privilege(e.extnamespace, 'USAGE') AND has_function_privilege(p.oid, 'EXECUTE')
                               FROM pg_extension e
                               JOIN pg_proc p ON p.pronamespace = e.extnamespace AND p.proname = 'dblink'
                                             AND pg_get_function_identity_arguments(p.oid) = 'text, text'
                              WHERE e.extname = 'dblink'), false)
            """,
            reader => (
                Installed: reader.GetBoolean(0),
                OnServer: reader.GetBoolean(1),
                Trusted: reader.GetBoolean(2),
                MayUse: reader.GetBoolean(3),
                Superuser: reader.GetBoolean(4),
                MayCreate: reader.GetBoolean(5),
                Login: reader.GetString(6),
                QuotedLogin: reader.GetString(7),
                AskSchema: reader.IsDBNull(8) ? null : reader.GetString(8),
                AskOnServer: reader.GetBoolean(9),
                AskTrusted: reader.GetBoolean(10),
                MayAsk: reader.GetBoolean(11)),
            cancellationToken))[0];

        const string grant = "GRANT USAGE ON FOREIGN DATA WRAPPER postgres_fdw TO";

        // An extension that is not marked as trusted is installed by a superuser only.
        var (availability, reason) = ExtensionState(
            "postgres_fdw",
            facts.Installed,
            facts.MayUse,
            facts.OnServer,
            facts.Superuser || (facts.Trusted && facts.MayCreate),
            facts.Login,
            $"{grant} {facts.QuotedLogin}",
            $"CREATE EXTENSION postgres_fdw; {grant} {facts.QuotedLogin}");
        var (definitions, definitionsReason) = ExtensionState(
            "dblink",
            facts.AskSchema is not null,
            facts.MayAsk,
            facts.AskOnServer,
            facts.Superuser || (facts.AskTrusted && facts.MayCreate),
            facts.Login,
            $"GRANT USAGE ON SCHEMA {facts.AskSchema} TO {facts.QuotedLogin}; " +
            $"GRANT EXECUTE ON FUNCTION {facts.AskSchema}.dblink(text, text) TO {facts.QuotedLogin}",
            "CREATE EXTENSION dblink");
        // postgres_fdw reads the other server in one transaction for as long as the statement
        // here runs, which sees that server as it was when the transaction first read it.
        return new SqlLinkKindState(kind, availability, reason, definitions, definitionsReason) { ReadsOneState = true };
    }

    /// <summary>
    /// Whether what an extension is needed for can be done, and why not when it cannot.
    /// </summary>
    /// <param name="extension">The extension's name.</param>
    /// <param name="installed">Whether it is installed in this database.</param>
    /// <param name="mayUse">Whether the login may use it.</param>
    /// <param name="onServer">Whether the server has it to install.</param>
    /// <param name="mayInstall">Whether the login may install it.</param>
    /// <param name="login">The login's name.</param>
    /// <param name="allow">The statements with which an administrator lets the login use it.</param>
    /// <param name="install">The statements with which an administrator installs it for the login.</param>
    /// <param name="notOnServer">What is said when the server lacks it, when that is not that it comes with PostgreSQL.</param>
    private static (SqlLinkAvailability Availability, string? Reason) ExtensionState(
        string extension,
        bool installed,
        bool mayUse,
        bool onServer,
        bool mayInstall,
        string login,
        string allow,
        string install,
        string? notOnServer = null)
    {
        if (installed)
        {
            return mayUse
                ? (SqlLinkAvailability.Available, null)
                : (SqlLinkAvailability.NotAvailable,
                    $"The extension {extension} is installed in this database, and the login {login} may not use " +
                    $"it. An administrator of the database can allow it with: {allow}");
        }

        if (!onServer)
        {
            return (SqlLinkAvailability.NotAvailable,
                notOnServer ?? $"The extension {extension}, which comes with PostgreSQL's additional modules, is not on " +
                "this database's server.");
        }

        return mayInstall
            ? (SqlLinkAvailability.CanBeEnabled, $"The extension {extension} is not installed in this database.")
            : (SqlLinkAvailability.NotAvailable,
                $"The extension {extension} is not installed in this database, and the login {login} may not " +
                $"install it. An administrator of the database can, with: {install}");
    }

    // When two connections install an extension at the same moment, the second is told that
    // it is there already, which is all that was wanted.
    protected override async Task InstallLinkKindAsync(SqlLinkKindState state, CancellationToken cancellationToken)
    {
        if (state.Kind == SqlLinkKind.SqlServer)
        {
            await TryRunAsync(
                "CREATE EXTENSION IF NOT EXISTS tds_fdw",
                e => IsError(e, PostgresErrorCodes.UniqueViolation),
                cancellationToken);
            return;
        }

        if (state.Availability == SqlLinkAvailability.CanBeEnabled)
        {
            await TryRunAsync(
                "CREATE EXTENSION IF NOT EXISTS postgres_fdw",
                e => IsError(e, PostgresErrorCodes.UniqueViolation),
                cancellationToken);
        }

        if (state.Definitions == SqlLinkAvailability.CanBeEnabled)
        {
            await TryRunAsync(
                "CREATE EXTENSION IF NOT EXISTS dblink",
                e => IsError(e, PostgresErrorCodes.UniqueViolation),
                cancellationToken);
        }
    }

    // Of the login's options only the user name is read. The password is another of them,
    // and it is left where it is.
    protected override async Task<SqlLink?> ReadLinkAsync(string name, CancellationToken cancellationToken)
    {
        var links = await ReadAsync(
            """
            SELECT (SELECT substr(option, 6) FROM unnest(server.srvoptions) AS option WHERE option LIKE 'host=%'),
                   (SELECT substr(option, 6) FROM unnest(server.srvoptions) AS option WHERE option LIKE 'port=%'),
                   (SELECT substr(option, 8) FROM unnest(server.srvoptions) AS option WHERE option LIKE 'dbname=%'),
                   (SELECT substr(option, 6) FROM pg_user_mappings mapping, unnest(mapping.umoptions) AS option
                     WHERE mapping.srvid = server.oid AND mapping.usename = current_user AND option LIKE 'user=%'),
                   (SELECT substr(option, 9) FROM unnest(server.srvoptions) AS option WHERE option LIKE 'sslmode=%')
            FROM pg_foreign_server server
            JOIN pg_foreign_data_wrapper wrapper ON wrapper.oid = server.srvfdw
            WHERE wrapper.fdwname = 'postgres_fdw' AND server.srvname = @name
            """,
            reader => new SqlLink
            {
                Name = name,
                Kind = SqlLinkKind.Postgres,
                Server = reader.IsDBNull(0) ? "" : reader.GetString(0),
                Port = !reader.IsDBNull(1) && int.TryParse(reader.GetString(1), CultureInfo.InvariantCulture, out var port)
                    ? port
                    : SqlLinkRules.DefaultPort(SqlLinkKind.Postgres),
                Database = reader.IsDBNull(2) ? "" : reader.GetString(2),
                User = reader.IsDBNull(3) ? "" : reader.GetString(3),
                Encryption = EncryptionOf(reader.IsDBNull(4) ? null : reader.GetString(4)),
            },
            cancellationToken,
            ("name", name));
        return links.FirstOrDefault() ?? await ReadSqlServerLinkAsync(name, cancellationToken);
    }

    // The settings a link is made from, the password among them, travel as the values of one
    // statement and are kept for the rest of the transaction only. The statements that make
    // or change the link read them from there, so no statement has a value in its text.
    private const string SetLinkSettingsSql =
        """
        SELECT set_config('abcdw.link_name', @name, true), set_config('abcdw.link_server', @server, true),
               set_config('abcdw.link_port', @port, true), set_config('abcdw.link_database', @database, true),
               set_config('abcdw.link_user', @user, true), set_config('abcdw.link_password', @password, true),
               set_config('abcdw.link_sslmode', @sslmode, true)
        """;

    // How a link is encrypted is the option sslmode of its server, as the library that makes
    // the connection calls it. A link that is to check the server's certificate checks it
    // against the authorities the system of this database's server trusts, which is the one
    // place certificates can be looked for without a file being put on that server by hand.
    private static string SslModeOf(SqlLinkEncryption encryption) => encryption switch
    {
        SqlLinkEncryption.Prefer => "prefer",
        SqlLinkEncryption.Require => "require",
        SqlLinkEncryption.VerifyFull => "verify-full",
        _ => throw new ArgumentOutOfRangeException(nameof(encryption), encryption, "A link is not made with this."),
    };

    // A server that says nothing is as the library has it, which is prefer. Anything this
    // model does not make, such as a link that was told never to encrypt, is read as other.
    private static SqlLinkEncryption EncryptionOf(string? sslMode) => sslMode switch
    {
        null or "prefer" => SqlLinkEncryption.Prefer,
        "require" => SqlLinkEncryption.Require,
        "verify-full" => SqlLinkEncryption.VerifyFull,
        _ => SqlLinkEncryption.Other,
    };

    // The options that say how a server's link is encrypted, written to be added to a server
    // that is being made (existing = NULL) or to change one that is there, whose options are
    // given: an option is set where the server has it, added where it has none, and the
    // place to look for authorities is dropped again from a link that no longer checks.
    private const string EncryptionOptionsSql =
        """
        CREATE OR REPLACE FUNCTION pg_temp.abcdw_link_encryption(existing text[]) RETURNS text
        LANGUAGE sql AS $options$
            SELECT CASE WHEN existing IS NULL THEN format(', sslmode %L', current_setting('abcdw.link_sslmode'))
                        WHEN EXISTS (SELECT 1 FROM unnest(existing) AS option WHERE option LIKE 'sslmode=%')
                            THEN format(', SET sslmode %L', current_setting('abcdw.link_sslmode'))
                        ELSE format(', ADD sslmode %L', current_setting('abcdw.link_sslmode')) END
                || CASE WHEN current_setting('abcdw.link_sslmode') = 'verify-full'
                            THEN CASE WHEN existing IS NULL THEN ', sslrootcert ''system'''
                                      WHEN EXISTS (SELECT 1 FROM unnest(existing) AS option WHERE option LIKE 'sslrootcert=%')
                                          THEN ', SET sslrootcert ''system'''
                                      ELSE ', ADD sslrootcert ''system''' END
                        WHEN EXISTS (SELECT 1 FROM unnest(existing) AS option WHERE option LIKE 'sslrootcert=%')
                            THEN ', DROP sslrootcert'
                        ELSE '' END
        $options$
        """;

    private const string ForgetPasswordSql = "SELECT set_config('abcdw.link_password', '', true)";

    // When the statement that carries the password fails, PostgreSQL attaches that statement
    // to the error, and would write it to its log with the password in it. So the error is
    // caught where it happens and raised again with its reason only, which leaves the
    // statement behind.
    //
    // PostgreSQL keeps the connection a link opens for as long as the session that used it
    // lasts, and AbcDw's sessions are pooled and last long. Every one of them would come to
    // hold a connection to every server it once read, and would go on using it after the
    // login's password was changed. So a link is told to close its connection when the
    // transaction that used it ends.
    private const string CreateLinkSql =
        """
        DO $abcdw$
        BEGIN
            EXECUTE format(
                'CREATE SERVER %I FOREIGN DATA WRAPPER postgres_fdw '
                    'OPTIONS (host %L, port %L, dbname %L, keep_connections ''off''%s)',
                current_setting('abcdw.link_name'), current_setting('abcdw.link_server'),
                current_setting('abcdw.link_port'), current_setting('abcdw.link_database'),
                pg_temp.abcdw_link_encryption(NULL));
            BEGIN
                EXECUTE format(
                    'CREATE USER MAPPING FOR CURRENT_USER SERVER %I OPTIONS (user %L, password %L)',
                    current_setting('abcdw.link_name'), current_setting('abcdw.link_user'),
                    current_setting('abcdw.link_password'));
            EXCEPTION WHEN OTHERS THEN
                RAISE EXCEPTION USING ERRCODE = SQLSTATE, MESSAGE = SQLERRM;
            END;
        END
        $abcdw$
        """;

    private const string ChangeLinkServerSql =
        """
        DO $abcdw$
        BEGIN
            EXECUTE format(
                'ALTER SERVER %I OPTIONS (SET host %L, SET port %L, SET dbname %L%s)',
                current_setting('abcdw.link_name'), current_setting('abcdw.link_server'),
                current_setting('abcdw.link_port'), current_setting('abcdw.link_database'),
                pg_temp.abcdw_link_encryption(
                    (SELECT srvoptions FROM pg_foreign_server WHERE srvname = current_setting('abcdw.link_name'))));
        END
        $abcdw$
        """;

    private const string ChangeLinkUserSql =
        """
        DO $abcdw$
        BEGIN
            EXECUTE format(
                'ALTER USER MAPPING FOR CURRENT_USER SERVER %I OPTIONS (SET user %L)',
                current_setting('abcdw.link_name'), current_setting('abcdw.link_user'));
        END
        $abcdw$
        """;

    private const string ChangeLinkUserAndPasswordSql =
        """
        DO $abcdw$
        BEGIN
            EXECUTE format(
                'ALTER USER MAPPING FOR CURRENT_USER SERVER %I OPTIONS (SET user %L, SET password %L)',
                current_setting('abcdw.link_name'), current_setting('abcdw.link_user'),
                current_setting('abcdw.link_password'));
        EXCEPTION WHEN OTHERS THEN
            RAISE EXCEPTION USING ERRCODE = SQLSTATE, MESSAGE = SQLERRM;
        END
        $abcdw$
        """;

    protected override async Task AddLinkAsync(SqlLink link, SqlSecret password, CancellationToken cancellationToken)
    {
        if (link.Kind == SqlLinkKind.SqlServer)
        {
            await AddSqlServerLinkAsync(link, password, cancellationToken);
            return;
        }

        await KeepValuesOutOfTheLogAsync(cancellationToken);
        await SetLinkSettingsAsync(link, password, cancellationToken);
        await RunAsync(CreateLinkSql, cancellationToken);
        await RunAsync(ForgetPasswordSql, cancellationToken);
    }

    protected override async Task ChangeLinkAsync(SqlLink link, SqlSecret? password, CancellationToken cancellationToken)
    {
        if (link.Kind == SqlLinkKind.SqlServer)
        {
            await ChangeSqlServerLinkAsync(link, password, cancellationToken);
            return;
        }

        if (password is not null)
        {
            await KeepValuesOutOfTheLogAsync(cancellationToken);
        }

        await SetLinkSettingsAsync(link, password, cancellationToken);
        await RunAsync(ChangeLinkServerSql, cancellationToken);
        await RunAsync(password is null ? ChangeLinkUserSql : ChangeLinkUserAndPasswordSql, cancellationToken);
        if (password is not null)
        {
            await RunAsync(ForgetPasswordSql, cancellationToken);
        }
    }

    /// <summary>
    /// Hands the database what a link is to be made from, for the statements that make or
    /// change it to read, and makes what writes its encryption options known to them.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The link is to check the other server's certificate, and this database's server is too
    /// old to look for authorities where its system keeps them.
    /// </exception>
    private async Task SetLinkSettingsAsync(SqlLink link, SqlSecret? password, CancellationToken cancellationToken)
    {
        if (link.Encryption is SqlLinkEncryption.VerifyFull)
        {
            var version = (await ReadAsync(
                "SELECT current_setting('server_version_num')::int, current_setting('server_version')",
                reader => (Number: reader.GetInt32(0), Text: reader.GetString(1)),
                cancellationToken))[0];
            if (version.Number < 160000)
            {
                throw new InvalidOperationException(
                    "A link can check the other server's certificate from PostgreSQL 16 on, where the certificate " +
                    $"authorities the system trusts can be used for it. This database's server is {version.Text}.");
            }
        }

        await RunAsync(SetLinkSettingsSql, SettingsOf(link, password), cancellationToken);
        await RunAsync(EncryptionOptionsSql, cancellationToken);
    }

    private static SqlParameterValue[] SettingsOf(SqlLink link, SqlSecret? password) =>
    [
        new("name", SqlDataKind.String, link.Name),
        new("server", SqlDataKind.String, link.Server),
        new("port", SqlDataKind.String, link.Port.ToString(CultureInfo.InvariantCulture)),
        new("database", SqlDataKind.String, link.Database),
        new("user", SqlDataKind.String, link.User),
        new("password", SqlDataKind.String, password?.Reveal() ?? ""),
        new("sslmode", SqlDataKind.String, SslModeOf(link.Encryption)),
    ];

    /// <summary>
    /// Makes sure that the values sent with the statements of this transaction are not written
    /// to the server's log, before a password is one of them.
    /// </summary>
    /// <remarks>
    /// A server logs those values only when it was set to log statements as they run, which
    /// it is not as it comes. A login that may turn the logging of values off does so for
    /// this transaction. A login that may not is refused when the server would log them.
    /// </remarks>
    private async Task KeepValuesOutOfTheLogAsync(CancellationToken cancellationToken)
    {
        var logging = (await ReadAsync(
            """
            SELECT has_parameter_privilege('log_parameter_max_length', 'SET'),
                   current_setting('log_parameter_max_length') <> '0'
                       AND (current_setting('log_statement') = 'all'
                            OR current_setting('log_min_duration_statement') <> '-1'
                            OR current_setting('log_min_duration_sample') <> '-1'
                            OR current_setting('log_transaction_sample_rate')::float8 > 0),
                   quote_ident(current_user)
            """,
            reader => (MayTurnOff: reader.GetBoolean(0), LogsValues: reader.GetBoolean(1), Login: reader.GetString(2)),
            cancellationToken))[0];

        if (logging.MayTurnOff)
        {
            await RunAsync("SET LOCAL log_parameter_max_length = 0", cancellationToken);
        }
        else if (logging.LogsValues)
        {
            throw new InvalidOperationException(
                "This database writes the values that are sent with statements to its log, so the password would " +
                "be written there. An administrator of the database can let this login keep it out, with: " +
                $"GRANT SET ON PARAMETER log_parameter_max_length TO {logging.Login}");
        }
    }

    // The login that made the link owns it, and so may drop the mappings other logins were
    // given on it. A server of another extension that happens to have the name is left alone.
    protected override Task<bool> TryRemoveLinkAsync(string name, CancellationToken cancellationToken)
    {
        var link = Quote(name);
        return TryRunAsync(
            $"""
            DO $abcdw$
            DECLARE
                mapping record;
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM pg_foreign_server server
                    JOIN pg_foreign_data_wrapper wrapper ON wrapper.oid = server.srvfdw
                    WHERE wrapper.fdwname IN ('postgres_fdw', '{TdsWrapper}') AND server.srvname = '{name}')
                THEN
                    FOR mapping IN SELECT umuser, usename FROM pg_user_mappings WHERE srvname = '{name}' LOOP
                        EXECUTE format(
                            'DROP USER MAPPING FOR %s SERVER {link}',
                            CASE WHEN mapping.umuser = 0 THEN 'PUBLIC' ELSE quote_ident(mapping.usename) END);
                    END LOOP;
                    DROP SERVER {link} RESTRICT;
                END IF;
            END
            $abcdw$
            """,
            e => IsError(e, PostgresErrorCodes.DependentObjectsStillExist),
            cancellationToken);
    }

    private const string ProbeSavepoint = "abcdw_probe";

    // Whatever the other server says is caught where it is said and kept as text, so that
    // the reason reaches the caller whole. A server that takes too long is the one thing
    // that cannot be caught there: the statement is stopped, and that is reported from here.
    private const string ProbeSql =
        """
        DO $abcdw$
        DECLARE
            state text;
            reason text;
            detail text;
        BEGIN
            PERFORM set_config('abcdw.probe_version',
                (SELECT setting FROM pg_temp.abcdw_probe_settings WHERE name = 'server_version'), true);
            PERFORM set_config('abcdw.probe_databases',
                (SELECT COALESCE(json_agg(datname), '[]')::text FROM pg_temp.abcdw_probe_databases
                  WHERE NOT datistemplate AND datallowconn), true);
            PERFORM set_config('abcdw.probe_state', '', true);
        EXCEPTION WHEN OTHERS THEN
            GET STACKED DIAGNOSTICS state = RETURNED_SQLSTATE, reason = MESSAGE_TEXT, detail = PG_EXCEPTION_DETAIL;
            PERFORM set_config('abcdw.probe_state', state, true);
            PERFORM set_config('abcdw.probe_reason', reason, true);
            PERFORM set_config('abcdw.probe_detail', COALESCE(detail, ''), true);
        END
        $abcdw$
        """;

    protected override async Task<SqlLinkTest> ReachThroughLinkAsync(SqlLink link, CancellationToken cancellationToken)
    {
        if (link.Kind == SqlLinkKind.SqlServer)
        {
            return await ReachSqlServerAsync(link, cancellationToken);
        }

        var transaction = BatchTransaction!;
        var server = Quote(link.Name);

        // Everything the probe makes is undone with the savepoint, whatever it finds.
        await SaveAsync(transaction, ProbeSavepoint, cancellationToken);
        SqlLinkTest found;
        try
        {
            string[] probe =
            [
                $"SET LOCAL statement_timeout = '{SqlLinkTest.TimeoutSeconds}s'",
                $"""
                CREATE FOREIGN TABLE pg_temp.abcdw_probe_settings (name text, setting text)
                SERVER {server} OPTIONS (schema_name 'pg_catalog', table_name 'pg_settings')
                """,
                $"""
                CREATE FOREIGN TABLE pg_temp.abcdw_probe_databases (datname text, datistemplate boolean, datallowconn boolean)
                SERVER {server} OPTIONS (schema_name 'pg_catalog', table_name 'pg_database')
                """,
                ProbeSql,
            ];
            foreach (var sql in probe)
            {
                await using var command = CreateCommand(BatchConnection!, transaction, sql);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            var answer = (await ReadAsync(
                """
                SELECT current_setting('abcdw.probe_state'), current_setting('abcdw.probe_version', true),
                       current_setting('abcdw.probe_databases', true), current_setting('abcdw.probe_reason', true),
                       current_setting('abcdw.probe_detail', true)
                """,
                reader => (
                    State: reader.GetString(0),
                    Version: reader.IsDBNull(1) ? "" : reader.GetString(1),
                    Databases: reader.IsDBNull(2) ? "[]" : reader.GetString(2),
                    Reason: reader.IsDBNull(3) ? "" : reader.GetString(3),
                    Detail: reader.IsDBNull(4) ? "" : reader.GetString(4)),
                cancellationToken))[0];

            if (answer.State.Length > 0)
            {
                found = new SqlLinkTest(null, [], ReasonOf(answer.State, answer.Reason, answer.Detail));
            }
            else
            {
                var databases = JsonSerializer.Deserialize<string[]>(answer.Databases) ?? [];
                found = new SqlLinkTest(answer.Version, databases.Order(StringComparer.Ordinal).ToArray(), null);
            }
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.QueryCanceled)
        {
            found = new SqlLinkTest(
                null, [], $"The other server did not answer within {SqlLinkTest.TimeoutSeconds} seconds.");
        }
        catch (PostgresException error)
        {
            found = new SqlLinkTest(null, [], OnOneLine(error.MessageText));
        }

        // Any other failure is passed on as it is: the transaction cannot go on after it.
        await RollbackToAsync(transaction, ProbeSavepoint, cancellationToken);
        return found;
    }

    /// <summary>
    /// Why the other server was not reached, in the database's words. When a connection fails,
    /// the message only names the link and the reason is in the detail.
    /// </summary>
    private static string ReasonOf(string sqlState, string reason, string detail)
    {
        if (detail.Length == 0)
        {
            return OnOneLine(reason);
        }

        return OnOneLine(sqlState.StartsWith("08", StringComparison.Ordinal) ? detail : $"{reason}: {detail}");
    }

    private static string OnOneLine(string text) => Regex.Replace(text, @"\s+", " ").Trim();
}
