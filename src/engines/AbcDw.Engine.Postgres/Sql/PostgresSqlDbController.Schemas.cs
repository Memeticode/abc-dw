
namespace AbcDw.Engine.Postgres;

// Schemas.
public sealed partial class PostgresSqlDbController
{
    protected override string CreateSchemaSql(string schema) => $"CREATE SCHEMA IF NOT EXISTS {Quote(schema)}";

    // RESTRICT is what PostgreSQL does unless told to cascade; it is spelled out because a
    // schema that still holds something must never be dropped with it.
    protected override Task<bool> TryDropSchemaAsync(string schema, CancellationToken cancellationToken) =>
        TryRunAsync(
            $"DROP SCHEMA IF EXISTS {Quote(schema)} RESTRICT",
            e => IsError(e, Npgsql.PostgresErrorCodes.DependentObjectsStillExist),
            cancellationToken);

    protected override async Task<bool> SchemaExistsAsync(string schema, CancellationToken cancellationToken)
    {
        var rows = await ReadAsync(
            "SELECT 1 FROM pg_namespace WHERE nspname = @schema",
            reader => reader.GetInt32(0),
            cancellationToken,
            ("schema", schema));
        return rows.Count > 0;
    }
}
