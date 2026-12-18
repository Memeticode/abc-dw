using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// A way of signing in to a deployment besides the password AbcDw keeps: an identity provider
/// the organisation already has, which says who someone is.
/// </summary>
/// <remarks>
/// <para>
/// A method says how the provider is asked, who is let in of those the provider says signed in
/// there, as <see cref="WhoGetsIn"/> lists, and for how long someone who came in through it
/// stays signed in. The provider proves who someone is. Whether they are let in, and what they
/// may do, is said here, by <see cref="ProviderSignIn"/>. The password AbcDw keeps is always
/// there beside the methods, and is no method that is kept: it is how a deployment is got into
/// when a provider does not answer.
/// </para>
/// <para>
/// What a method needs to ask its provider depends on its <see cref="Kind"/>: a provider that
/// speaks OpenID Connect is asked through the browser, and an Active Directory is asked by the
/// deployment itself, with the name and the password someone types or with the ticket their
/// browser has for being signed in to Windows. The rest of a method is the same whatever its
/// kind, so that another kind is no other thing.
/// </para>
/// </remarks>
public sealed partial record SignInMethod
{
    /// <summary>The longest ID a method can have.</summary>
    public const int MaxIdLength = 40;

    /// <summary>The longest name a method can have.</summary>
    public const int MaxNameLength = 60;

    /// <summary>The most groups a method can give a role for.</summary>
    public const int MaxGroupRoles = 100;

    /// <summary>The shortest time, in hours, that someone who came in through a method stays signed in.</summary>
    public const int MinSessionHours = 1;

    /// <summary>The longest time, in hours, that someone who came in through a method stays signed in: as long as any session lasts.</summary>
    public const int MaxSessionHours = 168;

    /// <summary>For how many hours someone who came in through a method stays signed in when the method says nothing else: a working day.</summary>
    public const int DefaultSessionHours = 10;

    /// <summary>
    /// A stable ID, which is part of the address the provider sends people back to, so it
    /// cannot be changed later. It must be at most <see cref="MaxIdLength"/> characters, start
    /// with a lower-case letter, and contain only lower-case ASCII letters, digits, and underscores.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>What the method is called where people pick it, as in "Sign in with Contoso".</summary>
    public required string Name { get; init; }

    /// <summary>What kind of provider it is, which says what the method needs.</summary>
    public SignInMethodKind Kind { get; init; } = SignInMethodKind.OpenIdConnect;

    /// <summary>False for a method that is kept and not offered: nobody signs in with it until it is offered again.</summary>
    public bool IsEnabled { get; init; } = true;

    /// <summary>What a method of the kind <see cref="SignInMethodKind.OpenIdConnect"/> needs. Null for one of another kind.</summary>
    public OpenIdConnectSettings? OpenIdConnect { get; init; }

    /// <summary>What a method of the kind <see cref="SignInMethodKind.ActiveDirectory"/> needs. Null for one of another kind.</summary>
    public ActiveDirectorySettings? ActiveDirectory { get; init; }

    /// <summary>Who is let in through the method, of those its provider says signed in there.</summary>
    public WhoGetsIn WhoGetsIn { get; init; } = WhoGetsIn.ThoseAdded;

    /// <summary>
    /// Which role each of the provider's groups gives, for a method that lets in
    /// <see cref="WhoGetsIn.ThoseWithARole"/>. Someone in several of the groups has the highest
    /// of their roles, and someone in none has no role. Empty for a method that lets in others.
    /// </summary>
    public IReadOnlyList<GroupRole> GroupRoles { get; init; } = [];

    /// <summary>
    /// For how many hours someone who came in through the method stays signed in, from
    /// <see cref="MinSessionHours"/> to <see cref="MaxSessionHours"/>. After that they are sent
    /// to the provider again, which is when the deployment hears that the provider no longer
    /// vouches for them, or gives them another role.
    /// </summary>
    public int SessionHours { get; init; } = DefaultSessionHours;

    /// <summary>When the method was added.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Who added the method, when that is known.</summary>
    public string? CreatedBy { get; init; }

    /// <summary>When the method was last changed. When it was added, for one never changed.</summary>
    public DateTimeOffset ChangedAt { get; init; }

    /// <summary>Who made that change, when that is known.</summary>
    public string? ChangedBy { get; init; }

    /// <summary>
    /// The name of the secret the method is let into its provider with, by which the
    /// deployment's secrets have it, or null for a provider that asks for none. Only the name
    /// is kept: for a provider that speaks OpenID Connect it names the client secret the
    /// provider gave the deployment. For an Active Directory that signs in whoever is signed
    /// in to Windows, it names the password of the <see cref="ActiveDirectorySettings.ServiceAccount"/>.
    /// One that only takes what someone types names none.
    /// </summary>
    public string? Secret { get; init; }

    /// <summary>
    /// The role the method gives someone the provider puts in some groups: the highest of the
    /// roles those groups give, or null when none of them gives one. Capitals do not tell one
    /// group from another.
    /// </summary>
    public UserRole? RoleOf(IEnumerable<string> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var theirs = groups.Select(group => (group ?? "").Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        UserRole? highest = null;
        foreach (var given in GroupRoles.Where(each => theirs.Contains(each.Group)))
        {
            highest = highest is { } role && role > given.Role ? role : given.Role;
        }

        return highest;
    }

    /// <summary>Whether another method is this one in everything, the role of each group included.</summary>
    public bool Equals(SignInMethod? other) =>
        other is not null
        && Id == other.Id
        && Name == other.Name
        && Kind == other.Kind
        && IsEnabled == other.IsEnabled
        && OpenIdConnect == other.OpenIdConnect
        && ActiveDirectory == other.ActiveDirectory
        && WhoGetsIn == other.WhoGetsIn
        && GroupRoles.SequenceEqual(other.GroupRoles)
        && SessionHours == other.SessionHours
        && Secret == other.Secret
        && CreatedAt == other.CreatedAt
        && CreatedBy == other.CreatedBy
        && ChangedAt == other.ChangedAt
        && ChangedBy == other.ChangedBy;

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Id, Name, Kind, IsEnabled, WhoGetsIn, SessionHours, Secret);

    /// <summary>Checks that text can be the ID of a method.</summary>
    /// <exception cref="ArgumentException">The ID breaks the rule <see cref="Id"/> states.</exception>
    public static void CheckId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength || !IdPattern().IsMatch(id))
        {
            throw new ArgumentException(
                $"The ID '{id}' of a sign-in method must be 1 to {MaxIdLength} characters, start with a lower-case " +
                "letter, and contain only lower-case ASCII letters, digits, and underscores.");
        }
    }

    /// <summary>
    /// The method as it is kept: with the blanks around its name gone, what its kind needs as
    /// its kind keeps it, and nothing of groups unless it lets in those with a role.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The ID, the name, the name of the secret, who gets in, the role of a group, the hours,
    /// or what the kind needs breaks a rule.
    /// </exception>
    public SignInMethod Checked()
    {
        CheckId(Id);
        var name = (Name ?? "").Trim();
        if (name.Length is 0 or > MaxNameLength || name.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"The name of a sign-in method is 1 to {MaxNameLength} characters on one line. It is what people " +
                "read where they pick how to sign in, such as the name of the organisation.");
        }

        if (!Enum.IsDefined(Kind))
        {
            throw new ArgumentException($"There is no kind '{Kind}' of sign-in method.");
        }

        if (Kind == SignInMethodKind.OpenIdConnect && OpenIdConnect is null)
        {
            throw new ArgumentException("A sign-in method of the kind OpenIdConnect says where its provider is, and who it is to the provider.");
        }

        if (Kind == SignInMethodKind.ActiveDirectory && ActiveDirectory is null)
        {
            throw new ArgumentException("A sign-in method of the kind ActiveDirectory says where its directory is.");
        }

        if (!Enum.IsDefined(WhoGetsIn))
        {
            throw new ArgumentException(
                $"There is no '{WhoGetsIn}' among who a sign-in method lets in: {string.Join(", ", Enum.GetNames<WhoGetsIn>())}.");
        }

        if (SessionHours is < MinSessionHours or > MaxSessionHours)
        {
            throw new ArgumentException(
                $"Someone who came in through a sign-in method stays signed in for {MinSessionHours} to " +
                $"{MaxSessionHours} hours. {SessionHours} is not in that range.");
        }

        var secret = string.IsNullOrWhiteSpace(Secret) ? null : Secret.Trim();
        if (secret is not null)
        {
            SecretRules.CheckName(secret);
        }

        var byRole = WhoGetsIn == WhoGetsIn.ThoseWithARole;
        var openIdConnect = Kind == SignInMethodKind.OpenIdConnect ? OpenIdConnect!.Checked() : null;
        var activeDirectory = Kind == SignInMethodKind.ActiveDirectory ? ActiveDirectory!.Checked() : null;
        if (activeDirectory is { TakesWindowsSignIn: true } && secret is null)
        {
            throw new ArgumentException(
                $"A sign-in method that takes the Windows sign-in of a PC reads tickets with the key of the account " +
                $"'{activeDirectory.ServiceAccount}', so it names the secret that holds the password of that account.");
        }

        return this with
        {
            Name = name,

            // A directory is asked with what someone types, and with no secret of the deployment's, unless it reads tickets.
            Secret = activeDirectory is { TakesWindowsSignIn: false } ? null : secret,
            GroupRoles = byRole ? CheckedGroupRoles() : [],
            ActiveDirectory = activeDirectory,

            // Where the provider names someone's groups matters only to a method that gives roles for them.
            OpenIdConnect = openIdConnect is null
                ? null
                : openIdConnect with { GroupClaim = byRole ? openIdConnect.GroupClaim ?? OpenIdConnectSettings.DefaultGroupClaim : null },
        };
    }

    private GroupRole[] CheckedGroupRoles()
    {
        var given = (GroupRoles ?? []).Select(each => each with { Group = (each.Group ?? "").Trim() }).ToArray();
        if (given.Length is 0 or > MaxGroupRoles)
        {
            throw new ArgumentException(
                $"A sign-in method that lets in whoever the provider gives a role says which of the provider's groups " +
                $"gives which role: 1 to {MaxGroupRoles} of them. Until one does, nobody would get in.");
        }

        foreach (var each in given)
        {
            if (each.Group.Length is 0 or > GroupRole.MaxGroupLength || each.Group.Any(char.IsControl))
            {
                throw new ArgumentException(
                    $"A group that gives a role is named as the provider names it, in 1 to {GroupRole.MaxGroupLength} " +
                    "characters on one line.");
            }

            if (!Enum.IsDefined(each.Role))
            {
                throw new ArgumentException($"There is no role '{each.Role}' for the group '{each.Group}' to give.");
            }
        }

        var twice = given.GroupBy(each => each.Group, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1);
        if (twice is not null)
        {
            throw new ArgumentException(
                $"The group '{twice.Key}' is given a role more than once. A group gives one role, and capitals do not " +
                "tell one group from another.");
        }

        return given;
    }

    [GeneratedRegex(@"^[a-z][a-z0-9_]*\z")]
    private static partial Regex IdPattern();
}

/// <summary>The kinds of provider a <see cref="SignInMethod"/> can ask who someone is.</summary>
public enum SignInMethodKind
{
    /// <summary>
    /// A provider that speaks OpenID Connect, as Microsoft Entra ID, Okta, Google, Keycloak, and
    /// AD FS do: the browser is sent to the provider, which sends it back with proof of who
    /// signed in there.
    /// </summary>
    OpenIdConnect,

    /// <summary>
    /// An Active Directory domain on the organisation's own network. Someone types the name
    /// and the password they sign in to Windows with, and the deployment asks a domain
    /// controller whether they are right, over an encrypted connection, and which groups they
    /// are in. The password passes through the deployment and is never kept. Or nothing is
    /// typed: the browser of a PC that is signed in to the domain sends a ticket that says who
    /// is signed in there, which the deployment reads with the key of an account of its own.
    /// </summary>
    ActiveDirectory,
}

/// <summary>Who is let in through a <see cref="SignInMethod"/>, of those its provider says signed in there.</summary>
public enum WhoGetsIn
{
    /// <summary>
    /// Only someone an administrator added as a user who signs in with the method, with the
    /// role the administrator gave them. Anyone else the provider vouches for is told that
    /// nobody added them.
    /// </summary>
    ThoseAdded = 0,

    /// <summary>
    /// Everyone the provider signs in. Someone who comes for the first time is made a user
    /// then, as a <see cref="UserRole.Consumer"/>, and has another role once an administrator
    /// gives them one.
    /// </summary>
    Everyone = 1,

    /// <summary>
    /// Whoever the provider puts in a group that the method gives a role for, as
    /// <see cref="SignInMethod.GroupRoles"/> says. They are made a user the first time they
    /// come, and have the role their groups give each time they sign in, so who may do what
    /// is said at the provider and nowhere else. Someone in none of the groups is not let in,
    /// and stays the user they were when they were one.
    /// </summary>
    ThoseWithARole = 2,
}

/// <summary>A group at the provider of a <see cref="SignInMethod"/>, and the role it gives whoever is in it.</summary>
/// <param name="Group">
/// The group as the provider names it where it says which groups someone is in: a name, a
/// path, or an ID, or the name of a role the provider has of its own.
/// </param>
/// <param name="Role">The role someone in the group has in the deployment.</param>
public sealed record GroupRole(string Group, UserRole Role)
{
    /// <summary>The longest name of a group.</summary>
    public const int MaxGroupLength = 400;
}

/// <summary>What a <see cref="SignInMethod"/> needs to ask a provider that speaks OpenID Connect.</summary>
/// <remarks>
/// The provider says where its parts are, and which keys it signs with, at an address that
/// follows from <see cref="Authority"/>, so nothing else of it is kept.
/// </remarks>
public sealed partial record OpenIdConnectSettings
{
    /// <summary>The longest address of a provider.</summary>
    public const int MaxAuthorityLength = 400;

    /// <summary>The longest ID a provider gives a client, the longest name of a claim, and the longest list of scopes.</summary>
    public const int MaxTextLength = 200;

    /// <summary>The claim that is what the provider calls someone, when a method names no other.</summary>
    public const string DefaultNameClaim = "preferred_username";

    /// <summary>The claim that names the groups someone is in, when a method that gives roles for groups names no other.</summary>
    public const string DefaultGroupClaim = "groups";

    /// <summary>The scopes every provider is asked for: that it says who signed in, and what it calls them.</summary>
    public static IReadOnlyList<string> AlwaysAsked { get; } = ["openid", "profile", "email"];

    /// <summary>
    /// The address the provider is known by: what it calls its issuer, such as
    /// https://login.microsoftonline.com/{tenant}/v2.0 or https://sso.example.com/realms/main.
    /// It is an https address. A provider on the host's own machine can be asked over http,
    /// where nothing crosses the network.
    /// </summary>
    public required string Authority { get; init; }

    /// <summary>The ID the provider gave the deployment when it was registered there.</summary>
    public required string ClientId { get; init; }

    /// <summary>
    /// The claim that holds what the provider calls someone, by which a user is told the first
    /// time they come: a sign-in name, or an address.
    /// </summary>
    public string NameClaim { get; init; } = DefaultNameClaim;

    /// <summary>
    /// The claim that names the groups someone is in at the provider, or the roles the provider
    /// has given them, for a method that gives roles for them: <c>groups</c> at most providers,
    /// and <c>roles</c> for the roles of an application at Microsoft Entra ID. Null for a
    /// method that gives no roles for groups.
    /// </summary>
    public string? GroupClaim { get; init; }

    /// <summary>
    /// The scopes the provider is asked for besides <see cref="AlwaysAsked"/>, with a blank
    /// between them, or null when it is asked for no other: some providers say which groups
    /// someone is in only when asked for a scope such as <c>groups</c>.
    /// </summary>
    public string? Scopes { get; init; }

    /// <summary>Every scope the provider is asked for, with a blank between them.</summary>
    public string AllScopes => Scopes is null ? string.Join(' ', AlwaysAsked) : $"{string.Join(' ', AlwaysAsked)} {Scopes}";

    /// <summary>The settings as they are kept: without the blanks around each, and the address without a slash at its end.</summary>
    /// <exception cref="ArgumentException">One of them breaks a rule.</exception>
    public OpenIdConnectSettings Checked()
    {
        var authority = (Authority ?? "").Trim().TrimEnd('/');
        if (authority.Length > MaxAuthorityLength
            || !Uri.TryCreate(authority, UriKind.Absolute, out var address)
            || !(address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && address.IsLoopback))
            || address.UserInfo.Length > 0
            || address.Query.Length > 0
            || address.Fragment.Length > 0)
        {
            throw new ArgumentException(
                $"The address of the provider is '{Authority}'. It is the https address the provider is known by, " +
                "such as https://sso.example.com/realms/main, with nothing after its path. Only a provider on the " +
                "host's own machine is asked over http.");
        }

        var clientId = (ClientId ?? "").Trim();
        if (clientId.Length is 0 or > MaxTextLength || clientId.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"The client ID is 1 to {MaxTextLength} characters: the ID the provider gave this deployment when it " +
                "was registered there.");
        }

        var nameClaim = string.IsNullOrWhiteSpace(NameClaim) ? DefaultNameClaim : NameClaim.Trim();
        if (!IsClaim(nameClaim))
        {
            throw new ArgumentException(
                $"The claim that holds what the provider calls someone is one word of at most {MaxTextLength} " +
                $"characters, such as {DefaultNameClaim} or email.");
        }

        var groupClaim = string.IsNullOrWhiteSpace(GroupClaim) ? null : GroupClaim.Trim();
        if (groupClaim is not null && !IsClaim(groupClaim))
        {
            throw new ArgumentException(
                $"The claim that names someone's groups is one word of at most {MaxTextLength} characters, such as " +
                $"{DefaultGroupClaim} or roles.");
        }

        return new OpenIdConnectSettings
        {
            Authority = authority,
            ClientId = clientId,
            NameClaim = nameClaim,
            GroupClaim = groupClaim,
            Scopes = CheckedScopes(),
        };
    }

    private static bool IsClaim(string claim) =>
        claim.Length <= MaxTextLength && !claim.Any(character => char.IsControl(character) || char.IsWhiteSpace(character));

    /// <summary>The other scopes, each once and in the order they were given, without those that are always asked for.</summary>
    private string? CheckedScopes()
    {
        var scopes = (Scopes ?? "")
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal)
            .Where(scope => !AlwaysAsked.Contains(scope))
            .ToArray();
        var joined = string.Join(' ', scopes);
        if (joined.Length > MaxTextLength || scopes.Any(scope => !ScopePattern().IsMatch(scope)))
        {
            throw new ArgumentException(
                $"The other scopes to ask the provider for are words with a blank between them, such as groups, in at " +
                $"most {MaxTextLength} characters. A scope holds no blank, no quotation mark, and no backslash.");
        }

        return scopes.Length == 0 ? null : joined;
    }

    // What a scope can be made of, as OAuth 2.0 says: visible ASCII but for the quotation mark and the backslash.
    [GeneratedRegex(@"^[\x21\x23-\x5B\x5D-\x7E]+\z")]
    private static partial Regex ScopePattern();
}

/// <summary>What a <see cref="SignInMethod"/> needs to ask an Active Directory domain.</summary>
/// <remarks>
/// <para>
/// A domain controller is asked over LDAP, and never in the clear: a password is sent to it,
/// so the connection is encrypted before anything is said, and the controller's certificate
/// is checked before the password is sent. What the domain is called, and where its people
/// are kept, the controller says of itself.
/// </para>
/// <para>
/// The certificate of a domain controller is mostly issued by an authority of the
/// organisation's own, which the host knows nothing of. <see cref="TrustedCertificates"/>
/// says what vouches for the controller: that authority's certificate, or the controller's
/// own. They are certificates, which anyone may read, and never a private key.
/// </para>
/// <para>
/// There are two ways to sign in at a domain, and a method takes one or both. With
/// <see cref="TakesPassword"/> someone types the name and the password they have there. With
/// a <see cref="ServiceAccount"/> nobody types: a browser on a PC that is signed in to the
/// domain asks the domain for a ticket for the deployment and sends it, and the deployment
/// reads the ticket with the key of that account, which nothing but the domain and the
/// account's password give. The password of the account is a secret of the deployment's,
/// which the method names.
/// </para>
/// </remarks>
public sealed record ActiveDirectorySettings
{
    /// <summary>The longest name of a server.</summary>
    public const int MaxServerLength = 255;

    /// <summary>The most certificates a method can trust.</summary>
    public const int MaxTrustedCertificates = 10;

    /// <summary>The longest text that holds the trusted certificates.</summary>
    public const int MaxTrustedCertificatesLength = 100_000;

    /// <summary>The port a domain controller answers encrypted connections on.</summary>
    public const int LdapsPort = 636;

    /// <summary>The port a domain controller answers on before a connection is encrypted.</summary>
    public const int StartTlsPort = 389;

    /// <summary>
    /// The name or the address of a domain controller, or the name of the domain when that
    /// leads to its controllers, such as <c>dc1.contoso.local</c> or <c>contoso.local</c>. It
    /// is the name the controller's certificate is to be good for.
    /// </summary>
    public required string Server { get; init; }

    /// <summary>The port the controller is asked on, or null for the one its <see cref="Encryption"/> goes by.</summary>
    public int? Port { get; init; }

    /// <summary>How the connection is encrypted.</summary>
    public DirectoryEncryption Encryption { get; init; } = DirectoryEncryption.Ldaps;

    /// <summary>
    /// The certificates that vouch for the controller, as PEM text, or null when the host's own
    /// list of authorities does: the certificate of the authority that issued the controller's
    /// certificate, or the controller's certificate itself, which is then taken whatever name
    /// it is good for.
    /// </summary>
    public string? TrustedCertificates { get; init; }

    /// <summary>
    /// True for a method that takes the name and the password someone types. False for one
    /// that only signs in whoever is signed in to Windows.
    /// </summary>
    public bool TakesPassword { get; init; } = true;

    /// <summary>
    /// The account of the domain whose key reads the tickets browsers send, such as
    /// <c>svc-abcdw</c>, for a method that signs in whoever is signed in to Windows on a PC of
    /// the domain. Null for a method that does not. The domain is told that the deployment's
    /// address is a service of this account, and encrypts tickets for the address with the
    /// account's key. The account needs no rights of its own: it is also who the deployment
    /// asks the directory as, about the person a ticket is for.
    /// </summary>
    public string? ServiceAccount { get; init; }

    /// <summary>Whether the method signs in whoever is signed in to Windows on a PC of the domain, with nothing typed.</summary>
    public bool TakesWindowsSignIn => ServiceAccount is not null;

    /// <summary>The port the controller is asked on.</summary>
    public int PortToUse => Port ?? (Encryption == DirectoryEncryption.Ldaps ? LdapsPort : StartTlsPort);

    /// <summary>The certificates that vouch for the controller. None when the host's own list of authorities does.</summary>
    /// <exception cref="ArgumentException">The text holds something that is no certificate.</exception>
    public X509Certificate2Collection ReadTrustedCertificates()
    {
        var certificates = new X509Certificate2Collection();
        if (!string.IsNullOrWhiteSpace(TrustedCertificates))
        {
            try
            {
                certificates.ImportFromPem(TrustedCertificates);
            }
            catch (CryptographicException unreadable)
            {
                throw new ArgumentException($"The certificates to trust cannot be read as PEM text. {unreadable.Message}");
            }
        }

        return certificates;
    }

    /// <summary>The settings as they are kept: without the blanks around the server, and the certificates as PEM text and nothing else.</summary>
    /// <exception cref="ArgumentException">One of them breaks a rule.</exception>
    public ActiveDirectorySettings Checked()
    {
        var server = (Server ?? "").Trim();
        if (server.Length is 0 or > MaxServerLength || Uri.CheckHostName(server) == UriHostNameType.Unknown)
        {
            throw new ArgumentException(
                $"The server of the directory is '{Server}'. It is the name or the address of a domain controller, or " +
                "the name of the domain, such as dc1.contoso.local, with no port and nothing else.");
        }

        if (!Enum.IsDefined(Encryption))
        {
            throw new ArgumentException(
                $"There is no '{Encryption}' among the ways a connection to a directory is encrypted: " +
                $"{string.Join(", ", Enum.GetNames<DirectoryEncryption>())}.");
        }

        if (Port is < 1 or > 65535)
        {
            throw new ArgumentException($"The port of the directory is 1 to 65535. {Port} is not a port.");
        }

        var serviceAccount = string.IsNullOrWhiteSpace(ServiceAccount) ? null : ServiceAccount.Trim();
        if (serviceAccount is not null && !DirectoryName.IsAskedAbout(serviceAccount))
        {
            throw new ArgumentException(
                $"The account that reads tickets is '{ServiceAccount}'. It is the name of an account of the domain, " +
                @"such as svc-abcdw, with its domain or without, as in svc-abcdw@contoso.local or CONTOSO\svc-abcdw.");
        }

        if (!TakesPassword && serviceAccount is null)
        {
            throw new ArgumentException(
                "A sign-in method of the kind ActiveDirectory takes a name and a password that are typed, the Windows " +
                "sign-in of a PC, or both. This one takes neither, so nobody could sign in with it.");
        }

        return new ActiveDirectorySettings
        {
            Server = server,
            Port = Port == (Encryption == DirectoryEncryption.Ldaps ? LdapsPort : StartTlsPort) ? null : Port,
            Encryption = Encryption,
            TrustedCertificates = CheckedCertificates(),
            TakesPassword = TakesPassword,
            ServiceAccount = serviceAccount,
        };
    }

    private string? CheckedCertificates()
    {
        var text = (TrustedCertificates ?? "").Trim();
        if (text.Length == 0)
        {
            return null;
        }

        // A key is what a certificate is the public half of. It is nobody's to paste here, and is not kept.
        if (text.Length > MaxTrustedCertificatesLength || text.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                text.Length > MaxTrustedCertificatesLength
                    ? $"The certificates to trust are at most {MaxTrustedCertificatesLength} characters of PEM text."
                    : "The certificates to trust hold a private key. Give the certificates alone: a key is not to leave " +
                      "where it is kept, and is not kept here.");
        }

        var read = (this with { TrustedCertificates = text }).ReadTrustedCertificates();
        try
        {
            if (read.Count is 0 or > MaxTrustedCertificates)
            {
                throw new ArgumentException(
                    $"The certificates to trust are 1 to {MaxTrustedCertificates} certificates as PEM text, each between " +
                    "-----BEGIN CERTIFICATE----- and -----END CERTIFICATE-----.");
            }

            return string.Join('\n', read.Select(certificate => certificate.ExportCertificatePem()));
        }
        finally
        {
            foreach (var certificate in read)
            {
                certificate.Dispose();
            }
        }
    }
}

/// <summary>How the connection to a directory is encrypted. It is never left in the clear.</summary>
public enum DirectoryEncryption
{
    /// <summary>Encrypted from the first byte, on the port a directory has for that: LDAPS, port 636.</summary>
    Ldaps,

    /// <summary>Begun in the clear on the directory's usual port, 389, and encrypted before anything else is said: StartTLS.</summary>
    StartTls,
}
