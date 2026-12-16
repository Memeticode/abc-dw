using System.ComponentModel.DataAnnotations;

namespace AbcDw;

/// <summary>Asks whether the database has a role of a name.</summary>
/// <param name="Role">The role's name, which follows the rules of <see cref="SqlIdentifier"/>.</param>
public sealed record RoleExistsQuery(
    [property: Required]
    [property: StringLength(SqlIdentifier.MaxLength, MinimumLength = 1)]
    [property: RegularExpression(SqlIdentifier.Pattern, ErrorMessage = SqlIdentifier.PatternErrorMessage)]
    string Role) : ISqlQuery<bool>;
