using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace AbcDw.Server;

/// <summary>
/// Asks a provider that speaks OpenID Connect who signed in there: says where to send a
/// browser, and, once the provider has sent it back, has the provider's proof and checks it.
/// </summary>
/// <remarks>
/// <para>
/// The browser is sent to the provider with a code challenge and comes back with a code,
/// which only the host can turn into the provider's proof: it shows the provider what the
/// challenge was made from, and the secret the provider gave the deployment when it has one.
/// The proof is a token the provider signs. It is taken when it is signed with a key the
/// provider publishes, was issued by the provider for this deployment and for this attempt,
/// and has not run out. The password someone typed at the provider never comes here.
/// </para>
/// <para>
/// The proof says who signed in: the ID the provider knows them by, what it calls them, and,
/// for a method that gives roles for groups, which groups they are in. A provider that leaves
/// one of the last two out of its proof is asked for it where it says more of whoever signed
/// in, when it has such a place. What it says there is taken only when it is of the one the
/// proof names.
/// </para>
/// <para>
/// What a provider says of itself, and the keys it signs with, are read from the provider
/// and kept in memory for a while, and read again when a proof is signed with a key that is
/// not among them, since providers change their keys. Everything of a provider is asked over
/// HTTPS, but for a provider on the host's own machine.
/// </para>
/// </remarks>
internal sealed class OpenIdConnectProvider(IHttpClientFactory clients, TimeProvider clock)
{
    /// <summary>The name of the HTTP client providers are asked with, by which a host can say how they are reached.</summary>
    public const string ClientName = "AbcDw.SignIn";

    /// <summary>How long a provider is given to answer.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>By how much the clock of a provider may differ from the host's.</summary>
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(2);

    // Signed with a key pair, never with something both sides hold.
    private static readonly string[] Algorithms =
        ["RS256", "RS384", "RS512", "PS256", "PS384", "PS512", "ES256", "ES384", "ES512"];

    private readonly ConcurrentDictionary<string, ConfigurationManager<OpenIdConnectConfiguration>> _providers = new();
    private readonly Documents _documents = new(clients);

    /// <summary>
    /// What a provider says of itself now, read from the provider and not from what is
    /// remembered of it: for whoever sets a method up, to see that the address is one.
    /// </summary>
    /// <exception cref="ProviderException">The provider did not answer, or what it said is not what a provider says.</exception>
    public async Task<OpenIdConnectConfiguration> AskAsync(OpenIdConnectSettings settings, CancellationToken cancellationToken)
    {
        try
        {
            return Usable(
                await OpenIdConnectConfigurationRetriever.GetAsync(MetadataAddressOf(settings), _documents, cancellationToken), settings);
        }
        catch (Exception unanswered) when (unanswered is not OperationCanceledException and not ProviderException)
        {
            throw new ProviderException(ProviderProblem.Unreachable, ReasonOf(unanswered), unanswered);
        }
    }

    /// <summary>The address to send a browser to, for someone to sign in at the provider and be sent back.</summary>
    /// <param name="settings">What the method says of the provider.</param>
    /// <param name="attempt">What ties the provider's answer to this attempt.</param>
    /// <param name="redirectUrl">Where the provider is to send the browser back to: an address the provider was given for this deployment.</param>
    /// <param name="cancellationToken">Cancels the asking.</param>
    /// <exception cref="ProviderException">The provider did not answer, or what it said is not what a provider says.</exception>
    public async Task<string> GetSignInUrlAsync(
        OpenIdConnectSettings settings, SignInAttempt attempt, string redirectUrl, CancellationToken cancellationToken)
    {
        var provider = await DescribeAsync(settings, cancellationToken);
        return QueryHelpers.AddQueryString(provider.AuthorizationEndpoint, new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = settings.ClientId,
            ["redirect_uri"] = redirectUrl,
            ["scope"] = settings.AllScopes,
            ["state"] = attempt.State,
            ["nonce"] = attempt.Nonce,
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(attempt.Verifier))),
            ["code_challenge_method"] = "S256",
        });
    }

    /// <summary>
    /// Has the provider's proof of who signed in, for the code the provider sent the browser
    /// back with, and says who it is of once it has been checked.
    /// </summary>
    /// <param name="settings">What the method says of the provider.</param>
    /// <param name="secret">The secret the provider gave the deployment, or null when it gave none.</param>
    /// <param name="attempt">The attempt the code is the answer to.</param>
    /// <param name="code">The code the browser came back with.</param>
    /// <param name="redirectUrl">Where the provider sent the browser back to, as it was said when the browser was sent.</param>
    /// <param name="cancellationToken">Cancels the asking.</param>
    /// <exception cref="ProviderException">
    /// The provider did not answer, did not give its proof for the code, or gave one that does
    /// not stand: not signed by the provider, not for this deployment or this attempt, run
    /// out, without the ID or the name of whoever signed in, or with more said of someone
    /// else than the one it names.
    /// </exception>
    public async Task<ProvenIdentity> GetIdentityAsync(
        OpenIdConnectSettings settings,
        SqlSecret? secret,
        SignInAttempt attempt,
        string code,
        string redirectUrl,
        CancellationToken cancellationToken)
    {
        var provider = await DescribeAsync(settings, cancellationToken);
        var (token, accessToken) = await RedeemAsync(provider, settings, secret, attempt, code, redirectUrl, cancellationToken);
        var proof = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            // Issued by the provider, and signed with one of the keys it publishes: both are
            // what the provider says of itself, read again when the key is not one of them.
            ConfigurationManager = ManagerOf(settings),
            ValidateIssuer = true,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            ValidAlgorithms = Algorithms,

            // For this deployment, and not run out.
            ValidateAudience = true,
            ValidAudience = settings.ClientId,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = ClockSkew,

            // By the host's clock, give or take what a provider's clock may differ by.
            LifetimeValidator = (notBefore, expires, _, parameters) =>
            {
                var now = clock.GetUtcNow().UtcDateTime;
                return expires is { } until
                    && now <= until + parameters.ClockSkew
                    && (notBefore is not { } from || now >= from - parameters.ClockSkew);
            },
        });
        if (!proof.IsValid)
        {
            throw new ProviderException(
                ProviderProblem.Refused, $"The provider's proof does not stand. {proof.Exception?.Message}", proof.Exception);
        }

        // What the proof says, as the provider wrote it.
        using var payload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(((JsonWebToken)proof.SecurityToken).EncodedPayload));
        var said = payload.RootElement;

        // For this attempt: a proof that was made for another sign-in is not taken in the place of this one.
        if (!IsSame(TextOf(said, "nonce"), attempt.Nonce))
        {
            throw new ProviderException(ProviderProblem.Refused, "The provider's proof was not made for this attempt to sign in.");
        }

        var subject = TextOf(said, "sub");
        if (string.IsNullOrWhiteSpace(subject))
        {
            throw new ProviderException(
                ProviderProblem.Refused, "The provider's proof does not say who signed in: it is to hold the claim 'sub'.");
        }

        var name = TextOf(said, settings.NameClaim);
        var isUnverified = IsFalse(said, "email_verified");
        var groups = settings.GroupClaim is { } inProof ? ValuesOf(said, inProof) : null;

        // What the proof leaves out, a provider may say where it says more of whoever signed in.
        if (string.IsNullOrWhiteSpace(name) || (settings.GroupClaim is not null && groups is null))
        {
            using var more = await AskMoreAsync(provider, accessToken, subject, cancellationToken);
            if (more is not null)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = TextOf(more.RootElement, settings.NameClaim);
                    isUnverified = IsFalse(more.RootElement, "email_verified");
                }

                groups ??= settings.GroupClaim is { } there ? ValuesOf(more.RootElement, there) : null;
            }
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ProviderException(
                ProviderProblem.Refused,
                $"The provider does not say what it calls whoever signed in: neither its proof nor what it says of them " +
                $"besides holds the claim '{settings.NameClaim}'. Which claim holds that is part of the sign-in method.");
        }

        // An address the provider has not seen its owner answer from is one anybody could have typed.
        if (settings.NameClaim == "email" && isUnverified)
        {
            throw new ProviderException(ProviderProblem.Refused, "The provider says the address of whoever signed in is not verified.");
        }

        return new ProvenIdentity(subject, name, groups);
    }

    /// <summary>
    /// What the provider says of whoever signed in besides its proof, at the place OpenID
    /// Connect has for that, or null when it has no such place or does not answer there. It is
    /// asked with the token the provider gave beside its proof.
    /// </summary>
    /// <exception cref="ProviderException">What it says there is of someone else than the proof names.</exception>
    private async Task<JsonDocument?> AskMoreAsync(
        OpenIdConnectConfiguration provider, string? accessToken, string subject, CancellationToken cancellationToken)
    {
        if (accessToken is null || !IsAsked(provider.UserInfoEndpoint))
        {
            return null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, provider.UserInfoEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        JsonDocument? more;
        try
        {
            using var client = clients.CreateClient(ClientName);
            using var answer = await client.SendAsync(request, cancellationToken);
            more = answer.IsSuccessStatusCode ? ParseOrNull(await answer.Content.ReadAsStringAsync(cancellationToken)) : null;
        }
        catch (Exception unanswered) when (unanswered is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        if (more is null || more.RootElement.ValueKind != JsonValueKind.Object)
        {
            more?.Dispose();
            return null;
        }

        // Of the one the proof names, or it is someone else's and not taken.
        if (TextOf(more.RootElement, "sub") != subject)
        {
            more.Dispose();
            throw new ProviderException(
                ProviderProblem.Refused, "What the provider says besides its proof is of someone else than the proof names.");
        }

        return more;
    }

    /// <summary>The provider's proof for a code, and the token it gave beside it, when it gave one.</summary>
    private async Task<(string Proof, string? AccessToken)> RedeemAsync(
        OpenIdConnectConfiguration provider,
        OpenIdConnectSettings settings,
        SqlSecret? secret,
        SignInAttempt attempt,
        string code,
        string redirectUrl,
        CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUrl,
            ["client_id"] = settings.ClientId,
            ["code_verifier"] = attempt.Verifier,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, provider.TokenEndpoint);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (secret is not null)
        {
            // In the form, unless the provider says it takes the secret in a header alone.
            var ways = provider.TokenEndpointAuthMethodsSupported;
            if (ways.Count > 0 && !ways.Contains("client_secret_post") && ways.Contains("client_secret_basic"))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue(
                    "Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(
                        $"{Uri.EscapeDataString(settings.ClientId)}:{Uri.EscapeDataString(secret.Reveal())}")));
            }
            else
            {
                form["client_secret"] = secret.Reveal();
            }
        }

        request.Content = new FormUrlEncodedContent(form);
        try
        {
            using var client = clients.CreateClient(ClientName);
            using var answer = await client.SendAsync(request, cancellationToken);
            var body = await answer.Content.ReadAsStringAsync(cancellationToken);
            using var document = ParseOrNull(body);
            var said = document?.RootElement;
            if (!answer.IsSuccessStatusCode || said?.TryGetProperty("id_token", out var token) != true || token.ValueKind != JsonValueKind.String)
            {
                // What the provider says of why, which is never the code, the secret, or a token.
                throw new ProviderException(
                    ProviderProblem.Refused,
                    $"The provider did not give its proof for the code ({(int)answer.StatusCode}). " +
                    $"{TextOf(said, "error")} {TextOf(said, "error_description")}".TrimEnd());
            }

            return (token.GetString()!, TextOf(said, "access_token"));
        }
        catch (Exception unanswered) when (unanswered is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new ProviderException(ProviderProblem.Unreachable, ReasonOf(unanswered), unanswered);
        }
    }

    private async Task<OpenIdConnectConfiguration> DescribeAsync(OpenIdConnectSettings settings, CancellationToken cancellationToken)
    {
        try
        {
            return Usable(await ManagerOf(settings).GetConfigurationAsync(cancellationToken), settings);
        }
        catch (Exception unanswered) when (unanswered is not OperationCanceledException and not ProviderException)
        {
            throw new ProviderException(ProviderProblem.Unreachable, ReasonOf(unanswered), unanswered);
        }
    }

    // What is remembered of a provider goes by its address, so a method that is given another asks another.
    private ConfigurationManager<OpenIdConnectConfiguration> ManagerOf(OpenIdConnectSettings settings) =>
        _providers.GetOrAdd(
            settings.Authority,
            _ => new ConfigurationManager<OpenIdConnectConfiguration>(
                MetadataAddressOf(settings), new OpenIdConnectConfigurationRetriever(), _documents));

    private static string MetadataAddressOf(OpenIdConnectSettings settings) =>
        $"{settings.Authority.TrimEnd('/')}/.well-known/openid-configuration";

    /// <summary>What a provider said of itself, when it says where browsers are sent and where its proof is had.</summary>
    private static OpenIdConnectConfiguration Usable(OpenIdConnectConfiguration provider, OpenIdConnectSettings settings)
    {
        if (string.IsNullOrEmpty(provider.Issuer)
            || !IsAsked(provider.AuthorizationEndpoint)
            || !IsAsked(provider.TokenEndpoint)
            || provider.SigningKeys.Count == 0)
        {
            throw new ProviderException(
                ProviderProblem.Unreachable,
                $"What is at {MetadataAddressOf(settings)} does not say what a provider says of itself: who it is, where " +
                "browsers are sent to sign in, where its proof is had, over HTTPS each, and the keys it signs with.");
        }

        return provider;
    }

    /// <summary>Whether an address is one a provider is asked at: https, or http on the host's own machine.</summary>
    private static bool IsAsked(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var url)
        && (url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && url.IsLoopback));

    private static string ReasonOf(Exception unanswered) =>
        unanswered.InnerException is { } cause ? $"{unanswered.Message} {cause.Message}" : unanswered.Message;

    private static JsonDocument? ParseOrNull(string body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? TextOf(JsonElement? said, string name) =>
        said is { ValueKind: JsonValueKind.Object } document
        && document.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>
    /// The values a claim names, such as the groups someone is in: each text of a list, or the
    /// one text of a claim that is no list. Null when nothing is said under that name.
    /// </summary>
    private static IReadOnlyList<string>? ValuesOf(JsonElement said, string name)
    {
        if (said.ValueKind != JsonValueKind.Object || !said.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => [value.GetString()!],
            JsonValueKind.Array => value.EnumerateArray()
                .Where(each => each.ValueKind == JsonValueKind.String)
                .Select(each => each.GetString()!)
                .ToArray(),
            _ => [],
        };
    }

    private static bool IsFalse(JsonElement said, string name) =>
        said.ValueKind == JsonValueKind.Object
        && said.TryGetProperty(name, out var value)
        && (value.ValueKind == JsonValueKind.False || (value.ValueKind == JsonValueKind.String && value.GetString() == "false"));

    private static bool IsSame(string? given, string expected) =>
        given is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(expected));

    /// <summary>Reads what a provider publishes, over HTTPS alone, but from the host's own machine.</summary>
    private sealed class Documents(IHttpClientFactory clients) : IDocumentRetriever
    {
        public async Task<string> GetDocumentAsync(string address, CancellationToken cancel)
        {
            if (!IsAsked(address))
            {
                throw new InvalidOperationException($"'{address}' is not an https address, so nothing is read from it.");
            }

            using var client = clients.CreateClient(ClientName);
            using var answer = await client.GetAsync(address, cancel);
            if (!answer.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"{address} answered {(int)answer.StatusCode}.");
            }

            return await answer.Content.ReadAsStringAsync(cancel);
        }
    }
}

/// <summary>Who signed in at a provider, as its proof says.</summary>
/// <param name="Subject">The ID the provider knows them by for good.</param>
/// <param name="Name">What the provider calls them now.</param>
/// <param name="Groups">
/// The groups the provider says they are in, for a method that gives roles for groups, or
/// null when the provider said nothing of groups or the method does not ask.
/// </param>
internal sealed record ProvenIdentity(string Subject, string Name, IReadOnlyList<string>? Groups = null);

/// <summary>What went wrong between the host and a provider.</summary>
internal enum ProviderProblem
{
    /// <summary>The provider did not answer, or what answered at its address is no provider.</summary>
    Unreachable,

    /// <summary>The provider answered, and did not give a proof that stands.</summary>
    Refused,
}

/// <summary>
/// A provider did not answer, or did not prove who signed in. The message is for the host's
/// log: for whoever runs the deployment, not for whoever tried to sign in.
/// </summary>
internal sealed class ProviderException(ProviderProblem problem, string message, Exception? cause = null)
    : Exception(message, cause)
{
    public ProviderProblem Problem { get; } = problem;
}
