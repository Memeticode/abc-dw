namespace AbcDw.Server;

// The JSON documents the endpoints for environment variables take and return.

/// <summary>An environment variable as it is now.</summary>
/// <param name="Name">What the variable is called, by which whatever reads it names it.</param>
/// <param name="Kind">The kind of value it holds: <c>Text</c>, <c>Integer</c>, <c>Decimal</c>, <c>Date</c>, or <c>Boolean</c>.</param>
/// <param name="Value">
/// Its value, as a value of the kind is written: a date as <c>2026-07-01</c>, a number with a
/// point before its decimals, <c>true</c> or <c>false</c>, and text as it is.
/// </param>
/// <param name="Description">What it is for, or null when that has not been said.</param>
/// <param name="Revision">How many times it has been changed, counting when it was made and each time it was removed.</param>
/// <param name="ChangedAt">When it was last changed.</param>
/// <param name="ChangedBy">Who changed it last, when that is known.</param>
/// <param name="UsedBy">
/// What names it in its SQL, with the tag <c>{env:name}</c>: transformations and their
/// validations, in order. While there is one, the variable keeps its kind and is not removed,
/// and giving it another value makes their views again.
/// </param>
public sealed record EnvironmentVariableDto(
    string Name,
    EnvironmentVariableKind Kind,
    string Value,
    string? Description,
    int Revision,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    IReadOnlyList<EnvironmentVariableUseDto> UsedBy)
{
    /// <param name="latest">The latest change to the variable, which left it there.</param>
    /// <param name="uses">What names the variable.</param>
    public static EnvironmentVariableDto From(EnvironmentVariableChange latest, IEnumerable<EnvironmentVariableUse> uses) => new(
        latest.Name,
        latest.Variable!.Kind,
        latest.Variable.Value,
        latest.Variable.Description,
        latest.Revision,
        latest.ChangedAt,
        latest.ChangedBy,
        uses.Select(use => new EnvironmentVariableUseDto(use.TransformationId, use.ValidationNumber, use.DataSourceId)).ToArray());
}

/// <summary>Something that names an environment variable: the SQL of a transformation or a validation, or a directory of a data source of files.</summary>
/// <param name="TransformationId">The transformation, or the one the validation is of. Null when it is a data source that names the variable.</param>
/// <param name="ValidationNumber">The number of the validation, or null when it is the SQL of the transformation itself.</param>
/// <param name="DataSourceId">The data source of files whose directory or folder names the variable, or null when SQL does.</param>
public sealed record EnvironmentVariableUseDto(string? TransformationId, int? ValidationNumber, string? DataSourceId);

/// <summary>One change to an environment variable.</summary>
/// <param name="Name">The name of the variable.</param>
/// <param name="Revision">Which change to the variable of that name it is, counted from 1.</param>
/// <param name="IsRemoved">Whether the change removed the variable. Its kind, value, and description are then null.</param>
/// <param name="Kind">The kind the change left it with.</param>
/// <param name="Value">The value the change left it with.</param>
/// <param name="Description">The description the change left it with, or null for none.</param>
/// <param name="ChangedAt">When the change was made.</param>
/// <param name="ChangedBy">Who made it, when that is known.</param>
/// <param name="Comment">Why it was made, when that was said.</param>
public sealed record EnvironmentVariableChangeDto(
    string Name,
    int Revision,
    bool IsRemoved,
    EnvironmentVariableKind? Kind,
    string? Value,
    string? Description,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    string? Comment)
{
    public static EnvironmentVariableChangeDto From(EnvironmentVariableChange change) => new(
        change.Name,
        change.Revision,
        change.Variable is null,
        change.Variable?.Kind,
        change.Variable?.Value,
        change.Variable?.Description,
        change.ChangedAt,
        change.ChangedBy,
        change.Comment);
}

/// <summary>
/// The request to set an environment variable. It says all of the variable but its name, which
/// the address has: a description that is left out, or is empty, is taken away.
/// </summary>
/// <param name="Kind">The kind of value it is to hold: <c>Text</c>, <c>Integer</c>, <c>Decimal</c>, <c>Date</c>, or <c>Boolean</c>.</param>
/// <param name="Value">The value, as a value of the kind is written. Left out, it is empty text, which only a variable of the kind <c>Text</c> can have.</param>
/// <param name="Description">What the variable is for, in plain text. At most 2,000 characters.</param>
/// <param name="Comment">Why it is set. Recorded with the change.</param>
public sealed record SetEnvironmentVariableRequest(
    EnvironmentVariableKind? Kind, string? Value = null, string? Description = null, string? Comment = null)
{
    /// <summary>The variable the request asks for. What was left out is left for the rules to refuse.</summary>
    /// <exception cref="ArgumentException">The request does not say which kind of value the variable holds.</exception>
    public EnvironmentVariable ToVariable(string name) => new()
    {
        Name = name,
        Kind = Kind ?? throw new ArgumentException(
            $"Environment variable '{name}' does not say which kind of value it holds: " +
            $"{string.Join(", ", Enum.GetNames<EnvironmentVariableKind>())}."),
        Value = Value ?? "",
        Description = string.IsNullOrWhiteSpace(Description) ? null : Description,
    };
}
