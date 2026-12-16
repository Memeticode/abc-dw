namespace AbcDw.Server;

// The JSON documents the endpoints for signing in take and return. A password and a setup
// code are taken, and are part of no answer.

/// <summary>Who is signed in, and whether the deployment has anyone to sign in as.</summary>
/// <param name="User">The user who is signed in, or null when nobody is.</param>
/// <param name="NeedsSetup">
/// True when the deployment has no administrator who may sign in, so that its first one is
/// to be made with the setup code the host writes to its log.
/// </param>
public sealed record SessionDto(SessionUserDto? User, bool NeedsSetup);

/// <summary>The user who is signed in.</summary>
/// <param name="Name">The name that changes made by this user are recorded under.</param>
/// <param name="Role">What the user may do: <c>Consumer</c>, <c>Engineer</c>, or <c>Administrator</c>.</param>
/// <param name="MustChangePassword">
/// True when the user's password was chosen by someone else, so that they may do nothing
/// until they have given themselves another.
/// </param>
public sealed record SessionUserDto(string Name, UserRole Role, bool MustChangePassword);

/// <summary>The request to sign in with a name and a password.</summary>
/// <param name="Name">The user's name. Capitals and the blanks around it do not matter.</param>
/// <param name="Password">The user's password.</param>
public sealed record SignInRequest(string? Name, string? Password);

/// <summary>The request of someone who is signed in to give themselves another password.</summary>
/// <param name="Current">The password they have.</param>
/// <param name="Replacement">The password they are to have.</param>
public sealed record ChangePasswordRequest(string? Current, string? Replacement);

/// <summary>The request to make the first administrator of a deployment that has none.</summary>
/// <param name="Code">The setup code from the host's log.</param>
/// <param name="Name">The name the administrator is to have.</param>
/// <param name="Password">The password the administrator is to sign in with.</param>
public sealed record SetUpRequest(string? Code, string? Name, string? Password);
