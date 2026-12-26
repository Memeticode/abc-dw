using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>
/// The endpoints that show how a deployment is set up, that prepare its database, and that
/// say what the deployment calls itself.
/// </summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /administration/environment</term><description>Reads what the deployment calls itself: its name, its environment tag, whether the tag is shown, and its colour, with who changed it last and when.</description></item>
/// <item><term>PUT /administration/environment</term><description>Gives the deployment another name, tag, and colour, all of them at once: what is left out is taken away. <c>?preview=true</c> shows what that would do. <c>comment</c> in the body says why.</description></item>
/// <item><term>GET /administration/database</term><description>Reads the engine and where the settings of the database point. The database is not asked.</description></item>
/// <item><term>GET /administration/database/state</term><description>Asks the database whether it answers, for its version, and which of AbcDw's schemas and tables it lacks.</description></item>
/// <item><term>POST /administration/database/setup</term><description>Creates the schemas and tables the database lacks. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>POST /administration/database/snapshot-reads/enable</term><description>Makes the database give each statement one view of the data, where that is a setting of the database and is off. No connection is ended for it: when something else is connected the answer is 409 and says what to do. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>GET /administration/database/connection-kinds</term><description>Tells, for each kind of connection, whether the database can make connections of that kind, and whether it can read the constraints and indexes of the tables such a connection reaches.</description></item>
/// <item><term>GET /administration/database/shapes</term><description>Tells whether the database can hold shapes, columns of the kinds Geography and Geometry, and why not when it cannot.</description></item>
/// <item><term>POST /administration/database/shapes/enable</term><description>Installs in the database what holding shapes needs and it lacks. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>POST /administration/database/connection-kinds/{kind}/enable</term><description>Installs in the database what connections of a kind need and it lacks, for both. <c>?preview=true</c> shows what that would do.</description></item>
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
/// <para>
/// What a kind of connection needs, such as an extension, is likewise installed here and
/// nowhere else, and only when someone asks. A database whose login may not install it says
/// what its administrator can do.
/// </para>
/// </remarks>
internal static class AdministrationEndpoints
{
    public static void MapAdministrationEndpoints(this IEndpointRouteBuilder api)
    {
        var database = api.MapGroup("/administration/database").WithMetadata(ApiAccess.Administration);
        database.MapGet("/", (ISqlDbController sql) => Results.Ok(DatabaseDto.From(sql)));
        database.MapGet("/state", GetStateAsync);
        database.MapPost("/setup", SetUpAsync);
        database.MapPost("/snapshot-reads/enable", EnableSnapshotReadsAsync);
        database.MapGet("/connection-kinds", GetConnectionKindsAsync);
        database.MapPost("/connection-kinds/{kind}/enable", EnableConnectionKindAsync);
        database.MapGet("/shapes", GetShapesAsync);
        database.MapPost("/shapes/enable", EnableShapesAsync);

        // What the deployment calls itself is shown to everyone who is signed in, at the top of the navigation.
        var environment = api.MapGroup("/administration/environment").WithMetadata(ApiAccess.ShownToAll);
        environment.MapGet("/", GetEnvironmentAsync);
        environment.MapPut("/", SetEnvironmentAsync);
    }

    private static async Task<IResult> GetEnvironmentAsync(
        HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var revisions = await new DeploymentEnvironmentController(sql)
            .GetRevisionsAsync(ApiUser.Context(http), cancellationToken);
        return Results.Ok(EnvironmentDto.From(revisions.FirstOrDefault()));
    }

    private static async Task<IResult> SetEnvironmentAsync(
        SetEnvironmentRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var environments = new DeploymentEnvironmentController(sql);
        var context = ApiUser.Context(http, request.Comment);
        var environment = request.ToEnvironment();
        if (preview == true)
        {
            var plan = await environments.PlanSetAsync(environment, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await environments.SetAsync(environment, context, cancellationToken);
        var revisions = await environments.GetRevisionsAsync(context, cancellationToken);
        return Results.Ok(EnvironmentDto.From(revisions.FirstOrDefault()));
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

    private static async Task<IResult> EnableSnapshotReadsAsync(
        bool? preview, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var database = new AbcDwDatabase(sql);
        var context = ApiUser.Context(http);
        if (preview == true)
        {
            var plan = new BatchCommand([new EnableSnapshotReadsCommand()]);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await database.EnableSnapshotReadsAsync(context, cancellationToken);
        return Results.Ok(DatabaseStateDto.From(await database.GetStateAsync(cancellationToken)));
    }

    private static async Task<IResult> GetConnectionKindsAsync(
        HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var kinds = await sql.QueryAsync(new GetLinkKindsQuery(), ApiUser.Context(http), cancellationToken);
        return Results.Ok(kinds.Select(ConnectionKindDto.From));
    }

    private static async Task<IResult> GetShapesAsync(HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
        Results.Ok(ShapeSupportDto.From(await sql.QueryAsync(new GetShapeSupportQuery(), ApiUser.Context(http), cancellationToken)));

    private static async Task<IResult> EnableShapesAsync(
        bool? preview, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var plan = new BatchCommand([new EnableShapesCommand()]);
        if (preview == true)
        {
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await sql.ExecuteAsync(plan, context, cancellationToken);
        return Results.Ok(ShapeSupportDto.From(await sql.QueryAsync(new GetShapeSupportQuery(), context, cancellationToken)));
    }

    private static async Task<IResult> EnableConnectionKindAsync(
        SqlLinkKind kind, bool? preview, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var plan = new BatchCommand([new EnableLinkKindCommand(kind)]);
        if (preview == true)
        {
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await sql.ExecuteAsync(plan, context, cancellationToken);
        var kinds = await sql.QueryAsync(new GetLinkKindsQuery(), context, cancellationToken);
        return Results.Ok(kinds.Select(ConnectionKindDto.From));
    }
}
