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

    /// <summary>The number SQL Server knows the relation named by <c>@schema</c> and <c>@name</c> by.</summary>
    private const string RelationId = "OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))";

    protected override async Task<List<SqlRelationConstraint>?> ReadRelationConstraintsAsync(
        SqlObjectName relation, CancellationToken cancellationToken)
    {
        if (!await ObjectExistsAsync(relation, [.. ReadableTypes, .. SynonymTypes], cancellationToken))
        {
            return null;
        }

        // A primary key and a unique constraint are each kept as an index, which holds their columns.
        var keys = await ReadAsync(
            $"""
            SELECT kc.name, RTRIM(kc.type), i.type_desc, i.is_disabled, c.name, ic.is_descending_key, ic.key_ordinal
            FROM sys.index_columns ic
            JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
            JOIN sys.key_constraints kc ON kc.parent_object_id = i.object_id AND kc.unique_index_id = i.index_id
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE ic.object_id = {RelationId} AND ic.key_ordinal > 0
            """,
            reader => (
                Name: reader.GetString(0),
                IsPrimary: reader.GetString(1) == "PK",
                Built: reader.GetString(2),
                IsDisabled: reader.GetBoolean(3),
                Column: reader.GetString(4),
                IsDescending: reader.GetBoolean(5),
                Position: (int)reader.GetByte(6)),
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name));

        var foreignKeys = await ReadAsync(
            $"""
            SELECT fk.name, c.name, rs.name, ro.name, rc.name, fk.delete_referential_action_desc,
                   fk.update_referential_action_desc, fk.is_disabled, fk.is_not_trusted, fkc.constraint_column_id
            FROM sys.foreign_key_columns fkc
            JOIN sys.foreign_keys fk ON fk.object_id = fkc.constraint_object_id
            JOIN sys.objects ro ON ro.object_id = fkc.referenced_object_id
            JOIN sys.schemas rs ON rs.schema_id = ro.schema_id
            JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
            JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
            WHERE fkc.parent_object_id = {RelationId}
            """,
            reader => (
                Name: reader.GetString(0),
                Column: reader.GetString(1),
                Referenced: new SqlObjectName(reader.GetString(2), reader.GetString(3)),
                ReferencedColumn: reader.GetString(4),
                OnDelete: reader.GetString(5),
                OnUpdate: reader.GetString(6),
                IsDisabled: reader.GetBoolean(7),
                IsNotTrusted: reader.GetBoolean(8),
                Position: reader.GetInt32(9)),
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name));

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
            reader => (
                Name: reader.GetString(0),
                Condition: reader.IsDBNull(1) ? null : reader.GetString(1),
                IsDisabled: reader.GetBoolean(2),
                IsNotTrusted: reader.GetBoolean(3),
                Column: reader.IsDBNull(4) ? null : reader.GetString(4),
                ColumnId: reader.IsDBNull(5) ? 0 : reader.GetInt32(5)),
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name));

        var constraints = new List<SqlRelationConstraint>();
        foreach (var key in keys.GroupBy(row => row.Name))
        {
            var columns = key.OrderBy(row => row.Position).ToArray();
            var first = columns[0];
            constraints.Add(new SqlRelationConstraint(
                key.Key,
                first.IsPrimary ? SqlRelationConstraintKind.PrimaryKey : SqlRelationConstraintKind.Unique,
                columns.Select(row => row.Column).ToArray(),
                null,
                [],
                $"{(first.IsPrimary ? "PRIMARY KEY" : "UNIQUE")} {first.Built} " +
                $"({string.Join(", ", columns.Select(row => Bracket(row.Column) + (row.IsDescending ? " DESC" : "")))})",
                !first.IsDisabled));
        }

        foreach (var foreignKey in foreignKeys.GroupBy(row => row.Name))
        {
            var columns = foreignKey.OrderBy(row => row.Position).ToArray();
            var first = columns[0];
            constraints.Add(new SqlRelationConstraint(
                foreignKey.Key,
                SqlRelationConstraintKind.ForeignKey,
                columns.Select(row => row.Column).ToArray(),
                first.Referenced,
                columns.Select(row => row.ReferencedColumn).ToArray(),
                $"FOREIGN KEY ({string.Join(", ", columns.Select(row => Bracket(row.Column)))}) REFERENCES " +
                $"{Bracket(first.Referenced.Schema)}.{Bracket(first.Referenced.Name)} " +
                $"({string.Join(", ", columns.Select(row => Bracket(row.ReferencedColumn)))})" +
                ActionSql("DELETE", first.OnDelete) + ActionSql("UPDATE", first.OnUpdate),
                !first.IsDisabled && !first.IsNotTrusted));
        }

        foreach (var check in checks.GroupBy(row => row.Name))
        {
            var first = check.First();
            constraints.Add(new SqlRelationConstraint(
                check.Key,
                SqlRelationConstraintKind.Check,
                check.Where(row => row.Column is not null)
                    .OrderBy(row => row.ColumnId)
                    .Select(row => row.Column!)
                    .Distinct()
                    .ToArray(),
                null,
                [],
                first.Condition is null ? "CHECK" : $"CHECK {first.Condition}",
                !first.IsDisabled && !first.IsNotTrusted));
        }

        return constraints;
    }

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

        // Left out: the heap, which is the table itself and no index, an index SQL Server only
        // imagines, and one that is switched off. A columnstore index is ordered by nothing,
        // so all it holds counts as kept in it.
        var columns = await ReadAsync(
            $"""
            SELECT i.name, i.type_desc, i.is_unique, i.filter_definition, kc.name,
                   c.name, ic.key_ordinal, ic.is_descending_key, ic.is_included_column, ic.index_column_id
            FROM sys.indexes i
            LEFT JOIN sys.key_constraints kc ON kc.parent_object_id = i.object_id AND kc.unique_index_id = i.index_id
            LEFT JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            LEFT JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE i.object_id = {RelationId} AND i.index_id > 0 AND i.is_hypothetical = 0 AND i.is_disabled = 0
            """,
            reader => (
                Index: reader.GetString(0),
                Method: reader.GetString(1).ToLowerInvariant(),
                IsUnique: reader.GetBoolean(2),
                Filter: reader.IsDBNull(3) ? null : reader.GetString(3),
                Constraint: reader.IsDBNull(4) ? null : reader.GetString(4),
                Column: reader.IsDBNull(5) ? null : reader.GetString(5),
                KeyPosition: reader.IsDBNull(6) ? 0 : (int)reader.GetByte(6),
                IsDescending: !reader.IsDBNull(7) && reader.GetBoolean(7),
                IsIncluded: !reader.IsDBNull(8) && reader.GetBoolean(8),
                Position: reader.IsDBNull(9) ? 0 : reader.GetInt32(9)),
            cancellationToken,
            ("schema", relation.Schema),
            ("name", relation.Name));

        return columns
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
                index.First().Filter,
                index.First().Constraint))
            .ToList();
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
            SELECT name, system_type_name, is_nullable, error_message
            FROM sys.dm_exec_describe_first_result_set(@sql, NULL, 0)
            WHERE is_hidden = 0 OR error_message IS NOT NULL
            ORDER BY column_ordinal
            """,
            reader => (
                Name: reader.IsDBNull(0) ? "" : reader.GetString(0),
                Type: reader.IsDBNull(1) ? "" : reader.GetString(1),
                IsNullable: reader.IsDBNull(2) || reader.GetBoolean(2),
                Error: reader.IsDBNull(3) ? null : reader.GetString(3)),
            cancellationToken,
            ("sql", $"SELECT * FROM {Quote(synonym)}"));

        if (described.FirstOrDefault(column => column.Error is not null).Error is { } error)
        {
            throw new InvalidOperationException($"Synonym {Label(synonym)} cannot be read: {error}");
        }

        // The type arrives with its size, such as decimal(38,10) or nvarchar(max).
        return described
            .Select(column => new SqlCatalogColumn(column.Name, column.Type.Split('(')[0], column.IsNullable))
            .ToList();
    }
}
