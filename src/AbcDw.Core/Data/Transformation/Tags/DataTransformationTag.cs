namespace AbcDw;

/// <summary>
/// A tag: a word that users make up to mark transformations with, such as <c>bronze</c>,
/// <c>silver</c>, and <c>gold</c> for how far along the data of a table is, with what it means
/// and a colour to show it in.
/// </summary>
/// <remarks>
/// <para>
/// A tag is told from the others by its name, and names that differ only in their capitals
/// count as the same. It can be given another name and stays the same tag: what stands for it
/// is its <see cref="Id"/>, a number it is given when it is created and keeps.
/// </para>
/// <para>
/// A tag says something of a transformation to those who read it, and nothing else: no
/// behaviour depends on it.
/// </para>
/// <para>
/// <see cref="DataTransformationTagController"/> creates, changes, and deletes tags. They are
/// kept in the <c>transformation_registry</c> schema.
/// </para>
/// </remarks>
public sealed record DataTransformationTag
{
    /// <summary>The longest name allowed, in characters. A tag is a word or two, not a sentence.</summary>
    public const int MaxNameLength = 40;

    /// <summary>
    /// The number that stands for the tag, which it keeps when it is given another name. 0 for
    /// a tag that has not been created, which is given its number then.
    /// </summary>
    public int Id { get; init; }

    /// <summary>
    /// What the tag is called, as it was written: one line of at most <see cref="MaxNameLength"/>
    /// characters, with no space before or after it.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>What the tag means, in plain text, or null when that was not said. It keeps to <see cref="DescriptionRules"/>.</summary>
    public string? Description { get; init; }

    /// <summary>The colour the tag is shown in, or null when it has none.</summary>
    public DataTransformationTagColor? Color { get; init; }

    /// <summary>When the tag was last saved: created, or changed. Null for a tag that has not been created.</summary>
    public DateTimeOffset? ChangedAt { get; init; }

    /// <summary>Who saved the tag last, when that is known.</summary>
    public string? ChangedBy { get; init; }

    /// <summary>
    /// What two names have in common when they count as the same name: the name without its
    /// capitals.
    /// </summary>
    public static string KeyOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.ToLowerInvariant();
    }

    /// <summary>
    /// Whether another tag says what this one says: it has the same name, capitals included,
    /// the same description, and the same colour. Which tag each is, and when and by whom each
    /// was saved, is not looked at.
    /// </summary>
    public bool SaysWhat(DataTransformationTag other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Name == other.Name && Description == other.Description && Color == other.Color;
    }

    /// <summary>Checks that the tag keeps its rules, as far as that can be told without the other tags.</summary>
    /// <exception cref="ArgumentException">
    /// The name says nothing, is longer than <see cref="MaxNameLength"/>, begins or ends with a
    /// space, or holds a line break or another character that cannot be shown, the description
    /// breaks a rule of <see cref="DescriptionRules"/>, or the colour is not one of
    /// <see cref="DataTransformationTagColor"/>.
    /// </exception>
    public void Check()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            throw new ArgumentException("A tag needs a name.");
        }

        if (Name.Length > MaxNameLength)
        {
            throw new ArgumentException(
                $"The name of the tag has {Name.Length} characters. The most allowed is {MaxNameLength}.");
        }

        if (Name.Any(char.IsControl))
        {
            throw new ArgumentException(
                "The name of the tag holds a line break or another character that cannot be shown. It is one line of text.");
        }

        if (Name != Name.Trim())
        {
            throw new ArgumentException("The name of the tag begins or ends with a space. Leave the spaces around it out.");
        }

        DescriptionRules.Check($"tag '{Name}'", Description);
        if (Color is { } color && !Enum.IsDefined(color))
        {
            throw new ArgumentException(
                $"'{color}' is not a colour a tag can be shown in. The colours are " +
                $"{string.Join(", ", Enum.GetNames<DataTransformationTagColor>())}.");
        }
    }
}

/// <summary>
/// The colours a tag can be shown in. They are named, and not given as a colour value, so that
/// wherever a tag is shown its colour can be a shade that reads well there.
/// </summary>
public enum DataTransformationTagColor
{
    Red,
    Orange,
    Yellow,
    Green,
    Teal,
    Blue,
    Purple,
    Pink,
    Gray,
}
