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
