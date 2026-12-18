using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AbcDw.Server;

/// <summary>The endpoints someone signs in through with a <see cref="SignInMethod"/>.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>POST /session/methods/{id}</term><description>Signs in with a name and a password that the method's directory checks, for a method of the kind Active Directory, and gives the browser the session's cookie.</description></item>
/// <item><term>GET /session/methods/{id}/windows</term><description>Signs in whoever is signed in to Windows on a PC of the domain, for a method of the kind Active Directory that takes that: asks the browser for the ticket it has for this address, reads it, and sends the browser on. <c>?returnTo=</c> names the page of the application to end up on.</description></item>
/// <item><term>GET /session/methods/{id}/start</term><description>Sends the browser to the method's provider to sign in there. <c>?returnTo=</c> names the page of the application to end up on.</description></item>
/// <item><term>GET /session/methods/{id}/callback</term><description>Where the provider sends the browser back to. Has the provider's proof of who signed in, lets them in when the method lets them in, as a user who was added or one who is made then, and sends the browser on to the page it was going to.</description></item>
/// </list>
/// <para>
/// The last three are addresses a browser is sent to, not ones a page asks, so they answer by
/// sending the browser on: to the provider, to the page it was going to, or back to the page
/// that signs in, with why it did not work in a cookie that lasts two minutes and that the
/// page reads and takes away. What is said there is what whoever tried may know: that they
/// are not a user here, never why the provider and the host did not agree, which the host's
/// log says. A browser is asked for its ticket by being refused once, with a page that leads
/// back to where people sign in for a browser that has no ticket to show.
/// </para>
/// <para>
/// The first is asked by the page that signs in, and answers it: with who is signed in, or
/// with why not, under the same words. A name and a password a directory did not take are
/// answered as a password AbcDw keeps is: without saying which of the two is wrong, or that
/// the name is held back.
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
        session.MapPost("/methods/{id}", SignInWithPasswordAsync);
        session.MapGet("/methods/{id}/windows", SignInWithWindowsAsync);
        session.MapGet("/methods/{id}/start", StartAsync);
        session.MapGet("/methods/{id}/callback", CompleteAsync);
    }

    /// <summary>
    /// Signs someone in who typed a name and a password for a method whose directory checks
    /// them. The password is shown to the directory and to nothing else.
    /// </summary>
    private static async Task<IResult> SignInWithPasswordAsync(
        string id,
        SignInRequest request,
        HttpContext http,
        ISqlDbController sql,
        ActiveDirectoryProvider directory,
        DirectoryHoldBack holdBack,
        TimeProvider clock,
        ILogger<ActiveDirectoryProvider> logger,
        CancellationToken cancellationToken)
    {
        var method = await new SignInMethodController(sql).FindAsync(id, cancellationToken: cancellationToken);
        if (method is not { IsEnabled: true, ActiveDirectory.TakesPassword: true })
        {
            return NotSignedIn(StatusCodes.Status404NotFound, "method-unavailable", null, null, "That way of signing in is not offered here.");
        }

        // A name no directory is asked about is answered at once, and keeps nobody else from being asked about.
        if (!DirectoryName.IsAskedAbout(request.Name))
        {
            return NotTaken(method);
        }

        // Held back after too many wrong passwords here, or asked about at this moment already: not said apart from a wrong one.
        using var attempt = holdBack.Begin(method.Id, request.Name);
        if (attempt is null)
        {
            return NotTaken(method);
        }

        DirectoryAnswer answer;
        try
        {
            answer = await directory.CheckAsync(method, request.Name, new SqlSecret(request.Password ?? ""), cancellationToken);
        }
        catch (ProviderException failed)
        {
            logger.LogError(failed, "Signing in with the method '{Method}' did not work: {Reason}", method.Id, failed.Message);
            return NotSignedIn(
                StatusCodes.Status503ServiceUnavailable,
                failed.Problem == ProviderProblem.Unreachable ? "provider-unreachable" : "provider-refused",
                method,
                null,
                $"{method.Name} did not answer, so nobody can sign in with it right now. The host's log says why.");
        }

        if (answer.Identity is not { } proven)
        {
            if (answer.Refusal == DirectoryRefusal.WrongNameOrPassword)
            {
                // What the directory was never shown counts for nothing: it was not a guess at a password.
                if (answer.WasAsked)
                {
                    attempt.WasWrong();
                }

                return NotTaken(method);
            }

            // The password was right, and the directory does not let it be used: that is theirs to know.
            attempt.WasRight();
            return answer.Refusal == DirectoryRefusal.PasswordMustChange
                ? NotSignedIn(
                    StatusCodes.Status403Forbidden,
                    "password-must-change",
                    method,
                    null,
                    $"Your password at {method.Name} has run out, or has to be changed before it is used. Change it where you sign in to Windows, and sign in here with the new one.")
                : NotSignedIn(
                    StatusCodes.Status403Forbidden,
                    "not-allowed-at-provider",
                    method,
                    null,
                    $"{method.Name} does not let your account sign in: it is disabled there, has run out, or may not sign in now.");
        }

        attempt.WasRight();
        var check = await new ProviderSignIn(sql, clock)
            .CheckAsync(method, proven.Subject, proven.Name, proven.Groups, cancellationToken);
        if (check.User is null)
        {
            var why = CodeOf(check.Refusal);
            logger.LogInformation(
                "Someone signed in with the method '{Method}' as '{Name}' and was not let in: {Why}.",
                method.Id,
                Shown(check.NameAtProvider),
                check.Refusal == ProviderRefusal.NoRole ? "the directory has them in none of the groups the method gives a role for" : why);
            return NotSignedIn(
                StatusCodes.Status403Forbidden, why, method, check.NameAtProvider, $"You signed in at {method.Name}, and are not let in here.");
        }

        await SessionEndpoints.BeginSessionAsync(http, sql, clock, check.User, mustChangePassword: false, cancellationToken);
        return Results.Ok(new SessionDto(
            new SessionUserDto(check.User.Name, check.User.Role, MustChangePassword: false, method.Name), NeedsSetup: false, []));
    }

    /// <summary>
    /// Signs in whoever is signed in to Windows on the PC a browser runs on, with the ticket
    /// the browser has from the domain for this address. Nothing is typed, and no password
    /// comes near the host.
    /// </summary>
    private static async Task<IResult> SignInWithWindowsAsync(
        string id,
        string? returnTo,
        HttpContext http,
        ISqlDbController sql,
        ActiveDirectoryProvider directory,
        SecretStoreSettings secrets,
        TimeProvider clock,
        ILogger<ActiveDirectoryProvider> logger,
        CancellationToken cancellationToken)
    {
        var returnPath = LocalPathOf(returnTo);
        var method = await new SignInMethodController(sql).FindAsync(id, cancellationToken: cancellationToken);
        if (method is not { IsEnabled: true, ActiveDirectory.TakesWindowsSignIn: true })
        {
            return NotLetIn(http, "method-unavailable", null, null, returnPath);
        }

        // A browser is asked for its ticket by being refused once, and one that has a ticket asks again with it.
        var sent = http.Request.Headers.Authorization.ToString();
        if (!sent.StartsWith(Negotiate, StringComparison.OrdinalIgnoreCase) || (sent.Length > Negotiate.Length && sent[Negotiate.Length] != ' '))
        {
            return AskForTicket(http, method, returnPath);
        }

        // From here on the browser has answered, and is not asked again whatever it answered: asked again, it would
        // ask whoever sits at it for a name and a password, over and over.
        TicketAnswer answer;
        try
        {
            var token = Convert.FromBase64String(sent[Negotiate.Length..].Trim());
            var password = await new SecretStore(sql, secrets).GetAsync(method.Secret!, cancellationToken: cancellationToken);
            answer = await directory.CheckTicketAsync(method, password, token, cancellationToken);
        }
        catch (FormatException)
        {
            logger.LogWarning("Signing in with the method '{Method}' did not work: what the browser sent as its ticket is no text of a kind a ticket is sent as.", method.Id);
            return NotLetIn(http, "provider-refused", method, null, returnPath);
        }
        catch (WindowsTicketException untaken) when (untaken.Problem == WindowsTicketProblem.NotKerberos)
        {
            // Not a fault of the host's: the browser had no ticket, which is said to whoever sits at it.
            logger.LogWarning("Nobody was signed in with the method '{Method}': {Reason}", method.Id, untaken.Message);
            return NotLetIn(http, "windows-not-signed-in", method, null, returnPath);
        }
        catch (WindowsTicketException untaken)
        {
            logger.LogError(untaken, "Signing in with the method '{Method}' did not work: {Reason}", method.Id, untaken.Message);
            return NotLetIn(http, "provider-refused", method, null, returnPath);
        }
        catch (ProviderException failed)
        {
            logger.LogError(failed, "Signing in with the method '{Method}' did not work: {Reason}", method.Id, failed.Message);
            return NotLetIn(
                http, failed.Problem == ProviderProblem.Unreachable ? "provider-unreachable" : "provider-refused", method, null, returnPath);
        }
        catch (InvalidOperationException noSecret)
        {
            // The secret the method names is not there, or cannot be opened.
            logger.LogError(noSecret, "Signing in with the method '{Method}' did not work: {Reason}", method.Id, noSecret.Message);
            return NotLetIn(http, "provider-refused", method, null, returnPath);
        }

        // A browser that asked the host to prove it could read the ticket is given the proof, whatever comes next.
        if (answer.ToBrowser is { } proof)
        {
            http.Response.Headers.WWWAuthenticate = $"{Negotiate} {Convert.ToBase64String(proof)}";
        }

        if (answer.Identity is not { } proven)
        {
            return NotLetIn(
                http, answer.Refusal == DirectoryRefusal.NotAllowedToSignIn ? "not-allowed-at-provider" : "not-in-directory", method, null, returnPath);
        }

        var check = await new ProviderSignIn(sql, clock)
            .CheckAsync(method, proven.Subject, proven.Name, proven.Groups, cancellationToken);
        if (check.User is null)
        {
            var why = CodeOf(check.Refusal);
            logger.LogInformation(
                "Someone signed in with the method '{Method}' as '{Name}' and was not let in: {Why}.",
                method.Id,
                Shown(check.NameAtProvider),
                check.Refusal == ProviderRefusal.NoRole ? "the domain has them in none of the groups the method gives a role for" : why);
            return NotLetIn(http, why, method, check.NameAtProvider, returnPath);
        }

        await SessionEndpoints.BeginSessionAsync(http, sql, clock, check.User, mustChangePassword: false, cancellationToken);

        // What the browser was told when it was asked for its ticket no longer holds.
        http.Response.Cookies.Delete(ProblemCookieName, new CookieOptions { Path = "/" });
        return Results.Redirect(returnPath);
    }

    /// <summary>
    /// Asks a browser for the ticket it has for this address, by refusing it in the way that
    /// says so. A browser on a PC of the domain, which is set to trust the address with that,
    /// asks again with the ticket and never shows what it was answered. Any other browser shows
    /// it, so it is a page that leads back to where people sign in, where why is said.
    /// </summary>
    private static IResult AskForTicket(HttpContext http, SignInMethod method, string returnPath)
    {
        SayWhy(http, "windows-not-signed-in", method, null);
        http.Response.Headers.WWWAuthenticate = Negotiate;
        http.Response.Headers.CacheControl = "no-store";
        var back = HtmlEncoder.Default.Encode(returnPath);
        return Results.Content(
            $"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta http-equiv="refresh" content="0;url={back}">
            <title>Sign in</title>
            </head>
            <body>
            <p>Your browser did not sign you in with Windows. <a href="{back}">Back to signing in</a></p>
            </body>
            </html>
            """,
            "text/html; charset=utf-8",
            statusCode: StatusCodes.Status401Unauthorized);
    }

    /// <summary>The word a browser is asked for its ticket with, and sends before its ticket.</summary>
    private const string Negotiate = "Negotiate";

    /// <summary>The answer to a name and a password that were not taken, for whichever reason.</summary>
    private static IResult NotTaken(SignInMethod method) => NotSignedIn(
        StatusCodes.Status401Unauthorized,
        "not-taken",
        method,
        null,
        $"The name or the password is not right, or the account is held back for a while after too many wrong passwords, at {method.Name} or here.");

    /// <summary>
    /// The answer to the page that signs in when nobody was signed in: why, as one of the
    /// words the page knows, with the method and the name the directory gave, for the page to
    /// say it as it says what a provider's answer came to.
    /// </summary>
    private static IResult NotSignedIn(int status, string code, SignInMethod? method, string? nameAtProvider, string detail) =>
        Results.Problem(
            statusCode: status,
            title: "Not signed in",
            detail: detail,
            extensions: new Dictionary<string, object?> { ["code"] = code, ["method"] = method?.Name, ["name"] = nameAtProvider });

    /// <summary>Why someone a provider vouched for is not let in, as one of the words the page that signs in knows.</summary>
    private static string CodeOf(ProviderRefusal? refusal) => refusal switch
    {
        ProviderRefusal.MayNotSignIn => "may-not-sign-in",
        ProviderRefusal.AnotherPerson => "another-person",
        ProviderRefusal.NoRole => "no-role",
        ProviderRefusal.NameTaken => "name-taken",
        ProviderRefusal.NameUnusable => "name-unusable",
        _ => "not-added",
    };

    /// <summary>
    /// The name a domain has the deployment registered under as a service of the account that
    /// reads tickets: <c>HTTP/</c> and the name people reach the deployment by, which is what a
    /// browser asks the domain for a ticket for. It is of the deployment's public address when
    /// the host was told one, and otherwise of the address this request was sent to.
    /// </summary>
    public static string ServiceNameOf(HttpContext http) =>
        $"HTTP/{(http.RequestServices.GetService<HttpsSettings>()?.PublicUrl is { } publicUrl ? publicUrl.Host : http.Request.Host.Host)}";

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
            var why = CodeOf(check.Refusal);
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
        SayWhy(http, code, method, nameAtProvider);
        return Results.Redirect(returnPath);
    }

    /// <summary>Leaves why nobody was let in where the page that signs in reads it.</summary>
    private static void SayWhy(HttpContext http, string code, SignInMethod? method, string? nameAtProvider)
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
/// <c>attempt-over</c>, or <c>method-unavailable</c>. The answer to a name and a password that a
/// directory checked says the same under <c>code</c>, and also <c>not-taken</c>,
/// <c>password-must-change</c>, and <c>not-allowed-at-provider</c>. For someone who came with
/// the Windows sign-in of their PC it can also be <c>windows-not-signed-in</c>, when the
/// browser had no ticket to show, <c>not-in-directory</c>, when the ticket is for someone the
/// method's domain has no person for, and <c>not-allowed-at-provider</c>.
/// </param>
/// <param name="Method">What the method is called, when it was through one that is there.</param>
/// <param name="Name">What the provider calls whoever signed in there, when the provider said so.</param>
public sealed record SignInProblemDto(string Code, string? Method, string? Name);
