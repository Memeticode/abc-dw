using System.Text.RegularExpressions;

namespace AbcDw.Semantic;

/// <summary>
/// What every definition of the semantic layer must be called: the rules for the ID, the
/// name, and the description of an entity, a population, and each of their fields.
/// </summary>
public static class DefinitionRules
{
    /// <summary>The longest ID allowed, in characters.</summary>
    public const int MaxIdLength = 100;

    /// <summary>
    /// What an ID looks like: lower-case ASCII letters, digits, underscores, and hyphens,
    /// starting with a letter or an underscore, such as <c>sales_order</c> or <c>sales-order</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The rule is the semantic layer's own. It is wider than the rule the IDs of data sources,
    /// transformations, and references follow, which take no hyphen because SQL objects are
    /// named from them. Nothing is named from an ID of the semantic layer.
    /// </para>
    /// <para>
    /// It ends with <c>\z</c>, the very end of the text, and not with <c>$</c>, which also
    /// matches before a line break at the end and so would let an ID end with one.
    /// </para>
    /// </remarks>
    public const string IdPattern = @"^[a-z_][a-z0-9_-]*\z";

    /// <summary>The longest name allowed, in characters.</summary>
    public const int MaxNameLength = 200;

    /// <summary>The longest description allowed, in characters.</summary>
    public const int MaxDescriptionLength = 2000;

    /// <summary>Checks an ID.</summary>
    /// <param name="what">
    /// What the ID is to name, as messages say it, such as <c>an entity</c> or
    /// <c>a field of entity 'sales_order'</c>.
    /// </param>
    /// <param name="id">The ID.</param>
    /// <exception cref="ArgumentException">
    /// The ID is empty, is longer than <see cref="MaxIdLength"/>, does not match
    /// <see cref="IdPattern"/>, or is <c>true</c> or <c>false</c>, which an expression reads
    /// as values.
    /// </exception>
    public static void CheckId(string what, string id)
    {
        if (id is "true" or "false")
        {
            throw new ArgumentException(
                $"'{id}' cannot be the ID of {what}, because an expression reads true and false as values.");
        }

        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength || !Regex.IsMatch(id, IdPattern))
        {
            throw new ArgumentException(
                $"'{id}' cannot be the ID of {what}. An ID is 1 to {MaxIdLength} characters, starts with a " +
                "lower-case letter or underscore, and contains only lower-case ASCII letters, digits, underscores, " +
                "and hyphens.");
        }
    }

    /// <summary>Checks a name.</summary>
    /// <param name="of">What is named, as messages say it, such as <c>entity 'sales_order'</c>.</param>
    /// <param name="name">The name, or null for none.</param>
    /// <exception cref="ArgumentException">
    /// The name says nothing, is longer than <see cref="MaxNameLength"/>, or is not on one line.
    /// </exception>
    public static void CheckName(string of, string? name) => CheckName("name", of, name);

    /// <summary>
    /// Checks a name, or something else a thing is called by where it is shown and that
    /// follows the rule of a name, such as the title of a report or the label of a column.
    /// </summary>
    /// <param name="what">What it is, as messages say it: <c>name</c>, <c>title</c>, <c>label</c>.</param>
    /// <param name="of">What is named, as messages say it, such as <c>entity 'sales_order'</c>.</param>
    /// <param name="name">The name, or null for none.</param>
    /// <exception cref="ArgumentException">
    /// The name says nothing, is longer than <see cref="MaxNameLength"/>, or is not on one line.
    /// </exception>
    internal static void CheckName(string what, string of, string? name)
    {
        if (name is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException($"The {what} of {of} says nothing. Leave it out instead.");
        }

        if (name.Length > MaxNameLength)
        {
            throw new ArgumentException(
                $"The {what} of {of} has {name.Length} characters. The most allowed is {MaxNameLength}.");
        }

        if (name.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"The {what} of {of} holds a line break or another character that cannot be shown. A {what} is on one line.");
        }
    }

    /// <summary>Checks a description.</summary>
    /// <param name="of">What is described, as messages say it, such as <c>entity 'sales_order'</c>.</param>
    /// <param name="description">The description, or null for none.</param>
    /// <exception cref="ArgumentException">
    /// The description says nothing, is longer than <see cref="MaxDescriptionLength"/>, or
    /// holds a null character, which no database can keep.
    /// </exception>
    public static void CheckDescription(string of, string? description)
    {
        if (description is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(description))
        {
            throw new ArgumentException($"The description of {of} says nothing. Leave it out instead.");
        }

        if (description.Length > MaxDescriptionLength)
        {
            throw new ArgumentException(
                $"The description of {of} has {description.Length} characters. The most allowed is {MaxDescriptionLength}.");
        }

        if (description.Contains('\0'))
        {
            throw new ArgumentException($"The description of {of} holds a null character, which cannot be kept.");
        }
    }

    /// <summary>Checks the order the fields of a definition are shown in.</summary>
    /// <param name="of">What has the fields, as messages say it, such as <c>entity 'sales_order'</c>.</param>
    /// <param name="order">The IDs in the order they are shown in, or null for none.</param>
    /// <param name="fields">The IDs of the fields there are.</param>
    /// <exception cref="ArgumentException">
    /// The order lists a field more than once, or something that is no field. It need not
    /// list every field: one it leaves out comes after those it lists.
    /// </exception>
    internal static void CheckFieldOrder(string of, IReadOnlyList<string>? order, IReadOnlySet<string> fields)
    {
        if (order is null)
        {
            return;
        }

        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in order)
        {
            if (!fields.Contains(id))
            {
                throw new ArgumentException($"The field order of {of} lists '{id}', which is no field of it.");
            }

            if (!listed.Add(id))
            {
                throw new ArgumentException($"The field order of {of} lists field '{id}' more than once.");
            }
        }
    }
}
