namespace AbcDw;

/// <summary>
/// What a description must be, wherever one is kept: what a reference, a data source, or a
/// dataset holds and what it is for, in a few sentences of plain text, with its line breaks.
/// </summary>
/// <remarks>
/// A reference keeps its description as the comment of its table, so the longest description
/// allowed is as long as such a comment can be in every engine. A data source and a dataset
/// keep theirs in the registry, and are held to the same rules.
/// </remarks>
public static class DescriptionRules
{
    /// <summary>The longest description allowed, in characters.</summary>
    public const int MaxLength = SqlColumnRules.MaxCommentLength;

    /// <summary>Checks a description.</summary>
    /// <param name="of">What is described, as messages name it, such as <c>reference 'currencies'</c>.</param>
    /// <param name="description">The description, or null for none.</param>
    /// <exception cref="ArgumentException">
    /// The description says nothing, is longer than <see cref="MaxLength"/>, or holds a null
    /// character, which no engine can keep.
    /// </exception>
    public static void Check(string of, string? description)
    {
        if (description is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(description))
        {
            throw new ArgumentException($"The description of {of} says nothing. Leave it out instead.");
        }

        if (description.Length > MaxLength)
        {
            throw new ArgumentException(
                $"The description of {of} has {description.Length} characters. The most allowed is {MaxLength}.");
        }

        if (description.Contains('\0'))
        {
            throw new ArgumentException($"The description of {of} holds a null character, which cannot be kept.");
        }
    }
}
