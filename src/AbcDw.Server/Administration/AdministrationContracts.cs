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
/// <param name="Schemas">The schemas AbcDw keeps in the database, each with the tables of its own it keeps there.</param>
public sealed record DatabaseDto(
    string Engine, string Name, string? Server, string? Database, string? User, IReadOnlyList<SchemaDto> Schemas)
{
    public static DatabaseDto From(ISqlDbController sql) => new(
        sql.EngineName,
        AbcDwDatabase.ConnectionStringName,
        sql.Connection.Server,
        sql.Connection.Database,
        sql.Connection.User,
        AbcDwDatabase.OwnSchemas.Select(SchemaDto.From).ToArray());
}

/// <summary>A schema AbcDw keeps in the database.</summary>
/// <param name="Name">The schema's name.</param>
/// <param name="Group">Which of the two groups the schema belongs to.</param>
/// <param name="Holds">What the schema holds, in a sentence.</param>
/// <param name="Tables">
/// The names of the tables of its own that AbcDw keeps in the schema. A table that users
/// define, such as a reference, is not one of them.
/// </param>
public sealed record SchemaDto(string Name, AbcDwSchemaGroup Group, string Holds, IReadOnlyList<string> Tables)
{
    public static SchemaDto From(AbcDwSchema schema) => new(
        schema.Name,
        schema.Group,
        schema.Holds,
        AbcDwDatabase.OwnTables
            .Where(table => table.Name.Schema == schema.Name)
            .Select(table => table.Name.Name)
            .ToArray());
}

/// <summary>What the database looks like at the moment it was asked.</summary>
/// <param name="Answers">Whether the database answered.</param>
/// <param name="Version">The server's version in its own words, or null when the database did not answer.</param>
/// <param name="Error">Why the database could not be read, or null when it answered.</param>
/// <param name="MissingSchemas">The names of the schemas AbcDw keeps in the database that it does not have.</param>
/// <param name="MissingTables">
/// The tables of its own that AbcDw keeps in the database and that it does not have, each as
/// schema and name. A table whose schema is missing is missing too.
/// </param>
/// <remarks>Both lists are empty when the database did not answer, because nothing is known about it then.</remarks>
public sealed record DatabaseStateDto(
    bool Answers,
    string? Version,
    string? Error,
    IReadOnlyList<string> MissingSchemas,
    IReadOnlyList<RelationNameDto> MissingTables)
{
    public static DatabaseStateDto From(AbcDwDatabaseState state) => new(
        state.Answers,
        state.Version,
        state.Error,
        state.MissingSchemas.Select(schema => schema.Name).ToArray(),
        state.MissingTables.Select(table => RelationNameDto.From(table.Name)).ToArray());
}
