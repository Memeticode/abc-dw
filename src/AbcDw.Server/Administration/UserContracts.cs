namespace AbcDw.Server;

// The JSON documents the user endpoints take and return. A password is taken, and is part
// of no answer, nor is anything that was made of it.

/// <summary>Someone who may sign in to the deployment.</summary>
/// <param name="Name">What the user is called, which is what their changes are recorded under.</param>
/// <param name="Role">What the user may do: <c>Consumer</c>, <c>Engineer</c>, or <c>Administrator</c>.</param>
/// <param name="IsEnabled">False for a user who is kept and may not sign in.</param>
/// <param name="IsYou">True for the user who asked.</param>
/// <param name="HasPassword">Whether the user has a password to sign in with.</param>
/// <param name="MustChangePassword">Whether the user has to give themselves another password when they next sign in.</param>
/// <param name="LockedUntil">Until when the user is held back after too many wrong passwords, or null when they are not.</param>
/// <param name="CreatedAt">When the user was added.</param>
/// <param name="CreatedBy">Who added the user, when that is known.</param>
/// <param name="ChangedAt">When the user's role, or whether they may sign in, was last changed.</param>
/// <param name="ChangedBy">Who made that change, when that is known.</param>
public sealed record UserDto(
    string Name,
    UserRole Role,
    bool IsEnabled,
    bool IsYou,
    bool HasPassword,
    bool MustChangePassword,
    DateTimeOffset? LockedUntil,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    DateTimeOffset ChangedAt,
    string? ChangedBy)
{
    public static UserDto From(User user, PasswordState? password, string? asker) => new(
        user.Name,
        user.Role,
        user.IsEnabled,
        user.Name == asker,
        password is not null,
        password?.MustChange ?? false,
        password?.LockedUntil,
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
/// of their own as soon as they have.
/// </param>
public sealed record AddUserRequest(string? Name, UserRole? Role, string? Password);

/// <summary>The request to change a user: both are given, as they are to be from now on.</summary>
/// <param name="Role">What the user is to be able to do.</param>
/// <param name="IsEnabled">Whether the user may sign in.</param>
public sealed record ChangeUserRequest(UserRole? Role, bool? IsEnabled);

/// <summary>The request to give a user another password, as when they forgot theirs.</summary>
/// <param name="Password">
/// A password for the user to sign in with once. They are asked for another one of their own
/// as soon as they have.
/// </param>
public sealed record SetUserPasswordRequest(string? Password);
