namespace AbcDw;

/// <summary>
/// What a deployment calls itself, so that someone who has more than one open can tell at a
/// glance which one they are in: a name, such as <c>Marketing DW</c>, a tag for the
/// environment it is, such as <c>dev</c> or <c>staging</c>, and a colour. Each is optional,
/// and a deployment that has none of them goes by the name of the application.
/// </summary>
/// <remarks>
/// <para>
/// It is what is shown where the application names itself, and nothing else: no behaviour
/// depends on it. The tag can be kept without being shown, as <see cref="ShowsTag"/> says.
/// </para>
/// <para>
/// It is kept in the deployment's database, as <see cref="DeploymentEnvironmentController"/>
/// describes, and so goes where the database goes: a database that is restored from the
/// backup of another deployment says what that one said until it is given its own.
/// </para>
/// </remarks>
public sealed record DeploymentEnvironment
{
    /// <summary>The longest name allowed, in characters.</summary>
    public const int MaxNameLength = 60;

    /// <summary>The longest tag allowed, in characters. A tag is a word or two, not a sentence.</summary>
    public const int MaxTagLength = 20;

    /// <summary>The environment of a deployment that has been given none: no name, no tag, and no colour.</summary>
    public static DeploymentEnvironment None { get; } = new();

    /// <summary>
    /// What the deployment is called, in place of the name of the application, or null when it
    /// has no name of its own. One line of at most <see cref="MaxNameLength"/> characters.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// Which environment the deployment is, in a word, such as <c>dev</c>, <c>staging</c>, or
    /// <c>production</c>, or null when it says none. One line of at most
    /// <see cref="MaxTagLength"/> characters, kept as it was written.
    /// </summary>
    public string? Tag { get; init; }

    /// <summary>The colour the deployment is marked with, or null when it has none.</summary>
    public DeploymentColor? Color { get; init; }

    /// <summary>
    /// Whether the tag is shown where the deployment is named. A deployment can keep its tag
    /// and not show it, for example one that is production and has no need to say so on every
    /// page. It says nothing for a deployment that has no tag.
    /// </summary>
    public bool ShowsTag { get; init; } = true;

    /// <summary>Checks that the environment can be kept.</summary>
    /// <exception cref="ArgumentException">
    /// The name or the tag says nothing, is longer than it may be, or holds a line break or
    /// another character that cannot be shown, or the colour is not one of
    /// <see cref="DeploymentColor"/>.
    /// </exception>
    public void Check()
    {
        CheckLine("name of the deployment", Name, MaxNameLength);
        CheckLine("environment tag", Tag, MaxTagLength);
        if (Color is { } color && !Enum.IsDefined(color))
        {
            throw new ArgumentException(
                $"'{color}' is not a colour a deployment can be marked with. The colours are " +
                $"{string.Join(", ", Enum.GetNames<DeploymentColor>())}.");
        }
    }

    private static void CheckLine(string what, string? text, int maxLength)
    {
        if (text is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException($"The {what} says nothing. Leave it out instead.");
        }

        if (text.Length > maxLength)
        {
            throw new ArgumentException(
                $"The {what} has {text.Length} characters. The most allowed is {maxLength}.");
        }

        if (text.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"The {what} holds a line break or another character that cannot be shown. It is one line of text.");
        }

        if (text != text.Trim())
        {
            throw new ArgumentException($"The {what} begins or ends with a space. Leave the spaces around it out.");
        }
    }
}

/// <summary>
/// The colours a deployment can be marked with. They are named, and not given as a colour
/// value, so that wherever one is shown it can be a shade that reads well there.
/// </summary>
public enum DeploymentColor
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

/// <summary>
/// One revision of a deployment's environment: what it said from then on, who made it, when,
/// and why. Every revision is kept, and none is ever changed.
/// </summary>
/// <remarks>
/// The revisions are numbered from 1 in the order they were made, and what the deployment
/// says now is what the latest of them says.
/// </remarks>
/// <param name="Revision">Which revision it is, from 1.</param>
/// <param name="Environment">What the deployment said of itself from then on.</param>
/// <param name="ChangedAt">When the revision was made.</param>
/// <param name="ChangedBy">Who made it, when that is known.</param>
/// <param name="Comment">Why it was made, when whoever made it said so.</param>
public sealed record DeploymentEnvironmentRevision(
    int Revision, DeploymentEnvironment Environment, DateTimeOffset ChangedAt, string? ChangedBy, string? Comment);
