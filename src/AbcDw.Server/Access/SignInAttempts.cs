using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace AbcDw.Server;

/// <summary>
/// What the host remembers of a sign-in that is under way while its browser is away at a
/// provider: which method it is through, what ties the provider's answer to this browser and
/// to this attempt, and where the browser was going.
/// </summary>
/// <param name="Method">The ID of the sign-in method.</param>
/// <param name="State">What the provider sends back with its answer, so that an answer nobody asked for is not taken.</param>
/// <param name="Nonce">What the provider puts into its proof, so that a proof made for another attempt is not taken.</param>
/// <param name="Verifier">What the host shows the provider when it asks for the proof, so that nobody else can ask for it.</param>
/// <param name="ReturnPath">The page of the application the browser was on its way to.</param>
/// <param name="ExpiresAt">After when the attempt is no longer taken.</param>
internal sealed record SignInAttempt(
    string Method, string State, string Nonce, string Verifier, string ReturnPath, DateTimeOffset ExpiresAt);

/// <summary>
/// Keeps a <see cref="SignInAttempt"/> for the few minutes it lasts, in a cookie of the browser
/// that began it and nowhere else.
/// </summary>
/// <remarks>
/// <para>
/// The attempt is in the cookie as the deployment's <see cref="SecretKey"/> sealed it, so the
/// browser can neither read nor change it, and any host of the deployment can open it. Nothing
/// is written to the database for someone who is not signed in yet, so starting to sign in
/// over and over fills nothing. A host that was given no key, as one in development can be,
/// seals with a key it makes up as it starts.
/// </para>
/// <para>
/// The cookie is one that scripts cannot read, and that the browser sends when the provider
/// sends it back here, which is the one moment it is needed. It is taken from the browser as
/// soon as it has been read.
/// </para>
/// </remarks>
internal sealed class SignInAttempts(SecretStoreSettings settings, TimeProvider clock)
{
    /// <summary>The name of the cookie that holds an attempt.</summary>
    public const string CookieName = "abcdw_sign_in";

    /// <summary>How long someone has to sign in at the provider.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    // What an attempt is sealed under, which keeps anything else the key sealed from being taken for one.
    private const string SealedAs = "sign-in-attempt";

    private readonly SecretKey _key = settings.Key ?? SecretKey.Create();

    /// <summary>A new attempt through a method, with what ties its answer to it made up at random.</summary>
    public SignInAttempt Begin(string method, string returnPath) =>
        new(method, Random(), Random(), Random(), returnPath, clock.GetUtcNow() + Lifetime);

    /// <summary>Gives the browser the attempt to hold until the provider sends it back.</summary>
    public void Keep(HttpContext http, SignInAttempt attempt) => http.Response.Cookies.Append(
        CookieName,
        Base64Url.EncodeToString(_key.Seal(SealedAs, new SqlSecret(JsonSerializer.Serialize(attempt)))),
        Cookie(http, Lifetime));

    /// <summary>
    /// The attempt the browser holds, which it holds no longer after this, or null when it
    /// holds none that this deployment sealed, or one whose time is over.
    /// </summary>
    public SignInAttempt? Take(HttpContext http)
    {
        if (!http.Request.Cookies.TryGetValue(CookieName, out var held) || string.IsNullOrEmpty(held))
        {
            return null;
        }

        http.Response.Cookies.Delete(CookieName, Cookie(http, null));
        try
        {
            var attempt = JsonSerializer.Deserialize<SignInAttempt>(_key.Open(SealedAs, Base64Url.DecodeFromChars(held)).Reveal());
            return attempt is not null && attempt.ExpiresAt > clock.GetUtcNow() ? attempt : null;
        }
        catch (Exception unreadable) when (unreadable is FormatException or CryptographicException or JsonException)
        {
            return null;
        }
    }

    private static string Random() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    // Sent along when the provider sends the browser back, which a cookie that goes to no
    // request another site started would not be, and to the endpoints of signing in alone.
    private static CookieOptions Cookie(HttpContext http, TimeSpan? lasts) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = http.Request.IsHttps,
        Path = $"{AbcDwApi.BasePath}/session",
        MaxAge = lasts,
        IsEssential = true,
    };
}
