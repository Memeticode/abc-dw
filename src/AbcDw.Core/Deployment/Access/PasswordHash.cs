using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace AbcDw;

/// <summary>
/// What is kept of a user's password in place of the password: a hash that the password can
/// be checked against and that does not give the password back.
/// </summary>
/// <remarks>
/// <para>
/// The hash is made with PBKDF2 over HMAC-SHA-256, with a salt of its own, worked through
/// <see cref="Iterations"/> times, so that someone who has the hashes still has to work that
/// long for every guess at every password. It is written as text that says how it was made:
/// <c>pbkdf2-sha256$600000$salt$hash</c>, the last two as base64.
/// </para>
/// <para>
/// A hash says how many times it was worked through, so one that an earlier version made
/// with fewer is still checked as it was made, and <see cref="IsCurrent"/> tells it from one
/// made as hashes are made now.
/// </para>
/// </remarks>
public static class PasswordHash
{
    /// <summary>How many times a hash is worked through now.</summary>
    public const int Iterations = 600_000;

    /// <summary>The most characters a hash is written in, for the column that keeps it.</summary>
    public const int MaxLength = 120;

    private const string Scheme = "pbkdf2-sha256";
    private const int SaltLength = 16;
    private const int HashLength = 32;

    /// <summary>The most times a hash that is read may say it was worked through, so that one that was tampered with cannot keep the host busy.</summary>
    private const int MaxIterations = 10_000_000;

    /// <summary>The hash of a password, with a salt nothing else has.</summary>
    public static string Of(SqlSecret password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var hash = Derive(password, salt, Iterations, HashLength);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{Scheme}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}");
    }

    /// <summary>
    /// Whether a password is the one a hash was made of. A hash that cannot be read is the
    /// hash of no password.
    /// </summary>
    public static bool Matches(string hash, SqlSecret password)
    {
        ArgumentNullException.ThrowIfNull(password);
        return Read(hash) is { } made
            && CryptographicOperations.FixedTimeEquals(
                Derive(password, made.Salt, made.Iterations, made.Hash.Length), made.Hash);
    }

    /// <summary>Whether a hash was made as hashes are made now. One that was not is made again when its password is next seen.</summary>
    public static bool IsCurrent(string hash) =>
        Read(hash) is { } made
        && made.Iterations == Iterations && made.Salt.Length == SaltLength && made.Hash.Length == HashLength;

    private static byte[] Derive(SqlSecret password, byte[] salt, int iterations, int length) =>
        Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password.Reveal()), salt, iterations, HashAlgorithmName.SHA256, length);

    private static (int Iterations, byte[] Salt, byte[] Hash)? Read(string? hash)
    {
        var parts = (hash ?? "").Split('$');
        if (parts.Length != 4
            || parts[0] != Scheme
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations)
            || iterations is < 1 or > MaxIterations)
        {
            return null;
        }

        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            return salt.Length == 0 || expected.Length == 0 ? null : (iterations, salt, expected);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
