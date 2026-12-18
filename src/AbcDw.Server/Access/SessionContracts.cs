namespace AbcDw.Server;

// The JSON documents the endpoints for signing in take and return. A password and a setup
// code are taken, and are part of no answer.

/// <summary>Who is signed in, and for someone who is not, whether there is anyone to sign in as and how one signs in.</summary>
/// <param name="User">The user who is signed in, or null when nobody is.</param>
/// <param name="NeedsSetup">
/// True when the deployment has no administrator who may sign in, so that its first one is
/// to be made with the setup code the host writes to its log.
/// </param>
/// <param name="Methods">
/// The sign-in methods that are offered beside a password, by ID, to someone who is not
/// signed in. Empty for someone who is.
/// </param>
/// <param name="PasswordsAreForAdministrators">
/// True when a password is taken from administrators alone, for someone who is not signed in
/// to be told before they type one. False for someone who is signed in.
/// </param>
public sealed record SessionDto(
    SessionUserDto? User,
    bool NeedsSetup,
    IReadOnlyList<OfferedSignInMethodDto> Methods,
    bool PasswordsAreForAdministrators = false);

/// <summary>A sign-in method that is offered to someone who is about to sign in.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="Name">What it is called, as in "Sign in with Contoso".</param>
/// <param name="TakesPassword">
/// True for a method whose directory checks a name and a password that are typed here, which
/// are sent to <c>/api/session/methods/{id}</c>.
/// </param>
/// <param name="TakesWindowsSignIn">
/// True for a method that signs in whoever is signed in to Windows on the PC, when the browser
/// goes to <c>/api/session/methods/{id}/windows</c>. A method that takes neither this nor a
/// password is one a browser signs in with at its provider, by going to
/// <c>/api/session/methods/{id}/start</c>.
/// </param>
public sealed record OfferedSignInMethodDto(string Id, string Name, bool TakesPassword = false, bool TakesWindowsSignIn = false);

/// <summary>The user who is signed in.</summary>
/// <param name="Name">The name that changes made by this user are recorded under.</param>
/// <param name="Role">What the user may do: <c>Consumer</c>, <c>Engineer</c>, or <c>Administrator</c>.</param>
/// <param name="MustChangePassword">
/// True when the user's password was chosen by someone else, so that they may do nothing
/// until they have given themselves another.
/// </param>
/// <param name="SignInMethod">
/// What the sign-in method the user signs in with is called, or null for one who signs in
/// with a password, which only such a user has to change.
/// </param>
public sealed record SessionUserDto(string Name, UserRole Role, bool MustChangePassword, string? SignInMethod = null);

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
