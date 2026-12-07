namespace AbcDw.Engine.SqlServer;

// Schemas.
public sealed partial class SqlServerSqlDbController
{
    // CREATE SCHEMA must be the only statement in its batch, so it runs through EXEC.
    protected override string CreateSchemaSql(string schema) =>
        $"IF SCHEMA_ID(N'{Unquoted(schema)}') IS NULL EXEC(N'CREATE SCHEMA {Quote(schema)}')";

    // SQL Server ends the whole transaction when it is told to drop a schema that still holds
    // something, so a batch could not go on after the attempt. What the schema holds is
    // looked at first, and the schema is dropped only when that is nothing.
    protected override async Task<bool> TryDropSchemaAsync(string schema, CancellationToken cancellationToken)
    {
        var held = await ReadAsync(
            """
            SELECT 1 FROM sys.objects WHERE schema_id = SCHEMA_ID(@schema)
            UNION ALL
            SELECT 1 FROM sys.types WHERE schema_id = SCHEMA_ID(@schema)
            UNION ALL
            SELECT 1 FROM sys.xml_schema_collections WHERE schema_id = SCHEMA_ID(@schema)
            """,
            reader => reader.GetInt32(0),
            cancellationToken,
            ("schema", schema));
        if (held.Count > 0)
        {
            return false;
        }

        await RunAsync($"DROP SCHEMA IF EXISTS {Quote(schema)}", cancellationToken);
        return true;
    }

    protected override async Task<bool> SchemaExistsAsync(string schema, CancellationToken cancellationToken)
    {
        var rows = await ReadAsync(
            "SELECT 1 FROM sys.schemas WHERE name = @schema",
            reader => reader.GetInt32(0),
            cancellationToken,
            ("schema", schema));
        return rows.Count > 0;
    }
}
