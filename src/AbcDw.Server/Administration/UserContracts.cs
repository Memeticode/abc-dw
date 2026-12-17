namespace AbcDw.Server;

// The JSON documents the user endpoints take and return. A password is taken, and is part
// of no answer, nor is anything that was made of it. Of a user who signs in with a sign-in
// method, what the provider calls them is said, and not the ID the provider knows them by.

/// <summary>Someone who may sign in to the deployment.</summary>
/// <param name="Name">What the user is called, which is what their changes are recorded under.</param>
/// <param name="Role">What the user may do: <c>Consumer</c>, <c>Engineer</c>, or <c>Administrator</c>.</param>
/// <param name="RoleIsFromProvider">
/// True when the user's sign-in method gives roles for the provider's groups, so that their
/// role is what the provider said when they last signed in, and is changed there.
/// </param>
/// <param name="IsEnabled">False for a user who is kept and may not sign in.</param>
/// <param name="IsYou">True for the user who asked.</param>
/// <param name="HasPassword">Whether the user has a password to sign in with.</param>
/// <param name="MustChangePassword">Whether the user has to give themselves another password when they next sign in.</param>
/// <param name="LockedUntil">Until when the user is held back after too many wrong passwords, or null when they are not.</param>
/// <param name="PasswordIsNotTaken">
/// True when the user has a password that is not taken, because passwords are for
/// administrators alone and the user is none.
/// </param>
/// <param name="SignInMethod">The ID of the sign-in method the user signs in with, or null for one who signs in with a password.</param>
/// <param name="SignInMethodName">What that method is called.</param>
/// <param name="NameAtProvider">What the method's provider calls the user, by which they are told the first time they come.</param>
/// <param name="LinkedAt">When the user first came through the provider, or null when they have not yet.</param>
/// <param name="CreatedAt">When the user was added.</param>
/// <param name="CreatedBy">
/// Who added the user, when that is known. For a user who was made when they first came
/// through a sign-in method, the method, as <c>sign-in method {id}</c>.
/// </param>
/// <param name="ChangedAt">When the user's role, or whether they may sign in, was last changed.</param>
/// <param name="ChangedBy">Who made that change, when that is known: the method, when the provider's groups gave another role.</param>
public sealed record UserDto(
    string Name,
    UserRole Role,
    bool RoleIsFromProvider,
    bool IsEnabled,
    bool IsYou,
    bool HasPassword,
    bool MustChangePassword,
    DateTimeOffset? LockedUntil,
    bool PasswordIsNotTaken,
    string? SignInMethod,
    string? SignInMethodName,
    string? NameAtProvider,
    DateTimeOffset? LinkedAt,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    DateTimeOffset ChangedAt,
    string? ChangedBy)
{
    /// <param name="user">The user.</param>
    /// <param name="password">What is known of their password, or null when they have none.</param>
    /// <param name="identity">Who they are to the provider of the method they sign in with, or null when they sign in with none.</param>
    /// <param name="method">That method, when it is known.</param>
    /// <param name="passwordsAreForAdministrators">Whether a password is taken from administrators alone.</param>
    /// <param name="asker">The user who asked.</param>
    public static UserDto From(
        User user,
        PasswordState? password,
        UserIdentity? identity,
        SignInMethod? method,
        bool passwordsAreForAdministrators,
        string? asker) => new(
        user.Name,
        user.Role,
        identity is not null && method?.WhoGetsIn == WhoGetsIn.ThoseWithARole,
        user.IsEnabled,
        user.Name == asker,
        password is not null,
        password?.MustChange ?? false,
        password?.LockedUntil,
        password is not null && passwordsAreForAdministrators && user.Role != UserRole.Administrator,
        identity?.MethodId,
        identity is null ? null : method?.Name ?? identity.MethodId,
        identity?.NameAtProvider,
        identity?.LinkedAt,
        user.CreatedAt,
        user.CreatedBy,
        user.ChangedAt,
        user.ChangedBy);
}

/// <summary>The request to add a user.</summary>
/// <param name="Name">The name the user is to have.</param>
/// <param name="Role">What the user is to be able to do.</param>
/// <param name="Password">
/// A password for the user to sign in with the first time. They are asked for another one
/// of their own as soon as they have. Left out for a user who signs in with a sign-in method.
/// </param>
/// <param name="SignInMethod">
/// The ID of the sign-in method the user signs in with, in place of a password. A user signs
/// in one way, so a request gives one or the other.
/// </param>
/// <param name="NameAtProvider">
/// What the method's provider calls the user, when that is not their name here. Capitals do
/// not matter.
/// </param>
public sealed record AddUserRequest(
    string? Name, UserRole? Role, string? Password, string? SignInMethod = null, string? NameAtProvider = null);

/// <summary>
/// The request to have a user sign in with a sign-in method from now on. The password they
/// had stops working, and whoever the provider knew them as before is forgotten, so that
/// they are told by the name when they next come.
/// </summary>
/// <param name="Method">The ID of the sign-in method.</param>
/// <param name="NameAtProvider">What the method's provider calls the user, when that is not their name here.</param>
public sealed record SetUserSignInMethodRequest(string? Method, string? NameAtProvider = null);

/// <summary>The request to change a user: both are given, as they are to be from now on.</summary>
/// <param name="Role">What the user is to be able to do.</param>
/// <param name="IsEnabled">Whether the user may sign in.</param>
public sealed record ChangeUserRequest(UserRole? Role, bool? IsEnabled);

/// <summary>
/// The request to give a user another password, as when they forgot theirs. A user who
/// signed in with a sign-in method signs in with the password from now on.
/// </summary>
/// <param name="Password">
/// A password for the user to sign in with once. They are asked for another one of their own
/// as soon as they have.
/// </param>
public sealed record SetUserPasswordRequest(string? Password);
