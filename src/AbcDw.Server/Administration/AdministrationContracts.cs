namespace AbcDw.Server;

// The JSON documents the administration endpoints return.

/// <summary>
/// The deployment's database as the settings describe it. None of it needs the database to
/// answer, and none of it is secret: a password is never part of it.
/// </summary>
/// <param name="Engine">The engine the database is on, such as <c>PostgreSQL</c>.</param>
/// <param name="Name">The name of the database's connection string in the settings, <c>AbcDw</c>.</param>
/// <param name="Server">The server the settings name, or null when they name none.</param>
/// <param name="Database">The database on that server, or null when the settings leave the choice to the server.</param>
/// <param name="User">The login the settings name, or null when they name none.</param>
/// <param name="Schemas">The schemas AbcDw keeps in the database.</param>
public sealed record DatabaseDto(
    string Engine, string Name, string? Server, string? Database, string? User, IReadOnlyList<SchemaDto> Schemas)
{
    public static DatabaseDto From(ISqlDbController sql) => new(
        sql.EngineName,
        AbcDwDatabase.ConnectionStringName,
        sql.Connection.Server,
        sql.Connection.Database,
        sql.Connection.User,
        AbcDwDatabase.OwnSchemas.Select(schema => new SchemaDto(schema.Name, schema.Group, schema.Holds)).ToArray());
}

/// <summary>A schema AbcDw keeps in the database, the group it belongs to, and what it holds.</summary>
public sealed record SchemaDto(string Name, AbcDwSchemaGroup Group, string Holds);

/// <summary>What the database looks like at the moment it was asked.</summary>
/// <param name="Answers">Whether the database answered.</param>
/// <param name="Version">The server's version in its own words, or null when the database did not answer.</param>
/// <param name="Error">Why the database could not be read, or null when it answered.</param>
/// <param name="MissingSchemas">
/// The names of the schemas AbcDw keeps in the database that it does not have. Empty when the
/// database did not answer, because nothing is known about it then.
/// </param>
public sealed record DatabaseStateDto(
    bool Answers, string? Version, string? Error, IReadOnlyList<string> MissingSchemas)
{
    public static DatabaseStateDto From(AbcDwDatabaseState state) => new(
        state.Answers, state.Version, state.Error, state.MissingSchemas.Select(schema => schema.Name).ToArray());
}
