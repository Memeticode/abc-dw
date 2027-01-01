using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using static AbcDw.Engine.SqlServer.SqlServerSqlDialect;

namespace AbcDw.Engine.SqlServer;

// Tables and their columns.
public sealed partial class SqlServerSqlDbController
{
    /// <summary>
    /// The class of the errors SQL Server gives for a statement that is wrong in itself, such
    /// as one that names a column that does not exist.
    /// </summary>
    private const byte StatementIsWrongClass = 16;

    protected override SqlDataKind DataKindOf(string typeName, string owner) =>
        SqlServerSqlDialect.DataKindOf(typeName, owner);

    protected override string AddColumnsSql(SqlObjectName table, IReadOnlyList<SqlColumn> columns) =>
        $"ALTER TABLE {Quote(table)} ADD " +
        string.Join(", ", columns.Select(column => $"{Quote(column.Name)} {ColumnTypeName(column, isIndexed: false)} NULL"));

    protected override string DropColumnsSql(SqlObjectName table, IReadOnlyList<SqlColumnName> columns) =>
        $"ALTER TABLE {Quote(table)} DROP COLUMN {string.Join(", ", columns.Select(Quote))}";

    // The procedure takes the new name as it is, without brackets. Quoting it checks that it
    // is safe to write into the statement.
    protected override string RenameColumnSql(SqlObjectName table, SqlColumnName column, SqlColumnName to)
    {
        _ = Quote(to);
        return $"EXEC sp_rename N'{Quote(table)}.{Quote(column)}', N'{to.Name}', N'COLUMN'";
    }

    /// <summary>The name of the extended property a column's comment is kept in, as SQL Server's own tools keep it.</summary>
    private const string CommentProperty = "MS_Description";

    // A comment is an extended property of the column, which is added when the column has
    // none and updated when it has one. Its value is a sql_variant, which holds up to 7,500
    // bytes: 3,750 characters of nvarchar, more than a comment can have.
    //
    // The extended properties of every object in the database are kept together, and a
    // change to one is locked until its transaction ends. They are read without waiting for
    // those locks, here and where columns are read: a row another transaction holds is of
    // another table, since a table that is being changed is locked whole. Waiting for it could
    // leave two batches that change tables each waiting for the other.
    protected override string ColumnCommentSql(SqlObjectName table, SqlColumnName column, string? comment)
    {
        // Every name is written as text, which the procedures take without brackets. Quoting
        // the column all the same checks that its name is safe, as for any other statement.
        _ = Quote(column);
        return CommentSql(
            table,
            $", @level2type = N'COLUMN', @level2name = {TextLiteral(column.Name)}",
            $"COLUMNPROPERTY(OBJECT_ID({TextLiteral(Quote(table))}), {TextLiteral(column.Name)}, 'ColumnId')",
            comment);
    }

    // A table's comment is the same extended property, of the table itself, which is a column
    // of number 0.
    protected override string TableCommentSql(SqlObjectName table, string? comment) =>
        CommentSql(table, "", "0", comment);

    /// <summary>The statement that sets or takes away the comment of a table, or of one of its columns.</summary>
    /// <param name="table">The table.</param>
    /// <param name="columnLevel">The level that names the column, after those of the schema and the table, or nothing for the table itself.</param>
    /// <param name="columnId">What finds the number of the column, or 0 for the table itself.</param>
    /// <param name="comment">The comment, or null to take it away.</param>
    private string CommentSql(SqlObjectName table, string columnLevel, string columnId, string? comment)
    {
        var levels =
            $"@level0type = N'SCHEMA', @level0name = {TextLiteral(table.Schema)}, " +
            $"@level1type = N'TABLE', @level1name = {TextLiteral(table.Name)}{columnLevel}";
        var exists =
            $"IF EXISTS (SELECT 1 FROM sys.extended_properties WITH (NOLOCK) WHERE class = 1 AND name = N'{CommentProperty}' " +
            $"AND major_id = OBJECT_ID({TextLiteral(Quote(table))}) " +
            $"AND minor_id = {columnId})";
        return comment is null
            ? $"{exists}\n    EXEC sys.sp_dropextendedproperty @name = N'{CommentProperty}', {levels};"
            : $"{exists}\n    EXEC sys.sp_updateextendedproperty @name = N'{CommentProperty}', @value = {TextLiteral(comment)}, {levels};\n" +
              $"ELSE\n    EXEC sys.sp_addextendedproperty @name = N'{CommentProperty}', @value = {TextLiteral(comment)}, {levels};";
    }

    // One table is found by its name, as its columns are, so that reading it inside a batch
    // passes over the tables other batches are making, as the extended properties are read
    // without waiting. Every table of a schema is read outside batches, to list them.
    protected override Task<List<(string Table, string Comment)>> GetTableCommentsAsync(
        string schema, string? table, CancellationToken cancellationToken) =>
        table is not null
            ? ReadAsync(
                $"""
                SELECT @name, CAST(ep.value AS nvarchar(4000))
                FROM sys.extended_properties ep WITH (NOLOCK)
                WHERE ep.class = 1 AND ep.minor_id = 0 AND ep.name = N'{CommentProperty}'
                  AND ep.major_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name), N'U')
                """,
                reader => (reader.GetString(0), reader.IsDBNull(1) ? "" : reader.GetString(1)),
                cancellationToken,
                ("schema", schema),
                ("name", table))
            : ReadAsync(
                $"""
                SELECT t.name, CAST(ep.value AS nvarchar(4000))
                FROM sys.tables t
                JOIN sys.schemas s ON s.schema_id = t.schema_id
                JOIN sys.extended_properties ep WITH (NOLOCK)
                  ON ep.class = 1 AND ep.major_id = t.object_id AND ep.minor_id = 0 AND ep.name = N'{CommentProperty}'
                WHERE s.name = @schema AND t.is_ms_shipped = 0
                """,
                reader => (reader.GetString(0), reader.IsDBNull(1) ? "" : reader.GetString(1)),
                cancellationToken,
                ("schema", schema));

    // SQL Server alters one column in a statement and is told the column's whole type each
    // time, also when only whether it allows null changes. A column whose kind and size stay
    // is told the type it has, which need not be the one a new column like it would get. A
    // text column keeps a collation of its own, which it would otherwise lose.
    protected override async Task<IReadOnlyList<string>> AlterColumnsSqlAsync(
        SqlObjectName table, IReadOnlyList<SqlColumnAlteration> columns, CancellationToken cancellationToken)
    {
        var declared = await GetDeclaredTypesAsync(table, cancellationToken);
        return columns
            .Select(column =>
            {
                var (type, collation) = declared[column.Current.Name.Name];
                if (column.ChangesKindOrSize)
                {
                    type = ColumnTypeName(column.To, isIndexed: false);
                }

                var collate = collation is not null && column.To.DataKind is SqlDataKind.String ? $" COLLATE {collation}" : "";
                return $"ALTER TABLE {Quote(table)} ALTER COLUMN {Quote(column.To.Name)} {type}{collate} " +
                       (column.AllowsNull ? "NULL" : "NOT NULL");
            })
            .ToArray();
    }

    /// <summary>
    /// The type of each column of a table as it was declared, by column name, with the
    /// column's collation when that is not the database's own.
    /// </summary>
    private async Task<Dictionary<string, (string Type, string? Collation)>> GetDeclaredTypesAsync(
        SqlObjectName table, CancellationToken cancellationToken)
    {
        // max_length is in bytes, two for each character of nvarchar and nchar, and -1 for an
        // unbounded column.
        var columns = await ReadAsync(
            """
            SELECT c.name, TYPE_NAME(c.system_type_id), CAST(c.max_length AS int), CAST(c.precision AS int),
                   CAST(c.scale AS int),
                   CASE WHEN c.collation_name <> CONVERT(sysname, DATABASEPROPERTYEX(DB_NAME(), 'Collation'))
                        THEN c.collation_name END
            FROM sys.columns c
            WHERE c.object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))
            """,
            reader =>
            {
                var type = reader.GetString(1);
                var length = reader.GetInt32(2);
                var declared = type switch
                {
                    "nvarchar" or "nchar" => $"{type}({(length < 0 ? "max" : length / 2)})",
                    "varchar" or "char" or "varbinary" or "binary" => $"{type}({(length < 0 ? "max" : length)})",
                    "decimal" or "numeric" => $"{type}({reader.GetInt32(3)}, {reader.GetInt32(4)})",
                    "datetime2" or "time" or "datetimeoffset" => $"{type}({reader.GetInt32(4)})",
                    _ => type,
                };
                return (Name: reader.GetString(0), Type: declared, Collation: reader.IsDBNull(5) ? null : reader.GetString(5));
            },
            cancellationToken,
            ("schema", table.Schema),
            ("name", table.Name));

        foreach (var column in columns.Where(column => column.Collation is not null))
        {
            if (!Regex.IsMatch(column.Collation!, "^[A-Za-z0-9_]+$"))
            {
                throw new NotSupportedException(
                    $"Column {Label(table)}.{column.Name} has the collation '{column.Collation}', " +
                    "which is not safe to write into a statement.");
            }
        }

        return columns.ToDictionary(column => column.Name, column => (column.Type, column.Collation), StringComparer.Ordinal);
    }

    // The size of the text in bytes, two for each character as .NET counts them. The spaces
    // at the end count, which they do not when SQL Server is asked for the length.
    protected override string TextLengthSql(string column) => $"(DATALENGTH(CAST({column} AS nvarchar(max))) / 2)";

    // SQL Server keeps what each view, trigger, and routine refers to by name, and finds the
    // views that name a table only by reading through all of it. Read the ordinary way, that
    // waits for whatever another connection is in the middle of creating, and the two can end
    // up waiting for each other. So the views are found by the table's name, without waiting,
    // which also counts a view that such a connection is about to make. Each view found is
    // then asked what it reads, and that answer is exact: a view that names another table of
    // the same name, or that is gone again, reads none of this table's columns.
    protected override async Task<List<SqlColumnReader>> GetColumnReadersAsync(
        SqlObjectName table, CancellationToken cancellationToken)
    {
        var views = await GetViewsNamingAsync(table, cancellationToken);
        var readers = new List<SqlColumnReader>();
        foreach (var view in views)
        {
            var columns = await GetColumnsReadByAsync(view, table, cancellationToken);
            readers.AddRange(columns.Select(column => new SqlColumnReader(column, view)));
        }

        return readers;
    }

    /// <summary>
    /// The views whose definition names a relation of that name, found without waiting for
    /// what other connections are in the middle of. A view found this way may name another
    /// relation of the same name, so each is then asked what it really reads.
    /// </summary>
    private Task<List<SqlObjectName>> GetViewsNamingAsync(SqlObjectName relation, CancellationToken cancellationToken) =>
        ReadAsync(
            """
            SELECT SCHEMA_NAME(o.schema_id), o.name
            FROM sys.sql_expression_dependencies d WITH (NOLOCK)
            JOIN sys.objects o WITH (NOLOCK) ON o.object_id = d.referencing_id AND o.type = 'V'
            WHERE d.referenced_entity_name = @name
              AND (d.referenced_schema_name = @schema OR d.referenced_schema_name IS NULL)
            GROUP BY o.schema_id, o.name
            """,
            reader => new SqlObjectName(reader.GetString(0), reader.GetString(1)),
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name));

    /// <summary>The columns of a table that one view reads.</summary>
    private async Task<List<SqlColumnName>> GetColumnsReadByAsync(
        SqlObjectName view, SqlObjectName table, CancellationToken cancellationToken)
    {
        try
        {
            // A view written with * is said to read every column the table has now. It goes
            // on returning the columns the table had when the view was made, so only the
            // ones the view has count.
            return await ReadAsync(
                """
                SELECT r.referenced_minor_name
                FROM sys.dm_sql_referenced_entities(QUOTENAME(@viewSchema) + N'.' + QUOTENAME(@viewName), N'OBJECT') r
                WHERE r.referenced_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))
                  AND r.referenced_minor_name IS NOT NULL
                  AND (r.is_select_all = 0 OR EXISTS (
                      SELECT 1
                      FROM sys.columns vc
                      WHERE vc.object_id = OBJECT_ID(QUOTENAME(@viewSchema) + N'.' + QUOTENAME(@viewName))
                        AND vc.name = r.referenced_minor_name))
                """,
                reader => new SqlColumnName(reader.GetString(0)),
                cancellationToken,
                ("viewSchema", view.Schema),
                ("viewName", view.Name),
                ("schema", table.Schema),
                ("name", table.Name));
        }
        catch (SqlException e) when (e.Class == StatementIsWrongClass)
        {
            // The view no longer works, for example because a column it names is gone, and
            // SQL Server says what is wrong with it instead of what it reads. All that is
            // known is that it names the table, so it counts as reading every column.
            var columns = await GetCatalogColumnsAsync(table, TableTypes, cancellationToken);
            return columns.Select(column => new SqlColumnName(column.Name)).ToList();
        }
    }

    protected override Task<List<SqlColumn>> GetTableColumnsAsync(
        SqlObjectName table, CancellationToken cancellationToken) =>
        GetColumnsAsync(table, TableTypes, cancellationToken);

    /// <summary>The primary key columns of a table in key order. Empty for a view or a table with no key.</summary>
    protected override Task<List<SqlColumnName>> GetKeyColumnsAsync(SqlObjectName name, CancellationToken cancellationToken)
    {
        return ReadAsync(
            """
            SELECT c.name
            FROM sys.indexes i
            JOIN sys.objects o ON o.object_id = i.object_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE i.is_primary_key = 1 AND s.name = @schema AND o.name = @name
              AND i.object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))
            ORDER BY ic.key_ordinal
            """,
            reader => new SqlColumnName(reader.GetString(0)),
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name));
    }

    // The key is kept as an index of the same name, which is found by table without reading
    // the keys of other tables.
    protected override async Task<string?> GetKeyNameAsync(SqlObjectName table, CancellationToken cancellationToken)
    {
        var names = await ReadAsync(
            """
            SELECT i.name
            FROM sys.indexes i
            WHERE i.object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name)) AND i.is_primary_key = 1
            """,
            reader => reader.GetString(0),
            cancellationToken,
            ("schema", table.Schema),
            ("name", table.Name));
        return names.Count > 0 ? names[0] : null;
    }

    private async Task<List<SqlColumn>> GetColumnsAsync(
        SqlObjectName name, string[] types, CancellationToken cancellationToken)
    {
        var columns = await GetCatalogColumnsAsync(name, types, cancellationToken);
        return columns.Select(column => ToColumn(name, column)).ToList();
    }

    private Task<List<SqlCatalogColumn>> GetCatalogColumnsAsync(
        SqlObjectName name, string[] types, CancellationToken cancellationToken)
    {
        // TYPE_NAME of the system type resolves alias types such as sysname to their base type.
        // A type that is made in .NET, such as geography, has no name there, and is named by
        // what the column itself says it is.
        // A view's column also says it is an identity, and has a size, when the table column
        // behind it does, so those are read for tables only. A seed or increment too large
        // for a whole number, which a decimal identity column can have, is left out.
        // max_length is in bytes, two for each character of nvarchar and nchar, and -1 for an
        // unbounded column. A comment is read for a table's column only, as its size is.
        return ReadAsync(
            $"""
            SELECT c.name, COALESCE(TYPE_NAME(c.system_type_id), TYPE_NAME(c.user_type_id)), c.is_nullable,
                   CAST(CASE WHEN o.type = 'U' THEN c.is_identity ELSE 0 END AS bit),
                   CASE WHEN o.type = 'U' THEN TRY_CAST(ic.seed_value AS bigint) END,
                   CASE WHEN o.type = 'U' THEN TRY_CAST(ic.increment_value AS bigint) END,
                   CASE WHEN o.type <> 'U' OR c.max_length <= 0 THEN NULL
                        WHEN TYPE_NAME(c.system_type_id) IN ('nvarchar', 'nchar') THEN c.max_length / 2
                        WHEN TYPE_NAME(c.system_type_id) IN ('varchar', 'char') THEN CAST(c.max_length AS int) END,
                   CASE WHEN o.type = 'U' AND TYPE_NAME(c.system_type_id) IN ('decimal', 'numeric', 'money', 'smallmoney')
                        THEN CAST(c.precision AS int) END,
                   CASE WHEN o.type = 'U' AND TYPE_NAME(c.system_type_id) IN ('decimal', 'numeric', 'money', 'smallmoney')
                        THEN CAST(c.scale AS int) END,
                   CASE WHEN o.type = 'U' THEN CAST(ep.value AS nvarchar(4000)) END,
                   c.collation_name
            FROM sys.columns c
            JOIN sys.objects o ON o.object_id = c.object_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            LEFT JOIN sys.identity_columns ic ON ic.object_id = c.object_id AND ic.column_id = c.column_id
            LEFT JOIN sys.extended_properties ep WITH (NOLOCK) ON ep.class = 1 AND ep.major_id = c.object_id
                                                AND ep.minor_id = c.column_id AND ep.name = N'{CommentProperty}'
            WHERE s.name = @schema AND o.name = @name AND o.type IN ({InTypes(types)})
              AND c.object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))
            ORDER BY c.column_id
            """,
            reader => new SqlCatalogColumn(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetBoolean(2),
                reader.GetBoolean(3),
                reader.IsDBNull(4) ? null : reader.GetInt64(4),
                reader.IsDBNull(5) ? null : reader.GetInt64(5),
                reader.IsDBNull(6) ? null : reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetInt32(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),

                // Only a column of text has a collation, and a view's column has the one its text comes out with.
                Collation: reader.IsDBNull(10) ? null : reader.GetString(10)),
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name));
    }
}
