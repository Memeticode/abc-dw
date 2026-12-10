using Microsoft.Data.SqlClient;

namespace AbcDw.Engine.SqlServer;

// Foreign keys.
public sealed partial class SqlServerSqlDbController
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
        // anything at all on update, are disabled, or were added without checking the rows
        // already there. Delete action 0 is NO ACTION and 1 is CASCADE.
        //
        // The query starts from the foreign key columns, which SQL Server finds by table, and
        // the rows are put in order here. Started from sys.foreign_keys, or asked to sort, SQL
        // Server reads every foreign key in the database, and then waits for any that another
        // connection has created and not yet committed.
        var columns = await ReadAsync(
            """
            SELECT fk.name, rs.name, ro.name, c.name, rc.name,
                   CAST(CASE WHEN fk.delete_referential_action = 1 THEN 1 ELSE 0 END AS bit),
                   fkc.constraint_object_id, fkc.constraint_column_id
            FROM sys.foreign_key_columns fkc
            JOIN sys.foreign_keys fk ON fk.object_id = fkc.constraint_object_id
            JOIN sys.objects ro ON ro.object_id = fkc.referenced_object_id
            JOIN sys.schemas rs ON rs.schema_id = ro.schema_id
            JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
            JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
            WHERE fkc.parent_object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))
              AND fk.delete_referential_action IN (0, 1) AND fk.update_referential_action = 0
              AND fk.is_disabled = 0 AND fk.is_not_trusted = 0
            """,
            reader => (
                Column: new CatalogForeignKeyColumn(
                    reader.GetString(0),
                    new SqlObjectName(reader.GetString(1), reader.GetString(2)),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetBoolean(5)),
                ForeignKeyId: reader.GetInt32(6),
                Position: reader.GetInt32(7)),
            cancellationToken,
            ("schema", name.Schema),
            ("name", name.Name));

        return columns
            .OrderBy(row => row.ForeignKeyId)
            .ThenBy(row => row.Position)
            .Select(row => row.Column)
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

    // Error 547 is a statement that conflicted with a constraint. The statement here adds a
    // foreign key, so the rows that conflict are the ones the table already holds.
    protected override bool IsMissingRowInNewForeignKey(Exception exception) =>
        exception is SqlException { Number: 547 };

    // SQL Server keeps constraints, tables, views, and routines of a schema under one set of names.
    protected override async Task<bool> ForeignKeyNameIsTakenAsync(
        string schema, string foreignKey, CancellationToken cancellationToken)
    {
        var rows = await ReadAsync(
            """
            SELECT 1
            FROM sys.objects o
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE s.name = @schema AND o.name = @foreign_key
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
            FROM sys.foreign_key_columns fkc
            JOIN sys.foreign_keys fk ON fk.object_id = fkc.constraint_object_id
            WHERE fkc.parent_object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))
              AND fk.name = @foreign_key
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
            SELECT DISTINCT s.name, o.name
            FROM sys.foreign_key_columns fkc
            JOIN sys.objects o ON o.object_id = fkc.parent_object_id
            JOIN sys.schemas s ON s.schema_id = o.schema_id
            WHERE fkc.referenced_object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@name))
            """,
            reader => new SqlObjectName(reader.GetString(0), reader.GetString(1)),
            cancellationToken,
            ("schema", table.Schema),
            ("name", table.Name));
    }
}
