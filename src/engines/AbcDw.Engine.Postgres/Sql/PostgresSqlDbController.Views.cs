using System.Data;
using System.Globalization;
using Npgsql;
using Npgsql.PostgresTypes;

namespace AbcDw.Engine.Postgres;

// Views, and describing queries.
public sealed partial class PostgresSqlDbController
{
    private const string InvalidTableDefinition = "42P16";

    protected override async Task CreateOrReplaceViewAsync(SqlView view, CancellationToken cancellationToken)
    {
        var name = Quote(view.Name);
        // PostgreSQL only replaces a view in place when the existing columns keep their names,
        // types, and order. Otherwise the view has to be dropped and created again.
        var replace = $"CREATE OR REPLACE VIEW {name} AS {view.Definition}";
        await CheckIsOneStatementAsync(replace, cancellationToken);
        if (!await TryRunAsync(replace, e => IsError(e, InvalidTableDefinition), cancellationToken))
        {
            await RunInTransactionAsync(
                [$"DROP VIEW {name}", $"CREATE VIEW {name} AS {view.Definition}"], cancellationToken);
        }

        if (view.Owner is { } owner)
        {
            // From here on the view reads its tables with the rights of the role, whoever reads the view.
            await RunAsync($"ALTER VIEW {name} OWNER TO {Quote(owner)}", cancellationToken);
        }
    }

    // Run as text with EXECUTE, so that no name in the view is taken for one of the procedure's.
    protected override IReadOnlyList<string> CreateViewInProcedureSql(SqlView view)
    {
        var create = $"CREATE VIEW {Quote(view.Name)} AS {view.Definition}";
        var tag = PostgresSqlDialect.DollarTag(create);
        return view.Owner is { } owner
            ? [$"EXECUTE {tag}{create}{tag}", $"ALTER VIEW {Quote(view.Name)} OWNER TO {Quote(owner)}"]
            : [$"EXECUTE {tag}{create}{tag}"];
    }

    /// <summary>
    /// Refuses the statement that creates a view when PostgreSQL does not take it as exactly
    /// one statement.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The text holds more than one statement, or cannot be read as a statement at all.
    /// </exception>
    /// <remarks>
    /// <para>
    /// The driver cuts the text of a command at each semicolon and sends the pieces one after
    /// another, so text that a person wrote could carry a statement of its own behind a view's
    /// SELECT. Asked to prepare the text as it is, without running it, PostgreSQL itself says
    /// whether it is one statement. It is asked on a connection of its own, so that being
    /// told no does not end a transaction the view is being created in.
    /// </para>
    /// <para>
    /// PostgreSQL gives one code both for text that is more than one statement and for text it
    /// cannot read as a statement, and either way the text is refused here, so that nothing
    /// of it is run whatever a later version of the server calls the first. What else is wrong
    /// with a definition, such as a column that does not exist, is said when the text is run.
    /// </para>
    /// </remarks>
    private async Task CheckIsOneStatementAsync(string createView, CancellationToken cancellationToken)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var batch = new NpgsqlBatch(connection) { BatchCommands = { new NpgsqlBatchCommand(createView) } };
        try
        {
            await using var reader = await batch.ExecuteReaderAsync(CommandBehavior.SchemaOnly, cancellationToken);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.SyntaxError)
        {
            // The part of the server that refuses more than one statement is the one that prepares.
            throw new InvalidOperationException(
                e.Routine == "exec_parse_message"
                    ? "A view is defined by one SELECT statement, and this definition holds more than one statement."
                    : $"The definition of the view is not valid: {e.MessageText}",
                e);
        }
        catch (PostgresException)
        {
            // Said again, in full, when the statement is run.
        }
    }

    protected override async Task<SqlView?> GetViewAsync(SqlObjectName name, CancellationToken cancellationToken)
    {
        var definitions = await ReadAsync(
            """
            SELECT pg_get_viewdef(c.oid, true), pg_get_userbyid(c.relowner)::text
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema AND c.relname = @name AND c.relkind = 'v'
            """,
            reader => (Definition: reader.GetString(0), Owner: reader.GetString(1)),
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name));

        if (definitions.Count == 0)
        {
            return null;
        }

        return new SqlView
        {
            Name = name,
            Definition = definitions[0].Definition,
            Columns = await GetColumnsAsync(name, ViewKinds, cancellationToken),
            Owner = definitions[0].Owner,
        };
    }

    protected override Task<List<SqlObjectName>> GetViewDependenciesAsync(
        SqlObjectName view, CancellationToken cancellationToken)
    {
        return ReadAsync(
            """
            SELECT rn.nspname::text, rc.relname::text
            FROM pg_class v
            JOIN pg_namespace vn ON vn.oid = v.relnamespace
            JOIN pg_rewrite r ON r.ev_class = v.oid
            JOIN pg_depend d ON d.classid = 'pg_rewrite'::regclass AND d.objid = r.oid
                            AND d.refclassid = 'pg_class'::regclass
            JOIN pg_class rc ON rc.oid = d.refobjid
            JOIN pg_namespace rn ON rn.oid = rc.relnamespace
            WHERE vn.nspname = @schema AND v.relname = @name AND v.relkind = 'v' AND rc.oid <> v.oid
            UNION
            SELECT pn.nspname::text, p.proname::text
            FROM pg_class v
            JOIN pg_namespace vn ON vn.oid = v.relnamespace
            JOIN pg_rewrite r ON r.ev_class = v.oid
            JOIN pg_depend d ON d.classid = 'pg_rewrite'::regclass AND d.objid = r.oid
                            AND d.refclassid = 'pg_proc'::regclass
            JOIN pg_proc p ON p.oid = d.refobjid
            JOIN pg_namespace pn ON pn.oid = p.pronamespace
            WHERE vn.nspname = @schema AND v.relname = @name AND v.relkind = 'v'
            ORDER BY 1, 2
            """,
            reader => new SqlObjectName(reader.GetString(0), reader.GetString(1)),
            cancellationToken,
            ("schema", view.Schema),
            ("name", view.Name));
    }

    // PostgreSQL records what the rule behind each view depends on. A materialized view has
    // such a rule too, so it is found as well.
    protected override Task<List<SqlObjectName>> GetReadingViewsAsync(
        SqlObjectName relation, CancellationToken cancellationToken)
    {
        return ReadAsync(
            """
            SELECT DISTINCT vn.nspname::text, v.relname::text
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_depend d ON d.refclassid = 'pg_class'::regclass AND d.refobjid = c.oid
                            AND d.classid = 'pg_rewrite'::regclass
            JOIN pg_rewrite r ON r.oid = d.objid
            JOIN pg_class v ON v.oid = r.ev_class AND v.oid <> c.oid
            JOIN pg_namespace vn ON vn.oid = v.relnamespace
            WHERE n.nspname = @schema AND c.relname = @name
            """,
            reader => new SqlObjectName(reader.GetString(0), reader.GetString(1)),
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name));
    }

    // A view's rule depends on each column it uses, and on every column for SELECT *.
    protected override Task<List<SqlViewColumnRead>> GetViewColumnReadsAsync(
        SqlObjectName relation, CancellationToken cancellationToken) =>
        ReadAsync(
            """
            SELECT DISTINCT vn.nspname::text, v.relname::text, a.attname::text
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_depend d ON d.refclassid = 'pg_class'::regclass AND d.refobjid = c.oid
                            AND d.classid = 'pg_rewrite'::regclass AND d.refobjsubid > 0
            JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = d.refobjsubid
            JOIN pg_rewrite r ON r.oid = d.objid
            JOIN pg_class v ON v.oid = r.ev_class AND v.oid <> c.oid
            JOIN pg_namespace vn ON vn.oid = v.relnamespace
            WHERE n.nspname = @schema AND c.relname = @name
            """,
            reader => new SqlViewColumnRead(new SqlObjectName(reader.GetString(0), reader.GetString(1)), new SqlColumnName(reader.GetString(2))),
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name));

    // What a type is told in brackets, such as varchar(20) or numeric(10, 2), comes with the
    // description of a column that the statement passes on as it is. PostgreSQL does not
    // work out the size of a computed column, and does not say whether any column of a
    // statement can be null.
    protected override async Task<List<SqlCatalogColumn>> DescribeQueryAsync(
        string sql, CancellationToken cancellationToken)
    {
        // Asking for the result's shape only: the statement is planned but returns no rows. It
        // is sent as it is, so text that holds more than one statement is refused by
        // PostgreSQL and no part of it is run.
        const string opening = "SELECT * FROM (\n";
        var probe = $"{opening}{sql.Trim().TrimEnd(';')}\n) AS abcdw_query LIMIT 0";
        await using var connection = BatchConnection is null
            ? await _dataSource.OpenConnectionAsync(cancellationToken)
            : null;

        try
        {
            var columns = new List<SqlCatalogColumn>();
            var unknown = new Dictionary<int, uint>();
            await using (var batch = new NpgsqlBatch(
                (NpgsqlConnection?)BatchConnection ?? connection, (NpgsqlTransaction?)BatchTransaction)
            {
                BatchCommands = { new NpgsqlBatchCommand(probe) },
            })
            {
                await using var reader = await batch.ExecuteReaderAsync(CommandBehavior.SchemaOnly, cancellationToken);
                var described = await reader.GetColumnSchemaAsync(cancellationToken);
                for (var i = 0; i < described.Count; i++)
                {
                    var postgresType = reader.GetPostgresType(i);
                    if (postgresType is UnknownBackendType)
                    {
                        unknown[i] = reader.GetDataTypeOID(i);
                    }

                    var type = postgresType.InternalName;
                    var column = described[i];
                    columns.Add(new SqlCatalogColumn(
                        column.ColumnName,
                        type,
                        IsNullable: true,
                        MaxLength: type is "varchar" or "bpchar" && column.ColumnSize > 0 ? column.ColumnSize : null,
                        Precision: type is "numeric" && column.NumericPrecision > 0 ? column.NumericPrecision : null,
                        Scale: type is "numeric" && column.NumericPrecision > 0 ? column.NumericScale : null));
                }
            }

            // The driver learns the types of a database when it first connects to it. A type
            // that was made since, such as those of an extension that was installed while the
            // host ran, it knows by number alone, so the database is asked for its name.
            if (unknown.Count > 0)
            {
                var numbers = string.Join(", ", unknown.Values.Distinct().Select(oid => oid.ToString(CultureInfo.InvariantCulture)));
                var names = (await ReadAsync(
                        $"SELECT oid::bigint, typname::text FROM pg_type WHERE oid IN ({numbers})",
                        reader => (Oid: (uint)reader.GetInt64(0), Name: reader.GetString(1)),
                        cancellationToken))
                    .ToDictionary(type => type.Oid, type => type.Name);
                foreach (var (index, oid) in unknown)
                {
                    if (names.TryGetValue(oid, out var name))
                    {
                        columns[index] = columns[index] with { TypeName = name };
                    }
                }
            }

            return columns;
        }
        catch (PostgresException e)
        {
            var message = $"The query is not valid: {e.MessageText}";
            if (e.Position < 1)
            {
                throw SqlStatementException.Near(message, sql, null, e.MessageText, e);
            }

            // PostgreSQL counts in characters from one, and in what it was sent: the statement
            // without the blanks before it, after the opening of the probe. A .NET string counts
            // a character outside the basic plane as two.
            var inProbe = 0;
            for (var character = 1; character < e.Position && inProbe < probe.Length; character++)
            {
                inProbe += char.IsHighSurrogate(probe[inProbe]) ? 2 : 1;
            }

            var blanksBefore = sql.Length - sql.TrimStart().Length;
            throw SqlStatementException.At(message, sql, inProbe - opening.Length + blanksBefore, e);
        }
    }
}
