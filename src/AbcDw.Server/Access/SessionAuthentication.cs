using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AbcDw.Server;

/// <summary>
/// Tells who a request is made by: the user whose session the request's cookie is the token
/// of, or the user a system signs in as with the token its request carries. And answers a
/// request that nobody may make as it was made.
/// </summary>
/// <remarks>
/// <para>
/// However someone proved who they are, what they have afterwards is a session of
/// <see cref="UserSessions"/>, whose token the browser holds in a cookie that scripts
/// cannot read and that the browser sends to no other site and with no request another site
/// started. So this is the one place a request is told from another by who made it.
/// </para>
/// <para>
/// A session is looked up for every request, so one that ended, by its user signing out or
/// by a change to what the user may do, is refused from that moment on.
/// </para>
/// <para>
/// A system that is no browser has no session. It sends a token of <see cref="UserTokens"/>
/// with each request, as <c>Authorization: Bearer</c> and the token, and is the user the
/// token was made for, with the role that user has at that moment. A request that carries
/// such a header is told by it alone: a cookie that came with it is not looked at, so a
/// token that is refused lets nobody in.
/// </para>
/// </remarks>
internal sealed class SessionAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    ISqlDbController sql,
    TimeProvider clock)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    /// <summary>The name of this way of telling who a request is made by.</summary>
    public const string SchemeName = "AbcDw.Session";

    /// <summary>The name of the cookie that holds a session's token.</summary>
    public const string CookieName = "abcdw_session";

    /// <summary>The <c>code</c> of the problem that says nobody is signed in.</summary>
    public const string NotSignedInCode = "not-signed-in";

    /// <summary>The <c>code</c> of the problem that says the user has to give themselves another password first.</summary>
    public const string PasswordChangeCode = "password-change-required";

    private static readonly object DatabaseDidNotAnswerKey = new();

    /// <summary>
    /// Whether the session of a request could not be looked up because the database did not
    /// answer, so that nobody can be told to be signed in or not.
    /// </summary>
    public static bool DatabaseDidNotAnswer(HttpContext http) => http.Items.ContainsKey(DatabaseDidNotAnswerKey);

    /// <summary>Gives the browser the token of a session that began, in place of the one it held.</summary>
    public static void Keep(HttpContext http, string token) => http.Response.Cookies.Append(CookieName, token, Cookie(http));

    /// <summary>Takes the token of a session from the browser.</summary>
    public static void Forget(HttpContext http) => http.Response.Cookies.Delete(CookieName, Cookie(http));

    /// <summary>The <c>code</c> of the problem that says the token of a request was not taken.</summary>
    public const string TokenNotTakenCode = "token-not-taken";

    private const string Bearer = "Bearer ";

    /// <summary>
    /// The token a system sent with a request to sign in with, or null when the request
    /// carries none. A request that carries one was not started by a page of another site:
    /// a browser sends this header for no site by itself.
    /// </summary>
    public static string? BearerTokenOf(HttpContext http) =>
        http.Request.Headers.Authorization.ToString() is { } header && header.StartsWith(Bearer, StringComparison.OrdinalIgnoreCase)
            ? header[Bearer.Length..].Trim()
            : null;

    /// <summary>The token the browser sent, or null when it sent none.</summary>
    public static string? TokenOf(HttpContext http) =>
        http.Request.Cookies.TryGetValue(CookieName, out var token) && !string.IsNullOrEmpty(token) ? token : null;

    /// <summary>The answer to a request that could not be let in because the database did not answer.</summary>
    public static IResult DatabaseUnreachable() => Results.Problem(
        statusCode: StatusCodes.Status503ServiceUnavailable,
        title: "The database cannot be reached",
        detail: "The deployment's database did not answer, so nobody can be signed in. The host's log says why.");

    // Scripts cannot read it, the browser sends it with no request that another site
    // started, and it lasts as long as the browser is open: how long a session lasts is the
    // server's to say. It goes over HTTPS alone when the request came over HTTPS, to the host
    // or to a proxy in front of it that AbcDwHttps takes the word of.
    private static CookieOptions Cookie(HttpContext http) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Secure = http.Request.IsHttps,
        Path = "/",
        IsEssential = true,
    };

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (BearerTokenOf(Context) is { } carried)
        {
            return await AuthenticateSystemAsync(carried);
        }

        if (TokenOf(Context) is not { } token)
        {
            return AuthenticateResult.NoResult();
        }

        UserSession? session;
        try
        {
            session = await new UserSessions(sql, clock).FindAsync(token, Context.RequestAborted);
        }
        catch (Exception unanswered) when (unanswered is not OperationCanceledException)
        {
            // Why is for whoever runs the deployment, not for whoever asks without being signed in.
            Logger.LogError(unanswered, "A session could not be looked up, because the database did not answer.");
            Context.Items[DatabaseDidNotAnswerKey] = true;
            return AuthenticateResult.NoResult();
        }

        return session is null
            ? AuthenticateResult.NoResult()
            : AuthenticateResult.Success(new AuthenticationTicket(ApiUser.PrincipalOf(session), SchemeName));
    }

    /// <summary>Tells which user a system that sent a token signs in as, when the token is one that is taken.</summary>
    private async Task<AuthenticateResult> AuthenticateSystemAsync(string token)
    {
        User? user;
        try
        {
            user = await new UserTokens(sql, clock).FindUserAsync(token, Context.RequestAborted);
        }
        catch (Exception unanswered) when (unanswered is not OperationCanceledException)
        {
            Logger.LogError(unanswered, "A token could not be looked up, because the database did not answer.");
            Context.Items[DatabaseDidNotAnswerKey] = true;
            return AuthenticateResult.NoResult();
        }

        return user is null
            ? AuthenticateResult.NoResult()
            : AuthenticateResult.Success(new AuthenticationTicket(ApiUser.PrincipalOf(user.Name, user.Role), SchemeName));
    }

    /// <summary>Answers a request that takes someone who is signed in, and was made by nobody who is.</summary>
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        // Why a token was not taken is not said: whoever holds one that was never made learns nothing from the answer.
        if (BearerTokenOf(Context) is not null && !DatabaseDidNotAnswer(Context))
        {
            Context.Response.Headers.WWWAuthenticate = "Bearer";
            return Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "The token was not taken",
                detail: "The token of this request signs in as nobody: it is none that was made here, it has expired or " +
                        "been taken away, or its user may not sign in. An administrator can make another under Users.",
                extensions: new Dictionary<string, object?> { ["code"] = TokenNotTakenCode }).ExecuteAsync(Context);
        }

        var answer = DatabaseDidNotAnswer(Context)
            ? DatabaseUnreachable()
            : Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Not signed in",
                detail: "You are not signed in, or your session has ended. Sign in to go on.",
                extensions: new Dictionary<string, object?> { ["code"] = NotSignedInCode });
        return answer.ExecuteAsync(Context);
    }

    /// <summary>Answers a request that was made by someone who is signed in and may not make it.</summary>
    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        var refusal = ApiAccess.RefusalOf(Context);
        var answer = refusal is { MustChangePassword: true }
            ? Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "The password has to be changed first",
                detail: "Your password was chosen by someone else. Give yourself another before you do anything else.",
                extensions: new Dictionary<string, object?> { ["code"] = PasswordChangeCode })
            : Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Your role does not allow this",
                detail: refusal is null
                    ? "Your role does not allow this."
                    : $"This takes the role {refusal.Needed}, and yours is {refusal.Role}. An administrator can give " +
                      "you another role.");
        return answer.ExecuteAsync(Context);
    }
}
