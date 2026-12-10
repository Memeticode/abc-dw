
using Npgsql;

namespace AbcDw.Engine.Postgres;

// Foreign keys.
public sealed partial class PostgresSqlDbController
{
    /// <summary>One column of a foreign key, as the system catalog describes it.</summary>
    private sealed record CatalogForeignKeyColumn(
        string ForeignKey, SqlObjectName ReferencedTable, string Column, string ReferencedColumn, bool Cascades);

    /// <summary>
    /// The foreign keys of a table in name order, leaving out the ones <see cref="SqlForeignKey"/>
    /// cannot describe.
    /// </summary>
    protected override async Task<List<SqlForeignKey>> GetForeignKeysAsync(
        SqlObjectName name, CancellationToken cancellationToken)
    {
        // Left out here: foreign keys that do anything on delete but refuse or cascade, that do
        // anything at all on update, are deferrable, are not yet validated, or match composite
        // keys in a way other than the default.
        var columns = await ReadAsync(
            """
            SELECT con.conname::text, rn.nspname::text, rt.relname::text, a.attname::text, ra.attname::text,
                   con.confdeltype = 'c'
            FROM pg_constraint con
            JOIN pg_class t ON t.oid = con.conrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            JOIN pg_class rt ON rt.oid = con.confrelid
            JOIN pg_namespace rn ON rn.oid = rt.relnamespace
            CROSS JOIN LATERAL unnest(con.conkey, con.confkey)
                       WITH ORDINALITY AS k (attnum, referenced_attnum, position)
            JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = k.attnum
            JOIN pg_attribute ra ON ra.attrelid = rt.oid AND ra.attnum = k.referenced_attnum
            WHERE n.nspname = @schema AND t.relname = @name AND con.contype = 'f'
              AND con.confdeltype IN ('a', 'c') AND con.confupdtype = 'a' AND con.confmatchtype = 's'
              AND con.convalidated AND NOT con.condeferrable
            ORDER BY con.conname, k.position
            """,
            reader => new CatalogForeignKeyColumn(
                reader.GetString(0),
                new SqlObjectName(reader.GetString(1), reader.GetString(2)),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetBoolean(5)),
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name));

        return columns
            .GroupBy(column => column.ForeignKey)
            .Select(foreignKey => new SqlForeignKey
            {
                Name = foreignKey.Key,
                Columns = foreignKey.Select(column => new SqlColumnName(column.Column)).ToList(),
                ReferencedTable = foreignKey.First().ReferencedTable,
                ReferencedColumns = foreignKey.Select(column => new SqlColumnName(column.ReferencedColumn)).ToList(),
                OnDelete = foreignKey.First().Cascades ? SqlForeignKeyAction.Cascade : SqlForeignKeyAction.NoAction,
            })
            .OrderBy(foreignKey => foreignKey.Name, StringComparer.Ordinal)
            .ToList();
    }

    protected override bool IsMissingRowInNewForeignKey(Exception exception) =>
        IsError(exception, PostgresErrorCodes.ForeignKeyViolation);

    // PostgreSQL only wants a constraint's name to be new to its table. The rest of the schema
    // is checked so that it refuses the names SQL Server refuses.
    protected override async Task<bool> ForeignKeyNameIsTakenAsync(
        string schema, string foreignKey, CancellationToken cancellationToken)
    {
        var rows = await ReadAsync(
            """
            SELECT 1
            FROM pg_constraint con
            JOIN pg_namespace n ON n.oid = con.connamespace
            WHERE n.nspname = @schema AND con.conname = @foreign_key
            UNION ALL
            SELECT 1
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema AND c.relname = @foreign_key AND c.relkind IN ('r', 'p', 'v', 'm', 'f')
            UNION ALL
            SELECT 1
            FROM pg_proc p
            JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname = @schema AND p.proname = @foreign_key
            """,
            reader => reader.GetInt32(0),
            cancellationToken,
            ("schema", schema),
            ("foreign_key", foreignKey));
        return rows.Count > 0;
    }

    /// <summary>Whether the table has a foreign key of that name, of any kind.</summary>
    protected override async Task<bool> ForeignKeyExistsAsync(
        SqlObjectName table, string foreignKey, CancellationToken cancellationToken)
    {
        var rows = await ReadAsync(
            """
            SELECT 1
            FROM pg_constraint con
            JOIN pg_class t ON t.oid = con.conrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            WHERE n.nspname = @schema AND t.relname = @name AND con.contype = 'f' AND con.conname = @foreign_key
            """,
            reader => reader.GetInt32(0),
            cancellationToken,
            ("schema", table.Schema),
            ("name", table.Name),
            ("foreign_key", foreignKey));
        return rows.Count > 0;
    }

    protected override Task<List<SqlObjectName>> GetReferencingTablesAsync(
        SqlObjectName table, CancellationToken cancellationToken)
    {
        return ReadAsync(
            """
            SELECT DISTINCT n.nspname::text, t.relname::text
            FROM pg_constraint con
            JOIN pg_class t ON t.oid = con.conrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            JOIN pg_class rt ON rt.oid = con.confrelid
            JOIN pg_namespace rn ON rn.oid = rt.relnamespace
            WHERE rn.nspname = @schema AND rt.relname = @name AND con.contype = 'f'
            """,
            reader => new SqlObjectName(reader.GetString(0), reader.GetString(1)),
            cancellationToken,
            ("schema", table.Schema),
            ("name", table.Name));
    }
}
