using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// Requests from other machines kept on HTTPS: sent there or refused when they came over plain
/// HTTP, taken at a named proxy's word when they came through one, and answered with what tells
/// a browser to stay on HTTPS. A request from this machine is answered however it came.
/// </summary>
public sealed class HttpsApiTests(ApiFixture api) : ApiTests(api)
{
    /// <summary>Another machine on the network, which is no proxy: an address kept for examples.</summary>
    private const string Elsewhere = "203.0.113.7";

    /// <summary>The proxy that serves HTTPS in front of the host, in the tests that have one.</summary>
    private const string Proxy = "10.0.0.4";

    private const string Password = "four quiet words here";

    /// <summary>
    /// Sends a request as it reaches the host: from an address, over plain HTTP, to a host
    /// name, with headers, and with a body of JSON when there is one.
    /// </summary>
    private static Task<HttpContext> SendAsync(
        TestApi to,
        string from,
        string path,
        string method = "GET",
        Dictionary<string, string>? headers = null,
        object? body = null,
        string host = "abcdw.example.com") =>
        to.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(from);
            var request = context.Request;
            request.Method = method;
            request.Scheme = "http";
            request.Host = new HostString(host);
            var query = path.IndexOf('?', StringComparison.Ordinal);
            request.Path = query < 0 ? path : path[..query];
            request.QueryString = query < 0 ? QueryString.Empty : new QueryString(path[query..]);
            request.Headers[TestApi.RequestHeader] = "1";
            foreach (var (name, value) in headers ?? new Dictionary<string, string>())
            {
                request.Headers[name] = value;
            }

            if (body is not null)
            {
                // A request made this way is taken to have no body unless the server is told it can.
                var json = JsonSerializer.SerializeToUtf8Bytes(body);
                context.Features.Set<IHttpRequestBodyDetectionFeature>(new HasABody());
                request.ContentType = "application/json";
                request.ContentLength = json.Length;
                request.Body = new MemoryStream(json);
            }
        });

    private sealed class HasABody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    /// <summary>What a proxy adds to a request it passes on: the scheme it was reached over, and by whom.</summary>
    private static Dictionary<string, string> Forwarded(string scheme) =>
        new() { ["X-Forwarded-Proto"] = scheme, ["X-Forwarded-For"] = Elsewhere };

    private static async Task<string> BodyOf(HttpContext answer)
    {
        using var reader = new StreamReader(answer.Response.Body);
        return await reader.ReadToEndAsync();
    }

    /// <summary>Checks that a request to the API was refused for having come over plain HTTP, and named the address to use.</summary>
    private static async Task AssertHttpsRequiredAsync(HttpContext answer, string target)
    {
        var body = await BodyOf(answer);
        Assert.True(answer.Response.StatusCode == StatusCodes.Status403Forbidden, $"Expected 403 but got {answer.Response.StatusCode}: {body}");
        var problem = JsonNode.Parse(body)!;
        Assert.Equal(AbcDwHttps.HttpsRequiredCode, problem["code"]!.GetValue<string>());
        Assert.Contains($"Send the request to {target}.", problem["detail"]!.GetValue<string>());
    }

    private static void AssertSentTo(HttpContext answer, string target)
    {
        Assert.Equal(StatusCodes.Status307TemporaryRedirect, answer.Response.StatusCode);
        Assert.Equal(target, answer.Response.Headers.Location.ToString());
    }

    private static bool TellsBrowsersToStayOnHttps(HttpContext answer) =>
        answer.Response.Headers.ContainsKey("Strict-Transport-Security");

    [Fact]
    public async Task ARequestFromAnotherMachineOverPlainHttpIsSentToHttpsAndNotAnswered()
    {
        var shared = Api.Shared;

        // A page is sent to the same address over HTTPS.
        var page = await SendAsync(shared, Elsewhere, "/reference-data/currency?tab=rows");
        AssertSentTo(page, "https://abcdw.example.com/reference-data/currency?tab=rows");
        Assert.False(TellsBrowsersToStayOnHttps(page));

        // A request to the API is refused, a password with it, and nobody is signed in.
        var signingIn = await SendAsync(
            shared, Elsewhere, "/api/session", "POST", body: new { name = ApiFixture.UserName, password = Password });
        await AssertHttpsRequiredAsync(signingIn, "https://abcdw.example.com/api/session");
        Assert.Equal(0, signingIn.Response.Headers.SetCookie.Count);
        await AssertHttpsRequiredAsync(await SendAsync(shared, Elsewhere, "/api/references"), "https://abcdw.example.com/api/references");

        // Whether the database answers is said all the same, to a load balancer that asks over plain HTTP.
        var health = await SendAsync(shared, Elsewhere, "/api/health");
        Assert.Equal(StatusCodes.Status200OK, health.Response.StatusCode);
    }

    [Fact]
    public async Task ARequestFromThisMachineIsAnsweredHoweverItCame()
    {
        foreach (var here in new[] { "127.0.0.1", "::1", "::ffff:127.0.0.1" })
        {
            // Answered, by saying that nobody is signed in.
            var answer = await SendAsync(Api.Shared, here, "/api/references");
            Assert.Equal(StatusCodes.Status401Unauthorized, answer.Response.StatusCode);
        }
    }

    [Fact]
    public async Task ThroughANamedProxyARequestThatCameOverHttpsIsAnsweredAndBrowsersAreToldToStayOnHttps()
    {
        await using var own = await Api.StartApiAsync(
            Api.ConnectionString, signedIn: false, https: new HttpsSettings { Proxies = [IPNetwork.Parse("10.0.0.0/24")] });

        // Answered, and told for a year.
        var answered = await SendAsync(own, Proxy, "/api/references", headers: Forwarded("https"));
        Assert.Equal(StatusCodes.Status401Unauthorized, answered.Response.StatusCode);
        Assert.Equal("max-age=31536000", answered.Response.Headers.StrictTransportSecurity.ToString());

        // The proxy says the one who asked reached it over plain HTTP: they are sent to HTTPS too.
        await AssertHttpsRequiredAsync(
            await SendAsync(own, Proxy, "/api/references", headers: Forwarded("http")), "https://abcdw.example.com/api/references");
        AssertSentTo(await SendAsync(own, Proxy, "/data-sources", headers: Forwarded("http")), "https://abcdw.example.com/data-sources");

        // Anyone else's word on it is not taken.
        await AssertHttpsRequiredAsync(
            await SendAsync(own, "10.0.1.9", "/api/references", headers: Forwarded("https")), "https://abcdw.example.com/api/references");
        AssertSentTo(await SendAsync(own, Elsewhere, "/data-sources", headers: Forwarded("https")), "https://abcdw.example.com/data-sources");
    }

    [Fact]
    public async Task BehindANamedProxyTheCookieOfASessionGoesOverHttpsAlone()
    {
        var connectionString = await Api.CreateDatabaseAsync();
        await using var own = await Api.StartApiAsync(
            connectionString, signedIn: false, https: new HttpsSettings { Proxies = [IPNetwork.Parse($"{Proxy}/32")] });
        await ReadAsync(await own.Client.GetAsync("/api/session"), HttpStatusCode.OK);

        // The first administrator is made by someone who reached the proxy over HTTPS.
        var made = await SendAsync(
            own, Proxy, "/api/setup", "POST", Forwarded("https"), new { code = own.SetupCode, name = "ana", password = Password });
        Assert.True(made.Response.StatusCode == StatusCodes.Status200OK, await BodyOf(made));
        var cookie = made.Response.Headers.SetCookie.Single(set => set!.StartsWith($"{TestApi.SessionCookie}=", StringComparison.Ordinal))!;
        Assert.Contains("secure", AttributesOf(cookie));

        // Signing in on this machine over plain HTTP, the browser is to send it back that way.
        var here = await own.Client.PostAsJsonAsync("/api/session", new { name = "ana", password = Password });
        await ReadAsync(here, HttpStatusCode.OK);
        Assert.DoesNotContain("secure", AttributesOf(TestApi.SessionCookieOf(here)));
    }

    // What a cookie says of how the browser is to keep it, without its name and value.
    private static string[] AttributesOf(string cookie) =>
        [.. cookie.Split(';').Skip(1).Select(attribute => attribute.Trim().ToLowerInvariant())];

    [Fact]
    public async Task ARequestIsSentToThePublicAddressWhenThereIsOne()
    {
        await using var own = await Api.StartApiAsync(
            Api.ConnectionString, signedIn: false, https: new HttpsSettings { PublicUrl = new Uri("https://abcdw.example.com:8443/") });

        // Wherever the request was sent: here to the address of the host's machine.
        AssertSentTo(
            await SendAsync(own, Elsewhere, "/data-sources/erp?tab=rows", host: "10.1.2.3:8080"),
            "https://abcdw.example.com:8443/data-sources/erp?tab=rows");
        await AssertHttpsRequiredAsync(
            await SendAsync(own, Elsewhere, "/api/references", host: "10.1.2.3:8080"), "https://abcdw.example.com:8443/api/references");
    }

    [Fact]
    public async Task WithoutOneItIsSentToThePortTheHostListensOnOverHttps()
    {
        await using var own = await Api.StartApiAsync(Api.ConnectionString, signedIn: false);
        own.SayListeningOn("http://[::]:8080", "https://[::]:8443");
        AssertSentTo(
            await SendAsync(own, Elsewhere, "/data-transformation", host: "abcdw.example.com:8080"),
            "https://abcdw.example.com:8443/data-transformation");

        // The port browsers take for HTTPS is left out.
        await using var standard = await Api.StartApiAsync(Api.ConnectionString, signedIn: false);
        standard.SayListeningOn("http://[::]:80", "https://[::]:443");
        AssertSentTo(await SendAsync(standard, Elsewhere, "/data-transformation"), "https://abcdw.example.com/data-transformation");
    }

    [Fact]
    public async Task InDevelopmentAHostAnswersOtherMachinesOverPlainHttp()
    {
        await using var own = await Api.StartApiAsync(
            Api.ConnectionString,
            signedIn: false,
            https: new HttpsSettings { IsRequired = false, Proxies = [IPNetwork.Parse($"{Proxy}/32")] });

        Assert.Equal(StatusCodes.Status401Unauthorized, (await SendAsync(own, Elsewhere, "/api/references")).Response.StatusCode);
        Assert.NotEqual(StatusCodes.Status307TemporaryRedirect, (await SendAsync(own, Elsewhere, "/data-sources")).Response.StatusCode);

        // Nor is a browser told to stay on HTTPS, which would follow it to every port of the developer's machine.
        var proxied = await SendAsync(own, Proxy, "/api/references", headers: Forwarded("https"));
        Assert.Equal(StatusCodes.Status401Unauthorized, proxied.Response.StatusCode);
        Assert.False(TellsBrowsersToStayOnHttps(proxied));
    }
}
