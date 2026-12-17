using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace AbcDw.Server;

/// <summary>
/// What the host is told of how browsers reach it over HTTPS: whether it insists on HTTPS, the
/// proxies that serve HTTPS in front of it, and the address people reach the deployment at.
/// </summary>
/// <remarks>
/// <para>
/// A host serves HTTPS in one of two ways. It has a certificate of its own, given in Kestrel's
/// settings, and an https address to listen on. Or a proxy serves HTTPS in front of it and
/// passes requests on, and the host is told the proxy's address in <see cref="ProxiesSetting"/>,
/// so that it takes the proxy's word, and nobody else's, that a request came over HTTPS. Either
/// way a request from another machine that did not come over HTTPS is sent there, as
/// <see cref="AbcDwHttps"/> describes. From the machine the host runs on it may always be
/// reached over plain HTTP, since nothing then crosses the network.
/// </para>
/// <para>
/// Outside development a host that other machines could reach over plain HTTP, and that has
/// neither, does not start, as <see cref="CheckAddresses"/> says. It would answer them that
/// way, and their passwords and the cookies of their sessions would cross the network as they
/// are. A certificate's settings are left behind when a deployment is moved or made again, and
/// a host that started all the same would look as it should. Refused as it starts, the one who
/// started it is told what is missing while they are looking.
/// </para>
/// </remarks>
public sealed record HttpsSettings
{
    /// <summary>The setting that holds the address people reach the deployment at, such as https://abcdw.example.com.</summary>
    public const string PublicUrlSetting = "AbcDw:PublicUrl";

    /// <summary>
    /// The setting that names the proxies that serve HTTPS in front of the host: addresses,
    /// such as 10.0.0.4, and networks, such as 10.0.0.0/24, separated by commas.
    /// </summary>
    public const string ProxiesSetting = "AbcDw:Proxies";

    /// <summary>The variable of the host's environment that is the setting <see cref="ProxiesSetting"/>.</summary>
    public const string ProxiesVariable = "AbcDw__Proxies";

    /// <summary>
    /// Whether the host keeps requests from other machines on HTTPS, which it does everywhere
    /// but in development.
    /// </summary>
    public bool IsRequired { get; init; } = true;

    /// <summary>
    /// The address people reach the deployment at, as its scheme, host, and port, or null when
    /// it was not given. A request from another machine that came over plain HTTP is sent there.
    /// </summary>
    public Uri? PublicUrl { get; init; }

    /// <summary>
    /// The proxies whose word is taken on how a request came to them and from where, each as a
    /// network: one address alone is a network of that address.
    /// </summary>
    public IReadOnlyList<IPNetwork> Proxies { get; init; } = [];

    /// <summary>Reads the settings, and checks each as it is read.</summary>
    /// <param name="configuration">The host's settings.</param>
    /// <param name="environment">Where the host runs, which says whether it insists on HTTPS.</param>
    /// <exception cref="InvalidOperationException">A setting holds what it cannot be.</exception>
    public static HttpsSettings Read(IConfiguration configuration, IHostEnvironment environment)
    {
        var required = !environment.IsDevelopment();
        return new HttpsSettings
        {
            IsRequired = required,
            PublicUrl = ReadPublicUrl(configuration[PublicUrlSetting], required),
            Proxies = ReadProxies(configuration.GetSection(ProxiesSetting)),
        };
    }

    /// <summary>
    /// Checks that no other machine can reach the host over plain HTTP, now that it listens:
    /// that it listens over plain HTTP on this machine alone, or also listens on an https
    /// address, or has a proxy in front of it. Which addresses it listens on is known for
    /// certain only once it does, whichever of its settings said so.
    /// </summary>
    /// <param name="addresses">The addresses the host listens on, such as http://[::]:8080.</param>
    /// <exception cref="InvalidOperationException">
    /// Other machines could reach the host over plain HTTP, and it has no https address and no
    /// proxy. The message names the settings that give it either.
    /// </exception>
    public void CheckAddresses(IEnumerable<string> addresses)
    {
        if (!IsRequired || Proxies.Count > 0)
        {
            return;
        }

        var listening = addresses.ToList();
        if (listening.Any(IsHttps) || listening.FirstOrDefault(address => !ReachesThisMachineAlone(address)) is not { } open)
        {
            return;
        }

        throw new InvalidOperationException(
            $"Other machines can reach this host over plain HTTP, at {open}, and it answers them that way only in " +
            "development: their passwords and the cookies of their sessions would cross the network as they are. " +
            "Give it a certificate and an https address, such as ASPNETCORE_URLS=https://+:443 with the files of " +
            "the certificate in Kestrel__Certificates__Default__Path and Kestrel__Certificates__Default__KeyPath. " +
            "Or, when a proxy serves HTTPS in front of it, name the proxy's address in the setting " +
            $"'{ProxiesSetting}', which is the variable '{ProxiesVariable}'. Or have it listen on this machine " +
            "alone, such as at http://127.0.0.1:5000.");
    }

    /// <summary>Whether an address the host listens on is an https one.</summary>
    internal static bool IsHttps(string address) => address.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether nothing but this machine can reach an address the host listens on: the loopback
    /// address, under its name or its number, or a Unix socket or a named pipe. An address
    /// that cannot be read is taken to reach further.
    /// </summary>
    private static bool ReachesThisMachineAlone(string address)
    {
        // Told by how it starts, since the path of a Unix socket is not read alike on every system.
        var start = address.IndexOf("://", StringComparison.Ordinal);
        if (start >= 0 && (address.AsSpan(start + 3).StartsWith("unix:", StringComparison.OrdinalIgnoreCase)
                           || address.AsSpan(start + 3).StartsWith("pipe:", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        BindingAddress binding;
        try
        {
            binding = BindingAddress.Parse(address);
        }
        catch (FormatException)
        {
            return false;
        }

        var host = binding.Host.Trim('[', ']');
        return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host, out var number) && IPAddress.IsLoopback(number));
    }

    private static Uri? ReadPublicUrl(string? text, bool required)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // The scheme, the host, and the port, and nothing after them: a deployment is served
        // from the root of its address.
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var url)
            || !(url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && !required))
            || url.UserInfo.Length > 0
            || url.AbsolutePath != "/"
            || url.Query.Length > 0
            || url.Fragment.Length > 0)
        {
            throw new InvalidOperationException(
                $"The setting '{PublicUrlSetting}' is '{text}'. It is the address people reach the deployment at, " +
                "such as https://abcdw.example.com: https, the host's name, and its port when that is not 443, " +
                "with nothing after them." + (required ? "" : " In development it can be http."));
        }

        return new Uri($"{url.GetLeftPart(UriPartial.Authority)}/");
    }

    private static List<IPNetwork> ReadProxies(IConfigurationSection section)
    {
        // A list in one setting, as a variable gives it, or a setting for each, as a file of settings can.
        IEnumerable<string> given = section.Value is { } text ? [text] : section.GetChildren().Select(child => child.Value ?? "");
        var proxies = new List<IPNetwork>();
        foreach (var entry in given.SelectMany(list => list.Split(
                     [',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            // A network is the one its address is in, so 10.0.0.4/24 is 10.0.0.0/24.
            if (IPNetwork.TryParse(entry, out var network) && IsWrittenInFull(entry.Split('/')[0], network.BaseAddress))
            {
                proxies.Add(network);
            }
            else if (IPAddress.TryParse(entry, out var address) && IsWrittenInFull(entry, address))
            {
                proxies.Add(new IPNetwork(address, address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128));
            }
            else
            {
                throw new InvalidOperationException(
                    $"The setting '{ProxiesSetting}' holds '{entry}', which is neither an address, such as 10.0.0.4, " +
                    "nor a network, such as 10.0.0.0/24. It names the proxies that serve HTTPS in front of the host, " +
                    "separated by commas.");
            }
        }

        return proxies;
    }

    // An IPv4 address of fewer than four numbers is read as one nobody means: 10.1 as 10.0.0.1.
    private static bool IsWrittenInFull(string written, IPAddress address) =>
        address.AddressFamily != AddressFamily.InterNetwork || written.Count(character => character == '.') == 3;
}
