namespace AbcDw;

/// <summary>The shared rules for identifiers that ABCDw uses in SQL object and column names.</summary>
public static class SqlIdentifier
{
    /// <summary>The longest identifier allowed, in characters.</summary>
    public const int MaxLength = 128;

    /// <summary>
    /// Matches an identifier that starts with a letter or underscore and contains only
    /// ASCII letters, digits, and underscores.
    /// </summary>
    /// <remarks>
    /// It ends with <c>\z</c>, the very end of the text, and not with <c>$</c>, which also
    /// matches before a line break at the end and so would let a name end with one.
    /// </remarks>
    public const string Pattern = @"^[A-Za-z_][A-Za-z0-9_]*\z";

    /// <summary>The validation message for a value that does not match <see cref="Pattern"/>.</summary>
    public const string PatternErrorMessage =
        "{0} must start with a letter or underscore and contain only ASCII letters, digits, and underscores.";
}
