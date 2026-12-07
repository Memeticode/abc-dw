using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints that show how a deployment is set up, and that prepare its database.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /administration/database</term><description>Reads the engine and where the settings of the database point. The database is not asked.</description></item>
/// <item><term>GET /administration/database/state</term><description>Asks the database whether it answers, for its version, and which of AbcDw's schemas and tables it lacks.</description></item>
/// <item><term>POST /administration/database/setup</term><description>Creates the schemas and tables the database lacks. <c>?preview=true</c> shows what that would do.</description></item>
/// </list>
/// <para>
/// The settings themselves are the host's: they are read here and changed in the host's
/// configuration. What the settings say is kept apart from what the database answers, so it
/// can be shown at once, and still be shown when the database does not answer.
/// </para>
/// <para>
/// Setting up is the one place where AbcDw's own schemas and tables are created. The other
/// endpoints answer 409 with the code <c>database-not-set-up</c> when they need one that is missing.
/// </para>
/// </remarks>
internal static class AdministrationEndpoints
{
    public static void MapAdministrationEndpoints(this IEndpointRouteBuilder api)
    {
        var database = api.MapGroup("/administration/database");
        database.MapGet("/", (ISqlDbController sql) => Results.Ok(DatabaseDto.From(sql)));
        database.MapGet("/state", GetStateAsync);
        database.MapPost("/setup", SetUpAsync);
    }

    private static async Task<IResult> GetStateAsync(ISqlDbController sql, CancellationToken cancellationToken) =>
        Results.Ok(DatabaseStateDto.From(await new AbcDwDatabase(sql).GetStateAsync(cancellationToken)));

    private static async Task<IResult> SetUpAsync(
        bool? preview, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var database = new AbcDwDatabase(sql);
        var context = ApiUser.Context(http);
        if (preview == true)
        {
            var plan = await database.PlanSetUpAsync(cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await database.SetUpAsync(context, cancellationToken);
        return Results.Ok(DatabaseStateDto.From(await database.GetStateAsync(cancellationToken)));
    }
}
