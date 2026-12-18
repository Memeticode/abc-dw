using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace AbcDw.Server;

/// <summary>The endpoints for signing in and out, and for making a deployment's first administrator.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /session</term><description>Says who is signed in, if anyone, whether the deployment has an administrator to sign in as, which sign-in methods are offered beside a password, and whether a password is taken from administrators alone.</description></item>
/// <item><term>POST /session</term><description>Signs in with a name and a password, and gives the browser the session's cookie.</description></item>
/// <item><term>DELETE /session</term><description>Signs out: ends the session and takes its cookie away.</description></item>
/// <item><term>PUT /session/password</term><description>Gives the user who is signed in another password, which ends every session they have and begins a new one here.</description></item>
/// <item><term>POST /setup</term><description>Makes the first administrator of a deployment that has none, with the setup code the host wrote to its log, after setting the database up, and signs them in.</description></item>
/// </list>
/// <para>
/// Signing in with a sign-in method goes through the endpoints of <see cref="ProviderSignInEndpoints"/>,
/// which are mapped here too.
/// </para>
/// <para>
/// These are the endpoints that can be asked by someone who is not signed in, as they are
/// how someone comes to be. None says why a name and a password were not taken, and none
/// says more of a database that does not answer than that it does not.
/// </para>
/// </remarks>
internal static class SessionEndpoints
{
    public static void MapSessionEndpoints(this IEndpointRouteBuilder api)
    {
        var session = api.MapGroup("/session").AllowAnonymous();
        session.MapGet("/", GetAsync);
        session.MapPost("/", SignInAsync);
        session.MapDelete("/", SignOutAsync);
        session.MapPut("/password", ChangePasswordAsync);
        session.MapProviderSignInEndpoints();
        api.MapPost("/setup", SetUpAsync).AllowAnonymous();
    }

    private static async Task<IResult> GetAsync(
        HttpContext http,
        ISqlDbController sql,
        SetupCode setupCode,
        ILogger<SessionAuthentication> logger,
        CancellationToken cancellationToken)
    {
        if (SessionAuthentication.DatabaseDidNotAnswer(http))
        {
            return SessionAuthentication.DatabaseUnreachable();
        }

        if (ApiUser.Describe(http.User) is { } user)
        {
            return Results.Ok(new SessionDto(
                user with { SignInMethod = await SignInMethodNameOfAsync(sql, user.Name, cancellationToken) }, NeedsSetup: false, []));
        }

        bool hasAdministrator;
        bool passwordsAreForAdministrators;
        IReadOnlyList<SignInMethod> offered;
        try
        {
            hasAdministrator = await new UserController(sql).HasAdministratorAsync(cancellationToken: cancellationToken);
            offered = await new SignInMethodController(sql).ListOfferedAsync(cancellationToken);
            passwordsAreForAdministrators = await new PasswordSignIn(sql).AreForAdministratorsOnlyAsync(cancellationToken);
        }
        catch (Exception unanswered) when (unanswered is not OperationCanceledException)
        {
            logger.LogError(unanswered, "Whether the deployment has an administrator could not be read, because the database did not answer.");
            return SessionAuthentication.DatabaseUnreachable();
        }

        if (!hasAdministrator)
        {
            setupCode.Announce();
        }

        return Results.Ok(new SessionDto(
            null,
            NeedsSetup: !hasAdministrator,
            offered
                .Select(method => new OfferedSignInMethodDto(
                    method.Id,
                    method.Name,
                    method.ActiveDirectory is { TakesPassword: true },
                    method.ActiveDirectory is { TakesWindowsSignIn: true }))
                .ToArray(),
            passwordsAreForAdministrators));
    }

    /// <summary>What the method a user signs in with is called, or null for one who signs in with a password.</summary>
    private static async Task<string?> SignInMethodNameOfAsync(
        ISqlDbController sql, string userName, CancellationToken cancellationToken)
    {
        if (await new ProviderSignIn(sql).FindAsync(userName, cancellationToken: cancellationToken) is not { } identity)
        {
            return null;
        }

        var method = await new SignInMethodController(sql).FindAsync(identity.MethodId, cancellationToken: cancellationToken);
        return method?.Name ?? identity.MethodId;
    }

    private static async Task<IResult> SignInAsync(
        SignInRequest request, HttpContext http, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken)
    {
        var taken = await new PasswordSignIn(sql, clock)
            .CheckAsync(request.Name, new SqlSecret(request.Password ?? ""), cancellationToken);
        if (taken is null)
        {
            // Which of the two is wrong, or that the user is held back, is not said: it would tell whose names there are.
            return Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Not signed in",
                detail: "The name or the password is not right, or the user is held back for a while after too many " +
                        "wrong passwords.");
        }

        return await BeginAsync(http, sql, clock, taken.User, taken.MustChange, cancellationToken);
    }

    private static async Task<IResult> SignOutAsync(
        HttpContext http, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken)
    {
        await new UserSessions(sql, clock).EndAsync(SessionAuthentication.TokenOf(http), cancellationToken);
        SessionAuthentication.Forget(http);
        return Results.NoContent();
    }

    private static async Task<IResult> ChangePasswordAsync(
        ChangePasswordRequest request,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (ApiUser.NameOf(http.User) is not { } name)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Not signed in",
                detail: "You are not signed in, or your session has ended. Sign in to go on.",
                extensions: new Dictionary<string, object?> { ["code"] = SessionAuthentication.NotSignedInCode });
        }

        if (await SignInMethodNameOfAsync(sql, name, cancellationToken) is { } method)
        {
            throw new InvalidOperationException(
                $"You sign in with {method}, so you have no password here to change. What you sign in with there is changed there.");
        }

        var passwords = new PasswordSignIn(sql, clock);
        var current = new SqlSecret(request.Current ?? "");
        var replacement = new SqlSecret(request.Replacement ?? "");
        UserRules.CheckPassword(name, replacement);
        if (replacement.Reveal() == current.Reveal())
        {
            throw new ArgumentException("The new password is the one you have. Choose another.");
        }

        // Having a session is not enough to change what the user signs in with: whoever
        // sits down at an open browser does not know the password.
        if (await passwords.CheckAsync(name, current, cancellationToken) is not { } taken)
        {
            throw new ArgumentException(
                "The password you have now is not what you typed, or you are held back for a while after too many " +
                "wrong passwords.");
        }

        // Every session the user has ends with the password it was begun with, this one too, and one begins here.
        await passwords.SetAsync(name, replacement, mustChange: false, ApiUser.Context(http), cancellationToken);
        return await BeginAsync(http, sql, clock, taken.User, mustChangePassword: false, cancellationToken);
    }

    private static async Task<IResult> SetUpAsync(
        SetUpRequest request,
        HttpContext http,
        ISqlDbController sql,
        SetupCode setupCode,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var users = new UserController(sql);
        if (await users.HasAdministratorAsync(cancellationToken: cancellationToken))
        {
            throw new InvalidOperationException(
                "This deployment has an administrator already. Sign in, or ask an administrator to add you as a user.");
        }

        if (!setupCode.Is(request.Code))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "The setup code is not right",
                detail: "The setup code is not what the host wrote to its log. It is in the log of the host that is " +
                        "running now, and is another each time the host starts.");
        }

        var name = UserRules.NameAsTyped(request.Name);
        var password = new SqlSecret(request.Password ?? "");
        UserRules.CheckName(name);
        UserRules.CheckPassword(name, password);

        // Whoever has the code runs the deployment, so what they do first is recorded under the name they take.
        var context = new SqlContext { User = name };
        await new AbcDwDatabase(sql).SetUpAsync(context, cancellationToken);

        // Someone who was a user before, and is the one to run the deployment now, is made its
        // administrator, and signs in with the password from now on, whatever they signed in with.
        var existing = await users.FindAsync(name, context, cancellationToken);
        var account = existing is null
            ? await users.PlanAddAsync(name, UserRole.Administrator, context, cancellationToken)
            : await users.PlanChangeAsync(name, UserRole.Administrator, isEnabled: true, context, cancellationToken);
        await sql.ExecuteAsync(
            new BatchCommand(
            [
                .. account.Commands,
                .. (await new ProviderSignIn(sql, clock).PlanForgetAsync(name, context, cancellationToken)).Commands,
                .. new PasswordSignIn(sql, clock).PlanSet(name, password, mustChange: false).Commands,
            ]),
            context,
            cancellationToken);

        var administrator = await users.GetAsync(name, context, cancellationToken);
        return await BeginAsync(http, sql, clock, administrator, mustChangePassword: false, cancellationToken);
    }

    /// <summary>Begins a session for a user who signed in with their password, and answers with who is signed in.</summary>
    private static async Task<IResult> BeginAsync(
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        User user,
        bool mustChangePassword,
        CancellationToken cancellationToken)
    {
        await BeginSessionAsync(http, sql, clock, user, mustChangePassword, cancellationToken);
        return Results.Ok(new SessionDto(
            new SessionUserDto(user.Name, user.Role, mustChangePassword, SignInMethod: null), NeedsSetup: false, []));
    }

    /// <summary>
    /// Begins a session for a user who has proved who they are, by whichever way, and gives
    /// the browser its cookie.
    /// </summary>
    internal static async Task BeginSessionAsync(
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        User user,
        bool mustChangePassword,
        CancellationToken cancellationToken)
    {
        var sessions = new UserSessions(sql, clock);

        // A session the browser still held is ended, so that signing in never leaves two behind.
        await sessions.EndAsync(SessionAuthentication.TokenOf(http), cancellationToken);
        var token = await sessions.StartAsync(user, mustChangePassword, cancellationToken);
        SessionAuthentication.Keep(http, token);
    }
}
