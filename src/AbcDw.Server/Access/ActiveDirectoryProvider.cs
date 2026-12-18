using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace AbcDw.Server;

/// <summary>
/// Asks an Active Directory domain who someone is: whether a name and a password that were
/// typed are theirs, or who the ticket is for that their browser sent, which ID the directory
/// knows them by for good, what it calls them, and, for a method that gives roles for groups,
/// which of those groups they are in.
/// </summary>
/// <remarks>
/// <para>
/// The name and the password are shown to a domain controller, over a connection that is
/// encrypted and whose certificate was checked, by saying who is asking as that person: the
/// controller takes them or does not. Nothing else is asked with the password, and it is kept
/// nowhere: not in the database, not in the log. A password that is empty is never shown to a
/// controller, which would take the name with no password for nobody in particular and say yes.
/// </para>
/// <para>
/// Once the controller has taken them, it is asked as them: who it takes them for, their own
/// entry, and the groups the method gives a role for. Someone is in a group when the
/// controller counts it among theirs, which it does for a group they are in through another
/// group, and for the one group every account has from the start. Only what the method names
/// is looked for, so someone in a thousand groups costs no more than someone in one.
/// </para>
/// <para>
/// A name is taken as it is typed when it says its domain, as <c>ana@contoso.local</c> and
/// <c>CONTOSO\ana</c> do, and as an account of the controller's own domain when it does not.
/// A controller would take someone by other names too: by where their entry is, by an ID of
/// it, and by their account written in characters it takes for others. None of those is
/// shown to it: <see cref="DirectoryName"/> says which names are, so that wrong passwords
/// can be counted by name.
/// </para>
/// <para>
/// Someone who is signed in to Windows types nothing: their browser sends a ticket, which
/// <see cref="WindowsTickets"/> reads with the password of the method's service account. The
/// ticket says who it is for by an ID of the domain's and names their groups. The directory is
/// then asked, as the service account, for the entry of that ID: the same ID for good that
/// someone who types has, so that they are one user whichever way they came, and whether the
/// account is still allowed to sign in, which a ticket made out earlier does not say.
/// </para>
/// </remarks>
/// <param name="tickets">What reads the tickets browsers send.</param>
/// <param name="timeProvider">What tells the time.</param>
/// <param name="logger">Where what goes wrong is written.</param>
internal sealed partial class ActiveDirectoryProvider(WindowsTickets tickets, TimeProvider timeProvider, ILogger<ActiveDirectoryProvider> logger)
{
    /// <summary>How long a directory is given to answer everything one sign-in asks of it.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>The longest password that is shown to a directory.</summary>
    public const int MaxPasswordLength = 256;

    /// <summary>
    /// What a directory says of itself now, and what certificate it presents: for whoever sets
    /// a method up, to see that the server is a domain controller and whether its certificate
    /// is trusted. Nothing is shown to the directory but the question, unless the method has
    /// an account that reads tickets: over a connection whose certificate is trusted, the
    /// directory is then also asked as that account what it has of it.
    /// </summary>
    /// <param name="settings">Where the directory is.</param>
    /// <param name="servicePassword">The password of the account that reads tickets, when the method has one and the deployment has its secret.</param>
    /// <param name="cancellationToken">Cancels the asking.</param>
    /// <exception cref="ProviderException">The directory did not answer, or what answered is no directory.</exception>
    public async Task<DirectoryTrial> AskAsync(ActiveDirectorySettings settings, SqlSecret? servicePassword, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            DirectoryTrial trial;
            await using (var directory = await LdapConnection.OpenAsync(settings, mustBeTrusted: false, timeout.Token))
            {
                var (domain, _, controller) = await DescribeAsync(directory, timeout.Token);
                trial = new DirectoryTrial(domain, controller, CertificateOf(directory.Certificate), directory.WhyNotTrusted);
            }

            // A password is shown only to a directory that something vouches for.
            return settings.ServiceAccount is { } account && servicePassword is not null && trial.WhyNotTrusted is null
                ? trial with { Service = await AskAboutServiceAsync(settings, account, servicePassword, timeout.Token) }
                : trial;
        }
        catch (LdapException unanswered)
        {
            unanswered.UntrustedCertificate?.Dispose();
            throw new ProviderException(ProviderProblem.Unreachable, unanswered.Message, unanswered);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ProviderException(
                ProviderProblem.Unreachable, $"The directory at {settings.Server}:{settings.PortToUse} did not answer within {Timeout.TotalSeconds:0} seconds.");
        }
    }

    /// <summary>
    /// Shows a name and a password to the directory of a method, and says who they are of
    /// when the directory takes them.
    /// </summary>
    /// <param name="method">The method, which says where its directory is and which groups give a role.</param>
    /// <param name="typedName">The name as it was typed.</param>
    /// <param name="password">The password as it was typed.</param>
    /// <param name="cancellationToken">Cancels the asking.</param>
    /// <returns>Who they are, or why the directory does not vouch for them.</returns>
    /// <exception cref="ProviderException">
    /// The directory did not answer, its certificate is not trusted, or it took the name and
    /// the password and then did not say who they are of.
    /// </exception>
    public async Task<DirectoryAnswer> CheckAsync(
        SignInMethod method, string? typedName, SqlSecret password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(password);
        var settings = method.ActiveDirectory
            ?? throw new InvalidOperationException($"Sign-in method '{method.Id}' is of the kind {method.Kind}, which has no directory to ask.");

        // What no directory is asked about: a name that is no account name or is written in a way that is not
        // counted, no password, or more of one than a directory keeps.
        var name = (typedName ?? "").Trim();
        var secret = password.Reveal();
        if (!DirectoryName.IsAskedAbout(name) || secret.Length is 0 or > MaxPasswordLength || secret.Contains('\0'))
        {
            return new DirectoryAnswer(null, DirectoryRefusal.WrongNameOrPassword, WasAsked: false);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            await using var directory = await LdapConnection.OpenAsync(settings, mustBeTrusted: true, timeout.Token);
            var (domain, people, _) = await DescribeAsync(directory, timeout.Token);

            // A name that says its domain is shown as it is. One that does not is an account of this domain.
            var shownAs = name.Contains('@') || name.Contains('\\') ? name : $"{name}@{domain}";
            var taken = await directory.BindAsync(shownAs, password, timeout.Token);
            if (taken.Code == LdapConnection.InvalidCredentials)
            {
                return new DirectoryAnswer(null, RefusalOf(taken.Message));
            }

            if (taken.Code != 0)
            {
                throw new ProviderException(
                    ProviderProblem.Refused, $"The directory did not say whether the name and the password are right (result {taken.Code}). {taken.Message}".TrimEnd());
            }

            // Who the directory takes them for, whichever way they wrote their name.
            var account = AccountOf(await directory.WhoAmIAsync(timeout.Token));
            if (account.Length == 0)
            {
                // Taken for nobody in particular: a directory that says yes to that has vouched for nobody.
                return new DirectoryAnswer(null, DirectoryRefusal.WrongNameOrPassword);
            }

            var found = await directory.SearchAsync(
                people,
                wholeSubtree: true,
                LdapFilter.All(
                    LdapFilter.Equal("objectCategory", "person"),
                    LdapFilter.Equal("objectClass", "user"),
                    LdapFilter.Equal("sAMAccountName", account)),
                ["objectGUID", "sAMAccountName"],
                timeout.Token);
            if (found is not [var entry] || entry.Values("objectGUID") is not [{ Length: 16 } id] || entry.Text("sAMAccountName") is not { Length: > 0 } called)
            {
                throw new ProviderException(
                    ProviderProblem.Refused,
                    $"The directory took the name and the password, and has {found.Count} entries of a person with the account name '{account}' where it is to have one.");
            }

            IReadOnlyList<string>? groups = null;
            if (method.WhoGetsIn == WhoGetsIn.ThoseWithARole)
            {
                // Every group the directory counts among theirs, by the ID a group is known by for good.
                var own = await directory.SearchAsync(
                    entry.Name, wholeSubtree: false, LdapFilter.Present("objectClass"), ["tokenGroups"], timeout.Token);
                var theirs = own.SelectMany(each => each.Values("tokenGroups")).Select(Convert.ToHexString).ToHashSet();
                groups = await GroupsOfAsync(directory, method, people, theirs, timeout.Token);
            }

            return new DirectoryAnswer(new ProvenIdentity(new Guid(id).ToString("D"), called, groups), null);
        }
        catch (LdapException unanswered)
        {
            // A directory that answered and refused is there. One that did not answer, or is not to be trusted, is not.
            unanswered.UntrustedCertificate?.Dispose();
            throw new ProviderException(
                unanswered.ResultCode is null ? ProviderProblem.Unreachable : ProviderProblem.Refused, unanswered.Message, unanswered);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ProviderException(
                ProviderProblem.Unreachable, $"The directory at {settings.Server}:{settings.PortToUse} did not answer within {Timeout.TotalSeconds:0} seconds.");
        }
    }

    /// <summary>
    /// Says who the ticket is for that a browser sent for someone who is signed in to Windows.
    /// </summary>
    /// <param name="method">The method, which says where its directory is, which account reads tickets, and which groups give a role.</param>
    /// <param name="servicePassword">The password of that account.</param>
    /// <param name="token">What the browser sent.</param>
    /// <param name="cancellationToken">Cancels the asking.</param>
    /// <returns>Who they are, or why the directory does not vouch for them, and what the browser is to be sent back.</returns>
    /// <exception cref="WindowsTicketException">What the browser sent is no ticket, or is not taken.</exception>
    /// <exception cref="ProviderException">
    /// The directory did not answer, its certificate is not trusted, or it does not take the
    /// account that reads tickets.
    /// </exception>
    public async Task<TicketAnswer> CheckTicketAsync(
        SignInMethod method, SqlSecret servicePassword, ReadOnlyMemory<byte> token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(servicePassword);
        var settings = method.ActiveDirectory
            ?? throw new InvalidOperationException($"Sign-in method '{method.Id}' is of the kind {method.Kind}, which has no directory to ask.");
        var serviceAccount = settings.ServiceAccount
            ?? throw new InvalidOperationException($"Sign-in method '{method.Id}' has no account that reads tickets.");

        // What is no ticket of a domain is told before a directory is asked anything.
        var cover = WindowsTickets.CoverOf(token);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            await using var directory = await LdapConnection.OpenAsync(settings, mustBeTrusted: true, timeout.Token);
            var (domain, people, _) = await DescribeAsync(directory, timeout.Token);

            // The directory is asked as the account that reads tickets, and says how it writes the account's names,
            // which the key that opens a ticket is made of.
            var service = await SignInAsServiceAsync(directory, serviceAccount, domain, people, servicePassword, timeout.Token)
                ?? throw new ProviderException(
                    ProviderProblem.Refused,
                    $"The directory does not take the account '{serviceAccount}' that reads tickets with the password the secret " +
                    $"'{method.Secret}' holds: the secret does not hold the password the account has now, or the account is disabled " +
                    "or held back there.");
            var ticket = await tickets.ReadAsync(token, cover, service.Name, service.KeyName, domain.ToUpperInvariant(), servicePassword);

            // Whose ID that is. A computer has one too, and is no person.
            var found = await directory.SearchAsync(
                people,
                wholeSubtree: true,
                LdapFilter.All(
                    LdapFilter.Equal("objectCategory", "person"),
                    LdapFilter.Equal("objectClass", "user"),
                    LdapFilter.Equal("objectSid", SidBytes(ticket.UserSid))),
                ["objectGUID", "sAMAccountName", "userAccountControl", "accountExpires"],
                timeout.Token);
            if (found.Count == 0)
            {
                logger.LogInformation(
                    "The ticket of '{Account}' was read for the method '{Method}', and the directory has no person of the ID {Sid}.",
                    ticket.Account,
                    method.Id,
                    ticket.UserSid);
                return new TicketAnswer(null, DirectoryRefusal.NotInTheDirectory, ticket.Answer);
            }

            if (found is not [var entry] || entry.Values("objectGUID") is not [{ Length: 16 } id] || entry.Text("sAMAccountName") is not { Length: > 0 } called)
            {
                throw new ProviderException(
                    ProviderProblem.Refused,
                    $"The directory has {found.Count} entries of a person with the ID {ticket.UserSid} where it is to have one.");
            }

            // A ticket is good for hours after it was made out. Whether the account may still sign in, the directory
            // says now: one that was disabled since, or has run out, is not let in on a ticket from before.
            if ((int.TryParse(entry.Text("userAccountControl"), out var flags) && (flags & AccountIsDisabled) != 0)
                || HasRunOut(entry.Text("accountExpires"), timeProvider.GetUtcNow()))
            {
                return new TicketAnswer(null, DirectoryRefusal.NotAllowedToSignIn, ticket.Answer);
            }

            var groups = method.WhoGetsIn == WhoGetsIn.ThoseWithARole
                ? await GroupsOfAsync(
                    directory, method, people, ticket.GroupSids.Select(each => Convert.ToHexString(SidBytes(each))).ToHashSet(), timeout.Token)
                : null;
            return new TicketAnswer(new ProvenIdentity(new Guid(id).ToString("D"), called, groups), null, ticket.Answer);
        }
        catch (LdapException unanswered)
        {
            unanswered.UntrustedCertificate?.Dispose();
            throw new ProviderException(
                unanswered.ResultCode is null ? ProviderProblem.Unreachable : ProviderProblem.Refused, unanswered.Message, unanswered);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ProviderException(
                ProviderProblem.Unreachable, $"The directory at {settings.Server}:{settings.PortToUse} did not answer within {Timeout.TotalSeconds:0} seconds.");
        }
    }

    /// <summary>
    /// What a directory has of the account that reads tickets: whether it takes the account
    /// with its password, which services it has the account registered for, and whether the
    /// account says that it takes tickets encrypted the newer way.
    /// </summary>
    private static async Task<ServiceAccountTrial> AskAboutServiceAsync(
        ActiveDirectorySettings settings, string serviceAccount, SqlSecret password, CancellationToken cancellationToken)
    {
        await using var directory = await LdapConnection.OpenAsync(settings, mustBeTrusted: true, cancellationToken);
        var (domain, people, _) = await DescribeAsync(directory, cancellationToken);
        var service = await SignInAsServiceAsync(directory, serviceAccount, domain, people, password, cancellationToken);
        return service is null
            ? new ServiceAccountTrial(serviceAccount, IsTaken: false, [], TakesAes: false)
            : new ServiceAccountTrial(service.Name, IsTaken: true, service.Services, service.TakesAes);
    }

    /// <summary>
    /// Asks a directory as the account that reads tickets, and answers with what the directory
    /// has of the account, or null when the directory does not take the account with the
    /// password.
    /// </summary>
    /// <exception cref="ProviderException">The directory did not say whether it takes the account, or what it has of it.</exception>
    private static async Task<ServiceAccount?> SignInAsServiceAsync(
        LdapConnection directory, string serviceAccount, string domain, string people, SqlSecret password, CancellationToken cancellationToken)
    {
        // A directory takes a name with no password for nobody in particular, and would say yes.
        if (password.Reveal().Length == 0)
        {
            return null;
        }

        var shownAs = serviceAccount.Contains('@') || serviceAccount.Contains('\\') ? serviceAccount : $"{serviceAccount}@{domain}";
        var taken = await directory.BindAsync(shownAs, password, cancellationToken);
        if (taken.Code == LdapConnection.InvalidCredentials)
        {
            return null;
        }

        if (taken.Code != 0)
        {
            throw new ProviderException(
                ProviderProblem.Refused,
                $"The directory did not say whether it takes the account '{serviceAccount}' that reads tickets (result {taken.Code}). {taken.Message}".TrimEnd());
        }

        var account = AccountOf(await directory.WhoAmIAsync(cancellationToken));
        if (account.Length == 0)
        {
            return null;
        }

        var found = await directory.SearchAsync(
            people,
            wholeSubtree: true,
            LdapFilter.All(LdapFilter.Equal("objectClass", "user"), LdapFilter.Equal("sAMAccountName", account)),
            ["sAMAccountName", "userPrincipalName", "servicePrincipalName", "msDS-SupportedEncryptionTypes"],
            cancellationToken);
        if (found is not [var entry])
        {
            throw new ProviderException(
                ProviderProblem.Refused,
                $"The directory took the account '{serviceAccount}' that reads tickets, and has {found.Count} entries of the account name '{account}' where it is to have one.");
        }

        // A domain makes the key of an account's tickets of its password and of a name: what stands before the @ of
        // the name the account signs in with, when it has such a name, with no stroke in it, and its account name
        // otherwise. The two are mostly the same, and are not for an account that was given a name like a service's.
        var name = entry.Text("sAMAccountName") ?? account;
        var signsInAs = entry.Text("userPrincipalName");
        var keyName = signsInAs is not null && signsInAs.LastIndexOf('@') is > 0 and var at ? signsInAs[..at].Replace("/", "") : name;
        return new ServiceAccount(
            name,
            keyName,
            entry.Values("servicePrincipalName").Select(System.Text.Encoding.UTF8.GetString).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            int.TryParse(entry.Text("msDS-SupportedEncryptionTypes"), out var encryption) && (encryption & AesEncryption) != 0);
    }

    /// <summary>The account that reads tickets, as a directory has it.</summary>
    /// <param name="Name">Its account name.</param>
    /// <param name="KeyName">The name the key of its tickets is made of, besides its password.</param>
    /// <param name="Services">The services the directory has it registered for.</param>
    /// <param name="TakesAes">Whether it says that it takes tickets encrypted with AES.</param>
    private sealed record ServiceAccount(string Name, string KeyName, IReadOnlyList<string> Services, bool TakesAes);

    /// <summary>
    /// Whether an account has run out, as a directory says when one does: in a count of ten
    /// millionths of a second since 1601, where nothing and the largest number stand for never.
    /// </summary>
    private static bool HasRunOut(string? accountExpires, DateTimeOffset now) =>
        long.TryParse(accountExpires, out var at)
        && at is > 0 and < long.MaxValue
        && at <= now.ToFileTime();

    /// <summary>
    /// The groups the method gives a role for that someone is in, each as the method names it.
    /// A group counts when the directory counts it among theirs, however they came to be in it.
    /// </summary>
    /// <param name="directory">The directory, asked as someone it has taken.</param>
    /// <param name="method">The method, which names the groups.</param>
    /// <param name="people">The name the directory's people and groups are found under.</param>
    /// <param name="theirs">The IDs of every group that is counted among theirs, each as the bytes a directory keeps one in, written in hexadecimal.</param>
    /// <param name="cancellationToken">Cancels the asking.</param>
    private async Task<IReadOnlyList<string>> GroupsOfAsync(
        LdapConnection directory, SignInMethod method, string people, IReadOnlySet<string> theirs, CancellationToken cancellationToken)
    {
        // The groups the method names, looked up by name. One that is named by where it is in the directory is read there.
        var named = method.GroupRoles.Select(each => each.Group).ToArray();
        var byWhere = named.Where(each => each.Contains('=')).ToArray();
        var byName = named.Except(byWhere).ToLookup(DirectoryName.AccountOf, StringComparer.OrdinalIgnoreCase);
        var inThem = new List<string>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (byName.Count > 0)
        {
            var groups = await directory.SearchAsync(
                people,
                wholeSubtree: true,
                LdapFilter.All(
                    LdapFilter.Equal("objectClass", "group"),
                    LdapFilter.Any(byName.Select(each => LdapFilter.Equal("sAMAccountName", each.Key)).ToArray())),
                ["sAMAccountName", "objectSid"],
                cancellationToken);
            foreach (var group in groups)
            {
                var asNamed = byName[group.Text("sAMAccountName") ?? ""].ToArray();
                known.UnionWith(asNamed);
                if (group.Values("objectSid") is [var sid] && theirs.Contains(Convert.ToHexString(sid)))
                {
                    inThem.AddRange(asNamed);
                }
            }
        }

        foreach (var where in byWhere)
        {
            try
            {
                var group = await directory.SearchAsync(where, wholeSubtree: false, LdapFilter.Equal("objectClass", "group"), ["objectSid"], cancellationToken);
                if (group is not [var one])
                {
                    continue;
                }

                known.Add(where);
                if (one.Values("objectSid") is [var sid] && theirs.Contains(Convert.ToHexString(sid)))
                {
                    inThem.Add(where);
                }
            }
            catch (LdapException none) when (none.ResultCode is LdapConnection.NoSuchObject or LdapConnection.InvalidDnSyntax)
            {
                // Nothing of that name: said below, with the others the directory does not have.
            }
        }

        // A group that is written otherwise than the directory names it gives nobody a role, and looks like
        // someone who is in none: so it is said, for whoever set the method up.
        var missing = named.Except(known, StringComparer.OrdinalIgnoreCase).ToArray();
        if (missing.Length > 0)
        {
            logger.LogWarning(
                "The directory of the method '{Method}' has no group named {Groups}, which the method gives a role for. " +
                "A group is named by its account name, or by where it is in the directory.",
                method.Id,
                string.Join(", ", missing.Select(each => $"'{each}'")));
        }

        return inThem;
    }

    /// <summary>What a directory calls its domain, the name its people are found under, and what the controller that answers calls itself.</summary>
    private static async Task<(string Domain, string People, string? Controller)> DescribeAsync(
        LdapConnection directory, CancellationToken cancellationToken)
    {
        var itself = await directory.SearchAsync(
            "", wholeSubtree: false, LdapFilter.Present("objectClass"), ["defaultNamingContext", "dnsHostName"], cancellationToken) is [var only]
            ? only
            : throw new LdapException("What answered is no directory: it says nothing of itself.");
        var people = itself.Text("defaultNamingContext");
        var domain = string.Join(
            '.',
            (people ?? "").Split(',')
                .Select(part => part.Trim())
                .Where(part => part.StartsWith("DC=", StringComparison.OrdinalIgnoreCase))
                .Select(part => part[3..]));
        return string.IsNullOrEmpty(people) || domain.Length == 0
            ? throw new LdapException(
                "What answered is no domain controller of an Active Directory: it does not say which domain it keeps.")
            : (domain.ToLowerInvariant(), people, itself.Text("dnsHostName"));
    }

    /// <summary>
    /// The account in what a directory says of who is asking: <c>ana</c> of <c>u:CONTOSO\ana</c>,
    /// and nothing of the nothing it says of nobody in particular.
    /// </summary>
    private static string AccountOf(string whoIsAsking) =>
        DirectoryName.AccountOf(whoIsAsking.StartsWith("u:", StringComparison.OrdinalIgnoreCase) ? whoIsAsking[2..] : whoIsAsking);

    /// <summary>
    /// Why an Active Directory did not take a name and a password, as the number in its answer
    /// says. Most of the numbers are said only of a password that was right.
    /// </summary>
    private static DirectoryRefusal RefusalOf(string message) =>
        ReasonPattern().Match(message) is { Success: true } reason
            ? reason.Groups[1].Value.ToLowerInvariant() switch
            {
                // The password has run out, or is to be changed before it is used.
                "532" or "773" => DirectoryRefusal.PasswordMustChange,

                // The account is disabled, has run out, or may not sign in at this hour or from here.
                "533" or "701" or "530" or "531" => DirectoryRefusal.NotAllowedToSignIn,

                // The name or the password is wrong, or the account is held back: which of them is not said on.
                _ => DirectoryRefusal.WrongNameOrPassword,
            }
            : DirectoryRefusal.WrongNameOrPassword;

    /// <summary>
    /// An ID of a domain as the bytes a directory keeps it in, of the text it is written as,
    /// such as S-1-5-21-1-2-3-1104.
    /// </summary>
    /// <exception cref="FormatException">The text is no such ID.</exception>
    internal static byte[] SidBytes(string sid)
    {
        var parts = sid.Split('-');
        if (parts.Length is < 3 or > 18 || parts[0] != "S" || !byte.TryParse(parts[1], out var revision) || !ulong.TryParse(parts[2], out var authority))
        {
            throw new FormatException($"'{sid}' is no ID of a domain.");
        }

        var bytes = new byte[8 + (4 * (parts.Length - 3))];
        bytes[0] = revision;
        bytes[1] = (byte)(parts.Length - 3);
        for (var at = 0; at < 6; at++)
        {
            bytes[2 + at] = (byte)(authority >> (8 * (5 - at)));
        }

        for (var at = 3; at < parts.Length; at++)
        {
            if (!uint.TryParse(parts[at], out var part))
            {
                throw new FormatException($"'{sid}' is no ID of a domain.");
            }

            BitConverter.TryWriteBytes(bytes.AsSpan(8 + (4 * (at - 3))), part);
        }

        return bytes;
    }

    /// <summary>The flag of an account that the directory does not let sign in.</summary>
    private const int AccountIsDisabled = 0x2;

    /// <summary>The flags of an account that takes tickets encrypted with AES, with keys of 128 or 256 bits.</summary>
    private const int AesEncryption = 0x18;

    private static DirectoryCertificate CertificateOf(X509Certificate2 certificate) => new(
        certificate.Subject,
        certificate.Issuer,
        new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero),
        certificate.GetCertHashString(HashAlgorithmName.SHA256),
        certificate.ExportCertificatePem());

    [GeneratedRegex(@"\bdata\s+([0-9a-fA-F]+)\b")]
    private static partial Regex ReasonPattern();
}

/// <summary>What a directory answered to a name and a password.</summary>
/// <param name="Identity">Who they are of, or null when the directory does not vouch for them.</param>
/// <param name="Refusal">Why it does not, or null when it does.</param>
/// <param name="WasAsked">
/// False when the directory was not asked at all, because what was typed is nothing a
/// directory is asked about: no password, say. It then counts for nothing at the directory.
/// </param>
internal sealed record DirectoryAnswer(ProvenIdentity? Identity, DirectoryRefusal? Refusal, bool WasAsked = true);

/// <summary>What came of the ticket a browser sent for someone who is signed in to Windows.</summary>
/// <param name="Identity">Who the ticket is for, or null when the directory does not vouch for them.</param>
/// <param name="Refusal">Why it does not, or null when it does.</param>
/// <param name="ToBrowser">What a browser that asked the host to prove it read the ticket is sent back, or null for one that did not ask.</param>
internal sealed record TicketAnswer(ProvenIdentity? Identity, DirectoryRefusal? Refusal, byte[]? ToBrowser);

/// <summary>Why a directory does not vouch for whoever typed a name and a password, or whoever a ticket is for.</summary>
internal enum DirectoryRefusal
{
    /// <summary>The name or the password is not right, or the account is held back after too many wrong ones. Which, is not said.</summary>
    WrongNameOrPassword,

    /// <summary>The password is right, and has run out or has to be changed before it is used anywhere.</summary>
    PasswordMustChange,

    /// <summary>The password is right, and the directory does not let the account sign in: it is disabled, has run out, or may not sign in now or from here.</summary>
    NotAllowedToSignIn,

    /// <summary>A ticket is for someone the directory has no person for: someone of another domain, or a computer.</summary>
    NotInTheDirectory,
}

/// <summary>What a directory said of itself when it was asked just now.</summary>
/// <param name="Domain">The domain it keeps, such as <c>contoso.local</c>.</param>
/// <param name="DomainController">What the controller that answered calls itself, when it says.</param>
/// <param name="Certificate">The certificate it presented.</param>
/// <param name="WhyNotTrusted">Why nothing vouches for that certificate, or null when something does.</param>
/// <param name="Service">
/// What it has of the account that reads tickets, for a method that has one. Null when the
/// method has none, the deployment does not have the account's secret, or nothing vouches for
/// the certificate, so that no password was shown.
/// </param>
internal sealed record DirectoryTrial(
    string Domain, string? DomainController, DirectoryCertificate Certificate, string? WhyNotTrusted, ServiceAccountTrial? Service = null);

/// <summary>What a directory has of the account that reads the tickets browsers send.</summary>
/// <param name="Account">The account, as the directory writes its name when it takes it, and as the method names it otherwise.</param>
/// <param name="IsTaken">Whether the directory takes the account with the password the method's secret holds.</param>
/// <param name="Services">The services the directory has the account registered for, such as <c>HTTP/abcdw.contoso.local</c>.</param>
/// <param name="TakesAes">
/// Whether the account says that it takes tickets encrypted with AES. One that does not say so
/// gets them as the domain is set to give them, which can be the older way that is not taken.
/// </param>
internal sealed record ServiceAccountTrial(string Account, bool IsTaken, IReadOnlyList<string> Services, bool TakesAes);

/// <summary>A certificate a directory presented, as much of it as whoever sets a method up has to see.</summary>
/// <param name="Subject">Whose certificate it is.</param>
/// <param name="Issuer">Which authority issued it.</param>
/// <param name="ExpiresAt">Until when it is good.</param>
/// <param name="Sha256">Its SHA-256 fingerprint, by which it is told from any other.</param>
/// <param name="Pem">The certificate as PEM text, which a method can be told to trust.</param>
internal sealed record DirectoryCertificate(string Subject, string Issuer, DateTimeOffset ExpiresAt, string Sha256, string Pem);
