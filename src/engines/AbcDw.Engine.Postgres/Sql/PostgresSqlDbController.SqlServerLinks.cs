using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using Npgsql;

namespace AbcDw.Engine.Postgres;

// Links to a SQL Server. Such a link is a foreign server of the extension tds_fdw, which talks
// to SQL Server through the library FreeTDS. What the extension and the library cannot be told
// through SQL is set on this database's server, in FreeTDS's own files, as AbcDw's image of the
// server has it and its README says: always encrypted, and dates written as ISO 8601.
//
// Three things set these links apart from the ones to a PostgreSQL server:
//
// - tds_fdw signs in with the user mapping of whoever runs the query, not of the owner of the
//   view the query goes through, as postgres_fdw does. A transformation runs as the engineer's
//   role and a BI tool as a login of its own, so the mapping is made for PUBLIC. Only the
//   owner of the link reads its options back, and nobody who may not use the server can make
//   anything that reads through it, so the password stays where it was.
// - The other server's catalog is asked in its own SQL, through foreign tables made from a
//   query, which last no longer than the question. Its constraints and indexes are read so
//   too, where those of a PostgreSQL server are asked for with dblink.
// - What SQL Server says when it refuses, such as "Login failed for user", reaches this
//   database only as a notice. AbcDw's links are told to pass those on, and they are gathered
//   while AbcDw asks, so that the reason is the server's own.
public sealed partial class PostgresSqlDbController
{
    private const string TdsWrapper = "tds_fdw";

    // The kind

    private async Task<SqlLinkKindState> GetSqlServerLinkKindStateAsync(CancellationToken cancellationToken)
    {
        var facts = (await ReadAsync(
            """
            SELECT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'tds_fdw'),
                   EXISTS (SELECT 1 FROM pg_available_extensions WHERE name = 'tds_fdw'),
                   COALESCE((SELECT bool_or(trusted) FROM pg_available_extension_versions
                              WHERE name = 'tds_fdw'), false),
                   COALESCE((SELECT has_foreign_data_wrapper_privilege(oid, 'USAGE') FROM pg_foreign_data_wrapper
                              WHERE fdwname = 'tds_fdw'), false),
                   (SELECT rolsuper FROM pg_roles WHERE rolname = current_user),
                   has_database_privilege(current_database(), 'CREATE'),
                   current_user::text,
                   quote_ident(current_user),
                   current_setting('server_version_num')::int / 10000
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
                Major: reader.GetInt32(8)),
            cancellationToken))[0];

        const string grant = "GRANT USAGE ON FOREIGN DATA WRAPPER tds_fdw TO";
        var (availability, reason) = ExtensionState(
            "tds_fdw",
            facts.Installed,
            facts.MayUse,
            facts.OnServer,
            facts.Superuser || (facts.Trusted && facts.MayCreate),
            facts.Login,
            $"{grant} {facts.QuotedLogin}",
            $"CREATE EXTENSION tds_fdw; {grant} {facts.QuotedLogin}",
            $"The extension tds_fdw is not on this database's server. It does not come with PostgreSQL: an " +
            $"administrator of the server installs it, as the package postgresql-{facts.Major}-tds-fdw, with FreeTDS " +
            "set up as AbcDw's README says.");

        // The constraints and indexes of what is there are read through the same extension as
        // everything else, so they can be read wherever a link can be made.
        return new SqlLinkKindState(SqlLinkKind.SqlServer, availability, reason, availability, reason)
        {
            Encryptions = [SqlLinkEncryption.Require],
            EncryptionNote =
                "This database reaches a SQL Server through FreeTDS, which encrypts as it is set up on this database's " +
                "server, for every such connection at once. AbcDw's image of the server sets it to always encrypt, " +
                "without checking the SQL Server's certificate.",
        };
    }

    // The link

    private async Task<SqlLink?> ReadSqlServerLinkAsync(string name, CancellationToken cancellationToken)
    {
        var links = await ReadAsync(
            """
            SELECT (SELECT substr(option, 12) FROM unnest(server.srvoptions) AS option WHERE option LIKE 'servername=%'),
                   (SELECT substr(option, 6) FROM unnest(server.srvoptions) AS option WHERE option LIKE 'port=%'),
                   (SELECT substr(option, 10) FROM unnest(server.srvoptions) AS option WHERE option LIKE 'database=%'),
                   (SELECT substr(option, 10) FROM pg_user_mappings mapping, unnest(mapping.umoptions) AS option
                     WHERE mapping.srvid = server.oid AND mapping.umuser = 0 AND option LIKE 'username=%')
            FROM pg_foreign_server server
            JOIN pg_foreign_data_wrapper wrapper ON wrapper.oid = server.srvfdw
            WHERE wrapper.fdwname = 'tds_fdw' AND server.srvname = @name
            """,
            reader => new SqlLink
            {
                Name = name,
                Kind = SqlLinkKind.SqlServer,
                Server = reader.IsDBNull(0) ? "" : reader.GetString(0),
                Port = !reader.IsDBNull(1) && int.TryParse(reader.GetString(1), CultureInfo.InvariantCulture, out var port)
                    ? port
                    : SqlLinkRules.DefaultPort(SqlLinkKind.SqlServer),
                Database = reader.IsDBNull(2) ? "" : reader.GetString(2),
                User = reader.IsDBNull(3) ? "" : reader.GetString(3),

                // FreeTDS on this server decides it, and AbcDw's image has it encrypt always.
                Encryption = SqlLinkEncryption.Require,
            },
            cancellationToken,
            ("name", name));
        return links.FirstOrDefault();
    }

    // The protocol's version is the one that knows SQL Server's newer types of date and time.
    // The other server's messages are passed on as notices, for AbcDw to gather.
    private const string CreateSqlServerLinkSql =
        """
        DO $abcdw$
        BEGIN
            EXECUTE format(
                'CREATE SERVER %I FOREIGN DATA WRAPPER tds_fdw '
                    'OPTIONS (servername %L, port %L, database %L, tds_version ''7.4'', msg_handler ''notice'')',
                current_setting('abcdw.link_name'), current_setting('abcdw.link_server'),
                current_setting('abcdw.link_port'), current_setting('abcdw.link_database'));
            BEGIN
                EXECUTE format(
                    'CREATE USER MAPPING FOR PUBLIC SERVER %I OPTIONS (username %L, password %L)',
                    current_setting('abcdw.link_name'), current_setting('abcdw.link_user'),
                    current_setting('abcdw.link_password'));
            EXCEPTION WHEN OTHERS THEN
                RAISE EXCEPTION USING ERRCODE = SQLSTATE, MESSAGE = SQLERRM;
            END;
        END
        $abcdw$
        """;

    private const string ChangeSqlServerLinkSql =
        """
        DO $abcdw$
        BEGIN
            EXECUTE format(
                'ALTER SERVER %I OPTIONS (SET servername %L, SET port %L, SET database %L)',
                current_setting('abcdw.link_name'), current_setting('abcdw.link_server'),
                current_setting('abcdw.link_port'), current_setting('abcdw.link_database'));
            IF current_setting('abcdw.link_password') = '' THEN
                EXECUTE format(
                    'ALTER USER MAPPING FOR PUBLIC SERVER %I OPTIONS (SET username %L)',
                    current_setting('abcdw.link_name'), current_setting('abcdw.link_user'));
            ELSE
                BEGIN
                    EXECUTE format(
                        'ALTER USER MAPPING FOR PUBLIC SERVER %I OPTIONS (SET username %L, SET password %L)',
                        current_setting('abcdw.link_name'), current_setting('abcdw.link_user'),
                        current_setting('abcdw.link_password'));
                EXCEPTION WHEN OTHERS THEN
                    RAISE EXCEPTION USING ERRCODE = SQLSTATE, MESSAGE = SQLERRM;
                END;
            END IF;
        END
        $abcdw$
        """;

    // As where a link to a PostgreSQL server is copied: the password goes from one mapping
    // straight into the other, inside the database.
    private const string CopySqlServerLinkSql =
        """
        DO $abcdw$
        DECLARE
            secret text;
        BEGIN
            SELECT substr(option, 10) INTO secret
            FROM pg_user_mappings mapping, unnest(mapping.umoptions) AS option
            WHERE mapping.srvname = current_setting('abcdw.link_from') AND mapping.umuser = 0
              AND option LIKE 'password=%';
            IF secret IS NULL THEN
                RAISE EXCEPTION 'Link % keeps no password that this login could copy.', current_setting('abcdw.link_from');
            END IF;

            IF current_setting('abcdw.link_exists') = 'true' THEN
                EXECUTE format(
                    'ALTER SERVER %I OPTIONS (SET servername %L, SET port %L, SET database %L)',
                    current_setting('abcdw.link_name'), current_setting('abcdw.link_server'),
                    current_setting('abcdw.link_port'), current_setting('abcdw.link_database'));
                EXECUTE format(
                    'ALTER USER MAPPING FOR PUBLIC SERVER %I OPTIONS (SET username %L, SET password %L)',
                    current_setting('abcdw.link_name'), current_setting('abcdw.link_user'), secret);
            ELSE
                EXECUTE format(
                    'CREATE SERVER %I FOREIGN DATA WRAPPER tds_fdw '
                        'OPTIONS (servername %L, port %L, database %L, tds_version ''7.4'', msg_handler ''notice'')',
                    current_setting('abcdw.link_name'), current_setting('abcdw.link_server'),
                    current_setting('abcdw.link_port'), current_setting('abcdw.link_database'));
                EXECUTE format(
                    'CREATE USER MAPPING FOR PUBLIC SERVER %I OPTIONS (username %L, password %L)',
                    current_setting('abcdw.link_name'), current_setting('abcdw.link_user'), secret);
            END IF;
        EXCEPTION WHEN OTHERS THEN
            RAISE EXCEPTION USING ERRCODE = SQLSTATE, MESSAGE = SQLERRM;
        END
        $abcdw$
        """;

    private async Task AddSqlServerLinkAsync(SqlLink link, SqlSecret password, CancellationToken cancellationToken)
    {
        await KeepValuesOutOfTheLogAsync(cancellationToken);
        await RunAsync(SetLinkSettingsSql, SettingsOf(link, password), cancellationToken);
        await RunAsync(CreateSqlServerLinkSql, cancellationToken);
        await RunAsync(ForgetPasswordSql, cancellationToken);
    }

    private async Task ChangeSqlServerLinkAsync(SqlLink link, SqlSecret? password, CancellationToken cancellationToken)
    {
        if (password is not null)
        {
            await KeepValuesOutOfTheLogAsync(cancellationToken);
        }

        await RunAsync(SetLinkSettingsSql, SettingsOf(link, password), cancellationToken);
        await RunAsync(ChangeSqlServerLinkSql, cancellationToken);
        if (password is not null)
        {
            await RunAsync(ForgetPasswordSql, cancellationToken);
        }
    }

    private async Task DuplicateSqlServerLinkAsync(string from, SqlLink link, bool exists, CancellationToken cancellationToken)
    {
        await RunAsync(SetLinkSettingsSql, SettingsOf(link, null), cancellationToken);
        await RunAsync(
            SetLinkOriginSql,
            [new("from", SqlDataKind.String, from), new("exists", SqlDataKind.String, exists ? "true" : "false")],
            cancellationToken);
        await RunAsync(CopySqlServerLinkSql, cancellationToken);
    }

    // Trying a link

    // A date that SQL Server sends is written out by FreeTDS, in the form its locale file
    // says. PostgreSQL takes only some forms, and the one FreeTDS has as it comes is not one
    // of them, so a link is tried with a date too.
    private async Task<SqlLinkTest> ReachSqlServerAsync(SqlLink link, CancellationToken cancellationToken)
    {
        var (found, refused) = await AskSqlServerAsync(
            link,
            async () =>
            {
                var version = (await ReadSqlServerAsync(
                    link,
                    "SELECT CAST(@@VERSION AS nvarchar(4000)) AS version",
                    "version text",
                    reader => reader.GetString(0),
                    cancellationToken))[0];
                var databases = await ReadSqlServerAsync(
                    link,
                    "SELECT name FROM sys.databases WHERE database_id > 4 AND state = 0",
                    "name text",
                    reader => reader.GetString(0),
                    cancellationToken);
                await ReadSqlServerAsync(
                    link,
                    "SELECT CAST('2001-02-03T04:05:06.1234567' AS datetime2(7)) AS sample",
                    "sample timestamp",
                    reader => reader.GetDateTime(0),
                    cancellationToken);
                return new SqlLinkTest(VersionOf(version), databases.Order(StringComparer.Ordinal).ToArray(), null);
            },
            cancellationToken);
        return found ?? new SqlLinkTest(null, [], refused);
    }

    /// <summary>
    /// What SQL Server says of its version, without its name, and on one line: the first line
    /// of <c>@@VERSION</c>, such as "2025 (RTM-CU11) (KB5129223) - 17.0.5065.3 (X64)".
    /// </summary>
    private static string VersionOf(string version)
    {
        var first = version.Split('\n')[0];
        const string name = "Microsoft SQL Server";
        return OnOneLine(first.StartsWith(name, StringComparison.Ordinal) ? first[name.Length..] : first);
    }

    // Reading the other database's catalog

    private Task<List<SqlRelation>> GetAllSqlServerRelationsAsync(SqlLink link, CancellationToken cancellationToken) =>
        ThroughSqlServerAsync(
            link,
            () => ReadSqlServerAsync(
                link,
                """
                SELECT s.name AS schema_name, o.name AS name, RTRIM(o.type) AS kind
                FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id
                WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0 AND s.name NOT IN ('sys', 'INFORMATION_SCHEMA')
                """,
                "schema_name text, name text, kind text",
                reader => new SqlRelation(
                    new SqlObjectName(reader.GetString(0), reader.GetString(1)),
                    reader.GetString(2) == "V" ? SqlRelationKind.View : SqlRelationKind.Table),
                cancellationToken),
            cancellationToken);

    private async Task<List<SqlCatalogColumn>> GetSqlServerColumnsAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken)
    {
        var columns = await ThroughSqlServerAsync(
            link, () => ReadSqlServerColumnsAsync(link, relation, cancellationToken), cancellationToken);
        return columns.Select(column => column.Column).ToList();
    }

    private Task<string?> ReadSqlServerRelationCommentAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken) =>
        ThroughSqlServerAsync(
            link,
            async () => (await ReadSqlServerAsync(
                link,
                $"""
                SELECT CAST(p.value AS nvarchar(4000)) AS comment
                FROM sys.objects o
                JOIN sys.schemas s ON s.schema_id = o.schema_id
                JOIN sys.extended_properties p ON p.class = 1 AND p.major_id = o.object_id AND p.minor_id = 0
                                              AND p.name = N'MS_Description'
                WHERE s.name = {TsqlText(relation.Schema)} AND o.name = {TsqlText(relation.Name)} AND o.type IN ('U', 'V')
                """,
                "comment text",
                reader => reader.IsDBNull(0) ? null : reader.GetString(0),
                cancellationToken)).FirstOrDefault(),
            cancellationToken);

    /// <summary>
    /// A column of a relation on a SQL Server, how its type is written in this database, and
    /// whether SQL Server can sort by it.
    /// </summary>
    private sealed record SqlServerColumn(SqlCatalogColumn Column, string TypeSql, bool Sortable)
    {
        /// <summary>Whether the column is one of SQL Server's two types of shapes, and is read here as a shape.</summary>
        public bool IsShape => Column.TypeName is "geography" or "geometry";
    }

    /// <summary>
    /// The term of a SELECT list that asks a SQL Server for a column as this database takes it,
    /// under the column's own name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A shape is asked for as text that PostGIS reads as one: the number of its coordinate
    /// system, then its well-known binary in hexadecimal, with the heights and measures it
    /// has. The shape itself, as SQL Server keeps it, is never asked for: FreeTDS cannot read
    /// it, and the server of this database stops when it tries.
    /// </para>
    /// <para>
    /// A shape on the earth that covers more than half of it is refused there, by a failure
    /// that carries the reason, since SQL has no other way to refuse a row in an expression.
    /// SQL Server tells such an area from the small one inside the same ring by the way round
    /// the ring is written. PostGIS does not, and would take it for the small one.
    /// </para>
    /// </remarks>
    private static string TsqlRead(SqlServerColumn column)
    {
        var name = TsqlName(column.Column.Name);
        if (!column.IsShape)
        {
            return name;
        }

        var refuse = column.Column.TypeName == "geography"
            ? $" + CASE WHEN {name}.EnvelopeAngle() > 90 THEN CAST(CAST('{PostgresSqlDialect.RefusalMark}A shape of column " +
              $"{column.Column.Name} covers more than half the earth, which PostgreSQL cannot hold.' AS int) AS varchar(1)) " +
              "ELSE '' END"
            : "";
        return
            $"CASE WHEN {name} IS NOT NULL THEN 'SRID=' + CAST({name}.STSrid AS varchar(11)) + ';' + " +
            $"CONVERT(varchar(max), {name}.AsBinaryZM(), 2){refuse} END AS {name}";
    }

    /// <summary>
    /// The columns of a relation on a SQL Server, in order, or none when there is no such table
    /// or view. It is called inside <see cref="ThroughSqlServerAsync"/>.
    /// </summary>
    /// <remarks>
    /// A type that someone defined from another is read as the type it was made from. As for a
    /// relation of this database, the sizes are reported for the columns of tables only.
    /// </remarks>
    private async Task<List<SqlServerColumn>> ReadSqlServerColumnsAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken)
    {
        var shapes = FindShapeSchema();
        return await ReadSqlServerAsync(
            link,
            $"""
            SELECT c.name AS name,
                   CASE WHEN t.is_user_defined = 1 AND t.is_assembly_type = 0 THEN TYPE_NAME(t.system_type_id)
                        ELSE t.name END AS type_name,
                   c.is_nullable AS nullable, CAST(c.max_length AS int) AS max_length,
                   CAST(c.precision AS int) AS precision, CAST(c.scale AS int) AS scale,
                   CAST(p.value AS nvarchar(4000)) AS comment, CASE WHEN o.type = 'U' THEN 1 ELSE 0 END AS is_table
            FROM sys.columns c
            JOIN sys.objects o ON o.object_id = c.object_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            JOIN sys.types t ON t.user_type_id = c.user_type_id
            LEFT JOIN sys.extended_properties p ON p.class = 1 AND p.major_id = c.object_id AND p.minor_id = c.column_id
                                               AND p.name = N'MS_Description'
            WHERE s.name = {TsqlText(relation.Schema)} AND o.name = {TsqlText(relation.Name)} AND o.type IN ('U', 'V')
            ORDER BY c.column_id
            """,
            "name text, type_name text, nullable boolean, max_length integer, precision integer, scale integer, " +
            "comment text, is_table integer",
            reader => SqlServerColumnOf(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetBoolean(2),
                reader.GetInt32(3),
                reader.GetInt32(4),
                reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.GetInt32(7) == 1,
                shapes),
            cancellationToken);
    }

    /// <summary>
    /// A column of SQL Server, as this database reads it. A type that cannot be read here as it
    /// is gets a name that no data kind is mapped from, so that it is reported and left out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A datetimeoffset is among those: FreeTDS hands it over without its offset, which would
    /// make it another moment.
    /// </para>
    /// <para>
    /// A geography and a geometry are read as shapes where this database has PostGIS. Either
    /// arrives as a flat shape, the type geometry of PostGIS, which takes every form SQL
    /// Server has, and what reads it turns a shape on the earth into one.
    /// </para>
    /// </remarks>
    /// <param name="shapes">The schema PostGIS is installed in here, quoted, or null when this database has none.</param>
    private static SqlServerColumn SqlServerColumnOf(
        string name,
        string type,
        bool nullable,
        int maxLength,
        int precision,
        int scale,
        string? comment,
        bool isTable,
        string? shapes)
    {
        // nchar and nvarchar are measured in bytes, two to a character. A size of -1 is max.
        int? Characters(bool national) => maxLength < 0 ? null : national ? maxLength / 2 : maxLength;
        string Text(string bounded, int? characters) => characters is null ? "text" : $"{bounded}({characters})";

        (string TypeName, string TypeSql, int? Length, int? Precision, int? Scale, bool Sortable) mapped = type switch
        {
            "bit" => ("bool", "boolean", null, null, null, true),
            "tinyint" or "smallint" => ("int2", "smallint", null, null, null, true),
            "int" => ("int4", "integer", null, null, null, true),
            "bigint" => ("int8", "bigint", null, null, null, true),
            "decimal" or "numeric" => ("numeric", $"numeric({precision},{scale})", null, precision, scale, true),
            "money" => ("numeric", "numeric(19,4)", null, 19, 4, true),
            "smallmoney" => ("numeric", "numeric(10,4)", null, 10, 4, true),
            "float" when precision <= 24 => ("float4", "real", null, null, null, true),
            "float" => ("float8", "double precision", null, null, null, true),
            "real" => ("float4", "real", null, null, null, true),
            "char" => ("bpchar", $"character({Characters(false)})", Characters(false), null, null, true),
            "nchar" => ("bpchar", $"character({Characters(true)})", Characters(true), null, null, true),
            "varchar" => (Characters(false) is null ? "text" : "varchar", Text("varchar", Characters(false)),
                Characters(false), null, null, true),
            "nvarchar" or "sysname" => (Characters(true) is null ? "text" : "varchar", Text("varchar", Characters(true)),
                Characters(true), null, null, true),
            "text" or "ntext" or "xml" => ("text", "text", null, null, null, false),
            "date" => ("date", "date", null, null, null, true),
            "time" => ("time", "time", null, null, null, true),
            "datetime" or "datetime2" or "smalldatetime" => ("timestamp", "timestamp", null, null, null, true),
            "uniqueidentifier" => ("uuid", "uuid", null, null, null, true),
            "binary" or "varbinary" => ("bytea", "bytea", null, null, null, true),
            "image" => ("bytea", "bytea", null, null, null, false),
            "geography" or "geometry" when shapes is not null => (type, $"{shapes}.geometry", null, null, null, false),
            _ => ("sqlserver." + type, "", null, null, null, false),
        };

        return new SqlServerColumn(
            new SqlCatalogColumn(
                name,
                mapped.TypeName,
                nullable,
                MaxLength: isTable ? mapped.Length : null,
                Precision: isTable ? mapped.Precision : null,
                Scale: isTable ? mapped.Scale : null,
                Comment: comment,
                ShownTypeName: type,
                WhyUnusable: shapes is null && type is "geography" or "geometry" ? ShapesNeedPostGis(type) : null),
            mapped.TypeSql,
            mapped.Sortable);
    }

    private bool HasDataKind(SqlServerColumn column)
    {
        try
        {
            DataKindOf(column.Column.TypeName, column.Column.Name);
            return true;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    // SQL Server sorts and pages the rows itself, and counts them, so that a page of a large
    // table is not read whole to show a few of its rows.
    private Task<SqlRowSet?> ReadSqlServerRowsAsync(SqlLink link, GetLinkRowsQuery query, CancellationToken cancellationToken) =>
        ThroughSqlServerAsync(
            link,
            async () =>
            {
                var remote = await ReadSqlServerColumnsAsync(link, query.Relation, cancellationToken);
                if (remote.Count == 0)
                {
                    return null;
                }

                var usable = remote.Where(column => CanBeNamed(column.Column.Name) && HasDataKind(column)).ToList();
                if (usable.Count == 0)
                {
                    throw new InvalidOperationException(
                        $"{Label(query.Relation)} in {Where(link)} has no column that can be read here.");
                }

                foreach (var sort in query.Sorts)
                {
                    if (usable.All(column => column.Column.Name != sort.Column.Name))
                    {
                        throw new ArgumentException(
                            $"{Label(query.Relation)} in {Where(link)} has no column named '{sort.Column.Name}' " +
                            "that can be read here.");
                    }
                }

                var sorts = query.Sorts.Count > 0
                    ? query.Sorts
                    : usable.Where(column => column.Sortable && column.Column.TypeName != "bytea")
                        .Take(1)
                        .Select(column => new SqlSort(new SqlColumnName(column.Column.Name)))
                        .ToArray();
                var order = sorts.Count > 0
                    ? string.Join(", ", sorts.Select(sort => TsqlName(sort.Column.Name) + (sort.Descending ? " DESC" : "")))
                    : "(SELECT NULL)";
                var from = $"{TsqlName(query.Relation.Schema)}.{TsqlName(query.Relation.Name)}";

                var total = (await ReadSqlServerAsync(
                    link,
                    $"SELECT COUNT_BIG(*) AS total FROM {from}",
                    "total bigint",
                    reader => reader.GetInt64(0),
                    cancellationToken))[0];

                // The names passed the rules for identifiers, so none holds a quote.
                var page = await MakeSqlServerQueryTableAsync(
                    link,
                    $"""
                    SELECT {string.Join(", ", usable.Select(TsqlRead))} FROM {from}
                    ORDER BY {order} OFFSET {query.Offset} ROWS FETCH NEXT {query.Limit} ROWS ONLY
                    """,
                    string.Join(", ", usable.Select(column => $"{Quote(column.Column.Name)} {column.TypeSql}")),
                    cancellationToken);
                if (usable.Any(column => column.IsShape))
                {
                    // A shape arrives flat, and is read as its kind through a view, as the view
                    // of a dataset reads it. The view is undone with the table it reads.
                    var read = new SqlObjectName(page.Schema, $"{page.Name}_read");
                    var terms = usable.Select(column => _dialect.ReadAs(ToColumn(query.Relation, column.Column)));
                    await using var create = CreateCommand(
                        BatchConnection!,
                        BatchTransaction,
                        $"CREATE VIEW pg_temp.{Quote(read.Name)} AS SELECT {string.Join(", ", terms)} FROM {Quote(page)}");
                    await create.ExecuteNonQueryAsync(cancellationToken);
                    page = read;
                }

                var rows = await GetRowsAsync(new GetRowsQuery(page, query.Limit), cancellationToken);
                return (SqlRowSet?)new SqlRowSet { Columns = rows.Columns, Rows = rows.Rows, TotalRowCount = total };
            },
            cancellationToken);

    // Linked tables

    private async Task AddSqlServerLinkedTableAsync(
        SqlLink link, CreateLinkedTableCommand command, CancellationToken cancellationToken)
    {
        var there = $"{Label(command.Relation)} in {Where(link)}";
        var remote = await ThroughSqlServerAsync(
            link, () => ReadSqlServerColumnsAsync(link, command.Relation, cancellationToken), cancellationToken);
        if (remote.Count == 0)
        {
            throw new InvalidOperationException($"There is no table or view {there}.");
        }

        var definitions = new List<string>();
        var read = new List<SqlServerColumn>();
        foreach (var column in command.Columns)
        {
            var found = remote.FirstOrDefault(each => each.Column.Name == column.Name)
                ?? throw new InvalidOperationException($"{there} has no column named '{column.Name}'.");
            if (!HasDataKind(found))
            {
                throw new InvalidOperationException(
                    $"Column '{column.Name}' of {there} cannot be read here. " +
                    (found.Column.WhyUnusable ?? $"No data kind represents its type, {found.Column.ShownTypeName}."));
            }

            definitions.Add($"{Quote(column)} {found.TypeSql}");
            read.Add(found);
        }

        // The names passed the rules for identifiers, so none holds a quote. A table that is
        // read with a shape is named to tds_fdw as a question of its own, which asks for each
        // shape as text. tds_fdw writes such a name into what it sends as it is, and still
        // sends the conditions of whoever reads on to the SQL Server.
        var from = read.Any(column => column.IsShape)
            ? "table_name '" +
              $"(SELECT {string.Join(", ", read.Select(TsqlRead))} FROM {TsqlName(command.Relation.Schema)}.{TsqlName(command.Relation.Name)}) AS abcdw_there"
                  .Replace("'", "''", StringComparison.Ordinal) +
              "'"
            : $"schema_name '{command.Relation.Schema}', table_name '{command.Relation.Name}'";
        try
        {
            await RunAsync(
                $"""
                CREATE FOREIGN TABLE {Quote(command.Name)} ({string.Join(", ", definitions)})
                SERVER {Quote(link.Name)}
                OPTIONS ({from})
                """,
                cancellationToken);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.DuplicateTable)
        {
            throw new InvalidOperationException($"{Label(command.Name)} already exists.");
        }

        // The other server is asked for nothing until the table is read, so it is read once
        // now. A login that may not read the relation is told here.
        var (_, refused) = await AskSqlServerAsync(
            link,
            async () =>
            {
                await using var read = CreateCommand(
                    BatchConnection!, BatchTransaction, $"SELECT {Quote(command.Columns[0])} FROM {Quote(command.Name)} LIMIT 1");
                await read.ExecuteNonQueryAsync(cancellationToken);
                return true;
            },
            cancellationToken);
        if (refused is not null)
        {
            throw new InvalidOperationException($"{there} cannot be read as {link.User}. {refused}");
        }
    }

    // Asking

    /// <summary>
    /// Runs <paramref name="read"/>, which asks the SQL Server at the other end of a link,
    /// and undoes whatever it made, whatever the other server did.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The other server could not be reached, refused, or took too long, with the reason.
    /// </exception>
    private async Task<T> ThroughSqlServerAsync<T>(SqlLink link, Func<Task<T>> read, CancellationToken cancellationToken)
    {
        var (result, refused) = await AskSqlServerAsync(link, read, cancellationToken);
        return refused is null
            ? result!
            : throw new InvalidOperationException($"Database {link.Database} on {link.Server} could not be read. {refused}");
    }

    /// <summary>
    /// Runs <paramref name="read"/>, which asks the SQL Server at the other end of a link,
    /// inside a savepoint that is rolled back afterwards, and gathers what the other server
    /// says meanwhile. Returns what was read, or why it could not be, as a sentence.
    /// </summary>
    /// <remarks>Any failure that is not the database's is passed on: the transaction cannot go on after it.</remarks>
    private async Task<(T? Result, string? Refused)> AskSqlServerAsync<T>(
        SqlLink link, Func<Task<T>> read, CancellationToken cancellationToken)
    {
        var transaction = BatchTransaction!;
        var connection = (NpgsqlConnection)BatchConnection!;
        var said = new List<string>();
        void Heard(object sender, NpgsqlNoticeEventArgs args)
        {
            if (ServerMessageOf(args.Notice.MessageText) is { } message && !said.Contains(message))
            {
                said.Add(message);
            }
        }

        await SaveAsync(transaction, ReachSavepoint, cancellationToken);
        connection.Notice += Heard;
        T? result = default;
        string? refused = null;
        try
        {
            await using (var timeout = CreateCommand(
                connection, transaction, $"SET LOCAL statement_timeout = '{SqlLinkTest.TimeoutSeconds}s'"))
            {
                await timeout.ExecuteNonQueryAsync(cancellationToken);
            }

            result = await read();
        }
        catch (PostgresException error)
        {
            refused = ReasonOfTds(link, error, said);
        }
        finally
        {
            connection.Notice -= Heard;
        }

        await RollbackToAsync(transaction, ReachSavepoint, cancellationToken);
        return (refused is null ? result : default, refused);
    }

    /// <summary>
    /// Asks the SQL Server at the other end of a link a question in its own SQL, through a
    /// foreign table made from the question, and reads the rows it answers with. It is called
    /// inside <see cref="AskSqlServerAsync"/>, which undoes the table.
    /// </summary>
    /// <param name="link">The link.</param>
    /// <param name="tsql">The question. It changes nothing on the other server.</param>
    /// <param name="columns">The columns of the answer, by the names the question gives them, each with its type here.</param>
    /// <param name="map">Turns a row of the answer into a value.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    private async Task<List<T>> ReadSqlServerAsync<T>(
        SqlLink link, string tsql, string columns, Func<DbDataReader, T> map, CancellationToken cancellationToken)
    {
        var table = await MakeSqlServerQueryTableAsync(link, tsql, columns, cancellationToken);
        return await ReadAsync($"SELECT * FROM {Quote(table)}", map, cancellationToken);
    }

    /// <summary>
    /// Makes a foreign table in the session's temporary schema whose rows are the answer to a
    /// question to the SQL Server, and returns its name.
    /// </summary>
    private async Task<SqlObjectName> MakeSqlServerQueryTableAsync(
        SqlLink link, string tsql, string columns, CancellationToken cancellationToken)
    {
        var name = $"abcdw_ask_{Guid.NewGuid():N}";
        await using (var create = CreateCommand(
            BatchConnection!,
            BatchTransaction,
            $"CREATE FOREIGN TABLE pg_temp.{name} ({columns}) SERVER {Quote(link.Name)} OPTIONS (query '{tsql.Replace("'", "''")}')"))
        {
            await create.ExecuteNonQueryAsync(cancellationToken);
        }

        // The temporary schema has a name of its own in each session.
        var schema = (await ReadAsync(
            "SELECT nspname::text FROM pg_namespace WHERE oid = pg_my_temp_schema()",
            reader => reader.GetString(0),
            cancellationToken))[0];
        return new SqlObjectName(schema, name);
    }

    /// <summary>Text, as a literal of SQL Server's SQL.</summary>
    private static string TsqlText(string text) => $"N'{text.Replace("'", "''")}'";

    /// <summary>A name, as SQL Server's SQL writes it.</summary>
    private static string TsqlName(string name) => $"[{name.Replace("]", "]]")}]";

    /// <summary>
    /// What SQL Server said in a notice that FreeTDS passed on, when it is a refusal or an
    /// error: what it says of the sign-in or the database, not that it changed the database it
    /// is in. Null for anything else.
    /// </summary>
    private static string? ServerMessageOf(string notice)
    {
        var match = Regex.Match(
            notice,
            @"^DB-Library notice: Msg #: \d+, Msg state: \d+, Msg: (?<message>.*), Server: [^,]*, Process: .*, Level: (?<level>\d+)\s*$",
            RegexOptions.Singleline);
        if (!match.Success || int.Parse(match.Groups["level"].Value, CultureInfo.InvariantCulture) <= 10)
        {
            return null;
        }

        // A refusal of AbcDw's own, which the question carried in what it made SQL Server fail on.
        var message = OnOneLine(match.Groups["message"].Value);
        var carried = Regex.Match(
            message,
            $"^Conversion failed when converting the varchar value '{Regex.Escape(PostgresSqlDialect.RefusalMark)}(?<said>.*)' to data type int\\.$");
        return AsSentence(carried.Success ? carried.Groups["said"].Value : message);
    }

    /// <summary>
    /// Why a question to a SQL Server failed, as a sentence: what the server itself said when
    /// it said something, and otherwise what FreeTDS did, in plainer words.
    /// </summary>
    private static string ReasonOfTds(SqlLink link, PostgresException error, IReadOnlyList<string> said)
    {
        if (error.SqlState is PostgresErrorCodes.InvalidDatetimeFormat or PostgresErrorCodes.DatetimeFieldOverflow)
        {
            return "This database's server reads the dates a SQL Server sends in a form PostgreSQL does not take. " +
                "FreeTDS on it is to write them as ISO 8601: in its file locales.conf, under [default], " +
                "date format = %Y-%m-%d %H:%M:%S.%z, as AbcDw's README says.";
        }

        if (said.Count > 0)
        {
            return string.Join(" ", said);
        }

        var text = error.MessageText;
        if (error.SqlState == PostgresErrorCodes.QueryCanceled
            || text.Contains("DB #: 20003,", StringComparison.Ordinal)
            || text.Contains("OS Msg: Connection timed out", StringComparison.Ordinal))
        {
            return $"The other server did not answer within {SqlLinkTest.TimeoutSeconds} seconds.";
        }

        var match = Regex.Match(text, @"DB Msg: (?<message>.*?), OS #: (?<os>-?\d+), OS Msg: (?<system>.*?), Level:");
        if (!match.Success)
        {
            return AsSentence(OnOneLine(text));
        }

        var message = match.Groups["message"].Value
            .Replace("Adaptive Server connection", "Connection to the server", StringComparison.Ordinal)
            .Replace("Adaptive Server", "the server", StringComparison.Ordinal);
        var system = match.Groups["system"].Value;
        if (match.Groups["os"].Value is not ("0" or "-1") && system.Length > 0 && system != "Success")
        {
            message += $": {system}";
        }

        return AsSentence(OnOneLine(message.Replace($"({link.Server})", "").Trim()));
    }
}
