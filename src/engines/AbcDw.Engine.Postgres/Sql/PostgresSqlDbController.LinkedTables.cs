using System.Data.Common;
using Npgsql;

namespace AbcDw.Engine.Postgres;

// Reading what is at the other end of a link. A linked table is a foreign table of the
// extension postgres_fdw. What the other database holds is read from its system catalog,
// through foreign tables that last no longer than the question. What only the other database
// can put into words, its constraints and indexes, it is asked with the extension dblink.
public sealed partial class PostgresSqlDbController
{
    // Copying a link

    private const string SetLinkOriginSql =
        "SELECT set_config('abcdw.link_from', @from, true), set_config('abcdw.link_exists', @exists, true)";

    // The password is read from the login's own mapping on the other link and goes straight
    // into the statement that keeps it, inside the database. As where a link is made, an
    // error is raised again with its reason only, which leaves that statement behind.
    private const string CopyLinkSql =
        """
        DO $abcdw$
        DECLARE
            secret text;
        BEGIN
            SELECT substr(option, 10) INTO secret
            FROM pg_user_mappings mapping, unnest(mapping.umoptions) AS option
            WHERE mapping.srvname = current_setting('abcdw.link_from') AND mapping.usename = current_user
              AND option LIKE 'password=%';
            IF secret IS NULL THEN
                RAISE EXCEPTION 'Link % keeps no password that this login could copy.', current_setting('abcdw.link_from');
            END IF;

            IF current_setting('abcdw.link_exists') = 'true' THEN
                EXECUTE format(
                    'ALTER SERVER %I OPTIONS (SET host %L, SET port %L, SET dbname %L%s)',
                    current_setting('abcdw.link_name'), current_setting('abcdw.link_server'),
                    current_setting('abcdw.link_port'), current_setting('abcdw.link_database'),
                    pg_temp.abcdw_link_encryption(
                        (SELECT srvoptions FROM pg_foreign_server WHERE srvname = current_setting('abcdw.link_name'))));
                EXECUTE format(
                    'ALTER USER MAPPING FOR CURRENT_USER SERVER %I OPTIONS (SET user %L, SET password %L)',
                    current_setting('abcdw.link_name'), current_setting('abcdw.link_user'), secret);
            ELSE
                EXECUTE format(
                    'CREATE SERVER %I FOREIGN DATA WRAPPER postgres_fdw '
                        'OPTIONS (host %L, port %L, dbname %L, keep_connections ''off''%s)',
                    current_setting('abcdw.link_name'), current_setting('abcdw.link_server'),
                    current_setting('abcdw.link_port'), current_setting('abcdw.link_database'),
                    pg_temp.abcdw_link_encryption(NULL));
                EXECUTE format(
                    'CREATE USER MAPPING FOR CURRENT_USER SERVER %I OPTIONS (user %L, password %L)',
                    current_setting('abcdw.link_name'), current_setting('abcdw.link_user'), secret);
            END IF;
        EXCEPTION WHEN OTHERS THEN
            RAISE EXCEPTION USING ERRCODE = SQLSTATE, MESSAGE = SQLERRM;
        END
        $abcdw$
        """;

    protected override async Task DuplicateLinkAsync(
        string from, SqlLink link, bool exists, CancellationToken cancellationToken)
    {
        if (link.Kind == SqlLinkKind.SqlServer)
        {
            await DuplicateSqlServerLinkAsync(from, link, exists, cancellationToken);
            return;
        }

        await SetLinkSettingsAsync(link, null, cancellationToken);
        await RunAsync(
            SetLinkOriginSql,
            [new("from", SqlDataKind.String, from), new("exists", SqlDataKind.String, exists ? "true" : "false")],
            cancellationToken);
        await RunAsync(CopyLinkSql, cancellationToken);
    }

    // Reading the other database's catalog

    private const string ReachSavepoint = "abcdw_reach";

    // Whatever the other server says when it is first asked is caught where it is said and
    // kept as text, as where a link is tried, so that the reason reaches the caller whole.
    private const string ReachSql =
        """
        DO $abcdw$
        DECLARE
            state text;
            reason text;
            detail text;
        BEGIN
            PERFORM 1 FROM pg_temp.abcdw_remote_namespace LIMIT 1;
            PERFORM set_config('abcdw.probe_state', '', true);
        EXCEPTION WHEN OTHERS THEN
            GET STACKED DIAGNOSTICS state = RETURNED_SQLSTATE, reason = MESSAGE_TEXT, detail = PG_EXCEPTION_DETAIL;
            PERFORM set_config('abcdw.probe_state', state, true);
            PERFORM set_config('abcdw.probe_reason', reason, true);
            PERFORM set_config('abcdw.probe_detail', COALESCE(detail, ''), true);
        END
        $abcdw$
        """;

    /// <summary>
    /// Reads from the system catalog of the database at the other end of a link. While
    /// <paramref name="read"/> runs, the tables <c>pg_temp.abcdw_remote_class</c>,
    /// <c>abcdw_remote_namespace</c>, <c>abcdw_remote_attribute</c>, <c>abcdw_remote_type</c>,
    /// and <c>abcdw_remote_description</c> stand for the other database's catalog tables of
    /// those names. Everything is undone afterwards, and the transaction goes on whatever the
    /// other server did.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The other server could not be reached, refused, or took too long, with the reason.
    /// </exception>
    private async Task<T> ThroughLinkAsync<T>(SqlLink link, Func<Task<T>> read, CancellationToken cancellationToken)
    {
        var transaction = BatchTransaction!;
        var server = Quote(link.Name);
        string Catalog(string table, string columns) =>
            $"""
            CREATE FOREIGN TABLE pg_temp.abcdw_remote_{table} ({columns})
            SERVER {server} OPTIONS (schema_name 'pg_catalog', table_name 'pg_{table}')
            """;

        await SaveAsync(transaction, ReachSavepoint, cancellationToken);
        var result = default(T)!;
        string? refused = null;
        try
        {
            string[] setUp =
            [
                $"SET LOCAL statement_timeout = '{SqlLinkTest.TimeoutSeconds}s'",
                Catalog("class", "oid oid, relname name, relnamespace oid, relkind \"char\", relispartition boolean"),
                Catalog("namespace", "oid oid, nspname name"),
                Catalog(
                    "attribute",
                    "attrelid oid, attname name, atttypid oid, atttypmod integer, attnotnull boolean, " +
                    "attnum smallint, attisdropped boolean"),
                Catalog("type", "oid oid, typname name, typnamespace oid"),
                Catalog("description", "objoid oid, classoid oid, objsubid integer, description text"),
                ReachSql,
            ];
            foreach (var sql in setUp)
            {
                await using var command = CreateCommand(BatchConnection!, transaction, sql);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            var reached = (await ReadAsync(
                """
                SELECT current_setting('abcdw.probe_state'), current_setting('abcdw.probe_reason', true),
                       current_setting('abcdw.probe_detail', true)
                """,
                reader => (
                    State: reader.GetString(0),
                    Reason: reader.IsDBNull(1) ? "" : reader.GetString(1),
                    Detail: reader.IsDBNull(2) ? "" : reader.GetString(2)),
                cancellationToken))[0];

            if (reached.State.Length > 0)
            {
                refused = ReasonOf(reached.State, reached.Reason, reached.Detail);
            }
            else
            {
                result = await read();
            }
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.QueryCanceled)
        {
            refused = $"The other server did not answer within {SqlLinkTest.TimeoutSeconds} seconds.";
        }
        catch (PostgresException error)
        {
            refused = OnOneLine(error.MessageText);
        }

        // Any other failure is passed on as it is: the transaction cannot go on after it.
        await RollbackToAsync(transaction, ReachSavepoint, cancellationToken);
        return refused is null
            ? result
            : throw new InvalidOperationException(
                $"Database {link.Database} on {link.Server} could not be read. {AsSentence(refused)}");
    }

    // A partition is read through the table it is part of, so it is not listed on its own.
    protected override Task<List<SqlRelation>> GetAllLinkRelationsAsync(SqlLink link, CancellationToken cancellationToken) =>
        link.Kind == SqlLinkKind.SqlServer
        ? GetAllSqlServerRelationsAsync(link, cancellationToken)
        : ThroughLinkAsync(
            link,
            () => ReadAsync(
                """
                SELECT n.nspname::text, c.relname::text, c.relkind::text
                FROM pg_temp.abcdw_remote_class c
                JOIN pg_temp.abcdw_remote_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind::text = ANY (@kinds) AND NOT c.relispartition
                  AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%'
                """,
                reader => new SqlRelation(
                    new SqlObjectName(reader.GetString(0), reader.GetString(1)), RelationKindOf(reader.GetString(2))),
                cancellationToken,
                ("kinds", ReadableKinds)),
            cancellationToken);

    protected override async Task<List<SqlCatalogColumn>> GetLinkColumnsAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken)
    {
        if (link.Kind == SqlLinkKind.SqlServer)
        {
            return await GetSqlServerColumnsAsync(link, relation, cancellationToken);
        }

        var columns = await ThroughLinkAsync(link, () => ReadRemoteColumnsAsync(relation, cancellationToken), cancellationToken);
        return columns.Select(column => column.Column).ToList();
    }

    // The relation is found first, and its comment is then asked for by its number, which the
    // other server is sent, so that only that one row of its pg_description comes back.
    protected override Task<string?> ReadLinkRelationCommentAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken) =>
        link.Kind == SqlLinkKind.SqlServer
        ? ReadSqlServerRelationCommentAsync(link, relation, cancellationToken)
        : ThroughLinkAsync(
            link,
            async () =>
            {
                var found = await ReadAsync(
                    """
                    SELECT c.oid::bigint
                    FROM pg_temp.abcdw_remote_class c
                    JOIN pg_temp.abcdw_remote_namespace n ON n.oid = c.relnamespace
                    WHERE n.nspname = @schema AND c.relname = @name AND c.relkind::text = ANY (@kinds)
                    """,
                    reader => reader.GetInt64(0),
                    cancellationToken,
                    ("schema", relation.Schema),
                    ("name", relation.Name),
                    ("kinds", ReadableKinds));
                if (found.Count == 0)
                {
                    return null;
                }

                var comments = await ReadAsync(
                    """
                    SELECT d.description
                    FROM pg_temp.abcdw_remote_description d
                    WHERE d.objoid = @relation::oid AND d.classoid = 'pg_catalog.pg_class'::regclass AND d.objsubid = 0
                    """,
                    reader => reader.GetString(0),
                    cancellationToken,
                    ("relation", found[0]));
                return comments.FirstOrDefault();
            },
            cancellationToken);

    /// <summary>A column of a relation in another database, and how its type is written in this one.</summary>
    private sealed record RemoteColumn(SqlCatalogColumn Column, string TypeSql);

    /// <summary>
    /// The columns of a relation in the other database, in order. Empty when it has no such
    /// relation. It is called while <see cref="ThroughLinkAsync"/> has the catalog in reach.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A type that comes with PostgreSQL has the same number on every server, so what this
    /// database calls it is what the other one does. A type that someone defined there is
    /// reported with its schema, which no data kind is mapped from, so it is never taken for
    /// a type of the same name here.
    /// </para>
    /// <para>
    /// Shapes are read where this database has PostGIS. A point, a path, or a polygon of
    /// PostgreSQL's own is read as a flat shape, as one of this database is. A type that
    /// someone defined there under the name geometry or geography is taken for the one PostGIS
    /// defines there, and is read as this database's type of that name: the two servers hand
    /// a shape over as text that either reads.
    /// </para>
    /// </remarks>
    private async Task<List<RemoteColumn>> ReadRemoteColumnsAsync(SqlObjectName relation, CancellationToken cancellationToken)
    {
        var found = await ReadAsync(
            """
            SELECT c.oid::bigint, c.relkind::text IN ('r', 'p')
            FROM pg_temp.abcdw_remote_class c
            JOIN pg_temp.abcdw_remote_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema AND c.relname = @name AND c.relkind::text = ANY (@kinds)
            """,
            reader => (Oid: reader.GetInt64(0), IsTable: reader.GetBoolean(1)),
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name),
            ("kinds", ReadableKinds));
        if (found.Count == 0)
        {
            return [];
        }

        // As for a relation of this database, what a type is told in brackets is reported for
        // the columns of tables only. A comment is reported whatever the relation is: it is
        // the description of the relation's row in pg_class, numbered by the column, and the
        // number pg_class has is the same on every server.
        var shapes = FindShapeSchema();
        return await ReadAsync(
            $"""
            SELECT a.attname::text,
                   CASE WHEN own_shape.is_one AND @shapes <> '' THEN 'geometry'
                        WHEN their_shape.is_one AND @shapes <> '' THEN t.typname::text
                        WHEN a.atttypid < 16384 THEN t.typname::text
                        ELSE n.nspname::text || '.' || t.typname::text END,
                   a.attnotnull,
                   CASE WHEN @table AND t.typname IN ('varchar', 'bpchar') AND a.atttypmod > 4
                        THEN a.atttypmod - 4 END,
                   CASE WHEN @table AND t.typname = 'numeric' AND a.atttypmod >= 4
                        THEN ((a.atttypmod - 4) >> 16) & 65535 END,
                   CASE WHEN @table AND t.typname = 'numeric' AND a.atttypmod >= 4
                        THEN (((a.atttypmod - 4) & 2047) # 1024) - 1024 END,
                   CASE WHEN their_shape.is_one AND @shapes <> '' THEN @shapes || '.' || t.typname::text
                        WHEN a.atttypid < 16384 THEN format_type(a.atttypid, a.atttypmod) ELSE '' END,
                   d.description,
                   CASE WHEN a.atttypid < 16384 THEN t.typname::text ELSE n.nspname::text || '.' || t.typname::text END,
                   own_shape.is_one, their_shape.is_one
            FROM pg_temp.abcdw_remote_attribute a
            JOIN pg_temp.abcdw_remote_type t ON t.oid = a.atttypid
            JOIN pg_temp.abcdw_remote_namespace n ON n.oid = t.typnamespace
            CROSS JOIN LATERAL (SELECT a.atttypid < 16384 AND t.typname IN ({OwnShapeTypes}) AS is_one) own_shape
            CROSS JOIN LATERAL (SELECT a.atttypid >= 16384 AND t.typname IN ('geometry', 'geography') AS is_one) their_shape
            LEFT JOIN pg_temp.abcdw_remote_description d
                   ON d.objoid = @relation::oid AND d.classoid = 'pg_catalog.pg_class'::regclass
                  AND d.objsubid = a.attnum
            WHERE a.attrelid = @relation::oid AND a.attnum > 0 AND NOT a.attisdropped
            ORDER BY a.attnum
            """,
            reader => new RemoteColumn(
                new SqlCatalogColumn(
                    reader.GetString(0),
                    reader.GetString(1),
                    !reader.GetBoolean(2),
                    MaxLength: reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    Precision: reader.IsDBNull(4) ? null : reader.GetInt32(4),
                    Scale: reader.IsDBNull(5) ? null : reader.GetInt32(5),
                    Comment: reader.IsDBNull(7) ? null : reader.GetString(7),
                    ShownTypeName: reader.GetString(8),
                    WhyUnusable: shapes is null && (reader.GetBoolean(9) || reader.GetBoolean(10))
                        ? ShapesNeedPostGis(reader.GetString(8))
                        : null,
                    Readings: shapes is not null && reader.GetBoolean(9) ? ReadingsOfOwnShapes : null),
                reader.GetString(6)),
            cancellationToken,
            ("relation", found[0].Oid),
            ("table", found[0].IsTable),
            ("shapes", shapes ?? ""));
    }

    // The rows are read through a foreign table that lasts no longer than the question. It is
    // made in the session's temporary schema, with the columns that have a data kind, and
    // undone with everything else when the catalog is let go of.
    protected override Task<SqlRowSet?> ReadLinkRowsAsync(
        SqlLink link, GetLinkRowsQuery query, CancellationToken cancellationToken) =>
        link.Kind == SqlLinkKind.SqlServer
        ? ReadSqlServerRowsAsync(link, query, cancellationToken)
        : ThroughLinkAsync(
            link,
            async () =>
            {
                var remote = await ReadRemoteColumnsAsync(query.Relation, cancellationToken);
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

                // The names passed the rules for identifiers, so none holds a quote.
                var definitions = usable.Select(column => $"{Quote(column.Column.Name)} {column.TypeSql}");
                await using (var create = CreateCommand(
                    BatchConnection!,
                    BatchTransaction,
                    $"""
                    CREATE FOREIGN TABLE pg_temp.abcdw_peek ({string.Join(", ", definitions)})
                    SERVER {Quote(link.Name)}
                    OPTIONS (schema_name '{query.Relation.Schema}', table_name '{query.Relation.Name}')
                    """))
                {
                    await create.ExecuteNonQueryAsync(cancellationToken);
                }

                // The temporary schema has a name of its own in each session.
                var schema = (await ReadAsync(
                    "SELECT nspname::text FROM pg_namespace WHERE oid = pg_my_temp_schema()",
                    reader => reader.GetString(0),
                    cancellationToken))[0];
                var firstSortable = usable
                    .Select(column => ToColumn(query.Relation, column.Column))
                    .FirstOrDefault(SqlRowRules.CanSort);
                return (SqlRowSet?)await GetRowsAsync(
                    new GetRowsQuery(new SqlObjectName(schema, "abcdw_peek"), query.Limit, query.Offset)
                    {
                        Sorts = query.Sorts.Count > 0 || firstSortable is null
                            ? query.Sorts
                            : [new SqlSort(firstSortable.Name)],
                    },
                    cancellationToken);
            },
            cancellationToken);

    private bool HasDataKind(RemoteColumn column)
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

    // Linked tables

    protected override async Task AddLinkedTableAsync(
        SqlLink link, CreateLinkedTableCommand command, CancellationToken cancellationToken)
    {
        if (link.Kind == SqlLinkKind.SqlServer)
        {
            await AddSqlServerLinkedTableAsync(link, command, cancellationToken);
            return;
        }

        var there = $"{Label(command.Relation)} in {Where(link)}";
        var remote = await ThroughLinkAsync(
            link, () => ReadRemoteColumnsAsync(command.Relation, cancellationToken), cancellationToken);
        if (remote.Count == 0)
        {
            throw new InvalidOperationException($"There is no table or view {there}.");
        }

        var definitions = new List<string>();
        foreach (var column in command.Columns)
        {
            var found = remote.FirstOrDefault(each => each.Column.Name == column.Name)
                ?? throw new InvalidOperationException($"{there} has no column named '{column.Name}'.");
            try
            {
                DataKindOf(found.Column.TypeName, $"Column {Label(command.Relation)}.{column.Name}");
            }
            catch (NotSupportedException)
            {
                throw new InvalidOperationException(
                    $"Column '{column.Name}' of {there} cannot be read here. " +
                    (found.Column.WhyUnusable
                        ?? $"No data kind represents its type, {found.Column.ShownTypeName ?? found.Column.TypeName}."));
            }

            definitions.Add($"{Quote(column)} {found.TypeSql}");
        }

        // The names passed the rules for identifiers, so none holds a quote.
        try
        {
            await RunAsync(
                $"""
                CREATE FOREIGN TABLE {Quote(command.Name)} ({string.Join(", ", definitions)})
                SERVER {Quote(link.Name)}
                OPTIONS (schema_name '{command.Relation.Schema}', table_name '{command.Relation.Name}')
                """,
                cancellationToken);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.DuplicateTable)
        {
            throw new InvalidOperationException($"{Label(command.Name)} already exists.");
        }

        // The other server is asked for nothing until the table is read, so it is read once
        // now. A login that may not read the relation is told here.
        var transaction = BatchTransaction!;
        await SaveAsync(transaction, ReachSavepoint, cancellationToken);
        string? refused = null;
        try
        {
            string[] attempt =
            [
                $"SET LOCAL statement_timeout = '{SqlLinkTest.TimeoutSeconds}s'",
                $"SELECT 1 FROM {Quote(command.Name)} LIMIT 1",
            ];
            foreach (var sql in attempt)
            {
                await using var read = CreateCommand(BatchConnection!, transaction, sql);
                await read.ExecuteNonQueryAsync(cancellationToken);
            }
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.QueryCanceled)
        {
            refused = $"The other server did not answer within {SqlLinkTest.TimeoutSeconds} seconds.";
        }
        catch (PostgresException error)
        {
            refused = OnOneLine(error.MessageText);
        }

        await RollbackToAsync(transaction, ReachSavepoint, cancellationToken);
        if (refused is not null)
        {
            throw new InvalidOperationException($"{there} cannot be read as {link.User}. {AsSentence(refused)}");
        }
    }

    protected override Task RemoveLinkedTableAsync(SqlObjectName name, CancellationToken cancellationToken) =>
        RunAsync($"DROP FOREIGN TABLE IF EXISTS {Quote(name)}", cancellationToken);

    // Asking the other database
    //
    // What PostgreSQL writes of a constraint or an index, it writes with functions that look
    // the thing up in the catalog of the database they run in. Through a foreign table such a
    // function runs here, where the thing is not. So these questions are sent to the other
    // database whole, with the extension dblink, which signs in with the login and password
    // the link keeps and closes its connection when it has the answer.
    //
    // A SQL Server writes neither out. It is asked what they are made of through its own link,
    // which needs nothing more than the link does, and they are written here as it declares them.

    protected override async Task<List<SqlRelationConstraint>?> ReadLinkRelationConstraintsAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken) =>
        link.Kind == SqlLinkKind.SqlServer
            ? await ReadSqlServerConstraintsAsync(link, relation, cancellationToken)
            : ToConstraints(await AskThroughLinkAsync(
                link, About(ConstraintsSql, relation), ConstraintsColumns, ReadConstraint, cancellationToken));

    protected override Task<List<(SqlObjectName Relation, SqlRelationConstraint Key)>> ReadLinkRelationKeysAsync(
        SqlLink link, IReadOnlyList<SqlObjectName> relations, CancellationToken cancellationToken) =>
        link.Kind == SqlLinkKind.SqlServer
            ? ReadSqlServerKeysAsync(link, relations, cancellationToken)
            : AskThroughLinkAsync(link, KeysSql(relations), KeysColumns, ReadKey, cancellationToken);

    protected override async Task<List<SqlRelationIndex>?> ReadLinkRelationIndexesAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken) =>
        link.Kind == SqlLinkKind.SqlServer
            ? await ReadSqlServerIndexesAsync(link, relation, cancellationToken)
            : ToIndexes(await AskThroughLinkAsync(
                link, About(IndexesSql, relation), IndexesColumns, ReadIndexColumn, cancellationToken));

    /// <summary>
    /// A question about a relation, as it is sent to another database: with the schema and
    /// the name written into it, since the values of a statement do not travel with it.
    /// </summary>
    /// <exception cref="ArgumentException">A name has a character that an identifier cannot have.</exception>
    private static string About(string sql, SqlObjectName relation)
    {
        // Only a name that passed the rules for identifiers is written into SQL: it holds no quote.
        CheckCanBeNamed(relation);
        return sql.Replace("@schema", $"'{relation.Schema}'").Replace("@name", $"'{relation.Name}'");
    }

    /// <summary>
    /// Sends a question to the database at the other end of a link, in that database's own
    /// SQL, and reads the rows it answers with. Everything is undone afterwards, and the
    /// transaction goes on whatever the other server did.
    /// </summary>
    /// <param name="link">The link.</param>
    /// <param name="sql">The question. It changes nothing in the other database.</param>
    /// <param name="columns">The columns the answer has, each with its type, as dblink is told to expect them.</param>
    /// <param name="map">Turns a row of the answer into a value.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <exception cref="InvalidOperationException">
    /// The other server could not be reached, refused, or took too long, with the reason.
    /// </exception>
    private async Task<List<T>> AskThroughLinkAsync<T>(
        SqlLink link, string sql, string columns, Func<DbDataReader, T> map, CancellationToken cancellationToken)
    {
        var schema = (await ReadAsync(
            """
            SELECT quote_ident(n.nspname) FROM pg_extension e
            JOIN pg_namespace n ON n.oid = e.extnamespace WHERE e.extname = 'dblink'
            """,
            reader => reader.GetString(0),
            cancellationToken)).FirstOrDefault()
            ?? throw new InvalidOperationException("The extension dblink is not installed in this database.");

        // The answer is kept in a table that lasts no longer than the question, and whatever
        // the other server says instead of answering is caught where it is said and kept as
        // text, as where a link is tried, so that the reason reaches the caller whole. The
        // link and the question travel as values, which a block of this kind cannot be given.
        var ask =
            $"""
            DO $abcdw$
            DECLARE
                state text;
                reason text;
                detail text;
            BEGIN
                CREATE TEMPORARY TABLE abcdw_answer AS
                SELECT * FROM {schema}.dblink(current_setting('abcdw.ask_link'), current_setting('abcdw.ask_question'))
                    AS answer ({columns});
                PERFORM set_config('abcdw.probe_state', '', true);
            EXCEPTION WHEN OTHERS THEN
                GET STACKED DIAGNOSTICS state = RETURNED_SQLSTATE, reason = MESSAGE_TEXT, detail = PG_EXCEPTION_DETAIL;
                PERFORM set_config('abcdw.probe_state', state, true);
                PERFORM set_config('abcdw.probe_reason', reason, true);
                PERFORM set_config('abcdw.probe_detail', COALESCE(detail, ''), true);
            END
            $abcdw$
            """;

        var transaction = BatchTransaction!;
        await SaveAsync(transaction, ReachSavepoint, cancellationToken);
        List<T> rows = [];
        string? refused = null;
        try
        {
            await using (var settings = CreateCommand(
                BatchConnection!,
                transaction,
                "SELECT set_config('abcdw.ask_link', @link, true), set_config('abcdw.ask_question', @question, true)"))
            {
                AddParameters(
                    settings,
                    [new("link", SqlDataKind.String, link.Name), new("question", SqlDataKind.String, sql)]);
                await settings.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var statement in new[] { $"SET LOCAL statement_timeout = '{SqlLinkTest.TimeoutSeconds}s'", ask })
            {
                await using var command = CreateCommand(BatchConnection!, transaction, statement);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            var answered = (await ReadAsync(
                """
                SELECT current_setting('abcdw.probe_state'), current_setting('abcdw.probe_reason', true),
                       current_setting('abcdw.probe_detail', true)
                """,
                reader => (
                    State: reader.GetString(0),
                    Reason: reader.IsDBNull(1) ? "" : reader.GetString(1),
                    Detail: reader.IsDBNull(2) ? "" : reader.GetString(2)),
                cancellationToken))[0];

            if (answered.State.Length > 0)
            {
                refused = ReasonOf(answered.State, answered.Reason, answered.Detail);
            }
            else
            {
                rows = await ReadAsync("SELECT * FROM pg_temp.abcdw_answer", map, cancellationToken);
            }
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.QueryCanceled)
        {
            refused = $"The other server did not answer within {SqlLinkTest.TimeoutSeconds} seconds.";
        }
        catch (PostgresException error)
        {
            refused = OnOneLine(error.MessageText);
        }

        // Any other failure is passed on as it is: the transaction cannot go on after it.
        await RollbackToAsync(transaction, ReachSavepoint, cancellationToken);
        return refused is null
            ? rows
            : throw new InvalidOperationException(
                $"Database {link.Database} on {link.Server} could not be read. {AsSentence(refused)}");
    }

    private static string Where(SqlLink link) => $"database {link.Database} on {link.Server}";

    /// <summary>What a server said, starting with a capital and ending with a full stop.</summary>
    private static string AsSentence(string text)
    {
        var sentence = char.ToUpperInvariant(text[0]) + text[1..];
        return sentence.EndsWith('.') ? sentence : sentence + ".";
    }
}
