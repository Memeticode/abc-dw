using System.ComponentModel.DataAnnotations;

namespace AbcDw;

/// <summary>
/// Creates a role that nobody signs in as: a set of rights that is given to logins and to
/// other roles. Does nothing when the role already exists.
/// </summary>
/// <param name="Role">The role's name, which follows the rules of <see cref="SqlIdentifier"/>.</param>
/// <remarks>
/// The command fails with <see cref="NotSupportedException"/> on an engine whose
/// <see cref="ISqlDialect.RunsAsRoles"/> is false, and with the database's own refusal when
/// the login may not create roles.
/// </remarks>
public sealed record CreateRoleCommand(
    [property: Required]
    [property: StringLength(SqlIdentifier.MaxLength, MinimumLength = 1)]
    [property: RegularExpression(SqlIdentifier.Pattern, ErrorMessage = SqlIdentifier.PatternErrorMessage)]
    string Role) : ISqlCommand;
