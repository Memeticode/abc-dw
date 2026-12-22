using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace AbcDw.Server;

/// <summary>Works out who is making a request, from the session they are signed in with.</summary>
/// <remarks>
/// Who a request is made by is what <see cref="SessionAuthentication"/> found the session of
/// its cookie to be, and nothing else: never anything the client can set freely, such as a
/// header or the body.
/// </remarks>
internal static class ApiUser
{
    private const string MustChangePasswordClaim = "abcdw:must-change-password";

    /// <summary>The context for an operation run on behalf of a request: who makes it, and why.</summary>
    /// <param name="http">The request.</param>
    /// <param name="comment">Why the user is making the change, when they said so.</param>
    public static SqlContext Context(HttpContext http, string? comment = null) =>
        new() { User = NameOf(http.User), Comment = comment };

    /// <summary>Who someone is to AbcDw for as long as a session lasts.</summary>
    public static ClaimsPrincipal PrincipalOf(UserSession session) => new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, session.UserName),
            new Claim(ClaimTypes.Role, session.Role.ToString()),
            new Claim(MustChangePasswordClaim, session.MustChangePassword ? "true" : "false"),
        ],
        SessionAuthentication.SchemeName));

    /// <summary>
    /// Who a user is to AbcDw where something is done for them inside the host and no session
    /// of theirs is at hand, such as a tool the agent runs as them.
    /// </summary>
    public static ClaimsPrincipal PrincipalOf(string name, UserRole role) => new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, name),
            new Claim(ClaimTypes.Role, role.ToString()),
            new Claim(MustChangePasswordClaim, "false"),
        ],
        SessionAuthentication.SchemeName));

    /// <summary>The name of the user who is signed in, or null when nobody is.</summary>
    public static string? NameOf(ClaimsPrincipal user) =>
        user.Identity is { IsAuthenticated: true, Name: { Length: > 0 } name } ? name : null;

    /// <summary>What the user who is signed in may do, or null when nobody is.</summary>
    public static UserRole? RoleOf(ClaimsPrincipal user) =>
        NameOf(user) is not null && Enum.TryParse<UserRole>(user.FindFirstValue(ClaimTypes.Role), out var role)
            ? role
            : null;

    /// <summary>Whether the user who is signed in may do nothing yet but give themselves another password.</summary>
    public static bool MustChangePassword(ClaimsPrincipal user) => user.HasClaim(MustChangePasswordClaim, "true");

    /// <summary>Who is signed in, as the API says it, or null when nobody is.</summary>
    public static SessionUserDto? Describe(ClaimsPrincipal user) =>
        NameOf(user) is { } name && RoleOf(user) is { } role
            ? new SessionUserDto(name, role, MustChangePassword(user))
            : null;
}
