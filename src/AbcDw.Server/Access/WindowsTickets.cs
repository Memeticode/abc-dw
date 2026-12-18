using System.Formats.Asn1;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Kerberos.NET;
using Kerberos.NET.Crypto;
using Kerberos.NET.Entities;
using Kerberos.NET.Entities.Pac;

namespace AbcDw.Server;

/// <summary>
/// Reads the ticket a browser sends for someone who is signed in to Windows at an Active
/// Directory domain, and says who the ticket is for.
/// </summary>
/// <remarks>
/// <para>
/// A PC that is signed in to a domain has the domain's word for who is signed in. When its
/// browser is asked to, it has the domain make out a ticket for one service, here the address
/// of the deployment, and sends that. The domain encrypts the ticket with the key of the
/// account the service is registered for, so that only that account reads it. What reads it
/// here is the password of that account, which is all the key is made of. A ticket the
/// password opens is the domain's word, to this service and no other: it names whoever it is
/// for by the ID the domain has for them, with the groups the domain counts among theirs,
/// under a signature that is checked with the same key.
/// </para>
/// <para>
/// A ticket is taken once: shown again, it is someone else showing it. It is taken while it is
/// in date, by a clock within <see cref="ClockSkew"/> of the domain's. It is taken when it is
/// for a web service, and encrypted the newer of the two ways a domain has (AES): the key of
/// the older way (RC4) is easier to find by trying, so an account that still gets such tickets
/// is set to the newer way before it is used here. What a browser sends that is no ticket of
/// a domain is not taken at all. That is what Windows falls back on where it cannot get a
/// ticket (NTLM), which only a computer of the domain could check.
/// </para>
/// <para>
/// The tickets and their encryption are read by Kerberos.NET, a library of the .NET
/// Foundation, with nothing of the operating system: a host reads a ticket the same way on
/// Windows and on Linux, whether or not it is part of the domain.
/// </para>
/// </remarks>
/// <param name="clock">What tells the time.</param>
internal sealed class WindowsTickets(TimeProvider clock)
{
    /// <summary>The most bytes of what a browser sends that are looked at.</summary>
    public const int MaxTokenBytes = 64 * 1024;

    /// <summary>How far the clock of the host may be from the clock of the domain.</summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);

    /// <summary>How many tickets that were shown are remembered at most, each for as long as it could be shown again.</summary>
    private const int MaxRemembered = 100_000;

    private const string KerberosMechanism = "1.2.840.113554.1.2.2";

    private readonly Dictionary<string, DateTimeOffset> _shown = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private DateTimeOffset _forgetAt;

    /// <summary>
    /// What a ticket says on its outside, which anyone can read and anyone could have written:
    /// the domain it claims to be of and the service it is for. Enough to tell what is no
    /// ticket before anything is asked of a directory.
    /// </summary>
    /// <exception cref="WindowsTicketException">What was sent is no ticket of a domain.</exception>
    public static WindowsTicketCover CoverOf(ReadOnlyMemory<byte> token)
    {
        if (token.Length is 0 or > MaxTokenBytes)
        {
            throw new WindowsTicketException(
                WindowsTicketProblem.NotATicket, $"What the browser sent is {token.Length} bytes, which is no ticket.");
        }

        if (IsNtlm(token.Span))
        {
            throw new WindowsTicketException(WindowsTicketProblem.NotKerberos, NtlmSaid);
        }

        try
        {
            var sent = MessageParser.ParseContext(token);
            string? asked = null;
            KrbApReq? request = null;
            switch (sent)
            {
                case KerberosContextToken kerberos:
                    request = kerberos.KrbApReq;
                    break;

                // As browsers send it: an offer of ways to say who one is, with the first of them begun.
                case NegotiateContextToken negotiate when negotiate.Token.InitialToken is { MechToken: { } begun } offer:
                    if (IsNtlm(begun.Span))
                    {
                        throw new WindowsTicketException(WindowsTicketProblem.NotKerberos, NtlmSaid);
                    }

                    asked = offer.MechTypes is [var first, ..] ? first.Value : null;
                    request = MessageParser.ParseContext(begun) is KerberosContextToken within ? within.KrbApReq : null;
                    break;
            }

            return request is { Ticket: { Realm.Length: > 0, SName.Name.Length: > 0, EncryptedPart: not null } ticket }
                ? new WindowsTicketCover(ticket.Realm, ticket.SName.Name, ticket.EncryptedPart.EType, asked)
                : throw new WindowsTicketException(
                    WindowsTicketProblem.NotKerberos, "What the browser sent is no ticket of a domain, and no other way of saying who someone is is taken.");
        }
        catch (NotSupportedException)
        {
            throw new WindowsTicketException(WindowsTicketProblem.NotKerberos, NtlmSaid);
        }
        catch (Exception unreadable) when (unreadable is not WindowsTicketException)
        {
            // Whatever a parser makes of bytes that anyone could have sent.
            throw new WindowsTicketException(
                WindowsTicketProblem.NotATicket, $"What the browser sent cannot be read as a ticket. {Shown(unreadable.Message)}");
        }
    }

    /// <summary>Reads a ticket with the password of the account its service is registered for.</summary>
    /// <param name="token">What the browser sent.</param>
    /// <param name="cover">What the ticket says on its outside.</param>
    /// <param name="account">The account, as the directory calls it, for what is said when the ticket is not taken.</param>
    /// <param name="keyName">
    /// The name the account's key is made of besides its password, to the letter and in the
    /// capitals the directory has it in: a domain makes the key of both. It is what stands
    /// before the @ of the name the account signs in with, when it has such a name, and its
    /// account name otherwise.
    /// </param>
    /// <param name="realm">The domain the account is of, in capitals, as a domain names itself where tickets are concerned.</param>
    /// <param name="password">The password of the account.</param>
    /// <returns>Who the ticket is for.</returns>
    /// <exception cref="WindowsTicketException">The ticket is not opened by the password, is not good, or was shown before.</exception>
    public async Task<WindowsTicket> ReadAsync(
        ReadOnlyMemory<byte> token, WindowsTicketCover cover, string account, string keyName, string realm, SqlSecret password)
    {
        ArgumentNullException.ThrowIfNull(cover);
        ArgumentNullException.ThrowIfNull(password);
        if (!cover.Realm.Equals(realm, StringComparison.OrdinalIgnoreCase))
        {
            throw new WindowsTicketException(
                WindowsTicketProblem.NotGood, $"The ticket is of the domain {Shown(cover.Realm)}, and the directory keeps {realm}.");
        }

        if (cover.Service.Length < 2 || !cover.Service[0].Equals("HTTP", StringComparison.OrdinalIgnoreCase))
        {
            throw new WindowsTicketException(
                WindowsTicketProblem.NotGood,
                $"The ticket is for the service '{Shown(string.Join('/', cover.Service))}', which is no web service: one is named HTTP/ and an address.");
        }

        if (!IsTaken(cover.Encryption))
        {
            // Never opened: the key of the older way would be made of the password with nothing added.
            throw new WindowsTicketException(
                WindowsTicketProblem.NotGood,
                $"The ticket is encrypted as {cover.Encryption}, and only AES is taken. Set the account '{account}' to take tickets " +
                "encrypted with AES (in Active Directory Users and Computers: \"This account supports Kerberos AES 256 bit encryption\"), " +
                "and set its password again so that the domain has the key for it.");
        }

        // The key is made of the password and of what the domain adds to it: its own name and the account's.
        var key = new KerberosKey(password.Reveal(), salt: $"{realm}{keyName}");
        var validator = new KerberosValidator(key, ticketCache: Unremembered.Instance)
        {
            // Whether it was shown before is told below, by who showed it and when, which is what cannot be shown twice.
            ValidateAfterDecrypt = ValidationActions.All & ~ValidationActions.Replay,
            Now = clock.GetUtcNow,
        };

        DecryptedKrbApReq read;
        PacLogonInfo who;
        try
        {
            read = await validator.Validate(token);

            // What the domain says of whoever the ticket is for: from the ticket itself, which the domain wrote, and
            // never from what came with it, which whoever sent it wrote.
            var signed = (read.Ticket.AuthorizationData ?? [])
                .Where(each => each.Type == AuthorizationDataType.AdIfRelevant)
                .SelectMany(each => each.DecodeAdIfRelevant())
                .FirstOrDefault(each => each.Type == AuthorizationDataType.AdWin2kPac)
                ?? throw new WindowsTicketException(
                    WindowsTicketProblem.NotGood,
                    "The ticket does not say who it is for by the ID the domain has for them, as a ticket of an Active Directory does.");
            var certificate = new PrivilegedAttributeCertificate(signed, SignatureMode.Server);
            if (!certificate.HasRequiredFields || certificate.LogonInfo is null)
            {
                throw new WindowsTicketException(
                    WindowsTicketProblem.NotGood, "The ticket says too little of who it is for to tell them from anyone else.");
            }

            try
            {
                validator.Validate(certificate, read.SName);
            }
            catch (Exception unsigned) when (unsigned is SecurityException or CryptographicException or InvalidOperationException)
            {
                throw new WindowsTicketException(
                    WindowsTicketProblem.NotGood, $"What the ticket says of who it is for is not signed for this service ({Shown(unsigned.Message)}).");
            }

            who = certificate.LogonInfo;
        }
        catch (KerberosValidationException outOfDate)
        {
            throw new WindowsTicketException(
                WindowsTicketProblem.NotGood,
                $"The ticket is not good now: {Shown(outOfDate.Message)} The clock of the host is to be within {ClockSkew.TotalMinutes:0} minutes of the domain's.");
        }
        catch (Exception unopened) when (unopened is SecurityException or CryptographicException or InvalidOperationException)
        {
            throw new WindowsTicketException(
                WindowsTicketProblem.NotOpened,
                $"The password of the account '{account}' does not open the ticket ({Shown(unopened.Message)}). Either the secret does not " +
                "hold the password the account has now, or the address people use is registered as a service of another account, or " +
                "the account was given another name since its password was last set, which is put right by setting the password again.");
        }
        catch (Exception unreadable) when (unreadable is not WindowsTicketException)
        {
            throw new WindowsTicketException(
                WindowsTicketProblem.NotATicket, $"What the browser sent cannot be read as a ticket. {Shown(unreadable.Message)}");
        }

        if (!read.Ticket.CRealm.Equals(realm, StringComparison.OrdinalIgnoreCase))
        {
            throw new WindowsTicketException(
                WindowsTicketProblem.NotGood,
                $"The ticket is for someone of the domain {Shown(read.Ticket.CRealm)}, and the directory keeps {realm}: people of another domain are not found there.");
        }

        if (!IsTaken(read.Ticket.Key.EType))
        {
            throw new WindowsTicketException(
                WindowsTicketProblem.NotGood, $"What came with the ticket is encrypted as {read.Ticket.Key.EType}, and only AES is taken.");
        }

        Remember(read);

        // A group counts when the domain has it switched on for them, and not when it is there only to keep them out of something.
        var groups = who.GroupSids
            .Concat(who.ExtraSids)
            .Concat(who.ResourceGroups)
            .Where(each => each.Attributes.HasFlag(SidAttributes.SE_GROUP_ENABLED) && !each.Attributes.HasFlag(SidAttributes.SE_GROUP_USE_FOR_DENY_ONLY))
            .Select(each => each.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new WindowsTicket(
            who.UserSid.Value,
            groups,
            read.Ticket.CName.FullyQualifiedName,
            read.Ticket.CRealm,
            read.SName.FullyQualifiedName,
            read.Options.HasFlag(ApOptions.MutualRequired) ? AnswerTo(read, cover) : null);
    }

    /// <summary>
    /// Remembers that a ticket was shown, by who showed it and at which moment by their own
    /// clock, which no two showings share. It could be shown again only while that moment is
    /// near enough to now, so that is for how long it is remembered.
    /// </summary>
    private void Remember(DecryptedKrbApReq read)
    {
        var shown = read.Authenticator;
        var showing = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{shown.CRealm}\n{shown.CName.FullyQualifiedName}\n{shown.CTime.UtcTicks}\n{shown.CuSec}\n{shown.SequenceNumber}")));
        var now = clock.GetUtcNow();
        lock (_gate)
        {
            if (_shown.TryGetValue(showing, out var until) && until > now)
            {
                throw new WindowsTicketException(WindowsTicketProblem.NotGood, "The ticket was shown before, and a ticket is taken once.");
            }

            // What can no longer be shown again is forgotten, now and then, and at once when there is no more room.
            if (now >= _forgetAt || _shown.Count >= MaxRemembered)
            {
                foreach (var old in _shown.Where(each => each.Value <= now).Select(each => each.Key).ToArray())
                {
                    _shown.Remove(old);
                }

                _forgetAt = now + ClockSkew;
                if (_shown.Count >= MaxRemembered)
                {
                    throw new WindowsTicketException(
                        WindowsTicketProblem.NotGood,
                        $"More than {MaxRemembered} tickets were shown within {2 * ClockSkew.TotalMinutes:0} minutes, which is more than are remembered.");
                }
            }

            _shown[showing] = now + ClockSkew + ClockSkew;
        }
    }

    /// <summary>
    /// What the browser is sent back to prove that the host could read the ticket, which a
    /// browser that asked for the proof waits for: wrapped as the ticket was.
    /// </summary>
    private static byte[] AnswerTo(DecryptedKrbApReq read, WindowsTicketCover cover)
    {
        // As a Kerberos message is framed: the mechanism, two bytes that say it is an answer, and the answer.
        var mechanism = new AsnWriter(AsnEncodingRules.DER);
        mechanism.WriteObjectIdentifier(KerberosMechanism);
        byte[] content = [.. mechanism.Encode(), 0x02, 0x00, .. read.CreateResponseMessage().EncodeApplication().Span];
        byte[] length = content.Length < 0x80
            ? [(byte)content.Length]
            : content.Length < 0x100 ? [0x81, (byte)content.Length] : [0x82, (byte)(content.Length >> 8), (byte)content.Length];
        byte[] framed = [0x60, .. length, .. content];
        if (cover.AskedWith is null)
        {
            return framed;
        }

        // As an offer of ways is answered: that it is done, in which way, and what that way answers.
        var answer = new AsnWriter(AsnEncodingRules.DER);
        using (answer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1)))
        using (answer.PushSequence())
        {
            using (answer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
            {
                answer.WriteEnumeratedValue(Negotiated.Done);
            }

            using (answer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1)))
            {
                answer.WriteObjectIdentifier(cover.AskedWith);
            }

            using (answer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 2)))
            {
                answer.WriteOctetString(framed);
            }
        }

        return answer.Encode();
    }

    private const string NtlmSaid =
        "The browser answered the older way Windows has of saying who someone is (NTLM), which is not taken. It does that when it " +
        "cannot get a ticket: the address people use is not registered as a service of the account that reads tickets, or is " +
        "registered for more than one account, or the PC is not signed in to the domain or cannot reach it.";

    private static bool IsNtlm(ReadOnlySpan<byte> sent) => sent.StartsWith("NTLMSSP\0"u8);

    private static bool IsTaken(EncryptionType encryption) => encryption
        is EncryptionType.AES256_CTS_HMAC_SHA1_96
        or EncryptionType.AES128_CTS_HMAC_SHA1_96
        or EncryptionType.AES256_CTS_HMAC_SHA384_192
        or EncryptionType.AES128_CTS_HMAC_SHA256_128;

    // What came from outside, or what a library says of it, and is written to the log: one line of it, and not all
    // of what someone chose to send.
    private static string Shown(string sent) => new(sent.Where(character => !char.IsControl(character)).Take(200).ToArray());

    private enum Negotiated
    {
        Done = 0,
    }

    /// <summary>
    /// The library's own memory of shown tickets, which is not asked: it goes by a number that
    /// two showings can share. What was shown is remembered here.
    /// </summary>
    private sealed class Unremembered : ITicketReplayValidator
    {
        public static readonly Unremembered Instance = new();

        public Task<bool> Add(TicketCacheEntry entry) => Task.FromResult(true);

        public Task<bool> Contains(TicketCacheEntry entry) => Task.FromResult(false);
    }
}

/// <summary>What a ticket says on its outside, before it is opened.</summary>
/// <param name="Realm">The domain it claims to be of.</param>
/// <param name="Service">The service it is for, in its parts: <c>HTTP</c> and an address.</param>
/// <param name="Encryption">How it is encrypted.</param>
/// <param name="AskedWith">
/// The first of the ways the browser offered to say who someone is, when it sent an offer, as
/// browsers do. Null for a ticket that came bare.
/// </param>
internal sealed record WindowsTicketCover(string Realm, string[] Service, EncryptionType Encryption, string? AskedWith);

/// <summary>Who a ticket is for, as the domain that made it out says.</summary>
/// <param name="UserSid">The ID the domain has for them, which stays theirs when they are renamed: S-1-5-21- and four numbers.</param>
/// <param name="GroupSids">The IDs of the groups the domain counts among theirs, groups in groups included.</param>
/// <param name="Account">What the domain calls them.</param>
/// <param name="Realm">The domain.</param>
/// <param name="Service">The service the ticket is for.</param>
/// <param name="Answer">What is sent back to a browser that asked the host to prove it read the ticket, or null for one that did not.</param>
internal sealed record WindowsTicket(
    string UserSid, IReadOnlyList<string> GroupSids, string Account, string Realm, string Service, byte[]? Answer);

/// <summary>Why what a browser sent says nothing of who is signed in to Windows.</summary>
internal enum WindowsTicketProblem
{
    /// <summary>It cannot be read as a ticket at all.</summary>
    NotATicket,

    /// <summary>It is another way of saying who someone is, which Windows falls back on where it cannot get a ticket.</summary>
    NotKerberos,

    /// <summary>The password of the account does not open it.</summary>
    NotOpened,

    /// <summary>It is a ticket, and is not taken: out of date, shown before, for another service or domain, or encrypted the old way.</summary>
    NotGood,
}

/// <summary>
/// What a browser sent was not taken as a ticket. The message is for the host's log and for
/// whoever sets a sign-in method up, not for whoever tried to sign in. It holds what was read
/// of the bytes as one line of text, and nothing else that came with them.
/// </summary>
internal sealed class WindowsTicketException(WindowsTicketProblem problem, string message) : Exception(message)
{
    /// <summary>Why not.</summary>
    public WindowsTicketProblem Problem { get; } = problem;
}
