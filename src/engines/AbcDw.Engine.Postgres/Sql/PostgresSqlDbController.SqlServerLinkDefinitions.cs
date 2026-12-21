using System.Data.Common;

namespace AbcDw.Engine.Postgres;

// The constraints and indexes of what is at the other end of a link to a SQL Server.
//
// SQL Server writes neither a constraint nor an index out as PostgreSQL does, so each is read
// from its catalog, a row for each column, and written here the way it would be declared, as
// a database on SQL Server writes its own. A relation is found by the number SQL Server knows
// it by, and its constraints and indexes by that number. The questions are asked as the rest
// of its catalog is, through foreign tables made from a query, and need nothing more of this
// database than the link does. The names are written into them: they passed the rules for
// identifiers, and so hold no quote. The columns of an answer are told by name, and by that
// name the foreign table takes them.
public sealed partial class PostgresSqlDbController
{
    /// <summary>The number the SQL Server knows a relation of the link's database by, as a question asks for it.</summary>
    private static string TsqlNumberOf(SqlObjectName relation) =>
        $"OBJECT_ID({TsqlText($"{TsqlName(relation.Schema)}.{TsqlName(relation.Name)}")})";

    /// <summary>A column of a primary key or a unique constraint, of the relation SQL Server knows by <paramref name="Owner"/>.</summary>
    private sealed record SqlServerKeyColumn(
        int Owner, string Name, bool IsPrimary, string Built, bool IsDisabled, string Column, bool IsDescending, int Position);

    /// <summary>A column of a foreign key, of the relation SQL Server knows by <paramref name="Owner"/>.</summary>
    private sealed record SqlServerForeignKeyColumn(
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
    private sealed record SqlServerCheckColumn(
        string Name, string? Condition, bool IsDisabled, bool IsNotTrusted, string? Column, int ColumnId);

    /// <summary>One thing an index of SQL Server holds, or the index alone when it holds nothing that is told.</summary>
    private sealed record SqlServerIndexColumn(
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

    /// <summary>Asks whether a table or view has the number <paramref name="owner"/> picks.</summary>
    private static string SqlServerExistsSql(string owner) =>
        $"SELECT 1 AS found FROM sys.objects o WHERE o.object_id {owner} AND o.type IN ('U', 'V')";

    /// <summary>
    /// Asks for the columns of the primary keys, and of the unique constraints unless only
    /// primary keys are wanted, of the relations whose numbers <paramref name="owners"/> picks.
    /// SQL Server keeps each as an index, which holds their columns.
    /// </summary>
    /// <param name="owners">What a relation's number is to be, such as <c>= OBJECT_ID(…)</c> or <c>IN (…)</c>.</param>
    /// <param name="primaryOnly">Whether the unique constraints are left out.</param>
    private static string SqlServerKeyColumnsSql(string owners, bool primaryOnly) =>
        $"""
        SELECT ic.object_id AS owner_id, kc.name AS constraint_name, RTRIM(kc.type) AS kind, i.type_desc AS built,
               i.is_disabled AS is_disabled, c.name AS column_name, ic.is_descending_key AS is_descending,
               ic.key_ordinal AS ordinal
        FROM sys.index_columns ic
        JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
        JOIN sys.key_constraints kc ON kc.parent_object_id = i.object_id AND kc.unique_index_id = i.index_id
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE ic.object_id {owners} AND ic.key_ordinal > 0{(primaryOnly ? " AND kc.type = 'PK'" : "")}
        """;

    /// <summary>What <see cref="SqlServerKeyColumnsSql"/> returns, as a foreign table takes it.</summary>
    private const string SqlServerKeyColumnsAnswer =
        "owner_id integer, constraint_name text, kind text, built text, is_disabled boolean, column_name text, " +
        "is_descending boolean, ordinal integer";

    private static SqlServerKeyColumn ReadSqlServerKeyColumn(DbDataReader reader) => new(
        reader.GetInt32(0),
        reader.GetString(1),
        reader.GetString(2) == "PK",
        reader.GetString(3),
        reader.GetBoolean(4),
        reader.GetString(5),
        reader.GetBoolean(6),
        reader.GetInt32(7));

    /// <summary>Asks for the columns of the foreign keys of the relations whose numbers <paramref name="owners"/> picks.</summary>
    private static string SqlServerForeignKeyColumnsSql(string owners) =>
        $"""
        SELECT fkc.parent_object_id AS owner_id, fk.name AS constraint_name, c.name AS column_name,
               rs.name AS referenced_schema, ro.name AS referenced_name, rc.name AS referenced_column,
               fk.delete_referential_action_desc AS on_delete, fk.update_referential_action_desc AS on_update,
               fk.is_disabled AS is_disabled, fk.is_not_trusted AS is_not_trusted, fkc.constraint_column_id AS ordinal
        FROM sys.foreign_key_columns fkc
        JOIN sys.foreign_keys fk ON fk.object_id = fkc.constraint_object_id
        JOIN sys.objects ro ON ro.object_id = fkc.referenced_object_id
        JOIN sys.schemas rs ON rs.schema_id = ro.schema_id
        JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
        JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
        WHERE fkc.parent_object_id {owners}
        """;

    /// <summary>What <see cref="SqlServerForeignKeyColumnsSql"/> returns, as a foreign table takes it.</summary>
    private const string SqlServerForeignKeyColumnsAnswer =
        "owner_id integer, constraint_name text, column_name text, referenced_schema text, referenced_name text, " +
        "referenced_column text, on_delete text, on_update text, is_disabled boolean, is_not_trusted boolean, ordinal integer";

    private static SqlServerForeignKeyColumn ReadSqlServerForeignKeyColumn(DbDataReader reader) => new(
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

    /// <summary>
    /// Asks for the checks of the relations whose numbers <paramref name="owners"/> picks, one
    /// row for each column a condition names.
    /// </summary>
    /// <remarks>
    /// Which columns a condition names is read as SQL Server's own INFORMATION_SCHEMA reads it,
    /// from what every login that sees a check is shown. The condition itself is shown only to
    /// a login that may see definitions there.
    /// </remarks>
    private static string SqlServerCheckColumnsSql(string owners) =>
        $"""
        SELECT cc.name AS constraint_name, cc.definition AS condition_sql, cc.is_disabled AS is_disabled,
               cc.is_not_trusted AS is_not_trusted, c.name AS column_name, c.column_id AS ordinal
        FROM sys.check_constraints cc
        LEFT JOIN sys.sql_dependencies d
               ON d.class = 1 AND d.object_id = cc.object_id AND d.column_id = 0
              AND d.referenced_major_id = cc.parent_object_id AND d.referenced_minor_id > 0
        LEFT JOIN sys.columns c ON c.object_id = cc.parent_object_id AND c.column_id = d.referenced_minor_id
        WHERE cc.parent_object_id {owners}
        """;

    /// <summary>What <see cref="SqlServerCheckColumnsSql"/> returns, as a foreign table takes it.</summary>
    private const string SqlServerCheckColumnsAnswer =
        "constraint_name text, condition_sql text, is_disabled boolean, is_not_trusted boolean, column_name text, " +
        "ordinal integer";

    private static SqlServerCheckColumn ReadSqlServerCheckColumn(DbDataReader reader) => new(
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
    private static string SqlServerIndexColumnsSql(string owners) =>
        $"""
        SELECT i.name AS index_name, i.type_desc AS built, i.is_unique AS is_unique, i.has_filter AS has_filter,
               i.filter_definition AS filter_sql, kc.name AS constraint_name, c.name AS column_name,
               ic.key_ordinal AS key_ordinal, ic.is_descending_key AS is_descending,
               ic.is_included_column AS is_included, ic.index_column_id AS ordinal
        FROM sys.indexes i
        LEFT JOIN sys.key_constraints kc ON kc.parent_object_id = i.object_id AND kc.unique_index_id = i.index_id
        LEFT JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
        LEFT JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE i.object_id {owners} AND i.index_id > 0 AND i.is_hypothetical = 0 AND i.is_disabled = 0
        """;

    /// <summary>What <see cref="SqlServerIndexColumnsSql"/> returns, as a foreign table takes it.</summary>
    private const string SqlServerIndexColumnsAnswer =
        "index_name text, built text, is_unique boolean, has_filter boolean, filter_sql text, constraint_name text, " +
        "column_name text, key_ordinal integer, is_descending boolean, is_included boolean, ordinal integer";

    private static SqlServerIndexColumn ReadSqlServerIndexColumn(DbDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1).ToLowerInvariant(),
        reader.GetBoolean(2),
        reader.GetBoolean(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.IsDBNull(6) ? null : reader.GetString(6),
        reader.IsDBNull(7) ? 0 : reader.GetInt32(7),
        !reader.IsDBNull(8) && reader.GetBoolean(8),
        !reader.IsDBNull(9) && reader.GetBoolean(9),
        reader.IsDBNull(10) ? 0 : reader.GetInt32(10));

    /// <summary>
    /// What is written in place of a condition that SQL Server does not show: that of a check,
    /// or of an index that holds only some of the rows. It shows them only to a login that may
    /// see definitions.
    /// </summary>
    private static string HiddenSqlServerCondition(SqlLink link) => $"(a condition the login {link.User} may not see)";

    /// <summary>The primary keys and unique constraints the columns make up, each with the number of its relation.</summary>
    private static IEnumerable<(int Owner, SqlRelationConstraint Constraint)> SqlServerKeysOf(
        IEnumerable<SqlServerKeyColumn> keyColumns) =>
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
                $"({string.Join(", ", columns.Select(row => TsqlName(row.Column) + (row.IsDescending ? " DESC" : "")))})",
                !first.IsDisabled));
        });

    /// <summary>The foreign keys the columns make up, each with the number of its relation.</summary>
    private static IEnumerable<(int Owner, SqlRelationConstraint Constraint)> SqlServerForeignKeysOf(
        IEnumerable<SqlServerForeignKeyColumn> foreignKeyColumns) =>
        foreignKeyColumns.GroupBy(row => (row.Owner, row.Name)).Select(foreignKey =>
        {
            var columns = foreignKey.OrderBy(row => row.Position).ToArray();
            var first = columns[0];

            // What a foreign key does when a row it refers to is deleted or changed is written as
            // it is declared, and refusing, which is what it does unless told otherwise, is not.
            string Action(string on, string action) =>
                action == "NO_ACTION" ? "" : $" ON {on} {action.Replace('_', ' ')}";
            return (foreignKey.Key.Owner, new SqlRelationConstraint(
                foreignKey.Key.Name,
                SqlRelationConstraintKind.ForeignKey,
                columns.Select(row => row.Column).ToArray(),
                first.Referenced,
                columns.Select(row => row.ReferencedColumn).ToArray(),
                $"FOREIGN KEY ({string.Join(", ", columns.Select(row => TsqlName(row.Column)))}) REFERENCES " +
                $"{TsqlName(first.Referenced.Schema)}.{TsqlName(first.Referenced.Name)} " +
                $"({string.Join(", ", columns.Select(row => TsqlName(row.ReferencedColumn)))})" +
                Action("DELETE", first.OnDelete) + Action("UPDATE", first.OnUpdate),
                !first.IsDisabled && !first.IsNotTrusted));
        });

    /// <summary>The checks the rows tell of, each with the columns its condition names, in the order the relation has them.</summary>
    private static IEnumerable<SqlRelationConstraint> SqlServerChecksOf(
        IEnumerable<SqlServerCheckColumn> checkColumns, string hidden) =>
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
    private static List<SqlRelationIndex> SqlServerIndexesOf(IEnumerable<SqlServerIndexColumn> indexColumns, string hidden) =>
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

    /// <summary>Whether the link's database has a table or view of the number <paramref name="owner"/> picks.</summary>
    private async Task<bool> SqlServerRelationExistsAsync(SqlLink link, string owner, CancellationToken cancellationToken) =>
        (await ReadSqlServerAsync(
            link, SqlServerExistsSql(owner), "found integer", reader => reader.GetInt32(0), cancellationToken)).Count > 0;

    private Task<List<SqlRelationConstraint>?> ReadSqlServerConstraintsAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken) =>
        ThroughSqlServerAsync(
            link,
            async () =>
            {
                var owner = $"= {TsqlNumberOf(relation)}";
                if (!await SqlServerRelationExistsAsync(link, owner, cancellationToken))
                {
                    return null;
                }

                var keys = await ReadSqlServerAsync(
                    link,
                    SqlServerKeyColumnsSql(owner, primaryOnly: false),
                    SqlServerKeyColumnsAnswer,
                    ReadSqlServerKeyColumn,
                    cancellationToken);
                var foreignKeys = await ReadSqlServerAsync(
                    link,
                    SqlServerForeignKeyColumnsSql(owner),
                    SqlServerForeignKeyColumnsAnswer,
                    ReadSqlServerForeignKeyColumn,
                    cancellationToken);
                var checks = await ReadSqlServerAsync(
                    link,
                    SqlServerCheckColumnsSql(owner),
                    SqlServerCheckColumnsAnswer,
                    ReadSqlServerCheckColumn,
                    cancellationToken);
                return (List<SqlRelationConstraint>?)
                [
                    .. SqlServerKeysOf(keys).Select(key => key.Constraint),
                    .. SqlServerForeignKeysOf(foreignKeys).Select(foreignKey => foreignKey.Constraint),
                    .. SqlServerChecksOf(checks, HiddenSqlServerCondition(link)),
                ];
            },
            cancellationToken);

    private Task<List<(SqlObjectName Relation, SqlRelationConstraint Key)>> ReadSqlServerKeysAsync(
        SqlLink link, IReadOnlyList<SqlObjectName> relations, CancellationToken cancellationToken) =>
        ThroughSqlServerAsync(
            link,
            async () =>
            {
                var found = new List<(SqlObjectName Relation, SqlRelationConstraint Key)>();
                foreach (var some in relations.Chunk(1000))
                {
                    // Each relation is found by its own number first. Two names can be one relation
                    // to SQL Server, which tells them apart as its database is set up to.
                    var asked = string.Join(", ", some.Select((relation, i) => $"({i}, {TsqlNumberOf(relation)})"));
                    var numbered = await ReadSqlServerAsync(
                        link,
                        $"SELECT asked.ordinal AS ordinal, asked.number AS number FROM (VALUES {asked}) " +
                        "AS asked (ordinal, number) WHERE asked.number IS NOT NULL",
                        "ordinal integer, number integer",
                        reader => (Asked: reader.GetInt32(0), Number: reader.GetInt32(1)),
                        cancellationToken);
                    var relationsOf = numbered.ToLookup(each => each.Number, each => some[each.Asked]);
                    if (relationsOf.Count == 0)
                    {
                        continue;
                    }

                    // The numbers are SQL Server's own, so they can be written into the question.
                    var owners = $"IN ({string.Join(", ", relationsOf.Select(each => each.Key))})";
                    var keys = await ReadSqlServerAsync(
                        link,
                        SqlServerKeyColumnsSql(owners, primaryOnly: true),
                        SqlServerKeyColumnsAnswer,
                        ReadSqlServerKeyColumn,
                        cancellationToken);
                    var foreignKeys = await ReadSqlServerAsync(
                        link,
                        SqlServerForeignKeyColumnsSql(owners),
                        SqlServerForeignKeyColumnsAnswer,
                        ReadSqlServerForeignKeyColumn,
                        cancellationToken);
                    foreach (var (owner, key) in SqlServerKeysOf(keys).Concat(SqlServerForeignKeysOf(foreignKeys)))
                    {
                        found.AddRange(relationsOf[owner].Select(relation => (relation, key)));
                    }
                }

                return found;
            },
            cancellationToken);

    private Task<List<SqlRelationIndex>?> ReadSqlServerIndexesAsync(
        SqlLink link, SqlObjectName relation, CancellationToken cancellationToken) =>
        ThroughSqlServerAsync(
            link,
            async () =>
            {
                var owner = $"= {TsqlNumberOf(relation)}";
                if (!await SqlServerRelationExistsAsync(link, owner, cancellationToken))
                {
                    return null;
                }

                return (List<SqlRelationIndex>?)SqlServerIndexesOf(
                    await ReadSqlServerAsync(
                        link,
                        SqlServerIndexColumnsSql(owner),
                        SqlServerIndexColumnsAnswer,
                        ReadSqlServerIndexColumn,
                        cancellationToken),
                    HiddenSqlServerCondition(link));
            },
            cancellationToken);
}
