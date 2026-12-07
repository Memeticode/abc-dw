using System.ComponentModel.DataAnnotations;

namespace AbcDw;

/// <summary>Drops a schema that holds nothing. Does nothing when the schema does not exist.</summary>
/// <param name="Schema">
/// The schema identifier as authored. It must be 1 to 128 characters, start with a letter
/// or underscore, and contain only ASCII letters, digits, and underscores.
/// </param>
/// <remarks>
/// The command fails with <see cref="InvalidOperationException"/> when the schema still holds
/// a table, a view, or anything else. What a schema holds is dropped first, object by object.
/// </remarks>
public sealed record DropSchemaCommand(
    [property: Required]
    [property: StringLength(SqlIdentifier.MaxLength, MinimumLength = 1)]
    [property: RegularExpression(SqlIdentifier.Pattern, ErrorMessage = SqlIdentifier.PatternErrorMessage)]
    string Schema) : ISqlCommand;
