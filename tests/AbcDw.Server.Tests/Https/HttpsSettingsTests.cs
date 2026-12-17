using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// What the host is told of how it is reached over HTTPS, and whether it starts on the
/// addresses it listens on. A host that is refused stops as it starts, with these messages.
/// </summary>
public sealed class HttpsSettingsTests
{
    private static HttpsSettings Read(Dictionary<string, string?> settings, string environment = "Production") =>
        HttpsSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), new HostIn(environment));

    private static InvalidOperationException Refused(Dictionary<string, string?> settings, string environment = "Production") =>
        Assert.Throws<InvalidOperationException>(() => Read(settings, environment));

    [Fact]
    public void OutsideDevelopmentAHostKeepsOtherMachinesOnHttpsAndInDevelopmentItDoesNot()
    {
        var told = Read([]);
        Assert.True(told.IsRequired);
        Assert.Null(told.PublicUrl);
        Assert.Empty(told.Proxies);

        Assert.True(Read([], "Staging").IsRequired);
        Assert.False(Read([], "Development").IsRequired);
    }

    [Fact]
    public void ProxiesAreNamedByAddressOrByNetworkInOneSettingOrInASettingEach()
    {
        // In one setting, as a variable of the environment gives it.
        var listed = Read(new() { [HttpsSettings.ProxiesSetting] = "10.0.0.4, 10.1.0.0/16;2001:db8::/32  ::1" });
        Assert.Equal(["10.0.0.4/32", "10.1.0.0/16", "2001:db8::/32", "::1/128"], listed.Proxies.Select(proxy => proxy.ToString()));

        // A setting each, as a file of settings can give them.
        var each = Read(new()
        {
            [$"{HttpsSettings.ProxiesSetting}:0"] = "10.0.0.4",
            [$"{HttpsSettings.ProxiesSetting}:1"] = "10.2.0.0/24",
        });
        Assert.Equal(["10.0.0.4/32", "10.2.0.0/24"], each.Proxies.Select(proxy => proxy.ToString()));

        // A network is the one its address is in.
        Assert.Equal("10.0.0.0/24", Assert.Single(Read(new() { [HttpsSettings.ProxiesSetting] = "10.0.0.4/24" }).Proxies).ToString());
        Assert.Empty(Read(new() { [HttpsSettings.ProxiesSetting] = " " }).Proxies);
    }

    [Theory]
    [InlineData("proxy.example.com")]
    [InlineData("10.0.0.256")]
    [InlineData("10.0.0.0/33")]
    [InlineData("10.1")]
    [InlineData("10.1/16")]
    public void AProxyThatIsNeitherAnAddressNorANetworkStopsTheHost(string entry)
    {
        var refused = Refused(new() { [HttpsSettings.ProxiesSetting] = $"10.0.0.4, {entry}" });

        Assert.Contains("'AbcDw:Proxies'", refused.Message);
        Assert.Contains($"'{entry}'", refused.Message);
    }

    [Fact]
    public void ThePublicAddressIsHttpsWithAHostAndAPortAndNothingAfterThem()
    {
        Assert.Equal(
            "https://abcdw.example.com/",
            Read(new() { [HttpsSettings.PublicUrlSetting] = "https://abcdw.example.com" }).PublicUrl?.ToString());
        Assert.Equal(
            "https://abcdw.example.com:8443/",
            Read(new() { [HttpsSettings.PublicUrlSetting] = " https://ABCDW.example.com:8443/ " }).PublicUrl?.ToString());
        Assert.Null(Read(new() { [HttpsSettings.PublicUrlSetting] = "" }).PublicUrl);

        // In development, where nothing is kept on HTTPS, it can be http.
        Assert.Equal(
            "http://localhost:5080/",
            Read(new() { [HttpsSettings.PublicUrlSetting] = "http://localhost:5080" }, "Development").PublicUrl?.ToString());
    }

    [Theory]
    [InlineData("http://abcdw.example.com")]
    [InlineData("https://abcdw.example.com/abcdw")]
    [InlineData("https://abcdw.example.com/?tab=rows")]
    [InlineData("https://abcdw.example.com/#rows")]
    [InlineData("https://someone@abcdw.example.com")]
    [InlineData("abcdw.example.com")]
    [InlineData("ftp://abcdw.example.com")]
    public void APublicAddressThatIsNotOneStopsTheHost(string given)
    {
        var refused = Refused(new() { [HttpsSettings.PublicUrlSetting] = given });

        Assert.Contains("'AbcDw:PublicUrl'", refused.Message);
        Assert.Contains($"'{given}'", refused.Message);
    }

    [Fact]
    public void AHostThatOnlyThisMachineCanReachOverPlainHttpStarts()
    {
        new HttpsSettings().CheckAddresses(
        [
            "http://127.0.0.1:5080",
            "http://localhost:5000",
            "http://[::1]:5001",
            "http://unix:/run/abcdw/host.sock",
            "http://pipe:/abcdw",
        ]);
        new HttpsSettings().CheckAddresses([]);
    }

    [Theory]
    [InlineData("http://[::]:8080")]
    [InlineData("http://0.0.0.0:80")]
    [InlineData("http://192.168.1.5:80")]
    [InlineData("http://abcdw.example.com:80")]
    public void AHostThatOtherMachinesCouldReachOverPlainHttpDoesNotStartAndSaysWhatToSet(string open)
    {
        var refused = Assert.Throws<InvalidOperationException>(
            () => new HttpsSettings().CheckAddresses(["http://127.0.0.1:5000", open]));

        Assert.Contains($"at {open},", refused.Message);
        Assert.Contains("Kestrel__Certificates__Default__Path", refused.Message);
        Assert.Contains("'AbcDw:Proxies'", refused.Message);
        Assert.Contains("'AbcDw__Proxies'", refused.Message);
    }

    [Fact]
    public void AnHttpsAddressANamedProxyOrDevelopmentLetsItStartOnAnyAddress()
    {
        // Plain HTTP then only sends other machines to HTTPS.
        new HttpsSettings().CheckAddresses(["http://[::]:80", "https://[::]:443"]);
        new HttpsSettings { Proxies = [IPNetwork.Parse("10.0.0.4/32")] }.CheckAddresses(["http://[::]:8080"]);
        new HttpsSettings { IsRequired = false }.CheckAddresses(["http://[::]:8080"]);
    }

    /// <summary>A host that runs in an environment of a name, and has nothing else to say of where.</summary>
    private sealed class HostIn(string environment) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environment;

        public string ApplicationName { get; set; } = "AbcDw.Host";

        public string ContentRootPath { get; set; } = "";

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
