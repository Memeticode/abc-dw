using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// That every endpoint of the API asks for someone who is signed in, and for the role its
/// part of the API takes. The endpoints are read from the API itself, so one that is added
/// is held to this without anyone thinking of it.
/// </summary>
public sealed class AccessApiTests(ApiFixture api) : ApiTests(api)
{
    /// <summary>The endpoints that are how someone comes to be signed in, and the one that says whether the database answers.</summary>
    private static readonly (string Method, string Path)[] OpenToAll =
    [
        ("GET", "/api/health"),
        ("GET", "/api/session"),
        ("POST", "/api/session"),
        ("DELETE", "/api/session"),
        ("PUT", "/api/session/password"),
        ("POST", "/api/setup"),

        // Where a browser is sent to sign in with a sign-in method, where its provider sends it back to,
        // where a name and a password are sent for a method whose directory checks them, and where a browser
        // shows the ticket it has for whoever is signed in to Windows.
        ("GET", "/api/session/methods/nothing_of_this_name/start"),
        ("GET", "/api/session/methods/nothing_of_this_name/callback"),
        ("POST", "/api/session/methods/nothing_of_this_name"),
        ("GET", "/api/session/methods/nothing_of_this_name/windows"),
    ];

    /// <summary>The parts of the API that say how the deployment is set up, which a consumer does not read.</summary>
    private static readonly string[] ForEngineersToRead =
        [
            "/api/administration/database", "/api/administration/secrets", "/api/administration/users",
            "/api/administration/sign-in-methods", "/api/administration/password-sign-in", "/api/administration/agent",
            "/api/administration/directories",
        ];

    /// <summary>
    /// What whoever is signed in sends something other than a GET to, whatever their role: what is a user's
    /// own, which is their chats with the agent, and what changes nothing but carries too much for a GET,
    /// which is checking a report, reading a page of one, listing what a selection of one can be chosen
    /// from, reading a page of a query, and reading a page of the entities of a population as they are
    /// listed without one.
    /// </summary>
    private static readonly string[] ForEveryoneToChange =
        ["/api/agent", "/api/reports/describe", "/api/reports/pages", "/api/reports/options", "/api/semantic/queries/pages", "/api/semantic/members/pages"];

    /// <summary>The parts of the API that only an administrator changes.</summary>
    private static readonly string[] ForAdministratorsToChange =
        ["/api/administration/", "/api/connections", "/api/directory-connections"];

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, (string Method, string Path) endpoint) =>
        client.SendAsync(new HttpRequestMessage(new HttpMethod(endpoint.Method), endpoint.Path)
        {
            Content = endpoint.Method == "GET" ? null : JsonContent.Create(new { }),
        });

    /// <summary>Whether an endpoint is the one that saves a report, which whoever is signed in does. Removing one takes an engineer.</summary>
    private static bool IsSavingAReport((string Method, string Path) endpoint) =>
        endpoint.Method == "PUT" && endpoint.Path.StartsWith("/api/reports/", StringComparison.Ordinal);

    /// <summary>
    /// Whether an endpoint looks into a directory of a connection: what it holds, or what a file of it says,
    /// before any data source reads it, or what is wrong with the files a source has not loaded yet. That is
    /// for those who make and load data sources, and so not for a consumer.
    /// </summary>
    private static bool IsLookingIntoADirectory((string Method, string Path) endpoint) =>
        (endpoint.Path.StartsWith("/api/directory-connections/", StringComparison.Ordinal)
            && (endpoint.Path.EndsWith("/contents", StringComparison.Ordinal)
                || endpoint.Path.EndsWith("/preview", StringComparison.Ordinal)))
        || (endpoint.Path.StartsWith("/api/data-sources/", StringComparison.Ordinal)
            && endpoint.Path.EndsWith("/files/check", StringComparison.Ordinal));

    private static bool StartsWithAny(string path, string[] parts) =>
        parts.Any(part => path.StartsWith(part, StringComparison.Ordinal));

    [Fact]
    public async Task EveryEndpointButThoseForSigningInRefusesWhoeverIsNotSignedIn()
    {
        var endpoints = Api.Shared.Endpoints;
        Assert.True(endpoints.Count > 90, $"Only {endpoints.Count} endpoints were found.");
        Assert.All(OpenToAll, open => Assert.Contains(open, endpoints));

        // Nobody, and someone who holds what is no session: one that was made up, or has ended.
        var nobody = Api.Shared.Anonymous();
        var holdingNothing = Api.Shared.Anonymous();
        holdingNothing.DefaultRequestHeaders.Add("Cookie", $"{TestApi.SessionCookie}={new string('x', 43)}");

        foreach (var endpoint in endpoints.Except(OpenToAll))
        {
            foreach (var client in new[] { nobody, holdingNothing })
            {
                var answer = await SendAsync(client, endpoint);
                var body = await answer.Content.ReadAsStringAsync();
                Assert.True(
                    answer.StatusCode == HttpStatusCode.Unauthorized && body.Contains("not-signed-in"),
                    $"{endpoint.Method} {endpoint.Path} answered {(int)answer.StatusCode} to someone who is not signed in: {body}");
            }
        }

        // An address that is no endpoint says no more to them than one that is.
        await AssertProblemAsync(await nobody.GetAsync("/api/no-such-endpoint"), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AConsumerReadsWhatTheWarehouseHoldsAndChangesNothing()
    {
        var consumer = await Api.Shared.SignedInAsAsync(UserRole.Consumer);

        foreach (var endpoint in Api.Shared.Endpoints.Except(OpenToAll))
        {
            var answer = await SendAsync(consumer, endpoint);
            var body = await answer.Content.ReadAsStringAsync();
            var refused = (endpoint.Method != "GET" && !StartsWithAny(endpoint.Path, ForEveryoneToChange) && !IsSavingAReport(endpoint))
                || StartsWithAny(endpoint.Path, ForEngineersToRead)
                || IsLookingIntoADirectory(endpoint);
            if (refused)
            {
                Assert.True(
                    answer.StatusCode == HttpStatusCode.Forbidden && body.Contains("yours is Consumer"),
                    $"{endpoint.Method} {endpoint.Path} answered {(int)answer.StatusCode} to a consumer: {body}");
            }
            else
            {
                Assert.False(
                    answer.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized,
                    $"{endpoint.Method} {endpoint.Path} refused a consumer: {body}");
            }
        }

        // What everyone is shown of how the deployment is set up: what it calls itself, and the connections there are.
        await ReadAsync(await consumer.GetAsync("/api/administration/environment"), HttpStatusCode.OK);
        await ReadAsync(await consumer.GetAsync("/api/connections"), HttpStatusCode.OK);
        await ReadAsync(await consumer.GetAsync("/api/references"), HttpStatusCode.OK);
        var session = await ReadAsync(await consumer.GetAsync("/api/session"), HttpStatusCode.OK);
        Assert.Equal("Consumer", session["user"]!["role"]!.GetValue<string>());
    }

    [Fact]
    public async Task AnEngineerChangesWhatTheWarehouseHoldsAndOnlyReadsHowTheDeploymentIsSetUp()
    {
        var engineer = await Api.Shared.SignedInAsAsync(UserRole.Engineer);

        // Refused before anything of the request is looked at, so that what was sent does not matter.
        foreach (var endpoint in Api.Shared.Endpoints.Except(OpenToAll)
            .Where(endpoint => endpoint.Method != "GET" && StartsWithAny(endpoint.Path, ForAdministratorsToChange)))
        {
            var answer = await SendAsync(engineer, endpoint);
            var body = await answer.Content.ReadAsStringAsync();
            Assert.True(
                answer.StatusCode == HttpStatusCode.Forbidden && body.Contains("takes the role Administrator"),
                $"{endpoint.Method} {endpoint.Path} answered {(int)answer.StatusCode} to an engineer: {body}");
        }

        // How the deployment is set up is theirs to read.
        foreach (var path in ForEngineersToRead)
        {
            await ReadAsync(await engineer.GetAsync(path), HttpStatusCode.OK);
        }

        // What the warehouse holds is theirs to change, and is recorded under their name.
        var id = Unique();
        await ReadAsync(
            await engineer.PostAsJsonAsync("/api/references", Countries(id)), HttpStatusCode.Created);
        var changes = await ReadAsync(await engineer.GetAsync($"/api/references/{id}/definition-changes"), HttpStatusCode.OK);
        Assert.Equal("test_engineer", changes.AsArray()[0]!["changedBy"]!.GetValue<string>());
    }
}
