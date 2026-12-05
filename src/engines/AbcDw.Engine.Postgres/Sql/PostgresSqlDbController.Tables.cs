using static AbcDw.Engine.Postgres.PostgresSqlDialect;

namespace AbcDw.Engine.Postgres;

// Tables and their columns.
public sealed partial class PostgresSqlDbController
{
    protected override SqlDataKind DataKindOf(string typeName, string owner) =>
        PostgresSqlDialect.DataKindOf(typeName, owner);

    // An identity column never allows null. ALWAYS makes PostgreSQL refuse a value given for it.
    protected override string ColumnSql(SqlColumn column, bool isKey, bool isIndexed) =>
        $"{Quote(column.Name)} {ColumnTypeName(column)}" +
        (column.IsIdentity ? " GENERATED ALWAYS AS IDENTITY" : column.IsNullable ? "" : " NOT NULL");

    protected override IReadOnlyList<string> AlterTableSql(
        SqlObjectName table, IReadOnlyList<SqlColumn> addColumns, IReadOnlyList<SqlColumnName> dropColumns)
    {
        // PostgreSQL takes every change in one statement. An added column allows null unless told otherwise.
        var changes = addColumns
            .Select(column => $"ADD COLUMN {Quote(column.Name)} {ColumnTypeName(column)}")
            .Concat(dropColumns.Select(column => $"DROP COLUMN {Quote(column)}"));
        return [$"ALTER TABLE {Quote(table)} {string.Join(", ", changes)}"];
    }

    protected override Task<List<SqlColumn>> GetTableColumnsAsync(
        SqlObjectName table, CancellationToken cancellationToken) =>
        GetColumnsAsync(table, TableKinds, cancellationToken);

    /// <summary>The primary key columns of a table in key order. Empty for a view or a table with no key.</summary>
    protected override Task<List<SqlColumnName>> GetKeyColumnsAsync(SqlObjectName name, CancellationToken cancellationToken)
    {
        return ReadAsync(
            """
            SELECT a.attname::text
            FROM pg_index i
            JOIN pg_class c ON c.oid = i.indrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            CROSS JOIN LATERAL unnest(i.indkey::int2[]) WITH ORDINALITY AS k (attnum, position)
            JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = k.attnum
            WHERE i.indisprimary AND n.nspname = @schema AND c.relname = @name
            ORDER BY k.position
            """,
            reader => new SqlColumnName(reader.GetString(0)),
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name));
    }

    protected override async Task<string?> GetKeyNameAsync(SqlObjectName table, CancellationToken cancellationToken)
    {
        var names = await ReadAsync(
            """
            SELECT con.conname::text
            FROM pg_constraint con
            JOIN pg_class c ON c.oid = con.conrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema AND c.relname = @name AND con.contype = 'p'
            """,
            reader => reader.GetString(0),
            cancellationToken,
            ("schema", table.Schema),
            ("name", table.Name));
        return names.Count > 0 ? names[0] : null;
    }

    private async Task<List<SqlColumn>> GetColumnsAsync(
        SqlObjectName name, string[] relationKinds, CancellationToken cancellationToken)
    {
        var columns = await GetCatalogColumnsAsync(name, relationKinds, cancellationToken);
        return columns.Select(column => ToColumn(name, column)).ToList();
    }

    private Task<List<SqlCatalogColumn>> GetCatalogColumnsAsync(
        SqlObjectName name, string[] relationKinds, CancellationToken cancellationToken)
    {
        // What a type is told in brackets, such as varchar(20) or numeric(10, 2), is kept in
        // atttypmod, four above the number for text. For a numeric the precision is in its
        // upper half and the scale in the lowest eleven bits, as a signed number.
        return ReadAsync(
            """
            SELECT a.attname::text, t.typname::text, a.attnotnull,
                   c.relkind IN ('r', 'p') AND a.attidentity::text <> '',
                   CASE WHEN c.relkind IN ('r', 'p') AND t.typname IN ('varchar', 'bpchar') AND a.atttypmod > 4
                        THEN a.atttypmod - 4 END,
                   CASE WHEN c.relkind IN ('r', 'p') AND t.typname = 'numeric' AND a.atttypmod >= 4
                        THEN ((a.atttypmod - 4) >> 16) & 65535 END,
                   CASE WHEN c.relkind IN ('r', 'p') AND t.typname = 'numeric' AND a.atttypmod >= 4
                        THEN (((a.atttypmod - 4) & 2047) # 1024) - 1024 END
            FROM pg_attribute a
            JOIN pg_class c ON c.oid = a.attrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_type t ON t.oid = a.atttypid
            WHERE n.nspname = @schema AND c.relname = @name AND c.relkind::text = ANY (@kinds)
              AND a.attnum > 0 AND NOT a.attisdropped
            ORDER BY a.attnum
            """,
            reader => new SqlCatalogColumn(
                reader.GetString(0),
                reader.GetString(1),
                !reader.GetBoolean(2),
                reader.GetBoolean(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4),
                reader.IsDBNull(5) ? null : reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetInt32(6)),
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name),
            ("kinds", relationKinds));
    }
}
