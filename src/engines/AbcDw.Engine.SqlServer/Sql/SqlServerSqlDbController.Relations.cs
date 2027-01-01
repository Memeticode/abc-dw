using System.Data.Common;

namespace AbcDw.Engine.SqlServer;

// Everything rows can be read from.
public sealed partial class SqlServerSqlDbController
{
    private static readonly string[] SynonymTypes = ["SN"];

    // The type of an object is two characters wide, filled out with a space.
    protected override Task<List<SqlRelation>> GetAllRelationsAsync(CancellationToken cancellationToken) =>
        ReadAsync(
            """
            SELECT s.name, o.name, RTRIM(o.type)
            FROM sys.objects o
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE o.type IN ('U', 'V', 'SN') AND o.is_ms_shipped = 0
            """,
            reader => new SqlRelation(
                new SqlObjectName(reader.GetString(0), reader.GetString(1)), RelationKindOf(reader.GetString(2))),
            cancellationToken);

    private static SqlRelationKind RelationKindOf(string type) => type switch
    {
        "V" => SqlRelationKind.View,
        "SN" => SqlRelationKind.Synonym,
        _ => SqlRelationKind.Table,
    };

    // A comment on a column, of a view as of a table, is the extended property that tools
    // made by Microsoft show as its description. It is read without waiting on locks, as the
    // comments of a table's columns are, since another batch can be writing one.
    protected override async Task<Dictionary<string, string>> ReadColumnCommentsAsync(
        SqlObjectName relation, CancellationToken cancellationToken)
    {
        var comments = await ReadAsync(
            $"""
            SELECT c.name, CAST(ep.value AS nvarchar(4000))
            FROM sys.columns c
            JOIN sys.objects o ON o.object_id = c.object_id
            JOIN sys.extended_properties ep WITH (NOLOCK) ON ep.class = 1 AND ep.major_id = c.object_id
                                              AND ep.minor_id = c.column_id AND ep.name = N'{CommentProperty}'
            WHERE c.object_id = {RelationId} AND o.type IN ({InTypes(ReadableTypes)})
            """,
            reader => (Column: reader.GetString(0), Comment: reader.IsDBNull(1) ? null : reader.GetString(1)),
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name));
        return comments
            .Where(each => each.Comment is not null)
            .ToDictionary(each => each.Column, each => each.Comment!, StringComparer.Ordinal);
    }

    // A comment on the relation itself is the extended property with no column's number. It is
    // found by the relation's own number and read without waiting on locks, as the comments of
    // its columns are.
    protected override async Task<string?> ReadRelationCommentAsync(
        SqlObjectName relation, CancellationToken cancellationToken)
    {
        var comments = await ReadAsync(
            $"""
            SELECT CAST(ep.value AS nvarchar(4000))
            FROM sys.extended_properties ep WITH (NOLOCK)
            JOIN sys.objects o ON o.object_id = ep.major_id
            WHERE ep.class = 1 AND ep.major_id = {RelationId} AND ep.minor_id = 0
              AND ep.name = N'{CommentProperty}' AND o.type IN ({InTypes([.. ReadableTypes, .. SynonymTypes])})
            """,
            reader => reader.IsDBNull(0) ? null : reader.GetString(0),
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name));
        return comments.FirstOrDefault();
    }

    // Constraints and indexes
    //
    // Each read below starts from what SQL Server finds by the relation's own number, and the
    // rows are put in order here. Asked to find them another way, or to sort, it reads every
    // constraint or index in the database, and then waits for any that another connection has
    // created and not yet committed. A synonym has none of its own, whatever it names.
    //
    // A database on another server is asked the same through a link, word for word. So each
    // question is written for a catalog, this database's own or that of a database that is
    // named, and for the numbers of the relations it is about, and it names every column of its
    // answer, since no two columns of an answer that comes through a linked server may share one.

    /// <summary>The number SQL Server knows the relation named by <c>@schema</c> and <c>@name</c> by.</summary>
    private const string RelationId = "OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))";

    protected override async Task<List<SqlRelationConstraint>?> ReadRelationConstraintsAsync(
        SqlObjectName relation, CancellationToken cancellationToken)
    {
        if (!await ObjectExistsAsync(relation, [.. ReadableTypes, .. SynonymTypes], cancellationToken))
        {
            return null;
        }

        var parameters = new (string, object)[] { ("schema", relation.Schema), ("name", relation.Name) };
        var keys = await ReadKeyColumnsAsync(relation, cancellationToken);
        var foreignKeys = await ReadAsync(
            ForeignKeyColumnsSql("", $"= {RelationId}"), ReadForeignKeyColumn, cancellationToken, parameters);

        // The columns a condition names are what SQL Server recorded that it depends on. The
        // condition itself is shown only to a login that may see definitions.
        var checks = await ReadAsync(
            $"""
            SELECT cc.name, cc.definition, cc.is_disabled, cc.is_not_trusted, c.name, c.column_id
            FROM sys.check_constraints cc
            LEFT JOIN sys.sql_expression_dependencies d
                   ON d.referencing_id = cc.object_id AND d.referenced_id = cc.parent_object_id
                  AND d.referenced_minor_id > 0
            LEFT JOIN sys.columns c ON c.object_id = cc.parent_object_id AND c.column_id = d.referenced_minor_id
            WHERE cc.parent_object_id = {RelationId}
            """,
            ReadCheckColumn,
            cancellationToken,
            parameters);

        return
        [
            .. KeysOf(keys).Select(key => key.Constraint),
            .. ForeignKeysOf(foreignKeys).Select(foreignKey => foreignKey.Constraint),
            .. ChecksOf(checks, HiddenCondition(null)),
        ];
    }

    // SQL Server is asked for each kind of constraint apart, so the keys alone are one question where all of them are three.
    protected override async Task<List<SqlRelationConstraint>?> ReadRelationKeyConstraintsAsync(
        SqlObjectName relation, CancellationToken cancellationToken) =>
        await ObjectExistsAsync(relation, [.. ReadableTypes, .. SynonymTypes], cancellationToken)
            ? [.. KeysOf(await ReadKeyColumnsAsync(relation, cancellationToken)).Select(key => key.Constraint)]
            : null;

    /// <summary>The columns of the primary key and of the unique constraints of one relation.</summary>
    private Task<List<KeyColumn>> ReadKeyColumnsAsync(SqlObjectName relation, CancellationToken cancellationToken) =>
        ReadAsync(
            KeyColumnsSql("", $"= {RelationId}", primaryOnly: false),
            ReadKeyColumn,
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name));

    protected override async Task<List<(SqlObjectName Relation, SqlRelationConstraint Key)>> ReadRelationKeysAsync(
        IReadOnlyList<SqlObjectName> relations, CancellationToken cancellationToken)
    {
        var found = new List<(SqlObjectName Relation, SqlRelationConstraint Key)>();

        // Two parameters for each relation, and SQL Server takes at most 2,100 in a statement.
        foreach (var some in relations.Chunk(1000))
        {
            // Each relation is found by its own number, as one is above, and its keys by that number.
            var numbers = (await ReadAsync(
                "SELECT " + string.Join(
                    ", ", some.Select((_, i) => $"OBJECT_ID(QUOTENAME(@schema{i}) + N'.' + QUOTENAME(@name{i}))")),
                reader => Enumerable.Range(0, reader.FieldCount)
                    .Select(i => reader.IsDBNull(i) ? (int?)null : reader.GetInt32(i))
                    .ToArray(),
                cancellationToken,
                [.. some.SelectMany((relation, i) => new (string, object)[]
                {
                    ($"schema{i}", relation.Schema),
                    ($"name{i}", relation.Name),
                })]))[0];
            var relationOf = some.Zip(numbers)
                .Where(each => each.Second is not null)
                .ToDictionary(each => each.Second!.Value, each => each.First);
            if (relationOf.Count == 0)
            {
                continue;
            }

            // The numbers are the database's own, so they can be written into the statement.
            var owners = $"IN ({string.Join(", ", relationOf.Keys)})";
            var keys = await ReadAsync(KeyColumnsSql("", owners, primaryOnly: true), ReadKeyColumn, cancellationToken);
            var foreignKeys = await ReadAsync(ForeignKeyColumnsSql("", owners), ReadForeignKeyColumn, cancellationToken);
            found.AddRange(KeysOf(keys).Select(key => (relationOf[key.Owner], key.Constraint)));
            found.AddRange(ForeignKeysOf(foreignKeys).Select(foreignKey => (relationOf[foreignKey.Owner], foreignKey.Constraint)));
        }

        return found;
    }

    /// <summary>A column of a primary key or a unique constraint, of the relation SQL Server knows by <paramref name="Owner"/>.</summary>
    private sealed record KeyColumn(
        int Owner, string Name, bool IsPrimary, string Built, bool IsDisabled, string Column, bool IsDescending, int Position);

    /// <summary>A column of a foreign key, of the relation SQL Server knows by <paramref name="Owner"/>.</summary>
    private sealed record ForeignKeyColumn(
        int Owner,
        string Name,
        string Column,
        SqlObjectName Referenced,
        string ReferencedColumn,
        string OnDelete,
        string OnUpdate,
        bool IsDisabled,
        bool IsNotTrusted,
        int Position);

    /// <summary>A column that the condition of a check names, or the check alone when none is told.</summary>
    private sealed record CheckColumn(
        string Name, string? Condition, bool IsDisabled, bool IsNotTrusted, string? Column, int ColumnId);

    /// <summary>One thing an index holds, or the index alone when it holds nothing that is told.</summary>
    private sealed record IndexColumn(
        string Index,
        string Method,
        bool IsUnique,
        bool HasFilter,
        string? Filter,
        string? Constraint,
        string? Column,
        int KeyPosition,
        bool IsDescending,
        bool IsIncluded,
        int Position);

    /// <summary>
    /// Asks for the columns of the primary keys, and of the unique constraints unless only
    /// primary keys are wanted, of the relations whose numbers <paramref name="owners"/> picks.
    /// A primary key and a unique constraint are each kept as an index, which holds their columns.
    /// </summary>
    /// <param name="catalog">Where the catalog is: nothing for this database's own, or the name of a database and a full stop.</param>
    /// <param name="owners">What a relation's number is to be, such as <c>= OBJECT_ID(…)</c> or <c>IN (…)</c>.</param>
    /// <param name="primaryOnly">Whether the unique constraints are left out.</param>
    private static string KeyColumnsSql(string catalog, string owners, bool primaryOnly) =>
        $"""
        SELECT ic.object_id AS owner_id, kc.name AS constraint_name, RTRIM(kc.type) AS kind, i.type_desc AS built,
               i.is_disabled AS is_disabled, c.name AS column_name, ic.is_descending_key AS is_descending,
               ic.key_ordinal AS ordinal
        FROM {catalog}sys.index_columns ic
        JOIN {catalog}sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
        JOIN {catalog}sys.key_constraints kc ON kc.parent_object_id = i.object_id AND kc.unique_index_id = i.index_id
        JOIN {catalog}sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE ic.object_id {owners} AND ic.key_ordinal > 0{(primaryOnly ? " AND kc.type = 'PK'" : "")}
        """;

    /// <summary>A row of what <see cref="KeyColumnsSql"/> asks for.</summary>
    private static KeyColumn ReadKeyColumn(DbDataReader reader) => new(
        reader.GetInt32(0),
        reader.GetString(1),
        reader.GetString(2) == "PK",
        reader.GetString(3),
        reader.GetBoolean(4),
        reader.GetString(5),
        reader.GetBoolean(6),
        reader.GetByte(7));

    /// <summary>Asks for the columns of the foreign keys of the relations whose numbers <paramref name="owners"/> picks.</summary>
    /// <param name="catalog">Where the catalog is, as for <see cref="KeyColumnsSql"/>.</param>
    /// <param name="owners">What a relation's number is to be, such as <c>= OBJECT_ID(…)</c> or <c>IN (…)</c>.</param>
    private static string ForeignKeyColumnsSql(string catalog, string owners) =>
        $"""
        SELECT fkc.parent_object_id AS owner_id, fk.name AS constraint_name, c.name AS column_name,
               rs.name AS referenced_schema, ro.name AS referenced_name, rc.name AS referenced_column,
               fk.delete_referential_action_desc AS on_delete, fk.update_referential_action_desc AS on_update,
               fk.is_disabled AS is_disabled, fk.is_not_trusted AS is_not_trusted, fkc.constraint_column_id AS ordinal
        FROM {catalog}sys.foreign_key_columns fkc
        JOIN {catalog}sys.foreign_keys fk ON fk.object_id = fkc.constraint_object_id
        JOIN {catalog}sys.objects ro ON ro.object_id = fkc.referenced_object_id
        JOIN {catalog}sys.schemas rs ON rs.schema_id = ro.schema_id
        JOIN {catalog}sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
        JOIN {catalog}sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
        WHERE fkc.parent_object_id {owners}
        """;

    /// <summary>A row of what <see cref="ForeignKeyColumnsSql"/> asks for.</summary>
    private static ForeignKeyColumn ReadForeignKeyColumn(DbDataReader reader) => new(
        reader.GetInt32(0),
        reader.GetString(1),
        reader.GetString(2),
        new SqlObjectName(reader.GetString(3), reader.GetString(4)),
        reader.GetString(5),
        reader.GetString(6),
        reader.GetString(7),
        reader.GetBoolean(8),
        reader.GetBoolean(9),
        reader.GetInt32(10));

    /// <summary>A row of a question about checks: the check, and one column its condition names when one is told.</summary>
    private static CheckColumn ReadCheckColumn(DbDataReader reader) => new(
        reader.GetString(0),
        reader.IsDBNull(1) ? null : reader.GetString(1),
        reader.GetBoolean(2),
        reader.GetBoolean(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.IsDBNull(5) ? 0 : reader.GetInt32(5));

    /// <summary>
    /// Asks for what the indexes of the relations whose numbers <paramref name="owners"/> picks
    /// hold. Left out: the heap, which is the table itself and no index, an index SQL Server
    /// only imagines, and one that is switched off.
    /// </summary>
    /// <param name="catalog">Where the catalog is, as for <see cref="KeyColumnsSql"/>.</param>
    /// <param name="owners">What a relation's number is to be, such as <c>= OBJECT_ID(…)</c>.</param>
    private static string IndexColumnsSql(string catalog, string owners) =>
        $"""
        SELECT i.name AS index_name, i.type_desc AS built, i.is_unique AS is_unique, i.has_filter AS has_filter,
               i.filter_definition AS filter_sql, kc.name AS constraint_name, c.name AS column_name,
               ic.key_ordinal AS key_ordinal, ic.is_descending_key AS is_descending,
               ic.is_included_column AS is_included, ic.index_column_id AS ordinal
        FROM {catalog}sys.indexes i
        LEFT JOIN {catalog}sys.key_constraints kc ON kc.parent_object_id = i.object_id AND kc.unique_index_id = i.index_id
        LEFT JOIN {catalog}sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
        LEFT JOIN {catalog}sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE i.object_id {owners} AND i.index_id > 0 AND i.is_hypothetical = 0 AND i.is_disabled = 0
        """;

    /// <summary>A row of what <see cref="IndexColumnsSql"/> asks for.</summary>
    private static IndexColumn ReadIndexColumn(DbDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1).ToLowerInvariant(),
        reader.GetBoolean(2),
        reader.GetBoolean(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.IsDBNull(6) ? null : reader.GetString(6),
        reader.IsDBNull(7) ? 0 : reader.GetByte(7),
        !reader.IsDBNull(8) && reader.GetBoolean(8),
        !reader.IsDBNull(9) && reader.GetBoolean(9),
        reader.IsDBNull(10) ? 0 : reader.GetInt32(10));

    /// <summary>
    /// What is written in place of a condition that SQL Server does not show: that of a check,
    /// or of an index that holds only some of the rows. It shows them only to a login that may
    /// see definitions.
    /// </summary>
    /// <param name="login">The login that asked, when it is not the one this database is reached with.</param>
    private static string HiddenCondition(string? login) =>
        login is null ? "(a condition the login may not see)" : $"(a condition the login {login} may not see)";

    /// <summary>The primary keys and unique constraints the columns make up, each with the number of its relation.</summary>
    private static IEnumerable<(int Owner, SqlRelationConstraint Constraint)> KeysOf(IEnumerable<KeyColumn> keyColumns) =>
        keyColumns.GroupBy(row => (row.Owner, row.Name)).Select(key =>
        {
            var columns = key.OrderBy(row => row.Position).ToArray();
            var first = columns[0];
            return (key.Key.Owner, new SqlRelationConstraint(
                key.Key.Name,
                first.IsPrimary ? SqlRelationConstraintKind.PrimaryKey : SqlRelationConstraintKind.Unique,
                columns.Select(row => row.Column).ToArray(),
                null,
                [],
                $"{(first.IsPrimary ? "PRIMARY KEY" : "UNIQUE")} {first.Built} " +
                $"({string.Join(", ", columns.Select(row => Bracket(row.Column) + (row.IsDescending ? " DESC" : "")))})",
                !first.IsDisabled));
        });

    /// <summary>The foreign keys the columns make up, each with the number of its relation.</summary>
    private static IEnumerable<(int Owner, SqlRelationConstraint Constraint)> ForeignKeysOf(
        IEnumerable<ForeignKeyColumn> foreignKeyColumns) =>
        foreignKeyColumns.GroupBy(row => (row.Owner, row.Name)).Select(foreignKey =>
        {
            var columns = foreignKey.OrderBy(row => row.Position).ToArray();
            var first = columns[0];
            return (foreignKey.Key.Owner, new SqlRelationConstraint(
                foreignKey.Key.Name,
                SqlRelationConstraintKind.ForeignKey,
                columns.Select(row => row.Column).ToArray(),
                first.Referenced,
                columns.Select(row => row.ReferencedColumn).ToArray(),
                $"FOREIGN KEY ({string.Join(", ", columns.Select(row => Bracket(row.Column)))}) REFERENCES " +
                $"{Bracket(first.Referenced.Schema)}.{Bracket(first.Referenced.Name)} " +
                $"({string.Join(", ", columns.Select(row => Bracket(row.ReferencedColumn)))})" +
                ActionSql("DELETE", first.OnDelete) + ActionSql("UPDATE", first.OnUpdate),
                !first.IsDisabled && !first.IsNotTrusted));
        });

    /// <summary>The checks the rows tell of, each with the columns its condition names, in the order the relation has them.</summary>
    /// <param name="checkColumns">The rows.</param>
    /// <param name="hidden">What is written in place of a condition that is not shown.</param>
    private static IEnumerable<SqlRelationConstraint> ChecksOf(IEnumerable<CheckColumn> checkColumns, string hidden) =>
        checkColumns.GroupBy(row => row.Name).Select(check =>
        {
            var first = check.First();
            return new SqlRelationConstraint(
                check.Key,
                SqlRelationConstraintKind.Check,
                check.Where(row => row.Column is not null)
                    .OrderBy(row => row.ColumnId)
                    .Select(row => row.Column!)
                    .Distinct()
                    .ToArray(),
                null,
                [],
                $"CHECK {first.Condition ?? hidden}",
                !first.IsDisabled && !first.IsNotTrusted);
        });

    /// <summary>
    /// The indexes the rows tell of. A columnstore index is ordered by nothing, so all it holds
    /// counts as kept in it.
    /// </summary>
    /// <param name="indexColumns">The rows.</param>
    /// <param name="hidden">What is written in place of a condition that is not shown.</param>
    private static List<SqlRelationIndex> IndexesOf(IEnumerable<IndexColumn> indexColumns, string hidden) =>
        indexColumns
            .GroupBy(column => column.Index)
            .Select(index => new SqlRelationIndex(
                index.Key,
                index.First().Method,
                index.First().IsUnique,
                index.Where(column => column.Column is not null && column.KeyPosition > 0)
                    .OrderBy(column => column.KeyPosition)
                    .Select(column => new SqlRelationIndexColumn(column.Column!, column.IsDescending))
                    .ToArray(),
                index.Where(column => column.Column is not null && column.IsIncluded)
                    .OrderBy(column => column.Position)
                    .Select(column => column.Column!)
                    .ToArray(),
                index.First().Filter ?? (index.First().HasFilter ? hidden : null),
                index.First().Constraint))
            .ToList();

    /// <summary>What a foreign key does when a row it refers to is deleted or changed, as it is declared. Refusing is not written.</summary>
    private static string ActionSql(string on, string action) =>
        action == "NO_ACTION" ? "" : $" ON {on} {action.Replace('_', ' ')}";

    /// <summary>A name found in the database as SQL Server writes it, whatever characters it has.</summary>
    private static string Bracket(string name) => $"[{name.Replace("]", "]]")}]";

    protected override async Task<List<SqlRelationIndex>?> ReadRelationIndexesAsync(
        SqlObjectName relation, CancellationToken cancellationToken)
    {
        if (!await ObjectExistsAsync(relation, [.. ReadableTypes, .. SynonymTypes], cancellationToken))
        {
            return null;
        }

        return IndexesOf(
            await ReadAsync(
                IndexColumnsSql("", $"= {RelationId}"),
                ReadIndexColumn,
                cancellationToken,
                ("schema", relation.Schema),
                ("name", relation.Name)),
            HiddenCondition(null));
    }

    /// <summary>
    /// The columns of what a synonym names. A synonym has no columns of its own in the system
    /// catalog, and what it names can be on another server, so SQL Server is asked to describe
    /// what reading it returns.
    /// </summary>
    /// <exception cref="InvalidOperationException">What the synonym names cannot be read, for example because it is gone.</exception>
    private async Task<List<SqlCatalogColumn>> GetSynonymColumnsAsync(
        SqlObjectName synonym, CancellationToken cancellationToken)
    {
        var described = await ReadAsync(
            """
            SELECT name, system_type_name, is_nullable, error_message, collation_name
            FROM sys.dm_exec_describe_first_result_set(@sql, NULL, 0)
            WHERE is_hidden = 0 OR error_message IS NOT NULL
            ORDER BY column_ordinal
            """,
            reader => (
                Name: reader.IsDBNull(0) ? "" : reader.GetString(0),
                Type: reader.IsDBNull(1) ? "" : reader.GetString(1),
                IsNullable: reader.IsDBNull(2) || reader.GetBoolean(2),
                Error: reader.IsDBNull(3) ? null : reader.GetString(3),
                Collation: reader.IsDBNull(4) ? null : reader.GetString(4)),
            cancellationToken,
            ("sql", $"SELECT * FROM {Quote(synonym)}"));

        if (described.FirstOrDefault(column => column.Error is not null).Error is { } error)
        {
            throw new InvalidOperationException($"Synonym {Label(synonym)} cannot be read: {error}");
        }

        // The type arrives with its size, such as decimal(38,10) or nvarchar(max).
        return described
            .Select(column => new SqlCatalogColumn(column.Name, column.Type.Split('(')[0], column.IsNullable, Collation: column.Collation))
            .ToList();
    }
}
