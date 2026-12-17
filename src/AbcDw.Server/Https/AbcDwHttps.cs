using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;

namespace AbcDw.Server;

/// <summary>
/// Keeps what other machines send the host on HTTPS, as <see cref="HttpsSettings"/> says.
/// </summary>
/// <remarks>
/// <para>
/// How a request came, over HTTPS or not and from which address, is taken from the proxy it
/// came through when that is one of <see cref="HttpsSettings.Proxies"/> or a proxy on this
/// machine. Anyone else's word on it is not taken.
/// </para>
/// <para>
/// Outside development a request from another machine that came over plain HTTP is not
/// answered. A page is sent to the same address over HTTPS. A request to the API is refused,
/// so that a script that was given the wrong address is told so, rather than sending its
/// password that way every time. Let through is the one request that asks whether the
/// database answers, which a load balancer asks over plain HTTP and which says nothing else.
/// A request from this machine is answered however it came. And every answer over HTTPS tells
/// the browser to use nothing but HTTPS for the deployment's host name, so that it never sends
/// a password otherwise, even when it is given an http link.
/// </para>
/// </remarks>
public static class AbcDwHttps
{
    /// <summary>The <c>code</c> of the problem that says a request to the API came over plain HTTP from another machine.</summary>
    public const string HttpsRequiredCode = "https-required";

    /// <summary>How long a browser uses nothing but HTTPS for the deployment's host name after it last heard so.</summary>
    public static readonly TimeSpan BrowsersStayOnHttpsFor = TimeSpan.FromDays(365);

    /// <summary>The endpoint that says whether the database answers, as <see cref="AbcDwApi"/> maps it.</summary>
    private static readonly PathString HealthPath = $"{AbcDwApi.BasePath}/health";

    /// <summary>Registers what keeping requests on HTTPS needs, with the host's settings for it.</summary>
    public static IServiceCollection AddAbcDwHttps(this IServiceCollection services, HttpsSettings settings)
    {
        services.AddSingleton(settings);
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            // The scheme a request came over and the address it came from, through as many of the
            // proxies as it passed. A proxy on this machine is taken at its word without being
            // named, which it is when nothing is said.
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = null;
            foreach (var proxy in settings.Proxies)
            {
                options.KnownIPNetworks.Add(proxy);
            }
        });
        services.AddHsts(options => options.MaxAge = BrowsersStayOnHttpsFor);
        return services;
    }

    /// <summary>
    /// Adds keeping requests on HTTPS to the application. It goes before anything else that
    /// reads a request, so that nothing reads one that is not to be answered.
    /// </summary>
    public static WebApplication UseAbcDwHttps(this WebApplication app)
    {
        var settings = app.Services.GetRequiredService<HttpsSettings>();
        app.UseForwardedHeaders();
        if (!settings.IsRequired)
        {
            return app;
        }

        app.UseHsts();

        // The port the host listens on over HTTPS is known once it listens, which is before the first request.
        var httpsPort = new Lazy<int?>(() => HttpsPortOf(app.Services.GetRequiredService<IServer>()));
        app.Use((context, next) => KeepOnHttpsAsync(context, next, settings, httpsPort));
        return app;
    }

    private static Task KeepOnHttpsAsync(
        HttpContext context, RequestDelegate next, HttpsSettings settings, Lazy<int?> httpsPort)
    {
        var request = context.Request;
        if (request.IsHttps || IsFromThisMachine(context.Connection.RemoteIpAddress) || IsHealthCheck(request))
        {
            return next(context);
        }

        // The same address over HTTPS: at the public address when there is one, and otherwise at
        // the host the request named, on the port the host listens on over HTTPS.
        var target = settings.PublicUrl is { } publicUrl
            ? publicUrl.GetLeftPart(UriPartial.Authority)
              + request.PathBase.Add(request.Path).ToUriComponent()
              + request.QueryString.ToUriComponent()
            : UriHelper.BuildAbsolute(
                Uri.UriSchemeHttps, HttpsHostOf(request.Host, httpsPort.Value), request.PathBase, request.Path, request.QueryString);

        if (request.Path.StartsWithSegments(AbcDwApi.BasePath))
        {
            return Results.Problem(
                    statusCode: StatusCodes.Status403Forbidden,
                    title: "HTTPS is required",
                    detail: $"This deployment answers other machines over HTTPS only. Send the request to {target}.",
                    extensions: new Dictionary<string, object?> { ["code"] = HttpsRequiredCode })
                .ExecuteAsync(context);
        }

        context.Response.Redirect(target, permanent: false, preserveMethod: true);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Whether a request came from this machine: from a loopback address, or from no address
    /// at all, as through a Unix socket or a named pipe.
    /// </summary>
    private static bool IsFromThisMachine(IPAddress? address) =>
        address is null || IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);

    private static bool IsHealthCheck(HttpRequest request) =>
        (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
        && request.Path.Equals(HealthPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>The host a request named, at the port given when it is not the one browsers assume for HTTPS.</summary>
    private static HostString HttpsHostOf(HostString requested, int? port) =>
        port is { } listening and not 443 ? new HostString(requested.Host, listening) : new HostString(requested.Host);

    /// <summary>The port of the first https address the host listens on, or null when it listens on none.</summary>
    private static int? HttpsPortOf(IServer server)
    {
        foreach (var address in server.Features.Get<IServerAddressesFeature>()?.Addresses ?? [])
        {
            if (!HttpsSettings.IsHttps(address))
            {
                continue;
            }

            try
            {
                return BindingAddress.Parse(address).Port;
            }
            catch (FormatException)
            {
                // Not an address with a port, such as a Unix socket: the next one may be.
            }
        }

        return null;
    }
}
