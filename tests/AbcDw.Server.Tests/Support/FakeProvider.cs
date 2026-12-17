using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// A provider that speaks OpenID Connect, in this process: what a host asks a provider is
/// answered here, and a test says who signs in at it. It holds the host to what a provider
/// holds one to, and can be told to answer as a provider that is not to be believed would.
/// </summary>
/// <remarks>
/// It stands in the place of the network: the API under test is given it as the handler of
/// the client it asks providers with, so nothing leaves the process.
/// </remarks>
public sealed class FakeProvider : HttpMessageHandler
{
    /// <summary>The address the provider is known by.</summary>
    public const string Authority = "https://sso.example.test/realms/main";

    /// <summary>The ID the provider gave the deployment.</summary>
    public const string ClientId = "abcdw";

    private const string KeyId = "key-of-the-test-provider";

    private readonly RSA _key = RSA.Create(2048);

    // The key of someone who is not the provider, made when a test first has a proof forged.
    private readonly Lazy<RSA> _anothersKey = new(() => RSA.Create(2048));
    private readonly ConcurrentDictionary<string, Grant> _codes = new();
    private readonly ConcurrentDictionary<string, (Grant Grant, Fault Fault)> _tokens = new();
    private readonly ConcurrentQueue<Dictionary<string, string>> _redeemed = new();

    /// <summary>What tells the provider the time, for a test that moves it.</summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>The secret the provider gave the deployment, which it then asks for, or null when it gave none.</summary>
    public string? ClientSecret { get; set; }

    /// <summary>True for a provider that cannot be reached.</summary>
    public bool IsDown { get; set; }

    /// <summary>What is wrong with the next proof the provider gives.</summary>
    public Fault Fault { get; set; } = Fault.None;

    /// <summary>
    /// True for a provider whose proof says no more than the ID it knows someone by, and that
    /// says what it calls them, and which groups they are in, where it says more of whoever
    /// signed in. Said before the host first asks the provider, which remembers what it is told.
    /// </summary>
    public bool KeepsItsProofThin { get; init; }

    /// <summary>The claim the provider names someone's groups in.</summary>
    public string GroupClaim { get; init; } = "groups";

    /// <summary>How many times the host asked the provider what more it says of whoever signed in.</summary>
    public int AskedForMore { get; private set; }

    /// <summary>What the host sent each time it asked for a proof, in order.</summary>
    public IReadOnlyList<Dictionary<string, string>> Redeemed => [.. _redeemed];

    /// <summary>How many times the host asked the provider anything.</summary>
    public int RequestCount { get; private set; }

    /// <summary>
    /// Someone signs in at the provider, having been sent there by the host, and the provider
    /// sends their browser back: answers with the address it is sent back to.
    /// </summary>
    /// <param name="sentTo">The address the host sent the browser to.</param>
    /// <param name="subject">The ID the provider knows whoever signs in by.</param>
    /// <param name="name">What the provider calls them.</param>
    /// <param name="groups">The groups the provider has them in, or null for a provider that says nothing of groups.</param>
    public Uri SignIn(Uri sentTo, string subject, string name, string[]? groups = null)
    {
        var asked = Asked(sentTo);
        Assert.Equal("code", asked["response_type"]);
        Assert.Equal("S256", asked["code_challenge_method"]);
        Assert.Contains("openid", asked["scope"].Split(' '));
        var code = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        _codes[code] = new Grant(asked["client_id"], asked["redirect_uri"], asked["nonce"], asked["code_challenge"], subject, name, groups);
        return new Uri(QueryHelpers.AddQueryString(asked["redirect_uri"], new Dictionary<string, string?> { ["code"] = code, ["state"] = asked["state"] }));
    }

    /// <summary>The provider sends the browser back without having signed anyone in, as when someone gives up there.</summary>
    public static Uri GiveUp(Uri sentTo)
    {
        var asked = Asked(sentTo);
        return new Uri(QueryHelpers.AddQueryString(asked["redirect_uri"], new Dictionary<string, string?>
        {
            ["error"] = "access_denied",
            ["error_description"] = "The person closed the window",
            ["state"] = asked["state"],
        }));
    }

    private static Dictionary<string, string> Asked(Uri sentTo)
    {
        Assert.StartsWith($"{Authority}/authorize?", sentTo.AbsoluteUri);
        return QueryHelpers.ParseQuery(sentTo.Query).ToDictionary(pair => pair.Key, pair => pair.Value.ToString());
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        RequestCount++;
        if (IsDown)
        {
            throw new HttpRequestException("No connection could be made because the target machine actively refused it.");
        }

        return request.RequestUri!.AbsoluteUri switch
        {
            $"{Authority}/.well-known/openid-configuration" when request.Method == HttpMethod.Get => Json(HttpStatusCode.OK, SaysOfItself()),
            $"{Authority}/keys" when request.Method == HttpMethod.Get => Json(HttpStatusCode.OK, new { keys = new[] { PublicKeyOf(_key) } }),
            $"{Authority}/token" when request.Method == HttpMethod.Post => await RedeemAsync(request, cancellationToken),
            $"{Authority}/userinfo" when request.Method == HttpMethod.Get && KeepsItsProofThin => SayMore(request),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    private Dictionary<string, object> SaysOfItself()
    {
        var says = new Dictionary<string, object>
        {
            ["issuer"] = Authority,
            ["authorization_endpoint"] = $"{Authority}/authorize",
            ["token_endpoint"] = $"{Authority}/token",
            ["jwks_uri"] = $"{Authority}/keys",
            ["response_types_supported"] = new[] { "code" },
            ["subject_types_supported"] = new[] { "public" },
            ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
            ["token_endpoint_auth_methods_supported"] = new[] { "client_secret_post", "client_secret_basic" },
        };

        // Only a provider whose proof is thin has a place where it says more.
        if (KeepsItsProofThin)
        {
            says["userinfo_endpoint"] = $"{Authority}/userinfo";
        }

        return says;
    }

    /// <summary>Says more of whoever signed in than the proof does, to a host that shows the token it was given beside the proof.</summary>
    private HttpResponseMessage SayMore(HttpRequestMessage request)
    {
        AskedForMore++;
        if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: { } token } || !_tokens.TryGetValue(token, out var given))
        {
            return Json(HttpStatusCode.Unauthorized, new { error = "invalid_token" });
        }

        if (given.Fault == Fault.SaysNoMore)
        {
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }

        var said = new Dictionary<string, object>
        {
            ["sub"] = given.Fault == Fault.SaysMoreOfSomeoneElse ? "the-id-of-someone-else" : given.Grant.Subject,
            ["preferred_username"] = given.Grant.Name,
            ["email"] = given.Grant.Name,
            ["email_verified"] = given.Fault != Fault.AddressNotVerified,
        };
        if (given.Grant.Groups is not null)
        {
            said[GroupClaim] = given.Grant.Groups;
        }

        return Json(HttpStatusCode.OK, said);
    }

    /// <summary>Gives its proof of who signed in for a code, to a host that shows it is the one the code was meant for.</summary>
    private async Task<HttpResponseMessage> RedeemAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken))
            .ToDictionary(pair => pair.Key, pair => pair.Value.ToString());
        _redeemed.Enqueue(form);
        if (ClientSecret is not null && form.GetValueOrDefault("client_secret") != ClientSecret)
        {
            return Json(HttpStatusCode.Unauthorized, new { error = "invalid_client", error_description = "The client secret is not right." });
        }

        // A code is good once, for the one who asked for it, at the address it was sent to.
        if (form.GetValueOrDefault("grant_type") != "authorization_code"
            || !_codes.TryRemove(form.GetValueOrDefault("code") ?? "", out var grant)
            || form.GetValueOrDefault("client_id") != grant.ClientId
            || form.GetValueOrDefault("redirect_uri") != grant.RedirectUri
            || WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(form.GetValueOrDefault("code_verifier") ?? ""))) != grant.Challenge)
        {
            return Json(HttpStatusCode.BadRequest, new { error = "invalid_grant", error_description = "The code is not one that can be redeemed." });
        }

        var fault = Fault;
        Fault = Fault.None;

        // The token beside the proof is what the provider says more for, of the one who signed in and nobody else.
        var accessToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        _tokens[accessToken] = (grant, fault);
        return Json(HttpStatusCode.OK, new { token_type = "Bearer", access_token = accessToken, id_token = ProofOf(grant, fault) });
    }

    private string ProofOf(Grant grant, Fault fault)
    {
        var now = Clock.GetUtcNow().UtcDateTime;
        var claims = new Dictionary<string, object>
        {
            ["nonce"] = fault == Fault.MadeForAnotherAttempt ? "the-nonce-of-another-attempt" : grant.Nonce,
        };
        if (fault != Fault.SaysNoId)
        {
            claims["sub"] = grant.Subject;
        }

        // A thin proof says who signed in by the provider's ID for them, and nothing else of them.
        if (!KeepsItsProofThin)
        {
            claims["email"] = grant.Name;
            claims["email_verified"] = fault != Fault.AddressNotVerified;
            if (fault != Fault.SaysNoName)
            {
                claims["preferred_username"] = grant.Name;
            }

            if (grant.Groups is not null)
            {
                claims[GroupClaim] = grant.Groups;
            }
        }

        // A forged proof is signed by someone else under the provider's own key ID.
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = fault == Fault.IssuedByAnother ? "https://sso.example.test/realms/another" : Authority,
            Audience = fault == Fault.MadeForAnotherClient ? "another-application" : grant.ClientId,
            IssuedAt = fault == Fault.RunOut ? now.AddHours(-2) : now,
            NotBefore = fault == Fault.RunOut ? now.AddHours(-2) : now,
            Expires = fault == Fault.RunOut ? now.AddHours(-1) : now.AddMinutes(5),
            Claims = claims,
            SigningCredentials = new SigningCredentials(
                new RsaSecurityKey((fault == Fault.SignedByAnother ? _anothersKey.Value : _key).ExportParameters(true)) { KeyId = KeyId },
                SecurityAlgorithms.RsaSha256),
        });
    }

    private static object PublicKeyOf(RSA key)
    {
        var parts = key.ExportParameters(false);
        return new
        {
            kty = "RSA",
            use = "sig",
            alg = "RS256",
            kid = KeyId,
            n = WebEncoders.Base64UrlEncode(parts.Modulus!),
            e = WebEncoders.Base64UrlEncode(parts.Exponent!),
        };
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) => new(status) { Content = JsonContent.Create(body) };

    /// <summary>What the provider remembers of someone who signed in, until the host asks for its proof.</summary>
    private sealed record Grant(
        string ClientId, string RedirectUri, string Nonce, string Challenge, string Subject, string Name, string[]? Groups);
}

/// <summary>What can be wrong with the proof a provider gives, each a reason not to believe it.</summary>
public enum Fault
{
    /// <summary>Nothing: the proof stands.</summary>
    None,

    /// <summary>Signed with a key that is not the provider's.</summary>
    SignedByAnother,

    /// <summary>Issued by another provider than the one the method names.</summary>
    IssuedByAnother,

    /// <summary>Made for another application than this deployment.</summary>
    MadeForAnotherClient,

    /// <summary>Made for another attempt to sign in.</summary>
    MadeForAnotherAttempt,

    /// <summary>No longer good: it ran out an hour ago.</summary>
    RunOut,

    /// <summary>Says nothing of the ID the provider knows whoever signed in by.</summary>
    SaysNoId,

    /// <summary>Says nothing of what the provider calls whoever signed in.</summary>
    SaysNoName,

    /// <summary>Says that the address of whoever signed in was never verified.</summary>
    AddressNotVerified,

    /// <summary>Where the provider says more of whoever signed in than its proof does, it says it of someone else.</summary>
    SaysMoreOfSomeoneElse,

    /// <summary>Where the provider says more of whoever signed in than its proof does, it does not answer.</summary>
    SaysNoMore,
}
