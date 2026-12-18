using System.Formats.Asn1;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace AbcDw.Server;

/// <summary>
/// A connection to a directory that speaks LDAP, encrypted before anything is said on it. It
/// does the few things signing in against an Active Directory takes, and nothing else of LDAP:
/// it says who is asking with a name and a password, asks who the directory takes them for,
/// and reads entries that match a filter.
/// </summary>
/// <remarks>
/// <para>
/// The connection is encrypted from its first byte, or right after it is opened, as
/// <see cref="DirectoryEncryption"/> says, and never used in the clear: a password goes over
/// it. The certificate the directory presents is checked before anything else is said. With no
/// certificates given, it is to be one the host trusts, good for the name the directory was
/// asked by. With certificates given, it is to be one of them, or issued by one of them and
/// good for that name.
/// </para>
/// <para>
/// What is sent and read is written and parsed here, with the encoding classes of .NET, so
/// that a host asks a directory the same way on every operating system and with nothing
/// installed beside it. A filter is made of its parts and never of text, so what someone
/// typed is only ever a value in it. A message longer than <see cref="MaxMessageBytes"/> is
/// not read, a search that answers with more than <see cref="MaxEntries"/> entries is given
/// up, and so is a connection over which more than <see cref="MaxConnectionBytes"/> came: a
/// directory that sends without end fills no memory.
/// </para>
/// </remarks>
internal sealed class LdapConnection : IAsyncDisposable
{
    /// <summary>The longest message that is read from a directory.</summary>
    public const int MaxMessageBytes = 8 * 1024 * 1024;

    /// <summary>The most that is read from a directory over one connection: many times what everything a sign-in asks comes to.</summary>
    public const int MaxConnectionBytes = 2 * MaxMessageBytes;

    /// <summary>The most entries one search is read for.</summary>
    public const int MaxEntries = 2000;

    /// <summary>The result that says a name and a password were not taken.</summary>
    public const int InvalidCredentials = 49;

    /// <summary>The results that say there is no entry of a name, or that the name is none.</summary>
    public const int NoSuchObject = 32;
    public const int InvalidDnSyntax = 34;

    private const string StartTlsOperation = "1.3.6.1.4.1.1466.20037";
    private const string WhoAmIOperation = "1.3.6.1.4.1.4203.1.11.3";

    private static readonly Asn1Tag BindRequest = new(TagClass.Application, 0);
    private static readonly Asn1Tag BindResponse = new(TagClass.Application, 1);
    private static readonly Asn1Tag UnbindRequest = new(TagClass.Application, 2);
    private static readonly Asn1Tag SearchRequest = new(TagClass.Application, 3);
    private static readonly Asn1Tag SearchEntry = new(TagClass.Application, 4);
    private static readonly Asn1Tag SearchDone = new(TagClass.Application, 5);
    private static readonly Asn1Tag SearchReference = new(TagClass.Application, 19);
    private static readonly Asn1Tag ExtendedRequest = new(TagClass.Application, 23);
    private static readonly Asn1Tag ExtendedResponse = new(TagClass.Application, 24);

    private readonly TcpClient _tcp;
    private readonly Stream _stream;
    private readonly Allowance _allowance;
    private int _lastId;

    private LdapConnection(TcpClient tcp, Stream stream, Allowance allowance, int lastId, X509Certificate2 certificate, string? whyNotTrusted)
    {
        _tcp = tcp;
        _stream = stream;
        _allowance = allowance;
        _lastId = lastId;
        Certificate = certificate;
        WhyNotTrusted = whyNotTrusted;
    }

    /// <summary>The certificate the directory presented.</summary>
    public X509Certificate2 Certificate { get; }

    /// <summary>
    /// Why nothing vouches for the certificate the directory presented, or null when something
    /// does. Only a connection that was opened to look at a directory has one that is not trusted.
    /// </summary>
    public string? WhyNotTrusted { get; }

    /// <summary>Opens a connection to a directory and encrypts it.</summary>
    /// <param name="settings">Where the directory is, how the connection is encrypted, and what vouches for its certificate.</param>
    /// <param name="mustBeTrusted">
    /// True for a connection that anything secret is said on: it is not opened to a directory
    /// whose certificate nothing vouches for. False to look at a directory and say what it
    /// presented, which sends nothing that is to stay secret.
    /// </param>
    /// <param name="cancellationToken">Cancels the opening.</param>
    /// <exception cref="LdapException">The directory did not answer, or its certificate is not trusted.</exception>
    public static async Task<LdapConnection> OpenAsync(
        ActiveDirectorySettings settings, bool mustBeTrusted, CancellationToken cancellationToken)
    {
        var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(settings.Server, settings.PortToUse, cancellationToken);
            Stream plain = tcp.GetStream();
            var allowance = new Allowance();
            var lastId = 0;
            if (settings.Encryption == DirectoryEncryption.StartTls)
            {
                // Asked in the clear to go on encrypted: nothing else is said before it is.
                lastId = 1;
                await SendAsync(plain, lastId, writer => WriteExtended(writer, StartTlsOperation), cancellationToken);
                var answer = ReadExtended(await ReadAnswerAsync(plain, lastId, allowance, cancellationToken));
                if (answer.Result.Code != 0)
                {
                    throw new LdapException(
                        $"The directory does not encrypt a connection that was begun in the clear (result {answer.Result.Code}). " +
                        $"{answer.Result.Message}".TrimEnd());
                }
            }

            using var trusted = new Trusted(settings.ReadTrustedCertificates());
            X509Certificate2? presented = null;
            string? whyNot = null;
            var encrypted = new SslStream(plain, leaveInnerStreamOpen: false);
            try
            {
                await encrypted.AuthenticateAsClientAsync(
                    new SslClientAuthenticationOptions
                    {
                        TargetHost = settings.Server,
                        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                        RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
                        {
                            if (certificate is null)
                            {
                                whyNot = "the directory presented no certificate";
                                return false;
                            }

                            presented = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
                            whyNot = Distrust(presented, chain, errors, trusted.Certificates, settings.Server);
                            return whyNot is null || !mustBeTrusted;
                        },
                    },
                    cancellationToken);
            }
            catch (AuthenticationException refused)
            {
                await encrypted.DisposeAsync();
                var certificate = presented;
                presented = null;
                throw new LdapException(
                    whyNot is null
                        ? $"The connection to the directory could not be encrypted. {refused.Message}"
                        : $"The certificate of the directory is not trusted: {whyNot}.",
                    refused)
                {
                    UntrustedCertificate = certificate,
                };
            }

            return new LdapConnection(tcp, encrypted, allowance, lastId, presented!, whyNot);
        }
        catch (Exception unanswered) when (unanswered is SocketException or IOException or EndOfStreamException or AsnContentException)
        {
            tcp.Dispose();
            throw new LdapException($"The directory at {settings.Server}:{settings.PortToUse} did not answer. {unanswered.Message}", unanswered);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Says who is asking, with a name and a password, and answers with what the directory
    /// said to that: result 0 when it took them. A password that is empty is never sent: a
    /// directory takes a name with no password for nobody in particular, and says yes.
    /// </summary>
    /// <exception cref="ArgumentException">The password is empty.</exception>
    /// <exception cref="LdapException">The directory did not answer.</exception>
    public async Task<LdapResult> BindAsync(string name, SqlSecret password, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(password);
        var secret = Encoding.UTF8.GetBytes(password.Reveal());
        if (secret.Length == 0)
        {
            throw new ArgumentException("A directory is not asked about a name with an empty password.");
        }

        try
        {
            var id = ++_lastId;
            await SendAsync(
                id,
                writer =>
                {
                    using (writer.PushSequence(BindRequest))
                    {
                        writer.WriteInteger(3);
                        writer.WriteOctetString(Encoding.UTF8.GetBytes(name));

                        // The simple way of saying who one is: the password, which is why the connection is encrypted.
                        writer.WriteOctetString(secret, new Asn1Tag(TagClass.ContextSpecific, 0));
                    }
                },
                cancellationToken);
            var answer = await ReadAnswerAsync(id, cancellationToken);
            return ReadResult(answer.ReadSequence(BindResponse));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }

    /// <summary>
    /// Who the directory takes whoever is asking for, in its own words, such as
    /// <c>u:CONTOSO\ana</c>, or empty when nobody said who they are.
    /// </summary>
    /// <exception cref="LdapException">The directory did not answer, or does not say.</exception>
    public async Task<string> WhoAmIAsync(CancellationToken cancellationToken)
    {
        var id = ++_lastId;
        await SendAsync(id, writer => WriteExtended(writer, WhoAmIOperation), cancellationToken);
        var answer = ReadExtended(await ReadAnswerAsync(id, cancellationToken));
        return answer.Result.Code == 0
            ? Encoding.UTF8.GetString(answer.Value ?? [])
            : throw new LdapException($"The directory does not say who is asking (result {answer.Result.Code}). {answer.Result.Message}".TrimEnd())
            {
                ResultCode = answer.Result.Code,
            };
    }

    /// <summary>Reads the entries under a name that match a filter, each with the attributes that were asked for.</summary>
    /// <param name="baseName">The name of the entry to look under, or empty for what the directory says of itself.</param>
    /// <param name="wholeSubtree">True to look at everything under the entry, false to look at the entry alone.</param>
    /// <param name="filter">What an entry is to match.</param>
    /// <param name="attributes">The attributes to read of each.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    /// <exception cref="LdapException">The directory did not answer, or refused the search: <see cref="LdapException.ResultCode"/> says how.</exception>
    public async Task<IReadOnlyList<LdapEntry>> SearchAsync(
        string baseName, bool wholeSubtree, LdapFilter filter, IReadOnlyList<string> attributes, CancellationToken cancellationToken)
    {
        var id = ++_lastId;
        await SendAsync(
            id,
            writer =>
            {
                using (writer.PushSequence(SearchRequest))
                {
                    writer.WriteOctetString(Encoding.UTF8.GetBytes(baseName));
                    writer.WriteEnumeratedValue(wholeSubtree ? Scope.WholeSubtree : Scope.BaseObject);
                    writer.WriteEnumeratedValue(Aliases.NeverFollowed);
                    writer.WriteInteger(0);
                    writer.WriteInteger(0);
                    writer.WriteBoolean(false);
                    filter.Write(writer);
                    using (writer.PushSequence())
                    {
                        foreach (var attribute in attributes)
                        {
                            writer.WriteOctetString(Encoding.UTF8.GetBytes(attribute));
                        }
                    }
                }
            },
            cancellationToken);

        var entries = new List<LdapEntry>();
        while (true)
        {
            var answer = await ReadAnswerAsync(id, cancellationToken);
            var tag = answer.PeekTag();
            if (tag.HasSameClassAndValue(SearchEntry))
            {
                if (entries.Count == MaxEntries)
                {
                    throw new LdapException($"The directory answered a search with more than {MaxEntries} entries.");
                }

                entries.Add(ReadEntry(answer.ReadSequence(SearchEntry)));
            }
            else if (tag.HasSameClassAndValue(SearchDone))
            {
                var result = ReadResult(answer.ReadSequence(SearchDone));
                return result.Code == 0
                    ? entries
                    : throw new LdapException($"The directory refused a search (result {result.Code}). {result.Message}".TrimEnd())
                    {
                        ResultCode = result.Code,
                    };
            }
            else if (!tag.HasSameClassAndValue(SearchReference))
            {
                throw new LdapException("The directory answered a search with something that is no answer to one.");
            }

            // What the directory says is kept elsewhere is not looked for there.
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            // Said out of courtesy, to a directory that may have gone already.
            using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await SendAsync(++_lastId, writer => writer.WriteNull(UnbindRequest), soon.Token);
        }
        catch (Exception gone) when (gone is LdapException or OperationCanceledException or ObjectDisposedException)
        {
        }

        await _stream.DisposeAsync();
        _tcp.Dispose();
        Certificate.Dispose();
    }

    // What is sent.

    private Task SendAsync(int id, Action<AsnWriter> write, CancellationToken cancellationToken) =>
        SendAsync(_stream, id, write, cancellationToken);

    private static async Task SendAsync(Stream stream, int id, Action<AsnWriter> write, CancellationToken cancellationToken)
    {
        var writer = new AsnWriter(AsnEncodingRules.BER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(id);
            write(writer);
        }

        var message = writer.Encode();
        try
        {
            await stream.WriteAsync(message, cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }
        catch (Exception unsent) when (unsent is IOException or SocketException or ObjectDisposedException)
        {
            throw new LdapException($"The directory stopped answering. {unsent.Message}", unsent);
        }
        finally
        {
            // A message can hold a password.
            CryptographicOperations.ZeroMemory(message);
            writer.Reset();
        }
    }

    private static void WriteExtended(AsnWriter writer, string operation)
    {
        using (writer.PushSequence(ExtendedRequest))
        {
            writer.WriteOctetString(Encoding.ASCII.GetBytes(operation), new Asn1Tag(TagClass.ContextSpecific, 0));
        }
    }

    // What is read.

    private Task<AsnReader> ReadAnswerAsync(int id, CancellationToken cancellationToken) =>
        ReadAnswerAsync(_stream, id, _allowance, cancellationToken);

    /// <summary>Reads the next answer to a request, past anything the directory says unasked.</summary>
    private static async Task<AsnReader> ReadAnswerAsync(Stream stream, int id, Allowance allowance, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                var message = new AsnReader(await ReadMessageAsync(stream, allowance, cancellationToken), AsnEncodingRules.BER).ReadSequence();
                if (!message.TryReadInt32(out var answered))
                {
                    throw new LdapException("The directory sent something that is no LDAP message.");
                }

                if (answered == id)
                {
                    return new AsnReader(message.ReadEncodedValue(), AsnEncodingRules.BER);
                }
            }
        }
        catch (Exception unread) when (unread is IOException or SocketException or EndOfStreamException or ObjectDisposedException)
        {
            throw new LdapException($"The directory stopped answering. {unread.Message}", unread);
        }
        catch (AsnContentException unreadable)
        {
            throw new LdapException($"The directory sent something that is no LDAP message. {unreadable.Message}", unreadable);
        }
    }

    /// <summary>Reads one message, which says how long it is before it says anything else.</summary>
    private static async Task<byte[]> ReadMessageAsync(Stream stream, Allowance allowance, CancellationToken cancellationToken)
    {
        var start = new byte[2];
        await stream.ReadExactlyAsync(start, cancellationToken);
        if (start[0] != 0x30)
        {
            throw new LdapException("The directory sent something that is no LDAP message.");
        }

        var lengthBytes = Array.Empty<byte>();
        int length = start[1];
        if (length >= 0x80)
        {
            // The length is in the bytes that follow, and this byte says how many of them there are.
            var count = length & 0x7F;
            if (count is 0 or > 4)
            {
                throw new LdapException("The directory sent a message that does not say how long it is.");
            }

            lengthBytes = new byte[count];
            await stream.ReadExactlyAsync(lengthBytes, cancellationToken);
            length = lengthBytes.Aggregate(0, (sum, each) => checked((sum << 8) | each));
        }

        if (length is < 0 or > MaxMessageBytes)
        {
            throw new LdapException($"The directory sent a message of {length} bytes, which is more than is read from one.");
        }

        if (length > allowance.BytesLeft)
        {
            throw new LdapException($"The directory sent more than {MaxConnectionBytes} bytes over one connection, which is more than is read from one.");
        }

        allowance.BytesLeft -= length;

        var message = new byte[2 + lengthBytes.Length + length];
        start.CopyTo(message, 0);
        lengthBytes.CopyTo(message, 2);
        await stream.ReadExactlyAsync(message.AsMemory(2 + lengthBytes.Length), cancellationToken);
        return message;
    }

    private static LdapResult ReadResult(AsnReader result) => ReadResult(result, out _);

    private static LdapResult ReadResult(AsnReader result, out AsnReader rest)
    {
        var code = result.ReadEnumeratedBytes().Span;
        var value = 0;
        foreach (var each in code)
        {
            value = (value << 8) | each;
        }

        result.ReadOctetString();
        var message = Encoding.UTF8.GetString(result.ReadOctetString());
        rest = result;
        return new LdapResult(value, message);
    }

    private static (LdapResult Result, byte[]? Value) ReadExtended(AsnReader answer)
    {
        var result = ReadResult(answer.ReadSequence(ExtendedResponse), out var rest);
        byte[]? value = null;
        var valueTag = new Asn1Tag(TagClass.ContextSpecific, 11);
        while (rest.HasData)
        {
            if (rest.PeekTag().HasSameClassAndValue(valueTag))
            {
                value = rest.ReadOctetString(valueTag);
            }
            else
            {
                rest.ReadEncodedValue();
            }
        }

        return (result, value);
    }

    private static LdapEntry ReadEntry(AsnReader entry)
    {
        var name = Encoding.UTF8.GetString(entry.ReadOctetString());
        var attributes = new Dictionary<string, IReadOnlyList<byte[]>>(StringComparer.OrdinalIgnoreCase);
        var all = entry.ReadSequence();
        while (all.HasData)
        {
            var attribute = all.ReadSequence();
            var type = Encoding.UTF8.GetString(attribute.ReadOctetString());
            var values = new List<byte[]>();
            var given = attribute.ReadSetOf(skipSortOrderValidation: true);
            while (given.HasData)
            {
                values.Add(given.ReadOctetString());
            }

            attributes[type] = values;
        }

        return new LdapEntry(name, attributes);
    }

    // What vouches for a certificate.

    /// <summary>Why nothing vouches for a certificate, or null when something does.</summary>
    private static string? Distrust(
        X509Certificate2 presented, X509Chain? chain, SslPolicyErrors errors, X509Certificate2Collection trusted, string server)
    {
        var notForTheName = errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch)
            ? $"it is not good for the name '{server}', which the directory was asked by"
            : null;
        var now = DateTime.Now;
        var notInDate = now > presented.NotAfter ? $"it ran out on {presented.NotAfter:yyyy-MM-dd}"
            : now < presented.NotBefore ? $"it is not good before {presented.NotBefore:yyyy-MM-dd}"
            : null;
        if (trusted.Count == 0)
        {
            // What the host trusts, as for any server.
            return errors == SslPolicyErrors.None
                ? null
                : notInDate ?? notForTheName ?? $"no authority this host trusts vouches for it ({StatusOf(chain)})";
        }

        // The certificate itself, as it was given: taken whatever name it is good for, for as long as it is good.
        if (trusted.Any(each => each.RawDataMemory.Span.SequenceEqual(presented.RawDataMemory.Span)))
        {
            return notInDate is null ? null : $"it is the one this method trusts, but {notInDate}";
        }

        using var own = new X509Chain();
        own.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        own.ChainPolicy.CustomTrustStore.AddRange(trusted);
        own.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (chain is not null)
        {
            own.ChainPolicy.ExtraStore.AddRange(chain.ChainElements.Select(element => element.Certificate).ToArray());
        }

        var built = own.Build(presented);
        if (!built)
        {
            // One of the given certificates may be an authority that another one issued, which ends the chain
            // before its root. Everything up to it has to hold: only the missing root is let pass.
            var statuses = own.ChainElements.SelectMany(element => element.ChainElementStatus).Select(status => status.Status).ToArray();
            var endsAtOneOfThem = own.ChainElements.Skip(1).Any(
                element => trusted.Any(each => each.RawDataMemory.Span.SequenceEqual(element.Certificate.RawDataMemory.Span)));
            if (statuses.Contains(X509ChainStatusFlags.NotTimeValid))
            {
                return notInDate ?? "a certificate that issued it has run out, or is not good yet";
            }

            if (!endsAtOneOfThem || statuses.Any(status => status is not (X509ChainStatusFlags.NoError or X509ChainStatusFlags.PartialChain)))
            {
                return $"none of the certificates this method trusts issued it ({StatusOf(own)})";
            }
        }

        return notForTheName;
    }

    private static string StatusOf(X509Chain? chain)
    {
        var statuses = chain?.ChainStatus.Select(status => status.Status.ToString()).Distinct().ToArray() ?? [];
        return statuses.Length == 0 ? "no chain could be built" : string.Join(", ", statuses);
    }

    /// <summary>How much may still be read over a connection.</summary>
    private sealed class Allowance
    {
        public int BytesLeft { get; set; } = MaxConnectionBytes;
    }

    /// <summary>The certificates a method trusts, held for as long as a connection is being opened.</summary>
    private sealed class Trusted(X509Certificate2Collection certificates) : IDisposable
    {
        public X509Certificate2Collection Certificates { get; } = certificates;

        public void Dispose()
        {
            foreach (var certificate in Certificates)
            {
                certificate.Dispose();
            }
        }
    }

    private enum Scope
    {
        BaseObject = 0,
        WholeSubtree = 2,
    }

    private enum Aliases
    {
        NeverFollowed = 0,
    }
}

/// <summary>What a directory said to a request: 0 when it did what was asked, and otherwise why not.</summary>
/// <param name="Code">The result, as LDAP numbers them.</param>
/// <param name="Message">What the directory says of it, in its own words. An Active Directory says here why a name and a password were not taken.</param>
internal sealed record LdapResult(int Code, string Message);

/// <summary>An entry of a directory, with the attributes that were asked for.</summary>
/// <param name="Name">The name the entry is found by, which says where in the directory it is.</param>
/// <param name="Attributes">The values of each attribute the entry has, by the attribute's name in any capitals.</param>
internal sealed record LdapEntry(string Name, IReadOnlyDictionary<string, IReadOnlyList<byte[]>> Attributes)
{
    /// <summary>The values of an attribute. None when the entry has none.</summary>
    public IReadOnlyList<byte[]> Values(string attribute) => Attributes.GetValueOrDefault(attribute) ?? [];

    /// <summary>The first value of an attribute as text, or null when the entry has none.</summary>
    public string? Text(string attribute) => Values(attribute) is [var first, ..] ? Encoding.UTF8.GetString(first) : null;
}

/// <summary>What an entry is to match to be read by a search. A value in it is a value, whatever it holds.</summary>
internal abstract record LdapFilter
{
    /// <summary>An entry that has an attribute with a value.</summary>
    public static LdapFilter Equal(string attribute, string value) => new EqualTo(attribute, Encoding.UTF8.GetBytes(value));

    /// <summary>An entry that has an attribute with a value that is no text, as the ID of an account is.</summary>
    public static LdapFilter Equal(string attribute, byte[] value) => new EqualTo(attribute, value);

    /// <summary>An entry that has an attribute at all.</summary>
    public static LdapFilter Present(string attribute) => new Has(attribute);

    /// <summary>An entry that matches every one of some filters.</summary>
    public static LdapFilter All(params LdapFilter[] filters) => new Each(filters, new Asn1Tag(TagClass.ContextSpecific, 0));

    /// <summary>An entry that matches at least one of some filters.</summary>
    public static LdapFilter Any(params LdapFilter[] filters) => new Each(filters, new Asn1Tag(TagClass.ContextSpecific, 1));

    /// <summary>Writes the filter as LDAP encodes one.</summary>
    public abstract void Write(AsnWriter writer);

    private sealed record EqualTo(string Attribute, byte[] Value) : LdapFilter
    {
        public override void Write(AsnWriter writer)
        {
            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 3)))
            {
                writer.WriteOctetString(Encoding.UTF8.GetBytes(Attribute));
                writer.WriteOctetString(Value);
            }
        }
    }

    private sealed record Has(string Attribute) : LdapFilter
    {
        public override void Write(AsnWriter writer) =>
            writer.WriteOctetString(Encoding.UTF8.GetBytes(Attribute), new Asn1Tag(TagClass.ContextSpecific, 7));
    }

    private sealed record Each(LdapFilter[] Filters, Asn1Tag Tag) : LdapFilter
    {
        public override void Write(AsnWriter writer)
        {
            using (writer.PushSequence(Tag))
            {
                foreach (var filter in Filters)
                {
                    filter.Write(writer);
                }
            }
        }
    }
}

/// <summary>
/// A directory did not answer, is not to be trusted, or refused what it was asked. The message
/// is for the host's log and for whoever sets a sign-in method up, not for whoever tried to
/// sign in.
/// </summary>
internal sealed class LdapException(string message, Exception? cause = null) : Exception(message, cause)
{
    /// <summary>The result the directory refused with, or null when it did not get as far as answering.</summary>
    public int? ResultCode { get; init; }

    /// <summary>The certificate the directory presented, when the connection was not opened because nothing vouches for it.</summary>
    public X509Certificate2? UntrustedCertificate { get; init; }
}
