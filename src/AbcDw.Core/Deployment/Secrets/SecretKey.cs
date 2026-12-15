using System.Security.Cryptography;
using System.Text;

namespace AbcDw;

/// <summary>
/// The key a deployment encrypts the secrets it keeps with. A secret is never kept as it was
/// given: what is kept of it can only be read with this key, which the deployment is given
/// apart from its database, so that neither a backup of the database nor a copy of it in
/// another deployment gives a secret away.
/// </summary>
/// <remarks>
/// <para>
/// The key is 32 random bytes, written as base64 where it is set. A secret is sealed with
/// AES-256 in Galois/Counter Mode: each time with a number of its own that is never used
/// again, and bound to the secret's name, so that what was kept under one name cannot be put
/// in the place of another, nor changed, without that being noticed when it is opened.
/// </para>
/// <para>
/// A key is told from another by its <see cref="Id"/>, which is worked out from the key and
/// says nothing of it. What is kept of a secret says which key sealed it, so that a
/// deployment can be given a new key while it still has the old one to open what the old one sealed.
/// </para>
/// </remarks>
public sealed class SecretKey
{
    /// <summary>How many bytes a key is.</summary>
    public const int Length = 32;

    private const int NonceLength = 12;
    private const int TagLength = 16;

    private readonly byte[] _key;

    /// <param name="key">The key: <see cref="Length"/> bytes that were made at random.</param>
    /// <exception cref="ArgumentException">The key is not <see cref="Length"/> bytes.</exception>
    public SecretKey(ReadOnlySpan<byte> key)
    {
        if (key.Length != Length)
        {
            throw new ArgumentException($"The key that secrets are encrypted with is {Length} bytes. This one is {key.Length}.");
        }

        _key = key.ToArray();
        Id = Convert.ToHexStringLower(SHA256.HashData(_key).AsSpan(0, 8));
    }

    /// <summary>
    /// What tells this key from another: 16 characters worked out from the key, from which
    /// the key cannot be worked out.
    /// </summary>
    public string Id { get; }

    /// <summary>Makes a new key at random.</summary>
    public static SecretKey Create() => new(RandomNumberGenerator.GetBytes(Length));

    /// <summary>Reads a key as it is set: <see cref="Length"/> bytes written as base64.</summary>
    /// <param name="text">The key as base64. Spaces and line breaks around it are not part of it.</param>
    /// <exception cref="FormatException">
    /// The text is not base64, or is not <see cref="Length"/> bytes. The message never repeats the text.
    /// </exception>
    public static SecretKey Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = new byte[Length + 1];
        if (!Convert.TryFromBase64String(text.Trim(), bytes, out var written) || written != Length)
        {
            throw new FormatException(
                $"The key that secrets are encrypted with is {Length} random bytes written as base64, which is 44 " +
                "characters. What was set is not that.");
        }

        return new SecretKey(bytes.AsSpan(0, Length));
    }

    /// <summary>The key as it is set: base64. For whoever makes a key, to hand it to the deployment.</summary>
    public string ToBase64() => Convert.ToBase64String(_key);

    /// <summary>
    /// Seals a secret under a name: what comes back is all that is kept of it, and can be
    /// opened only with this key and under that name.
    /// </summary>
    /// <param name="name">The name the secret is kept under.</param>
    /// <param name="value">The secret.</param>
    public byte[] Seal(string name, SqlSecret value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        var plain = Encoding.UTF8.GetBytes(value.Reveal());
        var kept = new byte[NonceLength + TagLength + plain.Length];
        var nonce = kept.AsSpan(0, NonceLength);
        RandomNumberGenerator.Fill(nonce);
        using var cipher = new AesGcm(_key, TagLength);
        cipher.Encrypt(nonce, plain, kept.AsSpan(NonceLength + TagLength), kept.AsSpan(NonceLength, TagLength), BoundTo(name));
        CryptographicOperations.ZeroMemory(plain);
        return kept;
    }

    /// <summary>Opens what <see cref="Seal"/> made of a secret, under the name it was sealed under.</summary>
    /// <param name="name">The name the secret is kept under.</param>
    /// <param name="kept">What was kept of the secret.</param>
    /// <exception cref="CryptographicException">
    /// What was kept was not sealed with this key, or under this name, or is not as it was sealed.
    /// </exception>
    public SqlSecret Open(string name, ReadOnlySpan<byte> kept)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (kept.Length < NonceLength + TagLength)
        {
            throw new CryptographicException("What is kept of the secret is too short to be one that was sealed.");
        }

        var plain = new byte[kept.Length - NonceLength - TagLength];
        using var cipher = new AesGcm(_key, TagLength);
        cipher.Decrypt(
            kept[..NonceLength], kept[(NonceLength + TagLength)..], kept.Slice(NonceLength, TagLength), plain, BoundTo(name));
        var value = new SqlSecret(Encoding.UTF8.GetString(plain));
        CryptographicOperations.ZeroMemory(plain);
        return value;
    }

    /// <summary>What ties what is kept of a secret to the name it is kept under.</summary>
    private static byte[] BoundTo(string name) => Encoding.UTF8.GetBytes("abcdw-secret:" + name);

    /// <summary>Text that stands for a key and says nothing of it but which one it is.</summary>
    public override string ToString() => $"key {Id}";
}
