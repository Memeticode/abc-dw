using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>What the name and the value of a secret must be, wherever one is kept or named.</summary>
public static class SecretRules
{
    /// <summary>The longest name a secret can have.</summary>
    public const int MaxNameLength = 60;

    /// <summary>The longest secret that is kept, in characters: room for a key or a certificate, not for a file.</summary>
    public const int MaxValueLength = 8000;

    /// <summary>
    /// Whether text could be the name of a secret: 1 to <see cref="MaxNameLength"/> characters,
    /// starting with a lower-case letter or an underscore, of lower-case ASCII letters, digits,
    /// and underscores. So a name is also the name of a file and of a variable.
    /// </summary>
    public static bool IsName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= MaxNameLength && Regex.IsMatch(name, DataSource.IdPattern);

    /// <summary>Checks that text can be the name of a secret.</summary>
    /// <exception cref="ArgumentException">The name breaks a rule that <see cref="IsName"/> lists.</exception>
    public static void CheckName(string name)
    {
        if (!IsName(name))
        {
            throw new ArgumentException(
                $"The secret name '{name}' must be 1 to {MaxNameLength} characters, start with a lower-case letter " +
                "or underscore, and contain only lower-case ASCII letters, digits, and underscores.");
        }
    }

    /// <summary>Checks that a secret can be kept.</summary>
    /// <exception cref="ArgumentException">
    /// The secret is empty, longer than <see cref="MaxValueLength"/>, or holds a null
    /// character. The message never repeats the secret.
    /// </exception>
    public static void CheckValue(SqlSecret value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var text = value.Reveal();
        if (text.Length is 0 or > MaxValueLength || text.Contains('\0'))
        {
            throw new ArgumentException(
                $"A secret must be 1 to {MaxValueLength} characters and hold no null character.");
        }
    }
}
