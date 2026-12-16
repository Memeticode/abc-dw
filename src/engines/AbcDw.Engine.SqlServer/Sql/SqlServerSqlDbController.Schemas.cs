namespace AbcDw.Engine.SqlServer;

// Schemas.
public sealed partial class SqlServerSqlDbController
{
    // CREATE SCHEMA must be the only statement in its batch, so it runs through EXEC.
    //
    // A schema belongs to whoever makes it unless it is said to be another's, and what is
    // made in a schema belongs to the schema's owner. A login that may do everything in the
    // database without being its owner would so own what AbcDw makes, while the tables that
    // others made, which a data source points at, mostly belong to the database's owner. SQL
    // Server lets a view show a table to those who may read the view only where the two have
    // one owner. So whoever may makes the schema the database owner's, which the owner's
    // own schemas are anyway. A login that may not makes it its own.
    protected override string CreateSchemaSql(string schema) =>
        $"IF SCHEMA_ID(N'{Unquoted(schema)}') IS NULL " +
        $"BEGIN IF IS_MEMBER(N'db_owner') = 1 EXEC(N'CREATE SCHEMA {Quote(schema)} AUTHORIZATION [dbo]') " +
        $"ELSE EXEC(N'CREATE SCHEMA {Quote(schema)}') END";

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
