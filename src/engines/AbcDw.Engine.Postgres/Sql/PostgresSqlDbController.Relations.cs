namespace AbcDw.Engine.Postgres;

// Everything rows can be read from.
public sealed partial class PostgresSqlDbController
{
    // A partition is read through the table it is part of, so it is not listed on its own.
    // PostgreSQL keeps every name that starts with pg_ for schemas of its own.
    protected override Task<List<SqlRelation>> GetAllRelationsAsync(CancellationToken cancellationToken) =>
        ReadAsync(
            """
            SELECT n.nspname::text, c.relname::text, c.relkind::text
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind::text = ANY (@kinds) AND NOT c.relispartition
              AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%'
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
}
