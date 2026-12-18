namespace AbcDw.Server;

// The JSON documents the sign-in method endpoints take and return. A method names the secret
// it is let into its provider with, and no document holds the secret.

/// <summary>The deployment's sign-in methods, and the address a provider is given for one.</summary>
/// <param name="CallbackUrl">
/// The address the provider of a method sends people back to, with <c>{id}</c> where the ID of
/// the method stands: so that a provider can be given it before the method is added here.
/// </param>
/// <param name="ServiceName">
/// The name an Active Directory domain is to have the deployment registered under, as a
/// service of the account that reads tickets: <c>HTTP/</c> and the name people reach the
/// deployment by. It is what a browser asks the domain for a ticket for.
/// </param>
/// <param name="Methods">The methods, by ID.</param>
public sealed record SignInMethodsDto(string CallbackUrl, string ServiceName, IReadOnlyList<SignInMethodDto> Methods);

/// <summary>A way of signing in to the deployment besides the password AbcDw keeps.</summary>
/// <param name="Id">The method's ID, which is part of <paramref name="CallbackUrl"/> and cannot be changed.</param>
/// <param name="Name">What the method is called where people pick it, as in "Sign in with Contoso".</param>
/// <param name="Kind">
/// What kind of provider it asks: <c>OpenIdConnect</c>, which a browser signs in at, or
/// <c>ActiveDirectory</c>, which checks a name and a password that are typed here, or reads
/// the ticket a browser has for whoever is signed in to Windows.
/// </param>
/// <param name="IsEnabled">False for a method that is kept and not offered.</param>
/// <param name="Secret">
/// The name of the secret the method is let into its provider with, or null when it names
/// none. For an Active Directory that reads tickets, it holds the password of the account that
/// reads them.
/// </param>
/// <param name="OpenIdConnect">What a method of the kind <c>OpenIdConnect</c> says of its provider. Null for one of another kind.</param>
/// <param name="ActiveDirectory">What a method of the kind <c>ActiveDirectory</c> says of its directory. Null for one of another kind.</param>
/// <param name="WhoGetsIn">
/// Who is let in of those the provider says signed in there: <c>ThoseAdded</c> (only users an
/// administrator added), <c>Everyone</c> (anyone, made a user as a consumer the first time
/// they come), or <c>ThoseWithARole</c> (whoever the provider's groups give a role, each time
/// they sign in, and nobody whose groups give none).
/// </param>
/// <param name="GroupRoles">Which role each of the provider's groups gives, for a method that lets in <c>ThoseWithARole</c>.</param>
/// <param name="SessionHours">For how many hours someone who came in through the method stays signed in.</param>
/// <param name="CallbackUrl">
/// The address the provider sends people back to after they signed in there, which the
/// provider is given when the deployment is registered with it. Null for a method no browser
/// is sent away for.
/// </param>
/// <param name="UserCount">How many users sign in with the method.</param>
/// <param name="CreatedAt">When the method was added.</param>
/// <param name="CreatedBy">Who added it, when that is known.</param>
/// <param name="ChangedAt">When the method was last changed.</param>
/// <param name="ChangedBy">Who made that change, when that is known.</param>
public sealed record SignInMethodDto(
    string Id,
    string Name,
    SignInMethodKind Kind,
    bool IsEnabled,
    string? Secret,
    OpenIdConnectDto? OpenIdConnect,
    ActiveDirectoryDto? ActiveDirectory,
    WhoGetsIn WhoGetsIn,
    IReadOnlyList<GroupRoleDto> GroupRoles,
    int SessionHours,
    string? CallbackUrl,
    int UserCount,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    DateTimeOffset ChangedAt,
    string? ChangedBy)
{
    public static SignInMethodDto From(SignInMethod method, string callbackUrl, int userCount) => new(
        method.Id,
        method.Name,
        method.Kind,
        method.IsEnabled,
        method.Secret,
        method.OpenIdConnect is { } settings
            ? new OpenIdConnectDto(settings.Authority, settings.ClientId, settings.NameClaim, settings.GroupClaim, settings.Scopes)
            : null,
        method.ActiveDirectory is { } directory ? ActiveDirectoryDto.From(directory) : null,
        method.WhoGetsIn,
        method.GroupRoles.Select(each => new GroupRoleDto(each.Group, each.Role)).ToArray(),
        method.SessionHours,
        method.Kind == SignInMethodKind.OpenIdConnect ? callbackUrl : null,
        userCount,
        method.CreatedAt,
        method.CreatedBy,
        method.ChangedAt,
        method.ChangedBy);
}

/// <summary>What a sign-in method says of a provider that speaks OpenID Connect.</summary>
/// <param name="Authority">
/// The address the provider is known by, such as https://login.microsoftonline.com/{tenant}/v2.0
/// or https://sso.example.com/realms/main: https, or http for a provider on the host's own machine.
/// </param>
/// <param name="ClientId">The ID the provider gave the deployment when it was registered there.</param>
/// <param name="NameClaim">
/// The claim that holds what the provider calls someone, by which a user is told the first
/// time they come. Left out, it is <c>preferred_username</c>.
/// </param>
/// <param name="GroupClaim">
/// The claim that names the groups someone is in, for a method that gives roles for groups.
/// Left out for such a method, it is <c>groups</c>. Null for a method that gives none.
/// </param>
/// <param name="Scopes">
/// The scopes the provider is asked for besides <c>openid profile email</c>, with a blank
/// between them, or null when it is asked for no other.
/// </param>
public sealed record OpenIdConnectDto(
    string? Authority, string? ClientId, string? NameClaim = null, string? GroupClaim = null, string? Scopes = null);

/// <summary>What a sign-in method says of an Active Directory domain.</summary>
/// <param name="Server">The name or the address of a domain controller, or the name of the domain, such as <c>dc1.contoso.local</c>.</param>
/// <param name="Port">The port the controller is asked on. Left out, it is the one the encryption goes by: 636 or 389.</param>
/// <param name="Encryption">
/// How the connection is encrypted: <c>Ldaps</c>, from its first byte, or <c>StartTls</c>, right
/// after it is opened. Left out, <c>Ldaps</c>. It is never left in the clear.
/// </param>
/// <param name="TrustedCertificates">
/// The certificates that vouch for the controller, as PEM text: the certificate of the
/// authority that issued the controller's, or the controller's own. Null when the host's own
/// list of authorities does. Never a private key.
/// </param>
/// <param name="Trusted">Whose those certificates are, for an answer to show. A request says nothing here.</param>
/// <param name="TakesPassword">
/// Whether the method takes a name and a password that are typed. Left out, it does.
/// </param>
/// <param name="ServiceAccount">
/// The account of the domain that reads the tickets browsers send, such as <c>svc-abcdw</c>,
/// for a method that signs in whoever is signed in to Windows on a PC of the domain. Null for
/// one that does not. Its password is the secret the method names.
/// </param>
public sealed record ActiveDirectoryDto(
    string? Server,
    int? Port = null,
    DirectoryEncryption? Encryption = null,
    string? TrustedCertificates = null,
    IReadOnlyList<TrustedCertificateDto>? Trusted = null,
    bool? TakesPassword = null,
    string? ServiceAccount = null)
{
    public static ActiveDirectoryDto From(ActiveDirectorySettings settings)
    {
        var certificates = settings.ReadTrustedCertificates();
        try
        {
            return new ActiveDirectoryDto(
                settings.Server,
                settings.PortToUse,
                settings.Encryption,
                settings.TrustedCertificates,
                certificates
                    .Select(certificate => new TrustedCertificateDto(
                        certificate.Subject,
                        new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero),
                        certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256)))
                    .ToArray(),
                settings.TakesPassword,
                settings.ServiceAccount);
        }
        finally
        {
            foreach (var certificate in certificates)
            {
                certificate.Dispose();
            }
        }
    }
}

/// <summary>A certificate a sign-in method trusts.</summary>
/// <param name="Subject">Whose certificate it is.</param>
/// <param name="ExpiresAt">Until when it is good.</param>
/// <param name="Sha256">Its SHA-256 fingerprint, by which it is told from any other.</param>
public sealed record TrustedCertificateDto(string Subject, DateTimeOffset ExpiresAt, string Sha256);

/// <summary>A group at a method's provider, and the role it gives whoever is in it.</summary>
/// <param name="Group">The group as the provider names it: a name, a path, or an ID, or a role the provider has of its own.</param>
/// <param name="Role">The role someone in the group has here: <c>Consumer</c>, <c>Engineer</c>, or <c>Administrator</c>.</param>
public sealed record GroupRoleDto(string? Group, UserRole? Role);

/// <summary>The request to add a sign-in method, or to change one: everything is given as it is to be from now on.</summary>
/// <param name="Id">The ID the method is to have, when it is added. A change takes the ID from its address.</param>
/// <param name="Name">What the method is to be called.</param>
/// <param name="IsEnabled">Whether the method is offered. Left out, it is.</param>
/// <param name="Secret">
/// The name of the secret the method is let into its provider with, or null when the provider
/// gave none. For an Active Directory that reads tickets, the secret that holds the password
/// of the account that reads them.
/// </param>
/// <param name="OpenIdConnect">What a method of the kind <c>OpenIdConnect</c> says of its provider.</param>
/// <param name="WhoGetsIn">Who the method lets in. Left out, only users an administrator added.</param>
/// <param name="GroupRoles">Which role each of the provider's groups gives, for a method that lets in <c>ThoseWithARole</c>.</param>
/// <param name="SessionHours">For how many hours someone who came in through the method stays signed in. Left out, 10.</param>
public sealed record SignInMethodRequest(
    string? Id,
    string? Name,
    bool? IsEnabled,
    string? Secret,
    OpenIdConnectDto? OpenIdConnect,
    WhoGetsIn? WhoGetsIn = null,
    IReadOnlyList<GroupRoleDto>? GroupRoles = null,
    int? SessionHours = null,
    SignInMethodKind? Kind = null,
    ActiveDirectoryDto? ActiveDirectory = null)
{
    /// <summary>The method the request asks for, under an ID.</summary>
    /// <exception cref="ArgumentException">A group is given no role.</exception>
    public SignInMethod ToMethod(string id) => new()
    {
        Id = id,
        Name = Name ?? "",

        // Left out, the kind is the one the request says something of.
        Kind = Kind ?? (ActiveDirectory is not null && OpenIdConnect is null ? SignInMethodKind.ActiveDirectory : SignInMethodKind.OpenIdConnect),
        IsEnabled = IsEnabled ?? true,
        Secret = Secret,
        ActiveDirectory = ActiveDirectory is null
            ? null
            : new ActiveDirectorySettings
            {
                Server = ActiveDirectory.Server ?? "",
                Port = ActiveDirectory.Port,
                Encryption = ActiveDirectory.Encryption ?? DirectoryEncryption.Ldaps,
                TrustedCertificates = ActiveDirectory.TrustedCertificates,
                TakesPassword = ActiveDirectory.TakesPassword ?? true,
                ServiceAccount = ActiveDirectory.ServiceAccount,
            },
        OpenIdConnect = OpenIdConnect is null
            ? null
            : new OpenIdConnectSettings
            {
                Authority = OpenIdConnect.Authority ?? "",
                ClientId = OpenIdConnect.ClientId ?? "",
                NameClaim = OpenIdConnect.NameClaim ?? "",
                GroupClaim = OpenIdConnect.GroupClaim,
                Scopes = OpenIdConnect.Scopes,
            },
        WhoGetsIn = WhoGetsIn ?? AbcDw.WhoGetsIn.ThoseAdded,
        GroupRoles = (GroupRoles ?? [])
            .Select(each => new GroupRole(
                each.Group ?? "",
                each.Role ?? throw new ArgumentException($"The group '{each.Group}' is given no role.")))
            .ToArray(),
        SessionHours = SessionHours ?? SignInMethod.DefaultSessionHours,
    };
}

/// <summary>What the provider of a sign-in method said of itself when it was asked just now.</summary>
/// <param name="Issuer">Who a provider that speaks OpenID Connect says it is.</param>
/// <param name="AuthorizationEndpoint">Where it has browsers sent for someone to sign in.</param>
/// <param name="TokenEndpoint">Where the host has its proof of who signed in.</param>
/// <param name="SecretIsMissing">
/// True when the method names a secret that the deployment does not have, so that the provider
/// would refuse the host when someone signs in.
/// </param>
/// <param name="Directory">What an Active Directory said of itself, for a method of that kind.</param>
public sealed record SignInMethodTrialDto(
    string? Issuer, string? AuthorizationEndpoint, string? TokenEndpoint, bool SecretIsMissing, DirectoryTrialDto? Directory = null);

/// <summary>What an Active Directory said of itself when it was asked just now, and the certificate it presented.</summary>
/// <param name="Domain">The domain it keeps, such as <c>contoso.local</c>.</param>
/// <param name="DomainController">What the controller that answered calls itself, when it says.</param>
/// <param name="IsTrusted">
/// Whether something vouches for the certificate the controller presented. Nobody signs in
/// with the method until something does.
/// </param>
/// <param name="WhyNotTrusted">Why nothing vouches for it, when nothing does.</param>
/// <param name="CertificateSubject">Whose certificate it is.</param>
/// <param name="CertificateIssuer">Which authority issued it.</param>
/// <param name="CertificateExpiresAt">Until when it is good.</param>
/// <param name="CertificateSha256">Its SHA-256 fingerprint, to compare with what whoever runs the directory says it is.</param>
/// <param name="CertificatePem">The certificate as PEM text, which the method can be told to trust.</param>
/// <param name="ServiceAccount">
/// What the directory has of the account that reads tickets, for a method that has one. Null
/// when the method has none, when the deployment does not have the secret the method names, or
/// when nothing vouches for the certificate: a password is shown to no directory that nothing
/// vouches for.
/// </param>
public sealed record DirectoryTrialDto(
    string Domain,
    string? DomainController,
    bool IsTrusted,
    string? WhyNotTrusted,
    string CertificateSubject,
    string CertificateIssuer,
    DateTimeOffset CertificateExpiresAt,
    string CertificateSha256,
    string CertificatePem,
    ServiceAccountTrialDto? ServiceAccount = null);

/// <summary>What a directory has of the account that reads the tickets browsers send.</summary>
/// <param name="Account">The account, as the directory writes its name.</param>
/// <param name="IsTaken">
/// Whether the directory takes the account with the password the method's secret holds. When
/// it does not, the secret holds another password than the account has, or the account is
/// disabled or held back.
/// </param>
/// <param name="Services">The services the directory has the account registered for.</param>
/// <param name="ServiceName">
/// The service a browser asks the domain for a ticket for when it is at the address this
/// request was sent to: <c>HTTP/</c> and the name of the address.
/// </param>
/// <param name="IsRegistered">
/// Whether that service is among those the account is registered for. Until it is, a browser
/// gets no ticket for the address.
/// </param>
/// <param name="TakesAes">
/// Whether the account says that it takes tickets encrypted with AES, which are the ones that
/// are read. An account that does not say so gets them as the domain is set to give them.
/// </param>
public sealed record ServiceAccountTrialDto(
    string Account, bool IsTaken, IReadOnlyList<string> Services, string ServiceName, bool IsRegistered, bool TakesAes);

/// <summary>Whom the password AbcDw keeps is taken from.</summary>
/// <param name="AdministratorsOnly">
/// True when a password is taken from administrators alone, and everyone else signs in with a
/// sign-in method. False when it is taken from every user who has one.
/// </param>
/// <param name="UsersKeptOut">
/// The users who have a password that is not taken, or would not be when passwords are for
/// administrators alone: those with a password who are no administrators, by name.
/// </param>
public sealed record PasswordSignInDto(bool AdministratorsOnly, IReadOnlyList<string> UsersKeptOut);

/// <summary>The request to say whom a password is taken from.</summary>
/// <param name="AdministratorsOnly">True to take a password from administrators alone.</param>
public sealed record PasswordSignInRequest(bool? AdministratorsOnly);
