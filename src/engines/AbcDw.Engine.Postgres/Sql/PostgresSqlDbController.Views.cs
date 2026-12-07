using System.Data;
using Npgsql;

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
        if (!await TryRunAsync(replace, e => IsError(e, InvalidTableDefinition), cancellationToken))
        {
            await RunInTransactionAsync(
                [$"DROP VIEW {name}", $"CREATE VIEW {name} AS {view.Definition}"], cancellationToken);
        }
    }

    protected override async Task<SqlView?> GetViewAsync(SqlObjectName name, CancellationToken cancellationToken)
    {
        var definitions = await ReadAsync(
            """
            SELECT pg_get_viewdef(c.oid, true)
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema AND c.relname = @name AND c.relkind = 'v'
            """,
            reader => reader.GetString(0),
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
            Definition = definitions[0],
            Columns = await GetColumnsAsync(name, ViewKinds, cancellationToken),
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

    protected override async Task<IReadOnlyList<SqlColumn>> GetQueryColumnsAsync(
        string sql, CancellationToken cancellationToken)
    {
        // Asking for the result's shape only: the statement is planned but returns no rows.
        var probe = $"SELECT * FROM (\n{sql.Trim().TrimEnd(';')}\n) AS abcdw_query LIMIT 0";
        await using var connection = BatchConnection is null
            ? await _dataSource.OpenConnectionAsync(cancellationToken)
            : null;

        try
        {
            await using var command = new NpgsqlCommand(
                probe, (NpgsqlConnection?)BatchConnection ?? connection, (NpgsqlTransaction?)BatchTransaction);
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SchemaOnly, cancellationToken);

            var columns = new List<SqlColumn>();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                var name = reader.GetName(i);
                columns.Add(new SqlColumn
                {
                    Name = new SqlColumnName(name),
                    DataKind = DataKindOf(reader.GetPostgresType(i).InternalName, $"Query column '{name}'"),
                    IsNullable = true,
                });
            }

            return columns;
        }
        catch (PostgresException e)
        {
            throw new InvalidOperationException($"The query is not valid: {e.MessageText}", e);
        }
    }
}
