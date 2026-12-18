using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AbcDw.Server.Tests;

/// <summary>
/// Certificates made for the tests: an authority, and a certificate it issued to a server for
/// the names the server is reached by. Nothing on this machine trusts the authority, as
/// nothing trusts the authority of an organisation's own until it is told to.
/// </summary>
public sealed class TestCertificates
{
    private static readonly Lazy<TestCertificates> OfAnother = new(() => Make("An authority that issued nothing here", "elsewhere.example.test"));

    private TestCertificates(X509Certificate2 authority, X509Certificate2 server)
    {
        Authority = authority;
        Server = server;
    }

    /// <summary>An authority that issued none of the certificates a test's server presents.</summary>
    public static TestCertificates Other => OfAnother.Value;

    /// <summary>The certificate of the authority.</summary>
    public X509Certificate2 Authority { get; }

    /// <summary>The certificate the authority issued to the server, with its key, for the server to present.</summary>
    public X509Certificate2 Server { get; }

    /// <summary>The certificate of the authority, as PEM text.</summary>
    public string AuthorityPem => Authority.ExportCertificatePem();

    /// <summary>The server's certificate, without its key, as PEM text.</summary>
    public string ServerPem => Server.ExportCertificatePem();

    /// <summary>Makes an authority and a certificate it issued to a server.</summary>
    /// <param name="authorityName">What the authority is called.</param>
    /// <param name="serverNames">The names and addresses the server's certificate is good for, the first of which it is called by.</param>
    public static TestCertificates Make(string authorityName, params string[] serverNames) => Make(authorityName, hasRunOut: false, serverNames);

    /// <summary>Makes an authority and a certificate it issued to a server, which can be one that ran out yesterday.</summary>
    public static TestCertificates Make(string authorityName, bool hasRunOut, params string[] serverNames)
    {
        var now = DateTimeOffset.UtcNow;
        using var authorityKey = RSA.Create(2048);
        var asAuthority = new CertificateRequest($"CN={authorityName}", authorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        asAuthority.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        asAuthority.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        asAuthority.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(asAuthority.PublicKey, false));
        var authority = asAuthority.CreateSelfSigned(now.AddDays(-60), now.AddYears(1));

        using var serverKey = RSA.Create(2048);
        var asServer = new CertificateRequest($"CN={serverNames[0]}", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        foreach (var name in serverNames)
        {
            if (IPAddress.TryParse(name, out var address))
            {
                names.AddIpAddress(address);
            }
            else
            {
                names.AddDnsName(name);
            }
        }

        asServer.CertificateExtensions.Add(names.Build());
        asServer.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        asServer.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        asServer.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var issued = hasRunOut
            ? asServer.Create(authority, now.AddDays(-30), now.AddDays(-1), RandomNumberGenerator.GetBytes(12))
            : asServer.Create(authority, now.AddDays(-1), now.AddMonths(6), RandomNumberGenerator.GetBytes(12));
        using var withKey = issued.CopyWithPrivateKey(serverKey);

        // A server on Windows presents a certificate whose key is kept as Windows keeps keys, which a key made just now is not.
        var server = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
        return new TestCertificates(X509CertificateLoader.LoadCertificate(authority.RawData), server);
    }
}
