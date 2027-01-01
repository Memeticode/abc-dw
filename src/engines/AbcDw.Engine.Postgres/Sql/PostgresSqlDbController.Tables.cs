using static AbcDw.Engine.Postgres.PostgresSqlDialect;

namespace AbcDw.Engine.Postgres;

// Tables and their columns.
public sealed partial class PostgresSqlDbController
{
    protected override SqlDataKind DataKindOf(string typeName, string owner) =>
        PostgresSqlDialect.DataKindOf(typeName, owner);

    // An added column allows null unless told otherwise.
    protected override string AddColumnsSql(SqlObjectName table, IReadOnlyList<SqlColumn> columns) =>
        $"ALTER TABLE {Quote(table)} " +
        string.Join(", ", columns.Select(column => $"ADD COLUMN {Quote(column.Name)} {_dialect.ColumnTypeName(column)}"));

    protected override string DropColumnsSql(SqlObjectName table, IReadOnlyList<SqlColumnName> columns) =>
        $"ALTER TABLE {Quote(table)} {string.Join(", ", columns.Select(column => $"DROP COLUMN {Quote(column)}"))}";

    protected override string RenameColumnSql(SqlObjectName table, SqlColumnName column, SqlColumnName to) =>
        $"ALTER TABLE {Quote(table)} RENAME COLUMN {Quote(column)} TO {Quote(to)}";

    protected override string ColumnCommentSql(SqlObjectName table, SqlColumnName column, string? comment) =>
        $"COMMENT ON COLUMN {Quote(table)}.{Quote(column)} IS {CommentLiteral(comment)}";

    protected override string TableCommentSql(SqlObjectName table, string? comment) =>
        $"COMMENT ON TABLE {Quote(table)} IS {CommentLiteral(comment)}";

    // Written as an escape string, whose backslashes are doubled, so that it reads the same
    // whatever standard_conforming_strings is set to. A comment of null takes it away.
    private static string CommentLiteral(string? comment) =>
        comment is null ? "NULL" : $"E'{comment.Replace("\\", "\\\\").Replace("'", "''")}'";

    // A table's comment is kept as the description of the table itself, which is a column's
    // description with no column.
    protected override Task<List<(string Table, string Comment)>> GetTableCommentsAsync(
        string schema, string? table, CancellationToken cancellationToken)
    {
        (string, object)[] parameters = table is null
            ? [("schema", schema), ("kinds", TableKinds)]
            : [("schema", schema), ("kinds", TableKinds), ("name", table)];
        return ReadAsync(
            $"""
            SELECT c.relname::text, d.description
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_description d ON d.objoid = c.oid AND d.classoid = 'pg_catalog.pg_class'::regclass AND d.objsubid = 0
            WHERE n.nspname = @schema AND c.relkind::text = ANY (@kinds){(table is null ? "" : " AND c.relname = @name")}
            """,
            reader => (reader.GetString(0), reader.GetString(1)),
            cancellationToken,
            parameters);
    }

    // PostgreSQL takes every alteration in one statement, and changes whether a column allows
    // null without being told its type again. It converts the values of a column to each of
    // the kinds a column can become without being told how.
    protected override Task<IReadOnlyList<string>> AlterColumnsSqlAsync(
        SqlObjectName table, IReadOnlyList<SqlColumnAlteration> columns, CancellationToken cancellationToken)
    {
        var actions = new List<string>();
        foreach (var column in columns)
        {
            var name = Quote(column.To.Name);
            if (column.ChangesKindOrSize)
            {
                actions.Add($"ALTER COLUMN {name} TYPE {_dialect.ColumnTypeName(column.To)}");
            }

            if (column.AllowsNull != column.Current.IsNullable)
            {
                actions.Add($"ALTER COLUMN {name} {(column.AllowsNull ? "DROP" : "SET")} NOT NULL");
            }
        }

        return Task.FromResult<IReadOnlyList<string>>([$"ALTER TABLE {Quote(table)} {string.Join(", ", actions)}"]);
    }

    // PostgreSQL counts characters, so a character outside the Basic Multilingual Plane counts
    // as one where .NET counts two. Taking every other character away leaves those, to be
    // counted once more.
    protected override string TextLengthSql(string column) =>
        $"(char_length({column}) + char_length(regexp_replace({column}, '[\\u0001-\\uFFFF]', '', 'g')))";

    // PostgreSQL keeps track of the columns a view reads, and of nothing a function reads.
    protected override Task<List<SqlColumnReader>> GetColumnReadersAsync(
        SqlObjectName table, CancellationToken cancellationToken)
    {
        return ReadAsync(
            """
            SELECT DISTINCT a.attname::text, vn.nspname::text, v.relname::text
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_depend d ON d.refclassid = 'pg_class'::regclass AND d.refobjid = c.oid AND d.refobjsubid > 0
                            AND d.classid = 'pg_rewrite'::regclass
            JOIN pg_rewrite r ON r.oid = d.objid
            JOIN pg_class v ON v.oid = r.ev_class AND v.oid <> c.oid
            JOIN pg_namespace vn ON vn.oid = v.relnamespace
            JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = d.refobjsubid
            WHERE n.nspname = @schema AND c.relname = @name
            """,
            reader => new SqlColumnReader(
                new SqlColumnName(reader.GetString(0)), new SqlObjectName(reader.GetString(1), reader.GetString(2))),
            cancellationToken,
            ("schema", table.Schema),
            ("name", table.Name));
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
        // An identity column counts with a sequence of its own, which is found by what it
        // depends on and holds where the column starts and how far it goes on each time.
        //
        // What a type is told in brackets, such as varchar(20) or numeric(10, 2), is kept in
        // atttypmod, four above the number for text. For a numeric the precision is in its
        // upper half and the scale in the lowest eleven bits, as a signed number.
        //
        // A comment is read for a table's column only, as the column's other details are.
        //
        // A point, a path, or a polygon of PostgreSQL's own is read as a flat shape, the type
        // geometry of PostGIS, where the database has PostGIS, and shown as what it is.
        return ReadAsync(
            $"""
            SELECT a.attname::text,
                   CASE WHEN own_shape.is_one AND postgis.installed THEN 'geometry' ELSE t.typname::text END,
                   a.attnotnull,
                   c.relkind IN ('r', 'p') AND a.attidentity::text <> '',
                   s.seqstart, s.seqincrement,
                   CASE WHEN c.relkind IN ('r', 'p') AND t.typname IN ('varchar', 'bpchar') AND a.atttypmod > 4
                        THEN a.atttypmod - 4 END,
                   CASE WHEN c.relkind IN ('r', 'p') AND t.typname = 'numeric' AND a.atttypmod >= 4
                        THEN ((a.atttypmod - 4) >> 16) & 65535 END,
                   CASE WHEN c.relkind IN ('r', 'p') AND t.typname = 'numeric' AND a.atttypmod >= 4
                        THEN (((a.atttypmod - 4) & 2047) # 1024) - 1024 END,
                   CASE WHEN c.relkind IN ('r', 'p') THEN col_description(c.oid, a.attnum) END,
                   t.typname::text, own_shape.is_one AND NOT postgis.installed, own_shape.is_one AND postgis.installed,
                   COALESCE((SELECT co.collisdeterministic FROM pg_collation co WHERE co.oid = a.attcollation), true),
                   CASE WHEN a.attcollation NOT IN (0, 'default'::regcollation) THEN a.attcollation::text END
            FROM pg_attribute a
            JOIN pg_class c ON c.oid = a.attrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_type t ON t.oid = a.atttypid
            CROSS JOIN LATERAL (SELECT t.typnamespace = 'pg_catalog'::regnamespace
                                       AND t.typname IN ({OwnShapeTypes}) AS is_one) own_shape
            CROSS JOIN (SELECT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'postgis') AS installed) postgis
            LEFT JOIN (pg_depend d JOIN pg_sequence s ON s.seqrelid = d.objid)
                   ON c.relkind IN ('r', 'p') AND a.attidentity::text <> ''
                  AND d.classid = 'pg_class'::regclass AND d.refclassid = 'pg_class'::regclass
                  AND d.refobjid = a.attrelid AND d.refobjsubid = a.attnum AND d.deptype = 'i'
            WHERE n.nspname = @schema AND c.relname = @name AND c.relkind::text = ANY (@kinds)
              AND a.attnum > 0 AND NOT a.attisdropped
            ORDER BY a.attnum
            """,
            reader => new SqlCatalogColumn(
                reader.GetString(0),
                reader.GetString(1),
                !reader.GetBoolean(2),
                reader.GetBoolean(3),
                reader.IsDBNull(4) ? null : reader.GetInt64(4),
                reader.IsDBNull(5) ? null : reader.GetInt64(5),
                reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetInt32(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                ShownTypeName: reader.GetString(10),
                WhyUnusable: reader.GetBoolean(11) ? ShapesNeedPostGis(reader.GetString(10)) : null,
                Readings: reader.GetBoolean(12) ? ReadingsOfOwnShapes : null,

                // PostgreSQL compares text character for character, unless the column has a
                // collation that was made to take different text for the same.
                ComparesExactly: reader.GetBoolean(13),

                // A collation is told by the number the database knows it by, which no two have. The one a database
                // has for text as it comes is told as none: set against a column of another, PostgreSQL compares
                // by that other, so a column of the database's own is compared as it stands with any. Two columns
                // of two others it refuses to compare until it is told by which.
                Collation: reader.IsDBNull(14) ? null : reader.GetString(14)),
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name),
            ("kinds", relationKinds));
    }
}
