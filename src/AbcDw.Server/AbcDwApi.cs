using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace AbcDw.Server;

/// <summary>Adds the AbcDw HTTP API to an ASP.NET Core application.</summary>
/// <remarks>
/// <para>
/// The application that hosts the API registers an <see cref="ISqlDbController"/> for the
/// deployment's database. The API itself knows nothing about which database engine that is.
/// </para>
/// <para>
/// It likewise registers an <see cref="IAgentProvider"/> for each provider the agent can be
/// answered by. An application that registers none has an agent that nobody answers for.
/// </para>
/// <para>
/// Every endpoint asks for someone who is signed in, and for the role <see cref="ApiAccess"/>
/// says, but the few that are how someone comes to be signed in, and the one that says
/// whether the database answers.
/// </para>
/// </remarks>
public static class AbcDwApi
{
    /// <summary>The path every endpoint of the API starts with.</summary>
    public const string BasePath = "/api";

    /// <summary>
    /// Registers what the API needs to read requests and write answers, and what the host
    /// does with refresh runs beside that, as <see cref="HostedRefreshRuns"/> describes, and
    /// with the schedules of refreshes, as <see cref="HostedRefreshSchedules"/> does.
    /// </summary>
    public static IServiceCollection AddAbcDwApi(this IServiceCollection services)
    {
        services.ConfigureHttpJsonOptions(options =>
        {
            // Data kinds are read and written by name, such as "Int64", never as a number.
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        });

        // A request that cannot be read, such as one whose JSON does not parse, is an error
        // like any other: it is thrown, and answered as a problem document that says why.
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            if (context.Exception is BadHttpRequestException unreadable)
            {
                context.ProblemDetails.Title = "The request is not valid";
                context.ProblemDetails.Detail = unreadable.InnerException is { } cause
                    ? $"{unreadable.Message} {cause.Message}"
                    : unreadable.Message;
            }
        });

        // A host that says nothing of its secrets keeps none and is given none. One that has a
        // key, or is given secrets from outside, says so before this is called.
        services.TryAddSingleton(SecretStoreSettings.None);

        // Which directories are read is decided where connections to them are made. A host that
        // says nothing more sets no limit on that, and keeps the folder it runs from unread. One
        // that sets a limit, or has more folders of its own, says so before this is called.
        services.TryAddSingleton(new AllowedDirectories(hostFolders: [AppContext.BaseDirectory]));

        // Who a request is made by is the user whose session its cookie is the token of, and
        // every endpoint is held to the role it asks for.
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<SetupCode>();

        // Signing in with a sign-in method: what the host remembers of an attempt while its
        // browser is at the provider, and how providers are asked. A provider is asked through
        // a client of its own name, which follows no redirect a provider answers with, so that
        // the secret it is shown goes nowhere but where the provider said.
        services.AddSingleton<SignInAttempts>();
        services.AddSingleton<OpenIdConnectProvider>();
        services.AddSingleton<ActiveDirectoryProvider>();
        services.AddSingleton<DirectoryHoldBack>();
        services.AddSingleton<WindowsTickets>();
        services
            .AddHttpClient(OpenIdConnectProvider.ClientName, client => client.Timeout = OpenIdConnectProvider.Timeout)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        // Only what telling who a request is made by needs. The whole of ASP.NET Core's
        // authentication would also keep keys of its own on the host's disk, for cookies it
        // encrypts itself, and there are none of those here: a session's cookie is a token
        // that the database knows by its hash.
        services.AddAuthenticationCore(options => options.DefaultScheme = SessionAuthentication.SchemeName);
        services.AddWebEncoders();
        new AuthenticationBuilder(services)
            .AddScheme<AuthenticationSchemeOptions, SessionAuthentication>(SessionAuthentication.SchemeName, null);
        services.AddSingleton<IAuthorizationHandler, ApiAccess.Handler>();
        services.AddAuthorizationBuilder().AddPolicy(
            ApiAccess.PolicyName,
            policy => policy.RequireAuthenticatedUser().AddRequirements(new ApiAccess.Requirement()));

        // What the host does by itself as it starts, beside answering requests.
        services.AddSingleton<HostedRefreshRuns>();
        services.AddHostedService(provider => provider.GetRequiredService<HostedRefreshRuns>());

        // The refreshes that schedules say are due, which a host starts unless it was told not to.
        services.TryAddSingleton(RefreshScheduleSettings.Default);
        services.AddHostedService<HostedRefreshSchedules>();

        // The answers of the agent, which the host has written to their end after the request
        // that asked for one has been answered, and stops as it is stopped itself.
        services.AddSingleton<AgentTools>();
        services.AddSingleton<AgentAnswers>();
        services.AddHostedService(provider => provider.GetRequiredService<AgentAnswers>());
        return services;
    }

    /// <summary>Maps every endpoint of the API under <see cref="BasePath"/>.</summary>
    public static WebApplication MapAbcDwApi(this WebApplication app)
    {
        // Only requests to the API get the API's error answers. The rest of the application,
        // such as the pages of the front end, keeps its own.
        app.UseWhen(
            context => context.Request.Path.StartsWithSegments(BasePath),
            api => api.UseExceptionHandler(new ExceptionHandlerOptions
            {
                // A request that cannot be read is the client's mistake. Anything else that
                // gets this far is ours.
                StatusCodeSelector = error => error is BadHttpRequestException unreadable
                    ? unreadable.StatusCode
                    : StatusCodes.Status500InternalServerError,
            }));

        // A request that changes something says that it comes from a client of the API, which
        // a page of another site cannot make a browser say for it. One that carries a token to
        // sign in with has said so: a browser sends that for no site by itself, and such a
        // request is told by its token and never by a cookie.
        app.UseWhen(
            context => context.Request.Path.StartsWithSegments(BasePath),
            api => api.Use(async (context, next) =>
            {
                var method = context.Request.Method;
                var reads = HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);
                if (reads
                    || context.Request.Headers.ContainsKey(ApiAccess.RequestHeader)
                    || SessionAuthentication.BearerTokenOf(context) is not null)
                {
                    await next(context);
                    return;
                }

                await ApiErrors
                    .BadRequest(
                        $"A request that is not a GET carries the header {ApiAccess.RequestHeader}, with any value, " +
                        "to say that it comes from a client of the API.")
                    .ExecuteAsync(context);
            }));

        // Who makes a request is worked out, and the request held to what its endpoint asks,
        // before anything of the request is read.
        app.UseAuthentication();
        app.UseAuthorization();

        var api = app.MapGroup(BasePath).AddEndpointFilter(ApiErrors.Filter).RequireAuthorization(ApiAccess.PolicyName);
        api.MapGet("/health", HealthAsync).AllowAnonymous();
        api.MapSessionEndpoints();
        api.MapAdministrationEndpoints();
        api.MapEnvironmentVariableEndpoints();
        api.MapUserEndpoints();
        api.MapSignInMethodEndpoints();
        api.MapSecretEndpoints();
        api.MapAgentSettingsEndpoints();
        api.MapAgentEndpoints();
        api.MapReferenceEndpoints();
        api.MapConnectionEndpoints();
        api.MapDataSourceEndpoints();
        api.MapDirectoryEndpoints();
        api.MapTransformationEndpoints();
        api.MapRefreshScheduleEndpoints();
        api.MapTransformationTagEndpoints();
        api.MapValidationEndpoints();
        api.MapSemanticEndpoints();
        api.MapReportEndpoints();

        // A path under /api that no endpoint handles is an error, not a page of the front end.
        api.MapFallback(() => ApiErrors.NotFound("There is no such endpoint."));
        return app;
    }

    /// <summary>
    /// Says whether the API can reach the database. Anyone may ask, so why it cannot is not
    /// part of the answer: that is written to the host's log.
    /// </summary>
    private static async Task<IResult> HealthAsync(
        ISqlDbController sql, ILogger<HealthDto> logger, CancellationToken cancellationToken)
    {
        try
        {
            await sql.QueryAsync(new SchemaExistsQuery(ReferenceData.Schema), cancellationToken: cancellationToken);
            return Results.Ok(new HealthDto("ok"));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning(error, "The database did not answer when the health of the host was asked for.");
            return Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "The database cannot be reached",
                detail: "The deployment's database did not answer. The host's log says why.");
        }
    }
}

/// <summary>The answer of the health endpoint.</summary>
/// <param name="Database"><c>ok</c> when the database answers.</param>
public sealed record HealthDto(string Database);
