using Microsoft.Data.SqlClient;
using static AbcDw.Engine.SqlServer.SqlServerSqlDialect;

namespace AbcDw.Engine.SqlServer;

// Indexes.
public sealed partial class SqlServerSqlDbController
{
    // SQL Server already sorts null as the smallest value and counts null as a value in a unique index.
    protected override string CreateIndexSql(SqlObjectName table, SqlIndex index)
    {
        var keys = index.KeyColumns.Select(SortSql);
        var include = index.IncludedColumns.Count > 0
            ? $" INCLUDE ({string.Join(", ", index.IncludedColumns.Select(Quote))})"
            : "";

        return $"CREATE {(index.IsUnique ? "UNIQUE " : "")}NONCLUSTERED INDEX {Quote(index.Name)} " +
               $"ON {Quote(table)} ({string.Join(", ", keys)}){include}";
    }

    protected override string DropIndexSql(SqlObjectName table, string index) =>
        $"DROP INDEX {Quote(index)} ON {Quote(table)}";

    // SQL Server counts null as a value in a unique constraint, and judges every constraint
    // when a statement ends.
    protected override string AddUniqueConstraintSql(SqlObjectName table, string name, IReadOnlyList<SqlColumnName> columns) =>
        $"ALTER TABLE {Quote(table)} ADD CONSTRAINT {Quote(name)} UNIQUE ({string.Join(", ", columns.Select(Quote))})";

    // SQL Server reports 1505 when the rows of a table repeat the key of a unique index it is
    // asked to build.
    protected override bool IsDuplicateInNewIndex(Exception exception) => exception is SqlException { Number: 1505 };

    /// <summary>
    /// The statements that give the named text and binary columns an indexable size, for those
    /// that are unbounded now. A table created with the column already indexed needs none.
    /// </summary>
    /// <remarks>
    /// A text column is given the max length that comes with it: the one of the column it is
    /// going to refer to, which SQL Server wants to be the same, or the most it can index.
    /// </remarks>
    protected override async Task<List<string>> IndexableColumnStatementsAsync(
        SqlObjectName table, IReadOnlyList<SqlIndexableColumn> columns, CancellationToken cancellationToken)
    {
        // A max_length of -1 marks an unbounded column such as nvarchar(max).
        var unbounded = await ReadAsync(
            """
            SELECT c.name, TYPE_NAME(c.system_type_id), c.is_nullable
            FROM sys.columns c
            JOIN sys.objects o ON o.object_id = c.object_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE s.name = @schema AND o.name = @name AND o.type = 'U' AND c.max_length = -1
              AND c.object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))
              AND TYPE_NAME(c.system_type_id) IN ('nvarchar', 'varchar', 'varbinary')
            """,
            reader => (Name: reader.GetString(0), Type: reader.GetString(1), IsNullable: reader.GetBoolean(2)),
            cancellationToken,
            ("schema", table.Schema),
            ("name", table.Name));

        var wanted = columns.ToDictionary(column => column.Name.Name, column => column.MaxLength, StringComparer.Ordinal);
        return unbounded
            .Where(column => wanted.ContainsKey(column.Name))
            .Select(column =>
            {
                var type = column.Type switch
                {
                    "nvarchar" => $"nvarchar({wanted[column.Name]})",
                    "varbinary" => TypeName(SqlDataKind.Binary, isKey: true),
                    _ => "varchar(900)",
                };
                return $"ALTER TABLE {Quote(table)} ALTER COLUMN {Quote(column.Name)} {type} " +
                       (column.IsNullable ? "NULL" : "NOT NULL");
            })
            .ToList();
    }

    /// <summary>One column of an index, as the system catalog describes it.</summary>
    private sealed record CatalogIndexColumn(
        string Index, bool IsUnique, string Column, bool IsDescending, bool IsIncluded);

    /// <summary>
    /// The secondary indexes of a table in name order, leaving out the ones <see cref="SqlIndex"/>
    /// cannot describe.
    /// </summary>
    protected override async Task<List<SqlIndex>> GetIndexesAsync(SqlObjectName name, CancellationToken cancellationToken)
    {
        // Index type 2 is a nonclustered rowstore index. Left out: the key's index, indexes that
        // back a unique constraint, filtered indexes, and clustered, columnstore, and other kinds.
        var columns = await ReadAsync(
            """
            SELECT i.name, i.is_unique, c.name, ic.is_descending_key, ic.is_included_column
            FROM sys.indexes i
            JOIN sys.objects o ON o.object_id = i.object_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE s.name = @schema AND o.name = @name AND o.type = 'U' AND i.object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))
              AND i.type = 2 AND i.is_primary_key = 0 AND i.is_unique_constraint = 0
              AND i.has_filter = 0 AND i.is_hypothetical = 0
            ORDER BY i.index_id, ic.is_included_column, ic.key_ordinal, ic.index_column_id
            """,
            reader => new CatalogIndexColumn(
                reader.GetString(0), reader.GetBoolean(1), reader.GetString(2),
                reader.GetBoolean(3), reader.GetBoolean(4)),
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name));

        return columns
            .GroupBy(column => column.Index)
            .Select(index => new SqlIndex
            {
                Name = index.Key,
                KeyColumns = index.Where(column => !column.IsIncluded)
                    .Select(column => new SqlSort(new SqlColumnName(column.Column), column.IsDescending))
                    .ToList(),
                IncludedColumns = index.Where(column => column.IsIncluded)
                    .Select(column => new SqlColumnName(column.Column))
                    .ToList(),
                IsUnique = index.First().IsUnique,
            })
            .OrderBy(index => index.Name, StringComparer.Ordinal)
            .ToList();
    }

    // SQL Server only wants an index's name to be new to its table. The rest of the schema is
    // checked so that it refuses the names PostgreSQL refuses.
    //
    // SQL Server cannot find an index by name without reading every index in the database,
    // and would wait for any that another connection has created and not yet committed. So
    // the indexes are read without waiting, which also counts a name that such a connection
    // is about to take or to give up.
    protected override async Task<bool> IndexNameIsTakenAsync(
        string schema, string index, CancellationToken cancellationToken)
    {
        var rows = await ReadAsync(
            """
            SELECT 1
            FROM sys.indexes i WITH (NOLOCK)
            JOIN sys.objects o WITH (NOLOCK) ON o.object_id = i.object_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE s.name = @schema AND i.name = @index
            UNION ALL
            SELECT 1
            FROM sys.objects o
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE s.name = @schema AND o.name = @index AND o.type IN ('U', 'V', 'SO')
            """,
            reader => reader.GetInt32(0),
            cancellationToken,
            ("schema", schema),
            ("index", index));
        return rows.Count > 0;
    }

    /// <summary>Whether the table has an index of that name, of any kind.</summary>
    protected override async Task<bool> IndexExistsAsync(SqlObjectName table, string index, CancellationToken cancellationToken)
    {
        var rows = await ReadAsync(
            """
            SELECT 1
            FROM sys.indexes i
            JOIN sys.objects o ON o.object_id = i.object_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE s.name = @schema AND o.name = @name AND o.type = 'U' AND i.name = @index
              AND i.object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))
            """,
            reader => reader.GetInt32(0),
            cancellationToken,
            ("schema", table.Schema),
            ("name", table.Name),
            ("index", index));
        return rows.Count > 0;
    }
}
