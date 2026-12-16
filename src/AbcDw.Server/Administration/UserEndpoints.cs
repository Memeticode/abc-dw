using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints for the deployment's users: who may sign in, and what each may do.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /administration/users</term><description>Lists the users by name, with the role of each, whether they may sign in, and what is known of their password. Never a password.</description></item>
/// <item><term>POST /administration/users</term><description>Adds a user with a role and a password to sign in with once.</description></item>
/// <item><term>PUT /administration/users/{name}</term><description>Gives a user another role, or lets them sign in or not, which ends the sessions they have.</description></item>
/// <item><term>PUT /administration/users/{name}/password</term><description>Gives a user another password to sign in with once, which ends the sessions they have and lets one who was held back try again.</description></item>
/// <item><term>DELETE /administration/users/{name}</term><description>Takes a user away, with their password and their sessions. What they did stays recorded under their name.</description></item>
/// </list>
/// <para>
/// Administrators change users, and nobody changes themselves here: what an administrator
/// may do is changed by another, so that there is always one left, and a password of one's
/// own is changed where one is signed in, by someone who knows the one it replaces.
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
        users.MapDelete("/{name}", RemoveAsync);
    }

    private static async Task<IResult> ListAsync(
        HttpContext http, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var users = await new UserController(sql).ListAsync(context, cancellationToken);
        var passwords = (await new PasswordSignIn(sql, clock).ListAsync(context, cancellationToken))
            .ToDictionary(password => password.UserName);
        return Results.Ok(users.Select(user => UserDto.From(user, passwords.GetValueOrDefault(user.Name), context.User)));
    }

    private static async Task<IResult> AddAsync(
        AddUserRequest request, HttpContext http, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (request.Role is not { } role)
        {
            return ApiErrors.BadRequest("The role of the user was not given.");
        }

        var context = ApiUser.Context(http);
        var name = request.Name ?? "";
        var passwords = new PasswordSignIn(sql, clock);

        // The user and what they sign in with come to be together or not at all.
        var add = await new UserController(sql).PlanAddAsync(name, role, context, cancellationToken);
        var password = passwords.PlanSet(name, new SqlSecret(request.Password ?? ""), mustChange: true);
        await sql.ExecuteAsync(new BatchCommand([.. add.Commands, .. password.Commands]), context, cancellationToken);
        return Results.Created(
            $"{AbcDwApi.BasePath}/administration/users/{name}", await DescribeAsync(name, sql, clock, context, cancellationToken));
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
        if (await users.FindAsync(name, context, cancellationToken) is null)
        {
            return NoSuchUser(name);
        }

        RefuseOneself(name, context, "change what you yourself may do");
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
        if (await new UserController(sql).FindAsync(name, context, cancellationToken) is null)
        {
            return NoSuchUser(name);
        }

        if (name == context.User)
        {
            throw new InvalidOperationException(
                "Your own password is changed under your name at the foot of the navigation, where the one you have " +
                "is asked for.");
        }

        await new PasswordSignIn(sql, clock)
            .SetAsync(name, new SqlSecret(request.Password ?? ""), mustChange: true, context, cancellationToken);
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

    private static async Task<UserDto> DescribeAsync(
        string name, ISqlDbController sql, TimeProvider clock, SqlContext context, CancellationToken cancellationToken)
    {
        var user = await new UserController(sql).GetAsync(name, context, cancellationToken);
        var password = (await new PasswordSignIn(sql, clock).ListAsync(context, cancellationToken))
            .FirstOrDefault(each => each.UserName == name);
        return UserDto.From(user, password, context.User);
    }

    private static IResult NoSuchUser(string name) => ApiErrors.NotFound($"There is no user named '{name}'.");
}
