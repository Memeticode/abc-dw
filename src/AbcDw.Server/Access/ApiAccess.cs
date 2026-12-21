using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace AbcDw.Server;

/// <summary>
/// Which role the endpoints of a part of the API ask of whoever calls them: one to read, and
/// one to change.
/// </summary>
/// <param name="Read">The role it takes to read: a request that is a GET.</param>
/// <param name="Change">
/// The role it takes to change: any other request. That includes one that changes nothing
/// and is no GET because it carries SQL to run, since running SQL is not for everyone.
/// </param>
/// <remarks>
/// <para>
/// Every endpoint of the API asks for someone who is signed in, unless it says that it does
/// not. One that says nothing more asks for <see cref="Data"/>, so an endpoint that is added
/// and forgets to say is not open: it can be read by anyone who is signed in and changed by
/// an engineer. A part of the API that asks for more says so on its group.
/// </para>
/// <para>
/// A session that is for nothing but giving its user another password is let into no
/// endpoint that asks for a role, whatever its role.
/// </para>
/// </remarks>
internal sealed record ApiAccess(UserRole Read, UserRole Change)
{
    /// <summary>The name of the policy that holds the endpoints of the API to what they ask.</summary>
    public const string PolicyName = "AbcDw.Api";

    /// <summary>
    /// The header every request that is not a GET carries. A page of another site can make a
    /// browser send a request here with the user's session, and cannot make it send this.
    /// </summary>
    public const string RequestHeader = "X-AbcDw-Request";

    /// <summary>What the warehouse holds: read by everyone who is signed in, changed by engineers.</summary>
    public static ApiAccess Data { get; } = new(UserRole.Consumer, UserRole.Engineer);

    /// <summary>How the deployment is set up: read by engineers, changed by administrators.</summary>
    public static ApiAccess Administration { get; } = new(UserRole.Engineer, UserRole.Administrator);

    /// <summary>What is a user's own, such as their chats with the agent: read and changed by whoever is signed in, whatever their role.</summary>
    public static ApiAccess Own { get; } = new(UserRole.Consumer, UserRole.Consumer);

    /// <summary>What everyone who is signed in is shown of how the deployment is set up, and administrators change.</summary>
    public static ApiAccess ShownToAll { get; } = new(UserRole.Consumer, UserRole.Administrator);

    /// <summary>The role a request to an endpoint takes.</summary>
    public static UserRole RoleFor(HttpContext http)
    {
        var access = http.GetEndpoint()?.Metadata.GetMetadata<ApiAccess>() ?? Data;
        return HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)
            ? access.Read
            : access.Change;
    }

    /// <summary>Why a request of someone who is signed in was refused, for the answer to say.</summary>
    public static ApiRefusal? RefusalOf(HttpContext http) =>
        http.Items.TryGetValue(RefusalKey, out var refusal) ? refusal as ApiRefusal : null;

    private static readonly object RefusalKey = new();

    /// <summary>Holds a request to the role its endpoint asks for.</summary>
    internal sealed class Handler : AuthorizationHandler<Requirement>
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, Requirement requirement)
        {
            if (context.Resource is not HttpContext http || ApiUser.RoleOf(context.User) is not { } role)
            {
                return Task.CompletedTask;
            }

            var needed = RoleFor(http);
            if (ApiUser.MustChangePassword(context.User))
            {
                http.Items[RefusalKey] = new ApiRefusal(role, needed, MustChangePassword: true);
            }
            else if (role < needed)
            {
                http.Items[RefusalKey] = new ApiRefusal(role, needed, MustChangePassword: false);
            }
            else
            {
                context.Succeed(requirement);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>What the policy asks: the role of the endpoint.</summary>
    internal sealed class Requirement : IAuthorizationRequirement;
}

/// <summary>Why a request of someone who is signed in was refused.</summary>
/// <param name="Role">The role they have.</param>
/// <param name="Needed">The role the request takes.</param>
/// <param name="MustChangePassword">Whether it was refused because they have to give themselves another password first.</param>
internal sealed record ApiRefusal(UserRole Role, UserRole Needed, bool MustChangePassword);
