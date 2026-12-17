using Npgsql;

namespace AbcDw.Engine.Postgres;

// Indexes.
public sealed partial class PostgresSqlDbController
{
    protected override string CreateIndexSql(SqlObjectName table, SqlIndex index)
    {
        // The key is declared with the null order of SortSql, so the index can serve a sort
        // that puts null first.
        var keys = index.KeyColumns.Select(SortSql);
        var include = index.IncludedColumns.Count > 0
            ? $" INCLUDE ({string.Join(", ", index.IncludedColumns.Select(Quote))})"
            : "";
        // By default PostgreSQL lets a unique index hold any number of rows with a null key.
        var unique = index.IsUnique ? " NULLS NOT DISTINCT" : "";

        return $"CREATE {(index.IsUnique ? "UNIQUE " : "")}INDEX {Quote(index.Name)} ON {Quote(table)} " +
               $"({string.Join(", ", keys)}){include}{unique}";
    }

    // Null counts as a value, as it does in a unique index. A constraint that can be deferred
    // is judged when a statement ends even while it is not deferred, which is what lets one
    // statement pass a value from a row to another.
    protected override string AddUniqueConstraintSql(SqlObjectName table, string name, IReadOnlyList<SqlColumnName> columns) =>
        $"ALTER TABLE {Quote(table)} ADD CONSTRAINT {Quote(name)} UNIQUE NULLS NOT DISTINCT " +
        $"({string.Join(", ", columns.Select(Quote))}) DEFERRABLE INITIALLY IMMEDIATE";

    // PostgreSQL reports rows that repeat the key of an index it is building as it reports a
    // row that repeats the key of one that is there.
    protected override bool IsDuplicateInNewIndex(Exception exception) =>
        IsError(exception, PostgresErrorCodes.UniqueViolation);

    // In PostgreSQL an index is named within its schema, not within its table.
    protected override string DropIndexSql(SqlObjectName table, string index) =>
        $"DROP INDEX {Quote(new SqlObjectName(table.Schema, index))}";

    /// <summary>One column of an index, as the system catalog describes it.</summary>
    private sealed record CatalogIndexColumn(
        string Index, bool IsUnique, bool NullsNotDistinct, string Column, bool IsKey, int Options);

    private const int DescendingOption = 1;
    private const int NullsFirstOption = 2;

    /// <summary>
    /// The secondary indexes of a table in name order, leaving out the ones <see cref="SqlIndex"/>
    /// cannot describe.
    /// </summary>
    protected override async Task<List<SqlIndex>> GetIndexesAsync(SqlObjectName name, CancellationToken cancellationToken)
    {
        // Left out here: the key's index, indexes that back a constraint, partial and expression
        // indexes, and every kind of index other than a B-tree.
        var columns = await ReadAsync(
            """
            SELECT ic.relname::text, i.indisunique, i.indnullsnotdistinct, a.attname::text,
                   k.position <= i.indnkeyatts, COALESCE(k.options, 0)::int
            FROM pg_index i
            JOIN pg_class t ON t.oid = i.indrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            JOIN pg_class ic ON ic.oid = i.indexrelid
            JOIN pg_am am ON am.oid = ic.relam
            CROSS JOIN LATERAL unnest(i.indkey::int2[], i.indoption::int2[])
                       WITH ORDINALITY AS k (attnum, options, position)
            JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = k.attnum
            WHERE n.nspname = @schema AND t.relname = @name
              AND am.amname = 'btree' AND i.indisvalid AND NOT i.indisprimary
              AND i.indpred IS NULL AND i.indexprs IS NULL
              AND NOT EXISTS (
                  -- A foreign key also names the unique index it refers to, which is still an index.
                  SELECT 1 FROM pg_constraint con WHERE con.conindid = i.indexrelid AND con.contype <> 'f')
            ORDER BY ic.relname, k.position
            """,
            reader => new CatalogIndexColumn(
                reader.GetString(0), reader.GetBoolean(1), reader.GetBoolean(2),
                reader.GetString(3), reader.GetBoolean(4), reader.GetInt32(5)),
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name));

        return columns
            .GroupBy(column => column.Index)
            // Also left out: an index whose null order, or whose treatment of null in a unique
            // key, differs from the one ABCDw declares.
            .Where(index => index.All(column =>
                (!column.IsKey || IsDescending(column) != NullsFirst(column))
                && (!column.IsUnique || column.NullsNotDistinct)))
            .Select(index => new SqlIndex
            {
                Name = index.Key,
                KeyColumns = index.Where(column => column.IsKey)
                    .Select(column => new SqlSort(new SqlColumnName(column.Column), IsDescending(column)))
                    .ToList(),
                IncludedColumns = index.Where(column => !column.IsKey)
                    .Select(column => new SqlColumnName(column.Column))
                    .ToList(),
                IsUnique = index.First().IsUnique,
            })
            .OrderBy(index => index.Name, StringComparer.Ordinal)
            .ToList();

        static bool IsDescending(CatalogIndexColumn column) => (column.Options & DescendingOption) != 0;
        static bool NullsFirst(CatalogIndexColumn column) => (column.Options & NullsFirstOption) != 0;
    }

    // PostgreSQL keeps indexes, tables, views, and sequences of a schema under one set of names.
    protected override async Task<bool> IndexNameIsTakenAsync(
        string schema, string index, CancellationToken cancellationToken)
    {
        var rows = await ReadAsync(
            """
            SELECT 1
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = @schema AND c.relname = @index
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
            FROM pg_index i
            JOIN pg_class t ON t.oid = i.indrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            JOIN pg_class ic ON ic.oid = i.indexrelid
            WHERE n.nspname = @schema AND t.relname = @name AND ic.relname = @index
            """,
            reader => reader.GetInt32(0),
            cancellationToken,
            ("schema", table.Schema),
            ("name", table.Name),
            ("index", index));
        return rows.Count > 0;
    }
}
