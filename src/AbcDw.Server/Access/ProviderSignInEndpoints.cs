using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AbcDw.Server;

/// <summary>The endpoints a browser goes through to sign in with a <see cref="SignInMethod"/>.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /session/methods/{id}/start</term><description>Sends the browser to the method's provider to sign in there. <c>?returnTo=</c> names the page of the application to end up on.</description></item>
/// <item><term>GET /session/methods/{id}/callback</term><description>Where the provider sends the browser back to. Has the provider's proof of who signed in, lets them in when the method lets them in, as a user who was added or one who is made then, and sends the browser on to the page it was going to.</description></item>
/// </list>
/// <para>
/// Both are addresses a browser is sent to, not ones a page asks, so both always answer by
/// sending the browser on: to the provider, to the page it was going to, or back to the page
/// that signs in, with why it did not work in a cookie that lasts two minutes and that the
/// page reads and takes away. What is said there is what whoever tried may know: that they
/// are not a user here, never why the provider and the host did not agree, which the host's
/// log says.
/// </para>
/// </remarks>
internal static class ProviderSignInEndpoints
{
    /// <summary>The name of the cookie that says why signing in with a method did not work, for the page that signs in to read.</summary>
    public const string ProblemCookieName = "abcdw_sign_in_problem";

    /// <summary>How long the page has to read why.</summary>
    private static readonly TimeSpan ProblemLasts = TimeSpan.FromMinutes(2);

    public static void MapProviderSignInEndpoints(this RouteGroupBuilder session)
    {
        session.MapGet("/methods/{id}/start", StartAsync);
        session.MapGet("/methods/{id}/callback", CompleteAsync);
    }

    /// <summary>
    /// The address the provider of a method sends browsers back to, which the provider is
    /// given when the deployment is registered there: at the deployment's public address when
    /// the host was told one, and otherwise at the address this request was sent to.
    /// </summary>
    public static string CallbackUrlOf(HttpContext http, string methodId)
    {
        var root = http.RequestServices.GetService<HttpsSettings>()?.PublicUrl is { } publicUrl
            ? publicUrl.GetLeftPart(UriPartial.Authority)
            : $"{http.Request.Scheme}://{http.Request.Host}";
        return $"{root}{AbcDwApi.BasePath}/session/methods/{methodId}/callback";
    }

    private static async Task<IResult> StartAsync(
        string id,
        string? returnTo,
        HttpContext http,
        ISqlDbController sql,
        OpenIdConnectProvider provider,
        SignInAttempts attempts,
        ILogger<OpenIdConnectProvider> logger,
        CancellationToken cancellationToken)
    {
        var returnPath = LocalPathOf(returnTo);
        var method = await new SignInMethodController(sql).FindAsync(id, cancellationToken: cancellationToken);
        if (method is not { IsEnabled: true, OpenIdConnect: { } settings })
        {
            return NotLetIn(http, "method-unavailable", null, null, returnPath);
        }

        try
        {
            var attempt = attempts.Begin(method.Id, returnPath);
            var url = await provider.GetSignInUrlAsync(settings, attempt, CallbackUrlOf(http, method.Id), cancellationToken);
            attempts.Keep(http, attempt);
            return Results.Redirect(url);
        }
        catch (ProviderException unanswered)
        {
            logger.LogError(
                unanswered, "Nobody can sign in with the method '{Method}' right now: {Reason}", method.Id, unanswered.Message);
            return NotLetIn(http, "provider-unreachable", method, null, returnPath);
        }
    }

    private static async Task<IResult> CompleteAsync(
        string id,
        string? code,
        string? state,
        string? error,
        string? error_description,
        HttpContext http,
        ISqlDbController sql,
        OpenIdConnectProvider provider,
        SignInAttempts attempts,
        SecretStoreSettings secrets,
        TimeProvider clock,
        ILogger<OpenIdConnectProvider> logger,
        CancellationToken cancellationToken)
    {
        // The attempt is taken from the browser whatever comes of it: an answer is taken once.
        var attempt = attempts.Take(http);
        var method = await new SignInMethodController(sql).FindAsync(id, cancellationToken: cancellationToken);
        if (method is not { IsEnabled: true, OpenIdConnect: { } settings })
        {
            return NotLetIn(http, "method-unavailable", null, null, "/");
        }

        // An answer nobody here asked for, in this browser and through this method, is no answer.
        if (attempt is null || attempt.Method != method.Id || !IsSame(state, attempt.State))
        {
            return NotLetIn(http, "attempt-over", method, null, "/");
        }

        if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code))
        {
            logger.LogWarning(
                "The provider of the method '{Method}' signed nobody in: {Error} {Description}",
                method.Id,
                Shown(error) ?? "it sent no code",
                Shown(error_description));
            return NotLetIn(http, "provider-refused", method, null, attempt.ReturnPath);
        }

        ProvenIdentity proven;
        try
        {
            var secret = method.Secret is null
                ? null
                : await new SecretStore(sql, secrets).GetAsync(method.Secret, cancellationToken: cancellationToken);
            proven = await provider.GetIdentityAsync(
                settings, secret, attempt, code, CallbackUrlOf(http, method.Id), cancellationToken);
        }
        catch (ProviderException failed)
        {
            logger.LogError(failed, "Signing in with the method '{Method}' did not work: {Reason}", method.Id, failed.Message);
            return NotLetIn(
                http,
                failed.Problem == ProviderProblem.Unreachable ? "provider-unreachable" : "provider-refused",
                method,
                null,
                attempt.ReturnPath);
        }
        catch (InvalidOperationException noSecret)
        {
            // The secret the method names is not there, or cannot be opened.
            logger.LogError(noSecret, "Signing in with the method '{Method}' did not work: {Reason}", method.Id, noSecret.Message);
            return NotLetIn(http, "provider-refused", method, null, attempt.ReturnPath);
        }

        var check = await new ProviderSignIn(sql, clock)
            .CheckAsync(method, proven.Subject, proven.Name, proven.Groups, cancellationToken);
        if (check.User is null)
        {
            var why = check.Refusal switch
            {
                ProviderRefusal.MayNotSignIn => "may-not-sign-in",
                ProviderRefusal.AnotherPerson => "another-person",
                ProviderRefusal.NoRole => "no-role",
                ProviderRefusal.NameTaken => "name-taken",
                ProviderRefusal.NameUnusable => "name-unusable",
                _ => "not-added",
            };
            if (check.Refusal == ProviderRefusal.NoRole)
            {
                // Whoever set the groups up is told what the provider said, to see which of them it did not name.
                logger.LogInformation(
                    "Someone signed in with the method '{Method}' as '{Name}' and was not let in: none of the groups " +
                    "the method gives a role for is among those the provider named in the claim '{Claim}': {Groups}.",
                    method.Id,
                    Shown(check.NameAtProvider),
                    settings.GroupClaim,
                    proven.Groups is null
                        ? "it said nothing under that name"
                        : proven.Groups.Count == 0 ? "none" : string.Join(", ", proven.Groups.Take(20).Select(Shown)));
            }
            else
            {
                logger.LogInformation(
                    "Someone signed in with the method '{Method}' as '{Name}' and was not let in: {Why}.",
                    method.Id,
                    Shown(check.NameAtProvider),
                    why);
            }

            return NotLetIn(http, why, method, check.NameAtProvider, attempt.ReturnPath);
        }

        await SessionEndpoints.BeginSessionAsync(http, sql, clock, check.User, mustChangePassword: false, cancellationToken);
        return Results.Redirect(attempt.ReturnPath);
    }

    /// <summary>
    /// Sends the browser back to the page that signs in, with why nobody was let in for the
    /// page to say.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <param name="code">Why, as one of the words the page knows.</param>
    /// <param name="method">The method it was through, when there is one.</param>
    /// <param name="nameAtProvider">What the provider calls whoever signed in there, when the provider said so.</param>
    /// <param name="returnPath">The page of the application the browser was going to, which it is shown the way in at.</param>
    private static IResult NotLetIn(
        HttpContext http, string code, SignInMethod? method, string? nameAtProvider, string returnPath)
    {
        // Read by the page, so not one that scripts cannot read. It says nothing that is not for whoever tried.
        http.Response.Cookies.Append(
            ProblemCookieName,
            JsonSerializer.Serialize(new SignInProblemDto(code, method?.Name, nameAtProvider), JsonSerializerOptions.Web),
            new CookieOptions
            {
                HttpOnly = false,
                SameSite = SameSiteMode.Lax,
                Secure = http.Request.IsHttps,
                Path = "/",
                MaxAge = ProblemLasts,
                IsEssential = true,
            });
        return Results.Redirect(returnPath);
    }

    /// <summary>
    /// The page of the application a browser is sent on to: what was asked for when that is a
    /// path of this application that is no part of the API, and its first page otherwise. Never
    /// an address elsewhere, which someone could have put into a link to here.
    /// </summary>
    private static string LocalPathOf(string? asked) =>
        asked is { Length: > 0 and <= 2000 }
        && asked[0] == '/'
        && (asked.Length == 1 || asked[1] is not ('/' or '\\'))
        && !asked.Any(char.IsControl)
        && !asked.Equals(AbcDwApi.BasePath, StringComparison.OrdinalIgnoreCase)
        && !asked.StartsWith($"{AbcDwApi.BasePath}/", StringComparison.OrdinalIgnoreCase)
            ? asked
            : "/";

    private static bool IsSame(string? given, string expected) =>
        given is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(expected));

    // What came with a request and is written to the log: one line of it, and not all of what someone chose to send.
    private static string? Shown(string? sent) =>
        sent is null ? null : new string(sent.Where(character => !char.IsControl(character)).Take(200).ToArray());
}

/// <summary>Why signing in with a method did not work, as the cookie says it to the page that signs in.</summary>
/// <param name="Code">
/// Why: <c>not-added</c>, <c>may-not-sign-in</c>, <c>another-person</c>, <c>no-role</c>,
/// <c>name-taken</c>, <c>name-unusable</c>, <c>provider-refused</c>, <c>provider-unreachable</c>,
/// <c>attempt-over</c>, or <c>method-unavailable</c>.
/// </param>
/// <param name="Method">What the method is called, when it was through one that is there.</param>
/// <param name="Name">What the provider calls whoever signed in there, when the provider said so.</param>
public sealed record SignInProblemDto(string Code, string? Method, string? Name);
