using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AbcDw.Server;

/// <summary>Adds the AbcDw HTTP API to an ASP.NET Core application.</summary>
/// <remarks>
/// The application that hosts the API registers an <see cref="ISqlDbController"/> for the
/// deployment's database. The API itself knows nothing about which database engine that is.
/// </remarks>
public static class AbcDwApi
{
    /// <summary>The path every endpoint of the API starts with.</summary>
    public const string BasePath = "/api";

    /// <summary>
    /// Registers what the API needs to read requests and write answers, and what the host
    /// does with refresh runs beside that, as <see cref="HostedRefreshRuns"/> describes.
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

        // What the host does by itself as it starts, beside answering requests.
        services.AddSingleton<HostedRefreshRuns>();
        services.AddHostedService(provider => provider.GetRequiredService<HostedRefreshRuns>());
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

        var api = app.MapGroup(BasePath).AddEndpointFilter(ApiErrors.Filter);
        api.MapGet("/health", HealthAsync);
        api.MapGet("/me", (HttpContext http) => Results.Ok(ApiUser.Describe(http)));
        api.MapAdministrationEndpoints();
        api.MapSecretEndpoints();
        api.MapReferenceEndpoints();
        api.MapConnectionEndpoints();
        api.MapDataSourceEndpoints();
        api.MapTransformationEndpoints();
        api.MapValidationEndpoints();

        // A path under /api that no endpoint handles is an error, not a page of the front end.
        api.MapFallback(() => ApiErrors.NotFound("There is no such endpoint."));
        return app;
    }

    /// <summary>Says whether the API can reach the database.</summary>
    private static async Task<IResult> HealthAsync(ISqlDbController sql, CancellationToken cancellationToken)
    {
        try
        {
            await sql.QueryAsync(new SchemaExistsQuery(ReferenceData.Schema), cancellationToken: cancellationToken);
            return Results.Ok(new HealthDto("ok"));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "The database cannot be reached",
                detail: error.Message);
        }
    }
}

/// <summary>The answer of the health endpoint.</summary>
/// <param name="Database"><c>ok</c> when the database answers.</param>
public sealed record HealthDto(string Database);
