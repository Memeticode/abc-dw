using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints for managing connections to other servers.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /connections</term><description>Lists the connections.</description></item>
/// <item><term>POST /connections</term><description>Makes a connection. <c>?preview=true</c> shows what that would do. <c>?test=true</c> tries where it would go and makes nothing.</description></item>
/// <item><term>GET /connections/{id}</term><description>Reads a connection.</description></item>
/// <item><term>GET /connections/{id}/state</term><description>Reaches through a connection, and says what no longer agrees with the database.</description></item>
/// <item><term>PUT /connections/{id}</term><description>Changes where a connection goes, its login, and its password when one is given. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>DELETE /connections/{id}</term><description>Drops a connection. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>POST /connections/{id}/apply-secret</term><description>Hands the database the value that the secret a connection signs in with has now. For a secret the deployment is given from outside, which AbcDw does not see change. <c>?preview=true</c> shows what that would do.</description></item>
/// </list>
/// <para>
/// A connection signs in with a password that is typed, which goes to the database and is
/// kept nowhere else, or with a secret of the deployment that is named, whose value is read
/// where the deployment keeps its secrets and handed to the database the same way.
/// </para>
/// <para>
/// A password comes in with a request and goes to the database, which keeps it with the
/// connection's link. No answer holds one: not a connection, not a preview, not an error.
/// </para>
/// <para>
/// Which kinds of connection the database can make is read from
/// <c>GET /administration/database/connection-kinds</c>. Every endpoint answers 409 with the
/// code <c>database-not-set-up</c> until the tables of the registry have been created.
/// </para>
/// </remarks>
internal static class ConnectionEndpoints
{
    public static void MapConnectionEndpoints(this IEndpointRouteBuilder api)
    {
        // The connections there are head the tree of data sources, which everyone who is signed in sees.
        var connections = api.MapGroup("/connections").WithMetadata(ApiAccess.ShownToAll);
        connections.MapGet("/", ListAsync);
        connections.MapPost("/", CreateAsync);
        connections.MapGet("/{id}", GetAsync);
        connections.MapGet("/{id}/state", GetStateAsync);
        connections.MapPut("/{id}", ChangeAsync);
        connections.MapDelete("/{id}", DropAsync);
        connections.MapPost("/{id}/apply-secret", ApplySecretAsync);
    }

    private static async Task<IResult> ListAsync(HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var connections = await new DataConnectionController(sql).ListAsync(ApiUser.Context(http), cancellationToken);
        return Results.Ok(connections.Select(ConnectionDto.From));
    }

    private static async Task<IResult> CreateAsync(
        CreateConnectionRequest request,
        bool? preview,
        bool? test,
        HttpContext http,
        ISqlDbController sql,
        SecretStoreSettings settings,
        CancellationToken cancellationToken)
    {
        if (request.Kind is not { } kind)
        {
            return ApiErrors.BadRequest("The kind of connection was not given.");
        }

        var connections = new DataConnectionController(sql);
        var context = ApiUser.Context(http);
        var connection = request.ToConnection(kind);
        var password = await PasswordOfAsync(request.Password, connection.PasswordSecret, sql, settings, context, cancellationToken)
            ?? new SqlSecret("");

        if (test == true)
        {
            return Results.Ok(ConnectionTestDto.From(
                await connections.TestAsync(connection, password, context, cancellationToken)));
        }

        if (preview == true)
        {
            var plan = await connections.PlanCreateAsync(connection, password, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await connections.CreateAsync(connection, password, context, cancellationToken);
        return Results.Created($"{AbcDwApi.BasePath}/connections/{connection.Id}", ConnectionDto.From(connection));
    }

    private static async Task<IResult> GetAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var connection = await new DataConnectionController(sql).GetAsync(id, ApiUser.Context(http), cancellationToken);
        return connection is null ? NoSuchConnection(id) : Results.Ok(ConnectionDto.From(connection));
    }

    private static async Task<IResult> GetStateAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var connections = new DataConnectionController(sql);
        var context = ApiUser.Context(http);
        if (await connections.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchConnection(id);
        }

        return Results.Ok(ConnectionStateDto.From(await connections.GetStateAsync(id, context, cancellationToken)));
    }

    private static async Task<IResult> ChangeAsync(
        string id,
        ChangeConnectionRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        SecretStoreSettings settings,
        CancellationToken cancellationToken)
    {
        var connections = new DataConnectionController(sql);
        var context = ApiUser.Context(http);
        if (await connections.GetAsync(id, context, cancellationToken) is not { } current)
        {
            return NoSuchConnection(id);
        }

        var connection = request.ToConnection(current);
        var password = await PasswordOfAsync(request.Password, request.PasswordSecret, sql, settings, context, cancellationToken);

        if (preview == true)
        {
            var plan = await connections.PlanChangeAsync(connection, password, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await connections.ChangeAsync(connection, password, context, cancellationToken);
        return Results.Ok(ConnectionDto.From(connection));
    }

    /// <summary>
    /// The password a request gives: the one that was typed, or the value of the secret it
    /// names, read from the deployment's secrets, or null when it gives neither.
    /// </summary>
    /// <exception cref="ArgumentException">The request gives both a typed password and a secret.</exception>
    /// <exception cref="InvalidOperationException">There is no secret of the name, or it cannot be opened.</exception>
    private static async Task<SqlSecret?> PasswordOfAsync(
        string? typed,
        string? secret,
        ISqlDbController sql,
        SecretStoreSettings settings,
        SqlContext context,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return typed is null ? null : new SqlSecret(typed);
        }

        if (!string.IsNullOrEmpty(typed))
        {
            throw new ArgumentException(
                "A connection signs in with a password that is typed, or with a secret that is named, and not with both.");
        }

        return await new SecretStore(sql, settings).GetAsync(secret.Trim(), context, cancellationToken);
    }

    /// <summary>
    /// Hands the database the value the connection's secret has now, as its password. For a
    /// secret the deployment is given from outside, which AbcDw does not see change.
    /// </summary>
    private static async Task<IResult> ApplySecretAsync(
        string id,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        SecretStoreSettings settings,
        CancellationToken cancellationToken)
    {
        var connections = new DataConnectionController(sql);
        var context = ApiUser.Context(http);
        if (await connections.GetAsync(id, context, cancellationToken) is not { } connection)
        {
            return NoSuchConnection(id);
        }

        if (connection.PasswordSecret is not { } secret)
        {
            throw new InvalidOperationException(
                $"Connection '{id}' signs in with a password that was typed, so there is no secret to take it from again.");
        }

        var value = await new SecretStore(sql, settings).GetAsync(secret, context, cancellationToken);
        var plan = await connections.PlanChangeAsync(connection, value, context, cancellationToken);
        if (preview == true)
        {
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await sql.ExecuteAsync(plan, context, cancellationToken);
        return Results.Ok(ConnectionDto.From(connection));
    }

    private static async Task<IResult> DropAsync(
        string id, bool? preview, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var connections = new DataConnectionController(sql);
        var context = ApiUser.Context(http);
        if (await connections.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchConnection(id);
        }

        if (preview == true)
        {
            var plan = await connections.PlanDropAsync(id, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await connections.DropAsync(id, context, cancellationToken);
        return Results.NoContent();
    }

    private static IResult NoSuchConnection(string id) => ApiErrors.NotFound($"Connection '{id}' does not exist.");
}
