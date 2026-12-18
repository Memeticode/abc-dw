using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// An Active Directory domain in a throwaway container, for the tests that sign in against a
/// directory that is one: the domain the development environment has, built from
/// <c>.dev/seed/directory</c>, where <c>start.sh</c> says who is in it. Samba is its domain
/// controller, which answers as a Windows one does.
/// </summary>
/// <remarks>
/// The image is built the first time, which takes the network once, and is kept by Docker
/// from then on. The domain is made anew for every container, in twenty seconds or so.
/// </remarks>
public sealed class DirectoryFixture : IAsyncLifetime
{
    /// <summary>The domain the controller keeps.</summary>
    public const string Domain = "abcdw.test";

    private const string TlsFolder = "/var/lib/samba/private/tls";

    private IFutureDockerImage? _image;
    private IContainer? _container;

    private IContainer Container => _container ?? throw new InvalidOperationException("The fixture has not been initialized.");

    /// <summary>The address the controller is reached at from this machine, which its certificate is good for.</summary>
    public string Server => "127.0.0.1";

    /// <summary>The port it answers encrypted connections on.</summary>
    public int LdapsPort => Container.GetMappedPublicPort(636);

    /// <summary>The port it answers on before a connection is encrypted.</summary>
    public int StartTlsPort => Container.GetMappedPublicPort(389);

    /// <summary>The certificate of the authority that issued the controller's certificate, as PEM text.</summary>
    public string AuthorityCertificate { get; private set; } = "";

    /// <summary>The controller's own certificate, as PEM text.</summary>
    public string ControllerCertificate { get; private set; } = "";

    public async ValueTask InitializeAsync()
    {
        _image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(CommonDirectoryPath.GetGitDirectory(), Path.Combine(".dev", "seed", "directory"))
            .WithDockerfile("Dockerfile")
            .WithName("abcdw-test-directory:latest")
            .WithCleanUp(false)
            .Build();
        await _image.CreateAsync();

        _container = new ContainerBuilder(_image)
            .WithHostname("dc")
            .WithPortBinding(636, assignRandomHostPort: true)
            .WithPortBinding(389, assignRandomHostPort: true)
            // It is asked every two seconds whether it serves yet, and does not for the twenty or so it takes to make the domain.
            .WithWaitStrategy(Wait.ForUnixContainer().UntilContainerIsHealthy(failingStreak: 120))
            .Build();
        await _container.StartAsync();

        AuthorityCertificate = Encoding.ASCII.GetString(await _container.ReadFileAsync($"{TlsFolder}/ca.pem"));
        ControllerCertificate = Encoding.ASCII.GetString(await _container.ReadFileAsync($"{TlsFolder}/cert.pem"));
    }

    /// <summary>Runs a command in the controller's container, such as one of <c>samba-tool</c> that changes the domain.</summary>
    public async Task RunAsync(params string[] command)
    {
        var done = await Container.ExecAsync(command);
        Assert.True(done.ExitCode == 0, $"'{string.Join(' ', command)}' ended with {done.ExitCode}: {done.Stdout} {done.Stderr}");
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }

        if (_image is not null)
        {
            await _image.DisposeAsync();
        }
    }
}
