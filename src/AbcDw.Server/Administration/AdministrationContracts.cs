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
/// <param name="Roles">
/// The roles AbcDw keeps in the database, the least first, each with what it may do. Empty
/// on an engine where SQL is not run as a role.
/// </param>
public sealed record DatabaseDto(
    string Engine,
    string Name,
    string? Server,
    string? Database,
    string? User,
    IReadOnlyList<SchemaDto> Schemas,
    IReadOnlyList<RoleDto> Roles)
{
    public static DatabaseDto From(ISqlDbController sql) => new(
        sql.EngineName,
        AbcDwDatabase.ConnectionStringName,
        sql.Connection.Server,
        sql.Connection.Database,
        sql.Connection.User,
        AbcDwDatabase.OwnSchemas.Select(SchemaDto.From).ToArray(),
        sql.Dialect.RunsAsRoles ? AbcDwRoles.All.Select(role => new RoleDto(role.Name, role.May)).ToArray() : []);
}

/// <summary>A role AbcDw keeps in the database, which nobody signs in as.</summary>
/// <param name="Name">The role's name.</param>
/// <param name="May">What the role may do, in a sentence.</param>
public sealed record RoleDto(string Name, string May);

/// <summary>A schema AbcDw keeps in the database.</summary>
/// <param name="Name">The schema's name.</param>
/// <param name="Group">Which of the groups the schema belongs to: <c>Warehouse</c>, <c>Catalog</c>, or <c>Deployment</c>.</param>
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
/// <param name="Login">The login AbcDw is signed in as, as the database knows it, or null when the database did not answer.</param>
/// <param name="LoginIsSuperuser">
/// Whether that login is one the server holds to no rule: a superuser on PostgreSQL, a member
/// of <c>sysadmin</c> on SQL Server. SQL that users write runs as the login, so it is to be false.
/// </param>
/// <param name="MissingRoles">
/// The names of the roles AbcDw keeps in the database that it lacks, or that it has given
/// nothing here. Empty on an engine where SQL is not run as a role.
/// </param>
/// <param name="OutdatedProcedures">
/// The procedures of the registered transformations that are not the ones this version of AbcDw
/// generates for what is registered, each as schema and name: made by a version that wrote them
/// differently, changed by hand, or missing. Setting the database up makes them again.
/// </param>
/// <param name="SnapshotReads">
/// Whether each statement sees the data as it was at one moment, whatever is changed while it
/// runs. A query of the semantic layer is answered only where it is so. On an engine where it
/// is a setting of the database, a database new to AbcDw is set to it when it is set up, and one
/// that was set up before is set to it only when an administrator says so.
/// </param>
/// <remarks>The lists are empty when the database did not answer, because nothing is known about it then.</remarks>
public sealed record DatabaseStateDto(
    bool Answers,
    string? Version,
    string? Error,
    IReadOnlyList<string> MissingSchemas,
    IReadOnlyList<RelationNameDto> MissingTables,
    string? Login,
    bool LoginIsSuperuser,
    IReadOnlyList<string> MissingRoles,
    IReadOnlyList<RelationNameDto> OutdatedProcedures,
    bool SnapshotReads)
{
    public static DatabaseStateDto From(AbcDwDatabaseState state) => new(
        state.Answers,
        state.Version,
        state.Error,
        state.MissingSchemas.Select(schema => schema.Name).ToArray(),
        state.MissingTables.Select(table => RelationNameDto.From(table.Name)).ToArray(),
        state.Login?.Name,
        state.Login?.IsSuperuser ?? false,
        state.MissingRoles,
        state.OutdatedProcedures.Select(RelationNameDto.From).ToArray(),
        state.SnapshotReads);
}

/// <summary>
/// What the deployment calls itself, as it is shown where the application names itself, with
/// who gave it that and when.
/// </summary>
/// <param name="Name">What the deployment is called, in place of the name of the application, or null when it has no name of its own.</param>
/// <param name="Tag">Which environment the deployment is, in a word, such as <c>dev</c> or <c>staging</c>, or null when it says none.</param>
/// <param name="Color">
/// The colour the deployment is marked with: <c>Red</c>, <c>Orange</c>, <c>Yellow</c>,
/// <c>Green</c>, <c>Teal</c>, <c>Blue</c>, <c>Purple</c>, <c>Pink</c>, or <c>Gray</c>, or null
/// when it has none.
/// </param>
/// <param name="ShowsTag">Whether the tag is shown where the deployment is named. A tag can be kept and not shown.</param>
/// <param name="ChangedAt">When it was last changed, or null when it has never been given anything.</param>
/// <param name="ChangedBy">Who changed it last, when that is known.</param>
public sealed record EnvironmentDto(
    string? Name, string? Tag, DeploymentColor? Color, bool ShowsTag, DateTimeOffset? ChangedAt, string? ChangedBy)
{
    /// <param name="latest">The latest revision of the environment, or null when there is none.</param>
    public static EnvironmentDto From(DeploymentEnvironmentRevision? latest)
    {
        var environment = latest?.Environment ?? DeploymentEnvironment.None;
        return new EnvironmentDto(
            environment.Name, environment.Tag, environment.Color, environment.ShowsTag, latest?.ChangedAt, latest?.ChangedBy);
    }
}

/// <summary>
/// The request to give the deployment another environment. It says all of it: what is left
/// out, or is empty, is taken away.
/// </summary>
/// <param name="Name">What the deployment is to be called. At most 60 characters, on one line.</param>
/// <param name="Tag">Which environment it is, in a word. At most 20 characters, on one line.</param>
/// <param name="Color">The colour to mark it with, by its name, or null for none.</param>
/// <param name="ShowsTag">Whether the tag is to be shown where the deployment is named. Left out, it is.</param>
/// <param name="Comment">Why it is changed. Recorded with the revision.</param>
public sealed record SetEnvironmentRequest(
    string? Name, string? Tag, DeploymentColor? Color = null, bool ShowsTag = true, string? Comment = null)
{
    /// <summary>The environment the request asks for, with the spaces around its name and its tag left out.</summary>
    public DeploymentEnvironment ToEnvironment() => new()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? null : Name.Trim(),
        Tag = string.IsNullOrWhiteSpace(Tag) ? null : Tag.Trim(),
        Color = Color,
        ShowsTag = ShowsTag,
    };
}

/// <summary>Whether the database can hold shapes, columns of the kinds Geography and Geometry.</summary>
/// <param name="Availability">
/// <c>Available</c> when it can, <c>CanBeEnabled</c> when something is missing that the
/// Administration page can install, and <c>NotAvailable</c> when nothing AbcDw may do changes that.
/// </param>
/// <param name="Reason">Why it cannot as things are, with the statement that changes it where there is one. Null when it can.</param>
public sealed record ShapeSupportDto(SqlLinkAvailability Availability, string? Reason)
{
    public static ShapeSupportDto From(SqlShapeSupport support) => new(support.Availability, support.Reason);
}
