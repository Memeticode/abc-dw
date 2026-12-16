namespace AbcDw;

/// <summary>
/// Gives a role to another role, or to the login the controller connects with, which then
/// may do whatever the role may. Does nothing when it has the role already.
/// </summary>
/// <param name="Role">The role that is given.</param>
/// <param name="Member">The role it is given to, or null for the login the controller connects with.</param>
public sealed record GrantRoleCommand(string Role, string? Member) : ISqlCommand;
