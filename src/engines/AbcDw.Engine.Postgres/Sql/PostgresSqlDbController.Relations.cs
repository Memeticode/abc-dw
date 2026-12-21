using System.Data.Common;

namespace AbcDw.Engine.Postgres;

// Everything rows can be read from.
public sealed partial class PostgresSqlDbController
{
    // A partition is read through the table it is part of, so it is not listed on its own.
    // PostgreSQL keeps every name that starts with pg_ for schemas of its own. What an
    // extension brought with it, such as the table of coordinate systems of PostGIS, is the
    // database's equipment and nobody's data, so it is not listed either.
    protected override Task<List<SqlRelation>> GetAllRelationsAsync(CancellationToken cancellationToken) =>
        ReadAsync(
            """
            SELECT n.nspname::text, c.relname::text, c.relkind::text
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind::text = ANY (@kinds) AND NOT c.relispartition
              AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%'
              AND NOT EXISTS (SELECT 1 FROM pg_depend d
                               WHERE d.classid = 'pg_class'::regclass AND d.objid = c.oid AND d.deptype = 'e')
            """,
            reader => new SqlRelation(
                new SqlObjectName(reader.GetString(0), reader.GetString(1)), RelationKindOf(reader.GetString(2))),
            cancellationToken,
            ("kinds", ReadableKinds));

    private static SqlRelationKind RelationKindOf(string relkind) => relkind switch
    {
        "v" => SqlRelationKind.View,
        "m" => SqlRelationKind.MaterializedView,
        "f" => SqlRelationKind.ForeignTable,
        _ => SqlRelationKind.Table,
    };

    // A comment on a column, of a view as of a table, is kept as the description of the
    // relation's row in pg_class, numbered by the column.
    protected override async Task<Dictionary<string, string>> ReadColumnCommentsAsync(
        SqlObjectName relation, CancellationToken cancellationToken)
    {
        var comments = await ReadAsync(
            """
            SELECT a.attname::text, d.description
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
            JOIN pg_description d ON d.objoid = c.oid AND d.classoid = 'pg_catalog.pg_class'::regclass
                                 AND d.objsubid = a.attnum
            WHERE n.nspname = @schema AND c.relname = @name AND c.relkind::text = ANY (@kinds)
            """,
            reader => (Column: reader.GetString(0), Comment: reader.GetString(1)),
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name),
            ("kinds", ReadableKinds));
        return comments.ToDictionary(each => each.Column, each => each.Comment, StringComparer.Ordinal);
    }

    // A comment on the relation itself is the description of its row in pg_class with no
    // column's number.
    protected override async Task<string?> ReadRelationCommentAsync(
        SqlObjectName relation, CancellationToken cancellationToken)
    {
        var comments = await ReadAsync(
            """
            SELECT d.description
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_description d ON d.objoid = c.oid AND d.classoid = 'pg_catalog.pg_class'::regclass
                                 AND d.objsubid = 0
            WHERE n.nspname = @schema AND c.relname = @name AND c.relkind::text = ANY (@kinds)
            """,
            reader => reader.GetString(0),
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name),
            ("kinds", ReadableKinds));
        return comments.FirstOrDefault();
    }

    // Constraints and indexes
    //
    // Each of the two statements below is asked of this database for a relation that is in
    // it, and of the database at the other end of a link for one that is there, word for word.
    // So it reads only what every PostgreSQL from version 11 on has in its catalog, and what
    // it returns is told by position, with nothing but text, numbers, and yes or no in it.
    //
    // The first part of each returns one row, with no name in it, when the relation is there.
    // That tells a relation that has no constraints from one that does not exist, in one
    // question. The kinds of relation are the ones ReadableKinds lists.

    /// <summary>
    /// The constraints of the relation named by <c>@schema</c> and <c>@name</c>. A constraint
    /// that was copied to the table for one of its partitions is not one of its own. That a
    /// column must have a value, which PostgreSQL 18 keeps as a constraint as well, is told
    /// with the column.
    /// </summary>
    private const string ConstraintsSql =
        """
        SELECT NULL::text, NULL::text, NULL::text[], NULL::text, NULL::text, NULL::text[], NULL::text, NULL::boolean
        FROM pg_class t
        JOIN pg_namespace n ON n.oid = t.relnamespace
        WHERE n.nspname = @schema AND t.relname = @name AND t.relkind IN ('r', 'p', 'v', 'm', 'f')
        UNION ALL
        SELECT con.conname::text, con.contype::text,
               ARRAY(SELECT a.attname::text
                     FROM unnest(con.conkey) WITH ORDINALITY AS k (attnum, position)
                     JOIN pg_attribute a ON a.attrelid = con.conrelid AND a.attnum = k.attnum
                     ORDER BY k.position),
               rn.nspname::text, rt.relname::text,
               ARRAY(SELECT a.attname::text
                     FROM unnest(con.confkey) WITH ORDINALITY AS k (attnum, position)
                     JOIN pg_attribute a ON a.attrelid = con.confrelid AND a.attnum = k.attnum
                     ORDER BY k.position),
               pg_get_constraintdef(con.oid, true), con.convalidated
        FROM pg_constraint con
        JOIN pg_class t ON t.oid = con.conrelid
        JOIN pg_namespace n ON n.oid = t.relnamespace
        LEFT JOIN pg_class rt ON rt.oid = con.confrelid
        LEFT JOIN pg_namespace rn ON rn.oid = rt.relnamespace
        WHERE n.nspname = @schema AND t.relname = @name AND t.relkind IN ('r', 'p', 'v', 'm', 'f')
          AND con.contype IN ('p', 'u', 'f', 'c', 'x') AND con.conparentid = 0
        """;

    /// <summary>
    /// The primary keys and the foreign keys of the relations listed, one row each, after the
    /// schema and the name of the relation it belongs to, and otherwise as
    /// <see cref="ConstraintsSql"/> returns a constraint. The list is written into the
    /// statement, so that the same question can be sent through a link, where the values of a
    /// statement do not travel with it.
    /// </summary>
    /// <param name="relations">The relations, whose names passed the rules for identifiers and so hold no quote.</param>
    private static string KeysSql(IEnumerable<SqlObjectName> relations) =>
        $"""
        SELECT n.nspname::text, t.relname::text, con.conname::text, con.contype::text,
               ARRAY(SELECT a.attname::text
                     FROM unnest(con.conkey) WITH ORDINALITY AS k (attnum, position)
                     JOIN pg_attribute a ON a.attrelid = con.conrelid AND a.attnum = k.attnum
                     ORDER BY k.position),
               rn.nspname::text, rt.relname::text,
               ARRAY(SELECT a.attname::text
                     FROM unnest(con.confkey) WITH ORDINALITY AS k (attnum, position)
                     JOIN pg_attribute a ON a.attrelid = con.confrelid AND a.attnum = k.attnum
                     ORDER BY k.position),
               pg_get_constraintdef(con.oid, true), con.convalidated
        FROM (VALUES {string.Join(", ", relations.Select(relation => $"('{relation.Schema}', '{relation.Name}')"))})
             AS asked (schema_name, relation_name)
        JOIN pg_namespace n ON n.nspname = asked.schema_name
        JOIN pg_class t ON t.relnamespace = n.oid AND t.relname = asked.relation_name
        JOIN pg_constraint con ON con.conrelid = t.oid
        LEFT JOIN pg_class rt ON rt.oid = con.confrelid
        LEFT JOIN pg_namespace rn ON rn.oid = rt.relnamespace
        WHERE t.relkind IN ('r', 'p', 'v', 'm', 'f') AND con.contype IN ('p', 'f') AND con.conparentid = 0
        """;

    /// <summary>What <see cref="KeysSql"/> returns, as a link is told to expect it.</summary>
    private const string KeysColumns = "schema_name text, relation_name text, " + ConstraintsColumns;

    /// <summary>What <see cref="ConstraintsSql"/> returns, as a link is told to expect it.</summary>
    private const string ConstraintsColumns =
        "constraint_name text, kind text, columns text[], referenced_schema text, referenced_name text, " +
        "referenced_columns text[], definition text, is_validated boolean";

    /// <summary>
    /// The indexes of the relation named by <c>@schema</c> and <c>@name</c> that the database
    /// keeps up, one row for each thing an index holds, in no order. A column is told by its
    /// name, and an expression as PostgreSQL writes it. Whether it runs from the largest value
    /// to the smallest is the lowest bit of what the index keeps for each thing it is ordered by.
    /// </summary>
    private const string IndexesSql =
        """
        SELECT NULL::text, NULL::text, NULL::boolean, NULL::integer, NULL::boolean, NULL::text, NULL::boolean,
               NULL::text, NULL::text
        FROM pg_class t
        JOIN pg_namespace n ON n.oid = t.relnamespace
        WHERE n.nspname = @schema AND t.relname = @name AND t.relkind IN ('r', 'p', 'v', 'm', 'f')
        UNION ALL
        SELECT ic.relname::text, am.amname::text, i.indisunique, k.position::integer, k.position <= i.indnkeyatts,
               COALESCE(a.attname::text, pg_get_indexdef(i.indexrelid, k.position::integer, true)),
               (COALESCE(k.options, 0) & 1) = 1,
               pg_get_expr(i.indpred, i.indrelid, true),
               (SELECT con.conname::text FROM pg_constraint con
                 WHERE con.conindid = i.indexrelid AND con.conrelid = i.indrelid AND con.contype IN ('p', 'u', 'x'))
        FROM pg_index i
        JOIN pg_class t ON t.oid = i.indrelid
        JOIN pg_namespace n ON n.oid = t.relnamespace
        JOIN pg_class ic ON ic.oid = i.indexrelid
        JOIN pg_am am ON am.oid = ic.relam
        CROSS JOIN LATERAL unnest(i.indkey::int2[], i.indoption::int2[])
                   WITH ORDINALITY AS k (attnum, options, position)
        LEFT JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = k.attnum AND k.attnum > 0
        WHERE n.nspname = @schema AND t.relname = @name AND i.indisvalid
        """;

    /// <summary>What <see cref="IndexesSql"/> returns, as a link is told to expect it.</summary>
    private const string IndexesColumns =
        "index_name text, method text, is_unique boolean, ordinal integer, is_key boolean, expression text, " +
        "is_descending boolean, predicate text, constraint_name text";

    protected override async Task<List<SqlRelationConstraint>?> ReadRelationConstraintsAsync(
        SqlObjectName relation, CancellationToken cancellationToken) =>
        ToConstraints(await ReadAsync(
            ConstraintsSql, ReadConstraint, cancellationToken, ("schema", relation.Schema), ("name", relation.Name)));

    protected override async Task<List<SqlRelationIndex>?> ReadRelationIndexesAsync(
        SqlObjectName relation, CancellationToken cancellationToken) =>
        ToIndexes(await ReadAsync(
            IndexesSql, ReadIndexColumn, cancellationToken, ("schema", relation.Schema), ("name", relation.Name)));

    protected override Task<List<(SqlObjectName Relation, SqlRelationConstraint Key)>> ReadRelationKeysAsync(
        IReadOnlyList<SqlObjectName> relations, CancellationToken cancellationToken) =>
        ReadAsync(KeysSql(relations), ReadKey, cancellationToken);

    /// <summary>A row of <see cref="ConstraintsSql"/>: a constraint, or null for the row that says the relation is there.</summary>
    private static SqlRelationConstraint? ReadConstraint(DbDataReader reader) =>
        reader.IsDBNull(0) ? null : ConstraintAt(reader, 0);

    /// <summary>A row of <see cref="KeysSql"/>: a key, with the relation it belongs to.</summary>
    private static (SqlObjectName Relation, SqlRelationConstraint Key) ReadKey(DbDataReader reader) =>
        (new SqlObjectName(reader.GetString(0), reader.GetString(1)), ConstraintAt(reader, 2));

    /// <summary>A constraint, as <see cref="ConstraintsSql"/> returns it, in the columns of a row from <paramref name="first"/> on.</summary>
    private static SqlRelationConstraint ConstraintAt(DbDataReader reader, int first)
    {
        var kind = reader.GetString(first + 1) switch
        {
            "p" => SqlRelationConstraintKind.PrimaryKey,
            "u" => SqlRelationConstraintKind.Unique,
            "f" => SqlRelationConstraintKind.ForeignKey,
            "x" => SqlRelationConstraintKind.Exclusion,
            _ => SqlRelationConstraintKind.Check,
        };
        var isForeignKey = kind == SqlRelationConstraintKind.ForeignKey
            && !reader.IsDBNull(first + 3) && !reader.IsDBNull(first + 4);
        return new SqlRelationConstraint(
            reader.GetString(first),
            kind,
            reader.GetFieldValue<string[]>(first + 2),
            isForeignKey ? new SqlObjectName(reader.GetString(first + 3), reader.GetString(first + 4)) : null,
            isForeignKey ? reader.GetFieldValue<string[]>(first + 5) : [],
            reader.GetString(first + 6),
            reader.GetBoolean(first + 7));
    }

    private static List<SqlRelationConstraint>? ToConstraints(List<SqlRelationConstraint?> rows) =>
        rows.Count == 0 ? null : rows.OfType<SqlRelationConstraint>().ToList();

    /// <summary>One thing an index holds, as <see cref="IndexesSql"/> returns it.</summary>
    private sealed record RelationIndexColumn(
        string Index,
        string Method,
        bool IsUnique,
        int Ordinal,
        bool IsKey,
        string Expression,
        bool IsDescending,
        string? Filter,
        string? Constraint);

    /// <summary>A row of <see cref="IndexesSql"/>, or null for the row that says the relation is there.</summary>
    private static RelationIndexColumn? ReadIndexColumn(DbDataReader reader) => reader.IsDBNull(0)
        ? null
        : new RelationIndexColumn(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetBoolean(2),
            reader.GetInt32(3),
            reader.GetBoolean(4),
            reader.GetString(5),
            reader.GetBoolean(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8));

    private static List<SqlRelationIndex>? ToIndexes(List<RelationIndexColumn?> rows) => rows.Count == 0
        ? null
        : rows.OfType<RelationIndexColumn>()
            .GroupBy(column => column.Index)
            .Select(index => new SqlRelationIndex(
                index.Key,
                index.First().Method,
                index.First().IsUnique,
                index.Where(column => column.IsKey)
                    .OrderBy(column => column.Ordinal)
                    .Select(column => new SqlRelationIndexColumn(column.Expression, column.IsDescending))
                    .ToArray(),
                index.Where(column => !column.IsKey)
                    .OrderBy(column => column.Ordinal)
                    .Select(column => column.Expression)
                    .ToArray(),
                index.First().Filter,
                index.First().Constraint))
            .ToList();
}
