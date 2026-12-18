using System.Collections.Concurrent;
using System.Formats.Asn1;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace AbcDw.Server.Tests;

/// <summary>
/// A directory that speaks LDAP as a domain controller of an Active Directory does, in this
/// process: it listens on this machine, encrypts with a certificate a test gave it, and
/// answers what a host asks to sign someone in. A test says who is in it, and counts what it
/// was asked. It can be told to answer as a directory that is not to be relied on would.
/// </summary>
/// <remarks>
/// It answers a name with an empty password as a domain controller does: by taking whoever
/// asks for nobody in particular, and saying yes. A host that showed it one would have let
/// in whoever typed a name.
/// </remarks>
public sealed class FakeDirectory : IAsyncDisposable
{
    /// <summary>The domain the directory keeps, and the name its people are under.</summary>
    public const string Domain = "contoso.test";
    public const string People = "DC=contoso,DC=test";

    private const CompareOptions AsNamesAreCompared =
        CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;

    private static readonly Asn1Tag BindRequest = new(TagClass.Application, 0);
    private static readonly Asn1Tag BindResponse = new(TagClass.Application, 1);
    private static readonly Asn1Tag UnbindRequest = new(TagClass.Application, 2);
    private static readonly Asn1Tag SearchRequest = new(TagClass.Application, 3);
    private static readonly Asn1Tag SearchEntry = new(TagClass.Application, 4);
    private static readonly Asn1Tag SearchDone = new(TagClass.Application, 5);
    private static readonly Asn1Tag ExtendedRequest = new(TagClass.Application, 23);
    private static readonly Asn1Tag ExtendedResponse = new(TagClass.Application, 24);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopped = new();
    private readonly X509Certificate2 _certificate;
    private readonly bool _startsInTheClear;
    private readonly ConcurrentDictionary<string, Person> _people = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Group> _groups = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> _shown = new();
    private readonly Task _serving;
    private int _connections;
    private int _withNoPassword;
    private int _saidTooMuch;
    private int _nextGroup = 1100;

    /// <param name="certificate">The certificate the directory presents, with its key.</param>
    /// <param name="startsInTheClear">True for a directory that is asked in the clear to go on encrypted, false for one that is encrypted from the first byte.</param>
    public FakeDirectory(X509Certificate2 certificate, bool startsInTheClear = false)
    {
        _certificate = certificate;
        _startsInTheClear = startsInTheClear;
        _listener.Start();
        _serving = ServeAsync();
    }

    /// <summary>The port the directory listens on, on this machine.</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>How many connections were opened to the directory.</summary>
    public int Connections => _connections;

    /// <summary>The names a password was shown for, in order: each time the directory was asked whether a name and a password are right.</summary>
    public IReadOnlyList<string> Shown => [.. _shown];

    /// <summary>How many times a name was shown with no password, which the directory says yes to.</summary>
    public int ShownWithNoPassword => _withNoPassword;

    /// <summary>True for something at the directory's address that is no directory: it answers with what is no LDAP.</summary>
    public bool TalksNonsense { get; set; }

    /// <summary>True for a directory that answers whatever it is asked to read with entries without end, a megabyte each.</summary>
    public bool SaysTooMuch { get; set; }

    /// <summary>How many of those entries it has sent.</summary>
    public int SaidTooMuch => _saidTooMuch;

    /// <summary>Puts someone in the directory, in some of its groups.</summary>
    public Person Add(string account, string password, params string[] groups)
    {
        foreach (var group in groups)
        {
            AddGroup(group);
        }

        return _people[account] = new Person(account, password, Guid.NewGuid(), groups);
    }

    /// <summary>Adds a group, which is itself in other groups: whoever is in it is in those too.</summary>
    public void AddGroup(string name, params string[] isIn)
    {
        foreach (var group in isIn)
        {
            AddGroup(group);
        }

        _groups.AddOrUpdate(
            name,
            _ => new Group(name, SidOf(Interlocked.Increment(ref _nextGroup)), isIn),
            (_, there) => isIn.Length == 0 ? there : there with { IsIn = isIn });
    }

    public async ValueTask DisposeAsync()
    {
        await _stopped.CancelAsync();
        _listener.Stop();
        try
        {
            await _serving;
        }
        catch (Exception stopped) when (stopped is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }

        _stopped.Dispose();
    }

    private async Task ServeAsync()
    {
        while (!_stopped.IsCancellationRequested)
        {
            var client = await _listener.AcceptTcpClientAsync(_stopped.Token);
            Interlocked.Increment(ref _connections);
            _ = Task.Run(() => AnswerAsync(client));
        }
    }

    /// <summary>Answers one connection until whoever opened it goes.</summary>
    private async Task AnswerAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                Stream stream = client.GetStream();
                if (TalksNonsense)
                {
                    await stream.WriteAsync("HTTP/1.1 400 Bad Request\r\n\r\n"u8.ToArray(), _stopped.Token);
                    return;
                }

                if (!_startsInTheClear)
                {
                    stream = await EncryptAsync(stream);
                }

                Person? asking = null;
                while (true)
                {
                    var message = new AsnReader(await ReadMessageAsync(stream), AsnEncodingRules.BER).ReadSequence();
                    message.TryReadInt32(out var id);
                    var operation = new AsnReader(message.ReadEncodedValue(), AsnEncodingRules.BER);
                    var tag = operation.PeekTag();
                    if (tag.HasSameClassAndValue(UnbindRequest))
                    {
                        return;
                    }

                    if (tag.HasSameClassAndValue(BindRequest))
                    {
                        var (code, why, who) = Bind(operation.ReadSequence(BindRequest));
                        asking = who;
                        await SendAsync(stream, id, writer => WriteResult(writer, BindResponse, code, why));
                    }
                    else if (tag.HasSameClassAndValue(ExtendedRequest))
                    {
                        var asked = Encoding.ASCII.GetString(operation.ReadSequence(ExtendedRequest).ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 0)));
                        if (asked == "1.3.6.1.4.1.1466.20037" && stream is not SslStream)
                        {
                            await SendAsync(stream, id, writer => WriteResult(writer, ExtendedResponse, 0, ""));
                            stream = await EncryptAsync(stream);
                        }
                        else if (asked == "1.3.6.1.4.1.4203.1.11.3")
                        {
                            var who = asking is null ? "" : $"u:CONTOSO\\{asking.Account}";
                            await SendAsync(stream, id, writer => WriteResult(writer, ExtendedResponse, 0, "", Encoding.UTF8.GetBytes(who)));
                        }
                        else
                        {
                            await SendAsync(stream, id, writer => WriteResult(writer, ExtendedResponse, 2, "No such operation."));
                        }
                    }
                    else if (tag.HasSameClassAndValue(SearchRequest))
                    {
                        await SearchAsync(stream, id, operation.ReadSequence(SearchRequest), asking);
                    }
                    else
                    {
                        return;
                    }
                }
            }
        }
        catch (Exception gone) when (gone is IOException or EndOfStreamException or SocketException or OperationCanceledException
            or ObjectDisposedException or AsnContentException or System.Security.Authentication.AuthenticationException)
        {
            // Whoever asked has gone, or would not have the certificate.
        }
    }

    private async Task<Stream> EncryptAsync(Stream stream)
    {
        var encrypted = new SslStream(stream, leaveInnerStreamOpen: false);
        await encrypted.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, _stopped.Token);
        return encrypted;
    }

    /// <summary>Says whether a name and a password are someone's, in the words a domain controller has for it.</summary>
    private (int Code, string Why, Person? Who) Bind(AsnReader request)
    {
        request.ReadInteger();
        var name = Encoding.UTF8.GetString(request.ReadOctetString());
        var password = Encoding.UTF8.GetString(request.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 0)));
        if (password.Length == 0)
        {
            // Nobody in particular: taken, as a domain controller takes it.
            Interlocked.Increment(ref _withNoPassword);
            return (0, "", null);
        }

        _shown.Enqueue(name);
        var account = name.Contains('\\')
            ? name[(name.LastIndexOf('\\') + 1)..]
            : name.EndsWith($"@{Domain}", StringComparison.OrdinalIgnoreCase) ? name[..^(Domain.Length + 1)] : null;

        // A domain controller compares names as Windows compares text: capitals, accents, and the width a
        // character is drawn with are nothing to it, so that someone is found under more than the one name.
        var person = account is null
            ? null
            : _people.Values.FirstOrDefault(each => CultureInfo.InvariantCulture.CompareInfo.Compare(each.Account, account, AsNamesAreCompared) == 0);
        var reason = person switch
        {
            null => "52e",
            { IsLockedOut: true } => "775",
            _ when person.Password != password => "52e",
            { IsDisabled: true } => "533",
            { MustChangePassword: true } => "773",
            _ => null,
        };
        return reason is null
            ? (0, "", person)
            : (49, $"80090308: LdapErr: DSID-0C090446, comment: AcceptSecurityContext error, data {reason}, v3839", null);
    }

    private async Task SearchAsync(Stream stream, int id, AsnReader request, Person? asking)
    {
        var under = Encoding.UTF8.GetString(request.ReadOctetString());
        var wholeSubtree = request.ReadEnumeratedBytes().Span[0] == 2;
        request.ReadEnumeratedBytes();
        request.ReadInteger();
        request.ReadInteger();
        request.ReadBoolean();
        var matches = ReadFilter(request);
        var attributes = new List<string>();
        var asked = request.ReadSequence();
        while (asked.HasData)
        {
            attributes.Add(Encoding.UTF8.GetString(asked.ReadOctetString()));
        }

        if (SaysTooMuch)
        {
            var much = new byte[1024 * 1024];
            while (true)
            {
                await SendAsync(
                    stream,
                    id,
                    writer =>
                    {
                        using (writer.PushSequence(SearchEntry))
                        {
                            writer.WriteOctetString("CN=much"u8);
                            using (writer.PushSequence())
                            using (writer.PushSequence())
                            {
                                writer.WriteOctetString("description"u8);
                                using (writer.PushSetOf())
                                {
                                    writer.WriteOctetString(much);
                                }
                            }
                        }
                    });
                Interlocked.Increment(ref _saidTooMuch);
            }
        }

        IEnumerable<Entry> looked;
        if (under.Length == 0 && !wholeSubtree)
        {
            // What the directory says of itself, which anyone is told.
            looked = [new Entry("", new() { ["objectClass"] = ["top"], ["defaultNamingContext"] = [People], ["dnsHostName"] = [$"dc1.{Domain}"] })];
        }
        else if (asking is null)
        {
            await SendAsync(
                stream, id, writer => WriteResult(writer, SearchDone, 1, "000004DC: LdapErr: DSID-0C090A5C, comment: In order to perform this operation a successful bind must be completed on the connection."));
            return;
        }
        else
        {
            var all = Entries();
            looked = wholeSubtree
                ? all.Where(entry => entry.Name.EndsWith(under, StringComparison.OrdinalIgnoreCase))
                : all.Where(entry => entry.Name.Equals(under, StringComparison.OrdinalIgnoreCase));
            if (!wholeSubtree && !looked.Any())
            {
                await SendAsync(stream, id, writer => WriteResult(writer, SearchDone, 32, "0000208D: NameErr: DSID-0310028B, problem 2001 (NO_OBJECT)"));
                return;
            }
        }

        foreach (var entry in looked.Where(matches))
        {
            await SendAsync(
                stream,
                id,
                writer =>
                {
                    using (writer.PushSequence(SearchEntry))
                    {
                        writer.WriteOctetString(Encoding.UTF8.GetBytes(entry.Name));
                        using (writer.PushSequence())
                        {
                            foreach (var attribute in attributes.Where(entry.Has))
                            {
                                using (writer.PushSequence())
                                {
                                    writer.WriteOctetString(Encoding.UTF8.GetBytes(attribute));
                                    using (writer.PushSetOf())
                                    {
                                        foreach (var value in entry.Values(attribute))
                                        {
                                            writer.WriteOctetString(value);
                                        }
                                    }
                                }
                            }
                        }
                    }
                });
        }

        await SendAsync(stream, id, writer => WriteResult(writer, SearchDone, 0, ""));
    }

    /// <summary>Everything the directory holds: its people, each with every group that counts as theirs, and its groups.</summary>
    private List<Entry> Entries()
    {
        var entries = new List<Entry>();
        foreach (var person in _people.Values)
        {
            var theirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Count(string group)
            {
                if (theirs.Add(group) && _groups.TryGetValue(group, out var found))
                {
                    foreach (var outer in found.IsIn)
                    {
                        Count(outer);
                    }
                }
            }

            foreach (var group in person.Groups)
            {
                Count(group);
            }

            entries.Add(new Entry(
                $"CN={person.Account},CN=Users,{People}",
                new()
                {
                    ["objectClass"] = ["top", "person", "organizationalPerson", "user"],
                    ["objectCategory"] = ["person"],
                    ["sAMAccountName"] = [person.Account],
                    ["objectGUID"] = [person.Id.ToByteArray()],
                    ["tokenGroups"] = [.. theirs.Where(_groups.ContainsKey).Select(group => (object)_groups[group].Sid)],
                }));
        }

        entries.AddRange(_groups.Values.Select(group => new Entry(
            $"CN={group.Name},CN=Users,{People}",
            new() { ["objectClass"] = ["top", "group"], ["sAMAccountName"] = [group.Name], ["objectSid"] = [group.Sid] })));
        return entries;
    }

    /// <summary>What a search asks an entry to match, as a host wrote it.</summary>
    private static Func<Entry, bool> ReadFilter(AsnReader request)
    {
        var tag = request.PeekTag();
        switch (tag.TagValue)
        {
            case 0 or 1:
            {
                var parts = new List<Func<Entry, bool>>();
                var each = request.ReadSequence(tag);
                while (each.HasData)
                {
                    parts.Add(ReadFilter(each));
                }

                return tag.TagValue == 0 ? entry => parts.All(part => part(entry)) : entry => parts.Any(part => part(entry));
            }

            case 3:
            {
                var equal = request.ReadSequence(tag);
                var attribute = Encoding.UTF8.GetString(equal.ReadOctetString());
                var value = equal.ReadOctetString();
                return entry => entry.Values(attribute).Any(
                    held => held.AsSpan().SequenceEqual(value) || Encoding.UTF8.GetString(held).Equals(Encoding.UTF8.GetString(value), StringComparison.OrdinalIgnoreCase));
            }

            case 7:
            {
                var attribute = Encoding.UTF8.GetString(request.ReadOctetString(tag));
                return entry => entry.Has(attribute);
            }

            default:
                request.ReadEncodedValue();
                return _ => false;
        }
    }

    private static void WriteResult(AsnWriter writer, Asn1Tag tag, int code, string why, byte[]? value = null)
    {
        using (writer.PushSequence(tag))
        {
            writer.WriteEnumeratedValue((Result)code);
            writer.WriteOctetString([]);
            writer.WriteOctetString(Encoding.UTF8.GetBytes(why));
            if (value is not null)
            {
                writer.WriteOctetString(value, new Asn1Tag(TagClass.ContextSpecific, 11));
            }
        }
    }

    private async Task SendAsync(Stream stream, int id, Action<AsnWriter> write)
    {
        var writer = new AsnWriter(AsnEncodingRules.BER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(id);
            write(writer);
        }

        await stream.WriteAsync(writer.Encode(), _stopped.Token);
        await stream.FlushAsync(_stopped.Token);
    }

    private async Task<byte[]> ReadMessageAsync(Stream stream)
    {
        var start = new byte[2];
        await stream.ReadExactlyAsync(start, _stopped.Token);
        var lengthBytes = Array.Empty<byte>();
        int length = start[1];
        if (length >= 0x80)
        {
            lengthBytes = new byte[length & 0x7F];
            await stream.ReadExactlyAsync(lengthBytes, _stopped.Token);
            length = lengthBytes.Aggregate(0, (sum, each) => (sum << 8) | each);
        }

        var message = new byte[2 + lengthBytes.Length + length];
        start.CopyTo(message, 0);
        lengthBytes.CopyTo(message, 2);
        await stream.ReadExactlyAsync(message.AsMemory(2 + lengthBytes.Length), _stopped.Token);
        return message;
    }

    /// <summary>The ID a group of the domain is known by for good, as a domain controller writes one.</summary>
    private static byte[] SidOf(int number)
    {
        var sid = new byte[28];
        sid[0] = 1;
        sid[1] = 5;
        sid[7] = 5;
        BitConverter.TryWriteBytes(sid.AsSpan(8), 21);
        BitConverter.TryWriteBytes(sid.AsSpan(12), 1001);
        BitConverter.TryWriteBytes(sid.AsSpan(16), 2002);
        BitConverter.TryWriteBytes(sid.AsSpan(20), 3003);
        BitConverter.TryWriteBytes(sid.AsSpan(24), number);
        return sid;
    }

    /// <summary>Someone in the directory.</summary>
    public sealed record Person(string Account, string Password, Guid Id, string[] Groups)
    {
        /// <summary>True for an account the directory does not let sign in, which it says of a password that is right.</summary>
        public bool IsDisabled { get; set; }

        /// <summary>True for a password that has to be changed before it is used, which the directory says of one that is right.</summary>
        public bool MustChangePassword { get; set; }

        /// <summary>True for an account the directory holds back, which it says whatever the password.</summary>
        public bool IsLockedOut { get; set; }
    }

    private sealed record Group(string Name, byte[] Sid, string[] IsIn);

    /// <summary>An entry, with its values as text or as bytes.</summary>
    private sealed record Entry(string Name, Dictionary<string, object[]> Attributes)
    {
        private readonly Dictionary<string, object[]> _byName = new(Attributes, StringComparer.OrdinalIgnoreCase);

        public bool Has(string attribute) => _byName.ContainsKey(attribute);

        public IEnumerable<byte[]> Values(string attribute) =>
            _byName.TryGetValue(attribute, out var values)
                ? values.Select(value => value as byte[] ?? Encoding.UTF8.GetBytes((string)value))
                : [];
    }

    private enum Result
    {
        Success = 0,
        OperationsError = 1,
        ProtocolError = 2,
        NoSuchObject = 32,
        InvalidCredentials = 49,
    }
}
