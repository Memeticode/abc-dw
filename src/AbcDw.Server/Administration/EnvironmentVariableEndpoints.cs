using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints for the deployment's environment variables.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /administration/environment/variables</term><description>Lists the variables there are, in order of their names, each with its kind, its value, what it is for, and who gave it that and when.</description></item>
/// <item><term>GET /administration/environment/variables/changes</term><description>Lists every change to every variable, the latest first: what each was given each time, and that it was removed when it was, with who made the change, when, and why.</description></item>
/// <item><term>PUT /administration/environment/variables/{name}</term><description>Sets a variable: makes one of that name, or gives the one there is another kind, value, or description. A variable that is given another value has the views of the transformations and validations that name it made again with it, in the same change. <c>?preview=true</c> shows what that would do. <c>comment</c> in the body says why.</description></item>
/// <item><term>DELETE /administration/environment/variables/{name}</term><description>Removes a variable that nothing names. <c>?preview=true</c> shows what that would do, and <c>?comment=</c> says why.</description></item>
/// </list>
/// <para>
/// A variable is a named value that differs from one deployment to the next. Everyone who is
/// signed in reads them, since what a definition means depends on them, and an administrator
/// changes them. A variable is no secret: every value it had is kept and shown.
/// </para>
/// <para>
/// The SQL of a transformation or a validation names a variable with the tag
/// <c>{env:name}</c>, and what the database is given has the variable's value there, written
/// as a value of its kind. Each variable says what names it, under <c>usedBy</c>. One that
/// something names keeps its kind and cannot be removed, which is answered with 409.
/// </para>
/// </remarks>
internal static class EnvironmentVariableEndpoints
{
    public static void MapEnvironmentVariableEndpoints(this IEndpointRouteBuilder api)
    {
        var variables = api.MapGroup("/administration/environment/variables").WithMetadata(ApiAccess.ShownToAll);
        variables.MapGet("/", ListAsync);
        variables.MapGet("/changes", GetChangesAsync);
        variables.MapPut("/{name}", SetAsync);
        variables.MapDelete("/{name}", RemoveAsync);
    }

    private static async Task<IResult> ListAsync(HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var variables = new EnvironmentVariableController(sql);
        var listed = await variables.ListAsync(context, cancellationToken);
        var uses = await variables.GetUsesAsync(context, cancellationToken);
        return Results.Ok(listed.Select(latest => EnvironmentVariableDto.From(latest, uses[latest.Name])));
    }

    private static async Task<IResult> GetChangesAsync(
        HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var changes = await new EnvironmentVariableController(sql).GetChangesAsync(ApiUser.Context(http), cancellationToken);
        return Results.Ok(changes.Select(EnvironmentVariableChangeDto.From));
    }

    private static async Task<IResult> SetAsync(
        string name,
        SetEnvironmentVariableRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var variables = new EnvironmentVariableController(sql);
        var context = ApiUser.Context(http, request.Comment);
        var variable = request.ToVariable(name);
        if (preview == true)
        {
            var plan = await variables.PlanSetAsync(variable, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await variables.SetAsync(variable, context, cancellationToken);
        return Results.Ok(EnvironmentVariableDto.From(
            (await variables.GetAsync(name, context, cancellationToken))!,
            (await variables.GetUsesAsync(context, cancellationToken))[name]));
    }

    private static async Task<IResult> RemoveAsync(
        string name,
        bool? preview,
        string? comment,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var variables = new EnvironmentVariableController(sql);
        var context = ApiUser.Context(http, comment);
        if (await variables.GetAsync(name, context, cancellationToken) is null)
        {
            return ApiErrors.NotFound($"There is no environment variable '{name}'.");
        }

        if (preview == true)
        {
            var plan = await variables.PlanRemoveAsync(name, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await variables.RemoveAsync(name, context, cancellationToken);
        return Results.NoContent();
    }
}
