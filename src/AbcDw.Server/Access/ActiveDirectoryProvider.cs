using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace AbcDw.Server;

/// <summary>
/// Asks an Active Directory domain who someone is: whether a name and a password that were
/// typed are theirs, which ID the directory knows them by for good, what it calls them, and,
/// for a method that gives roles for groups, which of those groups they are in.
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
/// </remarks>
internal sealed partial class ActiveDirectoryProvider(ILogger<ActiveDirectoryProvider> logger)
{
    /// <summary>How long a directory is given to answer everything one sign-in asks of it.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>The longest password that is shown to a directory.</summary>
    public const int MaxPasswordLength = 256;

    /// <summary>
    /// What a directory says of itself now, and what certificate it presents: for whoever sets
    /// a method up, to see that the server is a domain controller and whether its certificate
    /// is trusted. Nothing is shown to the directory but the question.
    /// </summary>
    /// <exception cref="ProviderException">The directory did not answer, or what answered is no directory.</exception>
    public async Task<DirectoryTrial> AskAsync(ActiveDirectorySettings settings, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            await using var directory = await LdapConnection.OpenAsync(settings, mustBeTrusted: false, timeout.Token);
            var (domain, _, controller) = await DescribeAsync(directory, timeout.Token);
            return new DirectoryTrial(domain, controller, CertificateOf(directory.Certificate), directory.WhyNotTrusted);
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

            var groups = method.WhoGetsIn == WhoGetsIn.ThoseWithARole
                ? await GroupsOfAsync(directory, method, people, entry.Name, timeout.Token)
                : null;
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
    /// The groups the method gives a role for that someone is in, each as the method names it.
    /// A group counts when the directory counts it among theirs, however they came to be in it.
    /// </summary>
    private async Task<IReadOnlyList<string>> GroupsOfAsync(
        LdapConnection directory, SignInMethod method, string people, string entryName, CancellationToken cancellationToken)
    {
        // Every group the directory counts among theirs, by the ID a group is known by for good.
        var own = await directory.SearchAsync(entryName, wholeSubtree: false, LdapFilter.Present("objectClass"), ["tokenGroups"], cancellationToken);
        var theirs = own.SelectMany(entry => entry.Values("tokenGroups")).Select(Convert.ToHexString).ToHashSet();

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

/// <summary>Why a directory does not vouch for whoever typed a name and a password.</summary>
internal enum DirectoryRefusal
{
    /// <summary>The name or the password is not right, or the account is held back after too many wrong ones. Which, is not said.</summary>
    WrongNameOrPassword,

    /// <summary>The password is right, and has run out or has to be changed before it is used anywhere.</summary>
    PasswordMustChange,

    /// <summary>The password is right, and the directory does not let the account sign in: it is disabled, has run out, or may not sign in now or from here.</summary>
    NotAllowedToSignIn,
}

/// <summary>What a directory said of itself when it was asked just now.</summary>
/// <param name="Domain">The domain it keeps, such as <c>contoso.local</c>.</param>
/// <param name="DomainController">What the controller that answered calls itself, when it says.</param>
/// <param name="Certificate">The certificate it presented.</param>
/// <param name="WhyNotTrusted">Why nothing vouches for that certificate, or null when something does.</param>
internal sealed record DirectoryTrial(string Domain, string? DomainController, DirectoryCertificate Certificate, string? WhyNotTrusted);

/// <summary>A certificate a directory presented, as much of it as whoever sets a method up has to see.</summary>
/// <param name="Subject">Whose certificate it is.</param>
/// <param name="Issuer">Which authority issued it.</param>
/// <param name="ExpiresAt">Until when it is good.</param>
/// <param name="Sha256">Its SHA-256 fingerprint, by which it is told from any other.</param>
/// <param name="Pem">The certificate as PEM text, which a method can be told to trust.</param>
internal sealed record DirectoryCertificate(string Subject, string Issuer, DateTimeOffset ExpiresAt, string Sha256, string Pem);
