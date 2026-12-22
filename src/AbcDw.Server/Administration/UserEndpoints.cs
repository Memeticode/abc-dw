using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints for the deployment's users: who may sign in, and what each may do.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /administration/users</term><description>Lists the users by name, with the role of each and whether it is their provider's to say, whether they may sign in, and what each signs in with: what is known of their password, the sign-in method and what its provider calls them, or the tokens of one that a system signs in as. Never a password, and never a token.</description></item>
/// <item><term>POST /administration/users</term><description>Adds a user with a role, and a password to sign in with once, the sign-in method they sign in with, or, for a user that stands for a system, its first token, which the answer shows this once.</description></item>
/// <item><term>POST /administration/users/{name}/tokens</term><description>Makes a token for a user that a system signs in as, with a label and for 30, 90, or 365 days, and answers 201 with the token. It is shown this once.</description></item>
/// <item><term>DELETE /administration/users/{name}/tokens/{id}</term><description>Takes a token away. Whatever signed in with it is refused from then on.</description></item>
/// <item><term>PUT /administration/users/{name}</term><description>Gives a user another role, or lets them sign in or not, which ends the sessions they have. The role of a user whose sign-in method gives roles for the provider's groups is changed at the provider.</description></item>
/// <item><term>PUT /administration/users/{name}/password</term><description>Gives a user another password to sign in with once, which ends the sessions they have and lets one who was held back try again. One who signed in with a sign-in method signs in with the password from now on.</description></item>
/// <item><term>PUT /administration/users/{name}/sign-in-method</term><description>Has a user sign in with a sign-in method from now on, under what its provider calls them, which ends the sessions they have and takes their password away.</description></item>
/// <item><term>DELETE /administration/users/{name}</term><description>Takes a user away, with their password and their sessions. What they did stays recorded under their name.</description></item>
/// </list>
/// <para>
/// Administrators change users, and nobody changes themselves here: what an administrator
/// may do is changed by another, so that there is always one left, and a password of one's
/// own is changed where one is signed in, by someone who knows the one it replaces.
/// </para>
/// <para>
/// Where passwords are for administrators alone, nobody else is given one: it would be a
/// password that is not taken.
/// </para>
/// <para>
/// A user signs in one way. One that has tokens is given no password and no sign-in method
/// until its tokens are taken away, and is never made an administrator, as
/// <see cref="UserTokens"/> describes.
/// </para>
/// </remarks>
internal static class UserEndpoints
{
    public static void MapUserEndpoints(this IEndpointRouteBuilder api)
    {
        var users = api.MapGroup("/administration/users").WithMetadata(ApiAccess.Administration);
        users.MapGet("/", ListAsync);
        users.MapPost("/", AddAsync);
        users.MapPut("/{name}", ChangeAsync);
        users.MapPut("/{name}/password", SetPasswordAsync);
        users.MapPut("/{name}/sign-in-method", SetSignInMethodAsync);
        users.MapDelete("/{name}", RemoveAsync);
        users.MapPost("/{name}/tokens", CreateTokenAsync);
        users.MapDelete("/{name}/tokens/{id:guid}", RevokeTokenAsync);
    }

    private static async Task<IResult> ListAsync(
        HttpContext http, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var users = await new UserController(sql).ListAsync(context, cancellationToken);
        var passwords = (await new PasswordSignIn(sql, clock).ListAsync(context, cancellationToken))
            .ToDictionary(password => password.UserName);
        var identities = (await new ProviderSignIn(sql, clock).ListAsync(context, cancellationToken))
            .GroupBy(identity => identity.UserName)
            .ToDictionary(group => group.Key, group => group.First());
        var methods = identities.Count == 0
            ? []
            : (await new SignInMethodController(sql).ListAsync(context, cancellationToken)).ToDictionary(method => method.Id);
        var forAdministrators = await new PasswordSignIn(sql, clock).AreForAdministratorsOnlyAsync(cancellationToken);
        var tokens = (await new UserTokens(sql, clock).ListAsync(context, cancellationToken)).ToLookup(token => token.UserName);
        var now = clock.GetUtcNow();
        return Results.Ok(users.Select(user =>
        {
            var identity = identities.GetValueOrDefault(user.Name);
            return UserDto.From(
                user,
                passwords.GetValueOrDefault(user.Name),
                identity,
                identity is null ? null : methods.GetValueOrDefault(identity.MethodId),
                forAdministrators,
                context.User,
                tokens[user.Name],
                now);
        }));
    }

    private static async Task<IResult> AddAsync(
        AddUserRequest request, HttpContext http, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (request.Role is not { } role)
        {
            return ApiErrors.BadRequest("The role of the user was not given.");
        }

        var signsInWithMethod = !string.IsNullOrWhiteSpace(request.SignInMethod);
        var signsInWithTokens = request.Token is not null;
        if ((signsInWithMethod ? 1 : 0) + (signsInWithTokens ? 1 : 0) + (string.IsNullOrEmpty(request.Password) ? 0 : 1) > 1)
        {
            return ApiErrors.BadRequest(
                "A user signs in one way: with a password, with a sign-in method, or, for one that stands for a system, " +
                "with a token. The request gives more than one.");
        }

        var context = ApiUser.Context(http);
        var name = request.Name ?? "";
        if (!signsInWithMethod && !signsInWithTokens)
        {
            await RefuseAPasswordThatIsNotTakenAsync(name, role, sql, clock, cancellationToken);
        }

        // The user and what they sign in with come to be together or not at all.
        var add = await new UserController(sql).PlanAddAsync(name, role, context, cancellationToken);
        IssuedUserToken? issued = null;
        BatchCommand way;
        if (signsInWithTokens)
        {
            (way, issued) = await new UserTokens(sql, clock).PlanCreateAsync(
                name, request.Token!.Label, request.Token.ExpiresInDays, role, context, cancellationToken);
        }
        else
        {
            way = signsInWithMethod
                ? await new ProviderSignIn(sql, clock).PlanExpectAsync(
                    name, request.SignInMethod!.Trim(), request.NameAtProvider, userIsNew: true, context, cancellationToken)
                : new PasswordSignIn(sql, clock).PlanSet(name, new SqlSecret(request.Password ?? ""), mustChange: true);
        }

        await sql.ExecuteAsync(new BatchCommand([.. add.Commands, .. way.Commands]), context, cancellationToken);
        var added = await DescribeAsync(name, sql, clock, context, cancellationToken);
        return Results.Created(
            $"{AbcDwApi.BasePath}/administration/users/{name}", added with { IssuedToken = issued?.Secret.Reveal() });
    }

    private static async Task<IResult> CreateTokenAsync(
        string name,
        NewUserTokenRequest request,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (await new UserController(sql).FindAsync(name, context, cancellationToken) is null)
        {
            return NoSuchUser(name);
        }

        var issued = await new UserTokens(sql, clock).CreateAsync(name, request.Label, request.ExpiresInDays, context, cancellationToken);
        return Results.Created(
            $"{AbcDwApi.BasePath}/administration/users/{name}",
            new IssuedUserTokenDto(issued.Secret.Reveal(), UserTokenDto.From(issued.Token, clock.GetUtcNow())));
    }

    private static async Task<IResult> RevokeTokenAsync(
        string name, Guid id, HttpContext http, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var tokens = new UserTokens(sql, clock);
        if ((await tokens.ListOfAsync(name, context, cancellationToken)).All(token => token.Id != id))
        {
            return ApiErrors.NotFound($"User '{name}' has no token {id}.");
        }

        await tokens.RevokeAsync(name, id, context, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ChangeAsync(
        string name,
        ChangeUserRequest request,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (request.Role is not { } role || request.IsEnabled is not { } isEnabled)
        {
            return ApiErrors.BadRequest("The role of the user, and whether they may sign in, are both to be given.");
        }

        var context = ApiUser.Context(http);
        var users = new UserController(sql);
        if (await users.FindAsync(name, context, cancellationToken) is not { } user)
        {
            return NoSuchUser(name);
        }

        RefuseOneself(name, context, "change what you yourself may do");

        // A role the provider's groups give is given again the next time they sign in, so it is not given here.
        if (role != user.Role
            && await MethodOfAsync(name, sql, clock, context, cancellationToken) is { WhoGetsIn: WhoGetsIn.ThoseWithARole } method)
        {
            throw new InvalidOperationException(
                $"The role of '{name}' is what {method.Name} says of their groups each time they sign in, so it is " +
                "changed there. Whether they may sign in is changed here.");
        }

        await users.ChangeAsync(name, role, isEnabled, context, cancellationToken);
        return Results.Ok(await DescribeAsync(name, sql, clock, context, cancellationToken));
    }

    private static async Task<IResult> SetPasswordAsync(
        string name,
        SetUserPasswordRequest request,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (await new UserController(sql).FindAsync(name, context, cancellationToken) is not { } user)
        {
            return NoSuchUser(name);
        }

        if (name == context.User)
        {
            throw new InvalidOperationException(
                "Your own password is changed under your name at the foot of the navigation, where the one you have " +
                "is asked for.");
        }

        await RefuseAPasswordThatIsNotTakenAsync(name, user.Role, sql, clock, cancellationToken);
        await new UserTokens(sql, clock).RequireNoneAsync(name, "given a password", context, cancellationToken);

        // One who signed in with a sign-in method signs in with the password from now on, all at once.
        var passwords = new PasswordSignIn(sql, clock);
        var password = new SqlSecret(request.Password ?? "");
        var forget = await new ProviderSignIn(sql, clock).PlanForgetAsync(name, context, cancellationToken);
        if (forget.Commands.Count == 0)
        {
            await passwords.SetAsync(name, password, mustChange: true, context, cancellationToken);
        }
        else
        {
            await sql.ExecuteAsync(
                new BatchCommand([.. forget.Commands, .. passwords.PlanSet(name, password, mustChange: true).Commands]),
                context,
                cancellationToken);
        }

        return Results.Ok(await DescribeAsync(name, sql, clock, context, cancellationToken));
    }

    private static async Task<IResult> SetSignInMethodAsync(
        string name,
        SetUserSignInMethodRequest request,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Method))
        {
            return ApiErrors.BadRequest("The sign-in method the user is to sign in with was not given.");
        }

        var context = ApiUser.Context(http);
        if (await new UserController(sql).FindAsync(name, context, cancellationToken) is null)
        {
            return NoSuchUser(name);
        }

        // An administrator who took their own password away, and could not sign in with the
        // method, would have no way back in.
        RefuseOneself(name, context, "change how you yourself sign in");
        await new UserTokens(sql, clock).RequireNoneAsync(name, "given a sign-in method", context, cancellationToken);
        await new ProviderSignIn(sql, clock)
            .ExpectAsync(name, request.Method.Trim(), request.NameAtProvider, context, cancellationToken);
        return Results.Ok(await DescribeAsync(name, sql, clock, context, cancellationToken));
    }

    private static async Task<IResult> RemoveAsync(
        string name, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var users = new UserController(sql);
        if (await users.FindAsync(name, context, cancellationToken) is null)
        {
            return NoSuchUser(name);
        }

        RefuseOneself(name, context, "take yourself away");
        await users.RemoveAsync(name, context, cancellationToken);
        return Results.NoContent();
    }

    // Whoever makes a change is an administrator who may sign in, and stays one when they
    // cannot change themselves: so a deployment is never left without one.
    private static void RefuseOneself(string name, SqlContext context, string what)
    {
        if (name == context.User)
        {
            throw new InvalidOperationException($"You cannot {what}. Another administrator can.");
        }
    }

    // Where passwords are for administrators alone, a password for anyone else would be kept and never taken.
    private static async Task RefuseAPasswordThatIsNotTakenAsync(
        string name, UserRole role, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (role != UserRole.Administrator && await new PasswordSignIn(sql, clock).AreForAdministratorsOnlyAsync(cancellationToken))
        {
            throw new InvalidOperationException(
                $"Passwords are for administrators alone in this deployment, so one would not be taken from '{name}'. " +
                "Have them sign in with a sign-in method, or take passwords from everyone again.");
        }
    }

    /// <summary>The sign-in method a user signs in with, or null for one who signs in with a password.</summary>
    private static async Task<SignInMethod?> MethodOfAsync(
        string name, ISqlDbController sql, TimeProvider clock, SqlContext context, CancellationToken cancellationToken) =>
        await new ProviderSignIn(sql, clock).FindAsync(name, context, cancellationToken) is { } identity
            ? await new SignInMethodController(sql).FindAsync(identity.MethodId, context, cancellationToken)
            : null;

    private static async Task<UserDto> DescribeAsync(
        string name, ISqlDbController sql, TimeProvider clock, SqlContext context, CancellationToken cancellationToken)
    {
        var user = await new UserController(sql).GetAsync(name, context, cancellationToken);
        var passwords = new PasswordSignIn(sql, clock);
        var password = (await passwords.ListAsync(context, cancellationToken)).FirstOrDefault(each => each.UserName == name);
        var identity = await new ProviderSignIn(sql, clock).FindAsync(name, context, cancellationToken);
        var method = identity is null
            ? null
            : await new SignInMethodController(sql).FindAsync(identity.MethodId, context, cancellationToken);
        return UserDto.From(
            user,
            password,
            identity,
            method,
            await passwords.AreForAdministratorsOnlyAsync(cancellationToken),
            context.User,
            await new UserTokens(sql, clock).ListOfAsync(name, context, cancellationToken),
            clock.GetUtcNow());
    }

    private static IResult NoSuchUser(string name) => ApiErrors.NotFound($"There is no user named '{name}'.");
}
