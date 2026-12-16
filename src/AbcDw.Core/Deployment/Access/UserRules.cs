using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>What the name and the password of a user must be, wherever one is given.</summary>
public static partial class UserRules
{
    /// <summary>The longest name a user can have.</summary>
    public const int MaxNameLength = 100;

    /// <summary>The shortest password a user can have. Length is what makes a password hard to guess, so it is all that is asked.</summary>
    public const int MinPasswordLength = 12;

    /// <summary>The longest password a user can have: room for a sentence, and an end to what is worked through to check one.</summary>
    public const int MaxPasswordLength = 200;

    /// <summary>
    /// Whether text could be the name of a user: 1 to <see cref="MaxNameLength"/> characters,
    /// starting with a lower-case letter or a digit, of lower-case ASCII letters, digits, and
    /// the characters <c>. _ - @</c>. So a name can be an address, such as
    /// <c>ana@example.com</c>, and two names never differ in capitals alone.
    /// </summary>
    public static bool IsName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= MaxNameLength && NamePattern().IsMatch(name);

    /// <summary>Checks that text can be the name of a user.</summary>
    /// <exception cref="ArgumentException">The name breaks a rule that <see cref="IsName"/> lists.</exception>
    public static void CheckName(string name)
    {
        if (!IsName(name))
        {
            throw new ArgumentException(
                $"The user name '{name}' must be 1 to {MaxNameLength} characters, start with a lower-case letter or " +
                "a digit, and contain only lower-case ASCII letters, digits, and the characters . _ - @");
        }
    }

    /// <summary>
    /// The name a user is looked for under when it is typed to sign in: without the blanks
    /// around it and in lower case, which every name is in.
    /// </summary>
    public static string NameAsTyped(string? typed) => (typed ?? "").Trim().ToLowerInvariant();

    /// <summary>Checks that a password can be the password of a user.</summary>
    /// <param name="userName">The name of the user, which the password may not be.</param>
    /// <param name="password">The password.</param>
    /// <exception cref="ArgumentException">
    /// The password is shorter than <see cref="MinPasswordLength"/>, longer than
    /// <see cref="MaxPasswordLength"/>, holds a null character, or is the user's name. The
    /// message never repeats the password.
    /// </exception>
    public static void CheckPassword(string userName, SqlSecret password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var text = password.Reveal();
        if (text.Length is < MinPasswordLength or > MaxPasswordLength || text.Contains('\0'))
        {
            throw new ArgumentException(
                $"A password must be {MinPasswordLength} to {MaxPasswordLength} characters. A few words in a row " +
                "make a good one.");
        }

        if (string.Equals(text.Trim(), userName, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("A password cannot be the name of its user.");
        }
    }

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._@-]*\z")]
    private static partial Regex NamePattern();
}
