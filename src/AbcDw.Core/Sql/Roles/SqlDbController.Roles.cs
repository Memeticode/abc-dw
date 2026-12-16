namespace AbcDw;

// Roles, and running statements as one. An engine that cannot run a statement as a role, in
// a way the statement cannot undo, leaves these as they are and says so in its dialect.
public abstract partial class SqlDbController
{
    protected virtual Task<bool> RoleExistsAsync(string role, CancellationToken cancellationToken) =>
        throw RolesNotSupported();

    protected virtual Task CreateRoleAsync(string role, CancellationToken cancellationToken) =>
        throw RolesNotSupported();

    protected virtual Task GrantRoleAsync(GrantRoleCommand command, CancellationToken cancellationToken) =>
        throw RolesNotSupported();

    protected virtual Task GrantSchemaAsync(GrantSchemaCommand command, CancellationToken cancellationToken) =>
        throw RolesNotSupported();

    protected virtual Task CreateRunAsRoutineAsync(SqlRunAs runAs, CancellationToken cancellationToken) =>
        throw RolesNotSupported();

    protected virtual Task<bool> RunAsRoutineExistsAsync(SqlRunAs runAs, CancellationToken cancellationToken) =>
        throw RolesNotSupported();

    protected virtual Task<string?> GetReadRefusalAsync(
        SqlObjectName source, SqlRunAs runAs, CancellationToken cancellationToken) =>
        throw RolesNotSupported();

    private NotSupportedException RolesNotSupported() =>
        new($"The {EngineName} engine does not run SQL as a role.");
}
