using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using static AbcDw.Engine.SqlServer.SqlServerSqlDialect;

namespace AbcDw.Engine.SqlServer;

// Links to other servers. SQL Server reaches another SQL Server through a linked server, and
// can make no link to a PostgreSQL server.
//
// What SQL Server asks of a linked server decides most of what is here:
//
// - A linked server is the whole server's, and is made, changed, and dropped outside every
//   transaction: SQL Server refuses to do any of it inside one. So it is made at once, on a
//   connection of its own, and dropped again when the batch it was made in is undone; it is
//   changed and dropped only once the batch is kept. What a link is to this database (which
//   linked server, and which database there) is a property of the database, which is kept or
//   undone with the batch like everything else.
// - Anything that goes wrong through a linked server undoes the whole transaction it happened
//   in, and that cannot be caught. So what AbcDw asks of the other server (whether it answers,
//   what it holds, a page of rows) is asked on a connection of its own.
// - Only a system administrator may use a linked server that is told how to connect, so one
//   is told nothing, and it connects as such a linked server does: always encrypted, with the
//   other server's certificate checked.
// - A linked server keeps the password of a login, and nobody can read it back. So the link of
//   a source is the link of its connection under another name, with the source's database.
// - The SQL of a transformation runs as the engineer's user, which SQL Server lets through a
//   linked server only as a login, with a signature it trusts. So once links to a SQL Server
//   are enabled, that user is tied to a login nobody signs in with, every procedure that runs
//   as it is signed with a certificate this database keeps, and the server trusts that
//   certificate. A linked server signs that login in to the other server as the connection's.
public sealed partial class SqlServerSqlDbController
{
    /// <summary>What the name of the database property that says what a link is starts with.</summary>
    private const string LinkPropertyPrefix = "abcdw.link.";

    /// <summary>The certificate the procedures that run as a role are signed with.</summary>
    private const string SigningCertificate = "abcdw_run_as";

    /// <summary>How many seconds AbcDw gives the other server to answer one of its questions.</summary>
    private const int LinkReadSeconds = 30;

    /// <summary>The longest password a linked server keeps for a login.</summary>
    private const int MaxLinkPasswordLength = 128;

    private string? _databaseName;

    /// <summary>The name of this database, which the names of what it keeps on the whole server start with.</summary>
    private async Task<string> DatabaseNameAsync(CancellationToken cancellationToken) =>
        _databaseName ??= (await ReadAsync("SELECT DB_NAME()", reader => reader.GetString(0), cancellationToken))[0];

    /// <summary>The linked server that is made for a link of that name, which belongs to this database.</summary>
    private static string LinkedServerOf(string database, string link) => $"{database}.{link}";

    /// <summary>The login nobody signs in with that the user of a role is tied to.</summary>
    private static string LoginOf(string database, string role) => $"{database}.{RunAsUser(role)}";

    /// <summary>The login on the whole server that stands for the certificate of this database.</summary>
    private static string CertificateLoginOf(string database) => $"{database}.{SigningCertificate}";

    /// <summary>A name as T-SQL writes it, whatever it holds.</summary>
    private static string Bracketed(string name) => $"[{name.Replace("]", "]]")}]";

    /// <summary>Text as a literal of T-SQL.</summary>
    private static string Literal(string text) => $"N'{text.Replace("'", "''")}'";

    // The kind

    protected override async Task<SqlLinkKindState> GetLinkKindStateAsync(SqlLinkKind kind, CancellationToken cancellationToken)
    {
        if (kind != SqlLinkKind.SqlServer)
        {
            var reason = $"A database on SQL Server cannot make a link to {SqlLinkRules.Describe(kind)}.";
            return new SqlLinkKindState(kind, SqlLinkAvailability.NotAvailable, reason, SqlLinkAvailability.NotAvailable, reason);
        }

        var (availability, why) = await SqlServerLinkStateAsync(cancellationToken);
        return new SqlLinkKindState(
            kind,
            availability,
            why,
            SqlLinkAvailability.NotAvailable,
            "AbcDw does not read the constraints and indexes of tables on another SQL Server yet.")
        {
            Encryptions = [SqlLinkEncryption.VerifyFull],
            EncryptionNote =
                "SQL Server lets only a system administrator use a linked server that is told how to connect, and the " +
                "SQL of transformations is never run as one. So a linked server connects as it does when it is told " +
                "nothing: always encrypted, and with the other server's certificate checked. That certificate has to " +
                "be issued by an authority that the system of this database's server trusts.",
        };
    }

    /// <summary>What is in place in this database and on the server for links to a SQL Server.</summary>
    private sealed record LinkFacts(
        bool MayLink,
        bool MayMakeLogins,
        bool MayTrust,
        string Login,
        string Database,
        bool IsSetUp,
        bool HasLogin,
        bool UserIsTied,
        bool HasCertificate,
        int Unsigned)
    {
        /// <summary>Whether everything this database itself keeps is in place.</summary>
        public bool IsReadyHere => HasLogin && UserIsTied && HasCertificate && Unsigned == 0;
    }

    private async Task<LinkFacts> ReadLinkFactsAsync(CancellationToken cancellationToken)
    {
        var database = await DatabaseNameAsync(cancellationToken);
        var user = RunAsUser(AbcDwRoles.Engineer);
        return (await ReadAsync(
            """
            SELECT CAST(HAS_PERMS_BY_NAME(NULL, NULL, 'ALTER ANY LINKED SERVER') AS bit),
                   CAST(HAS_PERMS_BY_NAME(NULL, NULL, 'ALTER ANY LOGIN') AS bit),
                   CAST(HAS_PERMS_BY_NAME(NULL, NULL, 'CONTROL SERVER') AS bit),
                   SUSER_SNAME(),
                   CAST(CASE WHEN OBJECT_ID(@routine, 'P') IS NULL THEN 0 ELSE 1 END AS bit),
                   CAST(CASE WHEN SUSER_ID(@login) IS NULL THEN 0 ELSE 1 END AS bit),
                   CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.database_principals p
                                          WHERE p.name = @user AND p.sid = SUSER_SID(@login)) THEN 1 ELSE 0 END AS bit),
                   CAST(CASE WHEN CERT_ID(@certificate) IS NULL THEN 0 ELSE 1 END AS bit),
                   (SELECT COUNT(*) FROM sys.sql_modules m
                     WHERE m.execute_as_principal_id = DATABASE_PRINCIPAL_ID(@user)
                       AND NOT EXISTS (SELECT 1 FROM sys.crypt_properties c
                                       JOIN sys.certificates k ON k.thumbprint = c.thumbprint
                                       WHERE c.major_id = m.object_id AND k.name = @certificate))
            """,
            reader => new LinkFacts(
                reader.GetBoolean(0),
                reader.GetBoolean(1),
                reader.GetBoolean(2),
                reader.GetString(3),
                database,
                reader.GetBoolean(4),
                reader.GetBoolean(5),
                reader.GetBoolean(6),
                reader.GetBoolean(7),
                reader.GetInt32(8)),
            cancellationToken,
            ("routine", $"{Quote(AbcDwRoles.UserSql.Routine)}"),
            ("login", LoginOf(database, AbcDwRoles.Engineer)),
            ("user", user),
            ("certificate", SigningCertificate)))[0];
    }

    /// <summary>
    /// Whether the server trusts what the engineer's procedures are signed with: asked of the
    /// engineer's own routine, which has the rights of that signature while it runs.
    /// </summary>
    private async Task<bool> IsTrustedAsync(CancellationToken cancellationToken) =>
        (await ReadAsync(
            $"EXEC {Quote(AbcDwRoles.UserSql.Routine)} @statement = N'SELECT HAS_PERMS_BY_NAME(NULL, NULL, ''AUTHENTICATE SERVER'')'",
            reader => reader.GetInt32(0),
            cancellationToken))[0] == 1;

    private async Task<(SqlLinkAvailability Availability, string? Reason)> SqlServerLinkStateAsync(
        CancellationToken cancellationToken)
    {
        var facts = await ReadLinkFactsAsync(cancellationToken);
        if (!facts.IsSetUp)
        {
            return (SqlLinkAvailability.NotAvailable,
                "This database is not set up yet. Links to a SQL Server are enabled once it is, under Engine.");
        }

        if (!facts.MayLink || !facts.MayMakeLogins)
        {
            var login = Bracketed(facts.Login);
            return (SqlLinkAvailability.NotAvailable,
                $"A link to a SQL Server is a linked server, which signs in with logins of this server, and the login " +
                $"{facts.Login} may not make either. An administrator of the server can allow it with: " +
                $"GRANT ALTER ANY LINKED SERVER TO {login}; GRANT ALTER ANY LOGIN TO {login}");
        }

        if (!facts.IsReadyHere)
        {
            return (SqlLinkAvailability.CanBeEnabled,
                "This database does not run the SQL of transformations as a login of its own yet, which reading " +
                "through a linked server needs." +
                (facts.MayTrust ? "" : " Once it does, an administrator of the server has one step to take, which is shown here then."));
        }

        if (await IsTrustedAsync(cancellationToken))
        {
            return (SqlLinkAvailability.Available, null);
        }

        const string untrusted =
            "The server does not trust the certificate this database signs the engineer's procedures with yet, so the " +
            "SQL of transformations cannot read through a linked server.";
        return facts.MayTrust
            ? (SqlLinkAvailability.CanBeEnabled, untrusted)
            : (SqlLinkAvailability.NotAvailable,
                $"{untrusted} An administrator of the server can trust it with: {TrustSql(facts.Database)}");
    }

    /// <summary>
    /// What makes the server trust the certificate this database signs with: a copy of it in
    /// master, a login made from that copy, and the right of that login to vouch for whoever a
    /// signed procedure runs as, on the whole server. It runs from this database, which has the
    /// certificate to copy.
    /// </summary>
    private static string TrustSql(string database)
    {
        // The name of the copy is written inside a literal, so its quotes are doubled there.
        var copy = Bracketed(CertificateLoginOf(database)).Replace("'", "''");
        return
            $"USE {Bracketed(database)}; DECLARE @certificate nvarchar(max) = " +
            $"CONVERT(nvarchar(max), CERTENCODED(CERT_ID(N'{SigningCertificate}')), 1); " +
            $"EXEC (N'USE master; CREATE CERTIFICATE {copy} FROM BINARY = ' + @certificate + N'; " +
            $"CREATE LOGIN {copy} FROM CERTIFICATE {copy}; GRANT AUTHENTICATE SERVER TO {copy};');";
    }

    protected override async Task InstallLinkKindAsync(SqlLinkKindState state, CancellationToken cancellationToken)
    {
        var facts = await ReadLinkFactsAsync(cancellationToken);
        var user = RunAsUser(AbcDwRoles.Engineer);
        var login = LoginOf(facts.Database, AbcDwRoles.Engineer);

        // A login nobody signs in with: its password is made on the server and is never seen.
        if (!facts.HasLogin)
        {
            await RunAsync(
                $"""
                DECLARE @password nvarchar(100) = CONVERT(nvarchar(36), NEWID()) + N'Aa1!';
                EXEC (N'CREATE LOGIN {Bracketed(login).Replace("'", "''")} WITH PASSWORD = ''' + @password + N''', CHECK_POLICY = OFF; ' +
                      N'ALTER LOGIN {Bracketed(login).Replace("'", "''")} DISABLE;');
                """,
                cancellationToken);
        }

        // The key that keeps the certificate's private key, which the server itself opens.
        await RunAsync(
            """
            IF NOT EXISTS (SELECT 1 FROM sys.symmetric_keys WHERE name = N'##MS_DatabaseMasterKey##')
            BEGIN
                DECLARE @password nvarchar(100) = CONVERT(nvarchar(36), NEWID()) + N'Aa1!';
                EXEC (N'CREATE MASTER KEY ENCRYPTION BY PASSWORD = ''' + @password + N'''');
            END
            """,
            cancellationToken);
        if (!facts.HasCertificate)
        {
            await RunAsync(
                $"CREATE CERTIFICATE {Bracketed(SigningCertificate)} WITH SUBJECT = N'AbcDw runs SQL as the engineer', " +
                "EXPIRY_DATE = '99991231'",
                cancellationToken);
        }

        // A user cannot be tied to a login once it was made without one, and cannot be dropped
        // while procedures run as it. So it is renamed, a new one is made under its name, each
        // such procedure is made again to run as the new one, and the old one is dropped.
        if (!facts.UserIsTied)
        {
            var replaced = $"{user}_replaced";
            await RunAsync(
                $"""
                ALTER USER {Bracketed(user)} WITH NAME = {Bracketed(replaced)};
                CREATE USER {Bracketed(user)} FOR LOGIN {Bracketed(login)};
                ALTER ROLE {Bracketed(AbcDwRoles.Engineer)} ADD MEMBER {Bracketed(user)};
                DECLARE @definition nvarchar(max);
                DECLARE modules CURSOR LOCAL FAST_FORWARD FOR
                    SELECT definition FROM sys.sql_modules WHERE execute_as_principal_id = DATABASE_PRINCIPAL_ID({Literal(replaced)});
                OPEN modules;
                FETCH NEXT FROM modules INTO @definition;
                WHILE @@FETCH_STATUS = 0
                BEGIN
                    SET @definition = STUFF(@definition, 1, CHARINDEX(N'PROCEDURE', @definition) - 1, N'ALTER ');
                    EXEC (@definition);
                    FETCH NEXT FROM modules INTO @definition;
                END
                CLOSE modules;
                DEALLOCATE modules;
                DROP USER {Bracketed(replaced)};
                """,
                cancellationToken);
        }

        await RunAsync(
            $"""
            DECLARE @module nvarchar(600);
            DECLARE modules CURSOR LOCAL FAST_FORWARD FOR
                SELECT QUOTENAME(OBJECT_SCHEMA_NAME(m.object_id)) + N'.' + QUOTENAME(OBJECT_NAME(m.object_id))
                FROM sys.sql_modules m
                WHERE m.execute_as_principal_id = DATABASE_PRINCIPAL_ID({Literal(user)})
                  AND NOT EXISTS (SELECT 1 FROM sys.crypt_properties c JOIN sys.certificates k ON k.thumbprint = c.thumbprint
                                  WHERE c.major_id = m.object_id AND k.name = {Literal(SigningCertificate)});
            OPEN modules;
            FETCH NEXT FROM modules INTO @module;
            WHILE @@FETCH_STATUS = 0
            BEGIN
                EXEC (N'ADD SIGNATURE TO ' + @module + N' BY CERTIFICATE {Bracketed(SigningCertificate)}');
                FETCH NEXT FROM modules INTO @module;
            END
            CLOSE modules;
            DEALLOCATE modules;
            """,
            cancellationToken);

        if (facts.MayTrust && !await IsTrustedAsync(cancellationToken))
        {
            await RunAsync(TrustSql(facts.Database), cancellationToken);
        }
    }

    /// <summary>
    /// The statement that signs a procedure that runs as a role, once this database signs
    /// them: making or changing a procedure takes its signature away.
    /// </summary>
    private string SignSql(SqlObjectName procedure) =>
        $"IF CERT_ID(N'{SigningCertificate}') IS NOT NULL " +
        $"ADD SIGNATURE TO {Quote(procedure)} BY CERTIFICATE {Bracketed(SigningCertificate)}";

    // The link

    /// <summary>What this database keeps of a link: the linked server it reads through, and the database there.</summary>
    private sealed record LinkRecord(string Server, string Database);

    private async Task<LinkRecord?> ReadLinkRecordAsync(string name, CancellationToken cancellationToken)
    {
        var values = await ReadAsync(
            "SELECT CAST(value AS nvarchar(4000)) FROM sys.extended_properties WITH (NOLOCK) WHERE class = 0 AND name = @name",
            reader => reader.IsDBNull(0) ? null : reader.GetString(0),
            cancellationToken,
            ("name", LinkPropertyPrefix + name));
        return values.FirstOrDefault() is { } json ? JsonSerializer.Deserialize<LinkRecord>(json) : null;
    }

    private async Task<List<(string Name, LinkRecord Record)>> ReadLinkRecordsAsync(CancellationToken cancellationToken)
    {
        var values = await ReadAsync(
            "SELECT name, CAST(value AS nvarchar(4000)) FROM sys.extended_properties WITH (NOLOCK) " +
            "WHERE class = 0 AND name LIKE @prefix",
            reader => (Name: reader.GetString(0)[LinkPropertyPrefix.Length..], Json: reader.GetString(1)),
            cancellationToken,
            ("prefix", LinkPropertyPrefix + "%"));
        return values.Select(each => (each.Name, JsonSerializer.Deserialize<LinkRecord>(each.Json)!)).ToList();
    }

    private Task KeepLinkRecordAsync(string name, LinkRecord record, bool exists, CancellationToken cancellationToken) =>
        RunAsync(
            $"EXEC sys.{(exists ? "sp_updateextendedproperty" : "sp_addextendedproperty")} @name = @name, @value = @value",
            [
                new("name", SqlDataKind.String, LinkPropertyPrefix + name),
                new("value", SqlDataKind.String, JsonSerializer.Serialize(record)),
            ],
            cancellationToken);

    protected override async Task<SqlLink?> ReadLinkAsync(string name, CancellationToken cancellationToken)
    {
        if (await ReadLinkRecordAsync(name, cancellationToken) is not { } record)
        {
            return null;
        }

        var servers = await ReadAsync(
            """
            SELECT s.data_source, s.provider_string,
                   (SELECT l.remote_name FROM sys.linked_logins l
                     WHERE l.server_id = s.server_id AND l.local_principal_id = SUSER_ID())
            FROM sys.servers s
            WHERE s.name = @server AND s.is_linked = 1
            """,
            reader => (
                Source: reader.IsDBNull(0) ? "" : reader.GetString(0),
                Settings: reader.IsDBNull(1) ? null : reader.GetString(1),
                User: reader.IsDBNull(2) ? "" : reader.GetString(2)),
            cancellationToken,
            ("server", record.Server));
        if (servers.Count == 0)
        {
            return null;
        }

        var (host, port) = HostAndPortOf(servers[0].Source);
        return new SqlLink
        {
            Name = name,
            Kind = SqlLinkKind.SqlServer,
            Server = host,
            Port = port,
            Database = record.Database,
            User = servers[0].User,

            // A linked server that is told how to connect was given that by other means.
            Encryption = servers[0].Settings is null ? SqlLinkEncryption.VerifyFull : SqlLinkEncryption.Other,
        };
    }

    /// <summary>Where a linked server goes, as its network name says it: a host, and a port after a comma.</summary>
    private static (string Host, int Port) HostAndPortOf(string source)
    {
        var comma = source.LastIndexOf(',');
        return comma > 0 && int.TryParse(source[(comma + 1)..], CultureInfo.InvariantCulture, out var port)
            ? (source[..comma], port)
            : (source, SqlLinkRules.DefaultPort(SqlLinkKind.SqlServer));
    }

    private static string NetworkNameOf(SqlLink link) => $"{link.Server},{link.Port.ToString(CultureInfo.InvariantCulture)}";

    // The linked server is told nothing of how to connect, as a linked server of the product
    // SQL Server is, whose network name is set apart from its name. It calls no procedure
    // there, and nobody but AbcDw's login and the engineer's signs in through it.
    private const string MakeLinkedServerSql =
        """
        EXEC sys.sp_addlinkedserver @server = @server, @srvproduct = N'SQL Server';
        EXEC sys.sp_setnetname @server, @network;
        EXEC sys.sp_serveroption @server, N'rpc', N'false';
        EXEC sys.sp_serveroption @server, N'rpc out', N'false';
        EXEC sys.sp_serveroption @server, N'connect timeout', N'10';
        EXEC sys.sp_droplinkedsrvlogin @rmtsrvname = @server, @locallogin = NULL;
        """;

    private const string SignInSql =
        """
        DECLARE @me sysname = SUSER_SNAME();
        EXEC sys.sp_addlinkedsrvlogin @rmtsrvname = @server, @useself = N'FALSE', @locallogin = @me,
             @rmtuser = @user, @rmtpassword = @password;
        IF SUSER_ID(@engineer) IS NOT NULL
            EXEC sys.sp_addlinkedsrvlogin @rmtsrvname = @server, @useself = N'FALSE', @locallogin = @engineer,
                 @rmtuser = @user, @rmtpassword = @password;
        """;

    protected override async Task AddLinkAsync(SqlLink link, SqlSecret password, CancellationToken cancellationToken)
    {
        CheckLinkPassword(password);
        var database = await DatabaseNameAsync(cancellationToken);
        var server = LinkedServerOf(database, link.Name);
        if ((await ReadAsync(
                "SELECT 1 FROM sys.servers WHERE name = @server", reader => reader.GetInt32(0), cancellationToken,
                ("server", server))).Count > 0)
        {
            throw new InvalidOperationException(
                $"The server already has a linked server named {server}, which AbcDw did not make for this link.");
        }

        var engineer = LoginOf(database, AbcDwRoles.Engineer);
        await OnItsOwnAsync(
            MakeLinkedServerSql + SignInSql,
            [
                new("server", SqlDataKind.String, server),
                new("network", SqlDataKind.String, NetworkNameOf(link)),
                new("user", SqlDataKind.String, link.User),
                new("password", SqlDataKind.String, password.Reveal()),
                new("engineer", SqlDataKind.String, engineer),
            ],
            cancellationToken);
        Record($"EXEC sys.sp_addlinkedserver @server = {Literal(server)}, @srvproduct = N'SQL Server'");
        Record($"EXEC sys.sp_setnetname {Literal(server)}, {Literal(NetworkNameOf(link))}");
        Record(
            $"EXEC sys.sp_addlinkedsrvlogin @rmtsrvname = {Literal(server)}, @useself = N'FALSE', " +
            $"@locallogin = SUSER_SNAME(), @rmtuser = {Literal(link.User)}, @rmtpassword = @password");
        WhenUndone(() => DropLinkedServerAsync(server));

        await KeepLinkRecordAsync(link.Name, new LinkRecord(server, link.Database), exists: false, cancellationToken);
    }

    protected override async Task ChangeLinkAsync(SqlLink link, SqlSecret? password, CancellationToken cancellationToken)
    {
        if (password is not null)
        {
            CheckLinkPassword(password);
        }

        var current = (await ReadLinkAsync(link.Name, cancellationToken))!;
        var record = (await ReadLinkRecordAsync(link.Name, cancellationToken))!;
        if (password is null && link.User != current.User)
        {
            throw new InvalidOperationException(
                "A linked server keeps a login only together with its password, which nobody can read back. So the " +
                "login it signs in with is changed with its password.");
        }

        if (link.Database != record.Database)
        {
            await KeepLinkRecordAsync(link.Name, record with { Database = link.Database }, exists: true, cancellationToken);
        }

        var moves = link.Server != current.Server || link.Port != current.Port;
        if (moves)
        {
            Record($"EXEC sys.sp_setnetname {Literal(record.Server)}, {Literal(NetworkNameOf(link))}");
        }

        if (password is not null)
        {
            Record(
                $"EXEC sys.sp_addlinkedsrvlogin @rmtsrvname = {Literal(record.Server)}, @useself = N'FALSE', " +
                $"@locallogin = SUSER_SNAME(), @rmtuser = {Literal(link.User)}, @rmtpassword = @password");
        }

        if (!moves && password is null)
        {
            return;
        }

        var engineer = LoginOf(await DatabaseNameAsync(cancellationToken), AbcDwRoles.Engineer);
        await WhenKeptAsync(() => OnItsOwnAsync(
            (moves ? "EXEC sys.sp_setnetname @server, @network;\n" : "") + (password is null ? "" : SignInSql),
            [
                new("server", SqlDataKind.String, record.Server),
                new("network", SqlDataKind.String, NetworkNameOf(link)),
                new("user", SqlDataKind.String, link.User),
                new("password", SqlDataKind.String, password?.Reveal() ?? ""),
                new("engineer", SqlDataKind.String, engineer),
            ],
            CancellationToken.None));
    }

    protected override async Task DuplicateLinkAsync(string from, SqlLink link, bool exists, CancellationToken cancellationToken)
    {
        var origin = await ReadLinkRecordAsync(from, cancellationToken)
            ?? throw new InvalidOperationException($"Link {from} does not exist.");
        await KeepLinkRecordAsync(link.Name, origin with { Database = link.Database }, exists, cancellationToken);
    }

    // The linked server of a connection is dropped with its link, and only once no other link
    // goes through it and no view reads through it. A source's link is a name for it, which
    // goes alone.
    protected override async Task<bool> TryRemoveLinkAsync(string name, CancellationToken cancellationToken)
    {
        if (await ReadLinkRecordAsync(name, cancellationToken) is not { } record)
        {
            return true;
        }

        var owns = record.Server == LinkedServerOf(await DatabaseNameAsync(cancellationToken), name);
        var reading = await ReadAsync(
            """
            SELECT referenced_database_name FROM sys.sql_expression_dependencies WITH (NOLOCK)
            WHERE referenced_server_name = @server
            """,
            reader => reader.IsDBNull(0) ? "" : reader.GetString(0),
            cancellationToken,
            ("server", record.Server));
        reading = owns
            ? reading
            : reading.Where(database => string.Equals(database, record.Database, StringComparison.OrdinalIgnoreCase)).ToList();
        if (reading.Count > 0
            || (owns && (await ReadLinkRecordsAsync(cancellationToken)).Any(each => each.Name != name && each.Record.Server == record.Server)))
        {
            return false;
        }

        await RunAsync(
            "EXEC sys.sp_dropextendedproperty @name = @name",
            [new("name", SqlDataKind.String, LinkPropertyPrefix + name)],
            cancellationToken);
        if (owns)
        {
            Record($"EXEC sys.sp_dropserver {Literal(record.Server)}, N'droplogins'");
            await WhenKeptAsync(() => DropLinkedServerAsync(record.Server));
        }

        return true;
    }

    private Task DropLinkedServerAsync(string server) =>
        OnItsOwnAsync(
            "IF EXISTS (SELECT 1 FROM sys.servers WHERE name = @server) EXEC sys.sp_dropserver @server, N'droplogins';",
            [new("server", SqlDataKind.String, server)],
            CancellationToken.None);

    private static void CheckLinkPassword(SqlSecret password)
    {
        if (password.Reveal().Length > MaxLinkPasswordLength)
        {
            throw new ArgumentException(
                $"A linked server keeps a password of at most {MaxLinkPasswordLength} characters.");
        }
    }

    /// <summary>
    /// Runs statements on a connection of their own, outside every transaction, for what SQL
    /// Server does to a linked server only there. A value is sent apart from the text.
    /// </summary>
    /// <exception cref="InvalidOperationException">SQL Server refused, with its reason.</exception>
    private async Task OnItsOwnAsync(string sql, IReadOnlyList<SqlParameterValue> values, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        AddParameters(command, values);
        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (SqlException refused)
        {
            throw new InvalidOperationException(ReasonOf(refused), refused);
        }
    }

    // Asking the other server

    /// <summary>The linked server a link reads through, and the database there.</summary>
    private async Task<LinkRecord> RequireLinkRecordAsync(SqlLink link, CancellationToken cancellationToken) =>
        await ReadLinkRecordAsync(link.Name, cancellationToken)
        ?? throw new InvalidOperationException($"Link {link.Name} does not exist.");

    /// <summary>
    /// Reads what the other server answers, on a connection of AbcDw's own outside every
    /// transaction, since whatever goes wrong through a linked server would undo the transaction
    /// it happened in.
    /// </summary>
    /// <exception cref="InvalidOperationException">The other server could not be reached or refused, with the reason.</exception>
    private async Task<List<T>> ReadThereAsync<T>(
        SqlLink link, string sql, Func<DbDataReader, T> map, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        var (rows, refused) = await TryReadThereAsync(sql, map, cancellationToken, parameters);
        return refused is null
            ? rows
            : throw new InvalidOperationException($"Database {link.Database} on {link.Server} could not be read. {refused}");
    }

    /// <summary>
    /// Reads the rows of every result of a question to the other server, each mapped alike,
    /// or says why it could not.
    /// </summary>
    private async Task<(List<T> Rows, string? Refused)> TryReadThereAsync<T>(
        string sql, Func<DbDataReader, T> map, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        var rows = new List<T>();
        var refused = await TryThereAsync(
            sql,
            async reader =>
            {
                do
                {
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        rows.Add(map(reader));
                    }
                }
                while (await reader.NextResultAsync(cancellationToken));
            },
            cancellationToken,
            parameters);
        return (refused is null ? rows : [], refused);
    }

    /// <summary>
    /// Asks the other server something, on a connection of AbcDw's own outside every
    /// transaction, and hands the answer to <paramref name="read"/>. Returns why it could not
    /// be asked, or null when it was.
    /// </summary>
    private async Task<string?> TryThereAsync(
        string sql,
        Func<SqlDataReader, Task> read,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = (SqlConnection)await OpenConnectionAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = LinkReadSeconds };
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue($"@{name}", value);
        }

        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            await read(reader);
            return null;
        }
        catch (SqlException refused) when (!cancellationToken.IsCancellationRequested)
        {
            return refused.Number == -2
                ? $"The other server did not answer within {LinkReadSeconds} seconds."
                : ReasonOf(refused);
        }
    }

    /// <summary>
    /// What SQL Server said when it refused, as one or more sentences: what the other server
    /// said, as the provider passed it on, and otherwise SQL Server's own words.
    /// </summary>
    private static string ReasonOf(SqlException refused)
    {
        var said = new List<string>();
        foreach (SqlError error in refused.Errors)
        {
            var text = ThroughLinkedServer(error.Message);

            // What only says that the provider could not go on, without why, is left out when
            // something else says why.
            if (text.Length > 0 && !said.Contains(text))
            {
                said.Add(text.EndsWith('.') ? text : text + ".");
            }
        }

        var reasons = said
            .Where(text => !text.StartsWith("Cannot initialize the data source object", StringComparison.Ordinal)
                           && !text.StartsWith("The OLE DB provider", StringComparison.Ordinal))
            .ToList();
        return string.Join(" ", reasons.Count > 0 ? reasons : said);
    }

    /// <summary>
    /// What SQL Server said of something that went through a linked server, in plainer words:
    /// on one line, what the other server said rather than that the provider passed it on, and
    /// without the name of the linked server, which AbcDw made and nobody is to need.
    /// </summary>
    internal static string ThroughLinkedServer(string message)
    {
        var text = Regex.Replace(message, @"\s+", " ").Trim();
        var passed = Regex.Match(text, "^OLE DB provider \"[^\"]*\" for linked server \"[^\"]*\" returned message \"(?<message>.*)\"\\.?$");
        if (passed.Success)
        {
            text = passed.Groups["message"].Value;

            // SQL Server says no more than this when the other server did not take what it
            // was sent, which it does not when its login may not read a table that is named.
            if (text.StartsWith("Deferred prepare could not be completed", StringComparison.Ordinal))
            {
                text += " The other server refused what it was asked, as it does when the login of the connection " +
                    "may not read a table it names.";
            }
        }

        return Regex.Replace(text, " for linked server \"[^\"]*\"", "");
    }

    /// <summary>A relation of a database of the other server, as that server names it.</summary>
    private static string InDatabase(string database, SqlObjectName relation) =>
        $"{Bracketed(database)}.{Bracketed(relation.Schema)}.{Bracketed(relation.Name)}";

    /// <summary>A question that is sent to the other server whole, as a source of rows here.</summary>
    private static string Sent(LinkRecord record, string question) =>
        $"OPENQUERY({Bracketed(record.Server)}, '{question.Replace("'", "''")}')";

    /// <summary>Whether a relation there has a column of a type that is made in .NET, such as geography.</summary>
    private async Task<bool> HasDotNetColumnAsync(
        SqlLink link, LinkRecord record, SqlObjectName relation, CancellationToken cancellationToken) =>
        (await ReadThereAsync(
            link,
            $"""
            SELECT COUNT(*)
            FROM {There(record, record.Database, "sys", "columns")} c
            JOIN {There(record, record.Database, "sys", "objects")} o ON o.object_id = c.object_id
            JOIN {There(record, record.Database, "sys", "schemas")} s ON s.schema_id = o.schema_id
            JOIN {There(record, record.Database, "sys", "types")} t ON t.user_type_id = c.user_type_id
            WHERE s.name = @schema AND o.name = @name AND t.is_assembly_type = 1
            """,
            reader => reader.GetInt32(0),
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name)))[0] > 0;

    /// <summary>A relation, or a catalog view, in the database a link goes to, as a name with four parts.</summary>
    private static string There(LinkRecord record, string database, string schema, string name) =>
        $"{Bracketed(record.Server)}.{Bracketed(database)}.{Bracketed(schema)}.{Bracketed(name)}";

    protected override async Task<SqlLinkTest> ReachThroughLinkAsync(SqlLink link, CancellationToken cancellationToken)
    {
        var record = await RequireLinkRecordAsync(link, cancellationToken);
        var server = Bracketed(record.Server);
        var (answers, refused) = await TryReadThereAsync(
            $"""
            SELECT version FROM OPENQUERY({server}, 'SELECT CAST(@@VERSION AS nvarchar(4000)) AS version');
            SELECT TOP (0) N'' FROM {There(record, record.Database, "sys", "objects")};
            SELECT name FROM {There(record, "master", "sys", "databases")} WHERE database_id > 4 AND state = 0;
            """,
            reader => reader.GetString(0),
            cancellationToken);
        if (refused is not null)
        {
            return new SqlLinkTest(null, [], refused);
        }

        var version = answers[0].Split('\n')[0];
        const string product = "Microsoft SQL Server";
        version = (version.StartsWith(product, StringComparison.Ordinal) ? version[product.Length..] : version).Trim();
        return new SqlLinkTest(version, answers.Skip(1).Order(StringComparer.Ordinal).ToArray(), null);
    }

    // Reading the other database's catalog

    protected override async Task<List<SqlRelation>> GetAllLinkRelationsAsync(SqlLink link, CancellationToken cancellationToken)
    {
        var record = await RequireLinkRecordAsync(link, cancellationToken);
        return await ReadThereAsync(
            link,
            $"""
            SELECT s.name, o.name, RTRIM(o.type)
            FROM {There(record, record.Database, "sys", "objects")} o
            JOIN {There(record, record.Database, "sys", "schemas")} s ON s.schema_id = o.schema_id
            WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0 AND s.name NOT IN (N'sys', N'INFORMATION_SCHEMA')
            """,
            reader => new SqlRelation(
                new SqlObjectName(reader.GetString(0), reader.GetString(1)),
                reader.GetString(2) == "V" ? SqlRelationKind.View : SqlRelationKind.Table),
            cancellationToken);
    }

    protected override async Task<List<SqlCatalogColumn>> GetLinkColumnsAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken) =>
        await ReadColumnsThereAsync(link, await RequireLinkRecordAsync(link, cancellationToken), relation, cancellationToken);

    /// <summary>
    /// The columns of a relation in the other database, in order, as the columns of one in
    /// this database are read, with the comment each has whatever the relation is.
    /// </summary>
    private Task<List<SqlCatalogColumn>> ReadColumnsThereAsync(
        SqlLink link, LinkRecord record, SqlObjectName relation, CancellationToken cancellationToken) =>
        ReadThereAsync(
            link,
            $"""
            SELECT c.name, COALESCE(st.name, ut.name), c.is_nullable,
                   CASE WHEN o.type <> 'U' OR c.max_length <= 0 THEN NULL
                        WHEN st.name IN ('nvarchar', 'nchar') THEN c.max_length / 2
                        WHEN st.name IN ('varchar', 'char') THEN CAST(c.max_length AS int) END,
                   CASE WHEN o.type = 'U' AND st.name IN ('decimal', 'numeric', 'money', 'smallmoney') THEN CAST(c.precision AS int) END,
                   CASE WHEN o.type = 'U' AND st.name IN ('decimal', 'numeric', 'money', 'smallmoney') THEN CAST(c.scale AS int) END,
                   CAST(ep.value AS nvarchar(4000))
            FROM {There(record, record.Database, "sys", "columns")} c
            JOIN {There(record, record.Database, "sys", "objects")} o ON o.object_id = c.object_id
            JOIN {There(record, record.Database, "sys", "schemas")} s ON s.schema_id = o.schema_id
            LEFT JOIN {There(record, record.Database, "sys", "types")} st ON st.user_type_id = c.system_type_id AND st.is_user_defined = 0
            LEFT JOIN {There(record, record.Database, "sys", "types")} ut ON ut.user_type_id = c.user_type_id
            LEFT JOIN {There(record, record.Database, "sys", "extended_properties")} ep
                   ON ep.class = 1 AND ep.major_id = c.object_id AND ep.minor_id = c.column_id AND ep.name = N'MS_Description'
            WHERE s.name = @schema AND o.name = @name AND o.type IN ('U', 'V')
            ORDER BY c.column_id
            """,
            reader => new SqlCatalogColumn(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetBoolean(2),
                MaxLength: reader.IsDBNull(3) ? null : reader.GetInt32(3),
                Precision: reader.IsDBNull(4) ? null : reader.GetInt32(4),
                Scale: reader.IsDBNull(5) ? null : reader.GetInt32(5),
                Comment: reader.IsDBNull(6) ? null : reader.GetString(6)),
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name));

    protected override async Task<string?> ReadLinkRelationCommentAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken)
    {
        var record = await RequireLinkRecordAsync(link, cancellationToken);
        return (await ReadThereAsync(
            link,
            $"""
            SELECT CAST(ep.value AS nvarchar(4000))
            FROM {There(record, record.Database, "sys", "objects")} o
            JOIN {There(record, record.Database, "sys", "schemas")} s ON s.schema_id = o.schema_id
            JOIN {There(record, record.Database, "sys", "extended_properties")} ep
              ON ep.class = 1 AND ep.major_id = o.object_id AND ep.minor_id = 0 AND ep.name = N'MS_Description'
            WHERE s.name = @schema AND o.name = @name AND o.type IN ('U', 'V')
            """,
            reader => reader.IsDBNull(0) ? null : reader.GetString(0),
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name))).FirstOrDefault();
    }

    private static bool HasDataKind(SqlCatalogColumn column)
    {
        try
        {
            SqlServerSqlDialect.DataKindOf(column.TypeName, column.Name);
            return true;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    // The other server sorts and pages the rows, and counts them, so that a page of a large
    // table is not fetched whole.
    protected override async Task<SqlRowSet?> ReadLinkRowsAsync(
        SqlLink link, GetLinkRowsQuery query, CancellationToken cancellationToken)
    {
        var record = await RequireLinkRecordAsync(link, cancellationToken);
        var remote = await ReadColumnsThereAsync(link, record, query.Relation, cancellationToken);
        if (remote.Count == 0)
        {
            return null;
        }

        var usable = remote
            .Where(column => CanBeNamed(column.Name) && HasDataKind(column))
            .Select(column => ToColumn(query.Relation, column))
            .ToList();
        var there = $"{Label(query.Relation)} in database {link.Database} on {link.Server}";
        if (usable.Count == 0)
        {
            throw new InvalidOperationException($"{there} has no column that can be read here.");
        }

        foreach (var sort in query.Sorts)
        {
            if (usable.All(column => column.Name.Name != sort.Column.Name))
            {
                throw new ArgumentException($"{there} has no column named '{sort.Column.Name}' that can be read here.");
            }
        }

        var sorts = query.Sorts.Count > 0
            ? query.Sorts
            : usable.Where(column => column.DataKind is not (SqlDataKind.JSON or SqlDataKind.Binary))
                .Take(1)
                .Select(column => new SqlSort(column.Name))
                .ToArray();
        var order = sorts.Count > 0 ? string.Join(", ", sorts.Select(SortSql)) : "(SELECT NULL)";
        var relation = InDatabase(record.Database, query.Relation);
        var selected = usable.Select(column => column.DataKind == SqlDataKind.JSON
            ? $"CAST({Quote(column.Name)} AS nvarchar(max)) AS {Quote(column.Name)}"
            : Quote(column.Name));

        // Both questions are sent to the other server whole, which then counts, sorts, and
        // pages there, also for a table with a column of a type of .NET, which SQL Server
        // reads nothing of through a linked server otherwise.
        long total = 0;
        var rows = new List<IReadOnlyList<object?>>();
        var refused = await TryThereAsync(
            $"""
            SELECT total FROM {Sent(record, $"SELECT COUNT_BIG(*) AS total FROM {relation}")};
            SELECT * FROM {Sent(record, $"SELECT {string.Join(", ", selected)} FROM {relation} ORDER BY {order} OFFSET {query.Offset} ROWS FETCH NEXT {query.Limit} ROWS ONLY")};
            """,
            async reader =>
            {
                // First how many there are, then the page.
                await reader.ReadAsync(cancellationToken);
                total = reader.GetInt64(0);
                await reader.NextResultAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    var row = new object?[usable.Count];
                    for (var i = 0; i < usable.Count; i++)
                    {
                        row[i] = reader.IsDBNull(i) ? null : ReadValue(reader, i, usable[i].DataKind);
                    }

                    rows.Add(row);
                }
            },
            cancellationToken);
        if (refused is not null)
        {
            throw new InvalidOperationException($"Database {link.Database} on {link.Server} could not be read. {refused}");
        }

        return new SqlRowSet { Columns = usable, Rows = rows, TotalRowCount = total };
    }

    // Linked tables

    // A linked table is a view of the relation there, through the linked server. Whether the
    // login may read it is asked first, on a connection of its own, since a view that cannot
    // read what it names would undo the batch it is made in.
    protected override async Task AddLinkedTableAsync(
        SqlLink link, CreateLinkedTableCommand command, CancellationToken cancellationToken)
    {
        var record = await RequireLinkRecordAsync(link, cancellationToken);
        var there = $"{Label(command.Relation)} in database {link.Database} on {link.Server}";
        var remote = await ReadColumnsThereAsync(link, record, command.Relation, cancellationToken);
        if (remote.Count == 0)
        {
            throw new InvalidOperationException($"There is no table or view {there}.");
        }

        foreach (var column in command.Columns)
        {
            var found = remote.FirstOrDefault(each => each.Name == column.Name)
                ?? throw new InvalidOperationException($"{there} has no column named '{column.Name}'.");
            if (!HasDataKind(found))
            {
                throw new InvalidOperationException(
                    $"Column '{column.Name}' of {there} cannot be read here. No data kind represents its type, " +
                    $"{found.TypeName}.");
            }
        }

        // A filter on the view is passed on to the other server where the view names the
        // relation there. SQL Server does that only for a relation without a column of a type
        // of .NET: one with such a column is read through a question that is sent whole.
        var columns = string.Join(", ", command.Columns.Select(column => Quote(column)));
        var relation = InDatabase(record.Database, command.Relation);
        var from = await HasDotNetColumnAsync(link, record, command.Relation, cancellationToken)
            ? $"{Sent(record, $"SELECT {columns} FROM {relation}")} AS there"
            : There(record, record.Database, command.Relation.Schema, command.Relation.Name);
        var (_, refused) = await TryReadThereAsync($"SELECT TOP (0) {columns} FROM {from}", _ => 0, cancellationToken);
        if (refused is not null)
        {
            throw new InvalidOperationException($"{there} cannot be read as {link.User}. {refused}");
        }

        if ((await ReadAsync(
                "SELECT 1 FROM sys.objects WHERE object_id = OBJECT_ID(@name)", reader => reader.GetInt32(0), cancellationToken,
                ("name", Quote(command.Name)))).Count > 0)
        {
            throw new InvalidOperationException($"{Label(command.Name)} already exists.");
        }

        await RunAsync($"CREATE VIEW {Quote(command.Name)} AS SELECT {columns} FROM {from}", cancellationToken);
    }

    protected override Task RemoveLinkedTableAsync(SqlObjectName name, CancellationToken cancellationToken) =>
        RunAsync($"DROP VIEW IF EXISTS {Quote(name)}", cancellationToken);

    // The constraints and indexes of a table there are not read yet, which the state of the
    // kind says, so the model asks for none of them.

    protected override Task<List<SqlRelationConstraint>?> ReadLinkRelationConstraintsAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken) =>
        throw NotRead();

    protected override Task<List<(SqlObjectName Relation, SqlRelationConstraint Key)>> ReadLinkRelationKeysAsync(
        SqlLink link, IReadOnlyList<SqlObjectName> relations, CancellationToken cancellationToken) =>
        throw NotRead();

    protected override Task<List<SqlRelationIndex>?> ReadLinkRelationIndexesAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken) =>
        throw NotRead();

    private static NotSupportedException NotRead() =>
        new("AbcDw does not read the constraints and indexes of tables on another SQL Server yet.");
}
