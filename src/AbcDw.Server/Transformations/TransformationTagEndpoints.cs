using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints for the tags transformations can be marked with.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /transformation-tags</term><description>Lists the tags, in order of their names.</description></item>
/// <item><term>POST /transformation-tags</term><description>Creates a tag, and answers with it under the number it was given. With <c>?preview=true</c>, says what that would do.</description></item>
/// <item><term>GET /transformation-tags/{id}</term><description>Reads one tag, by its number.</description></item>
/// <item><term>PUT /transformation-tags/{id}</term><description>Changes a tag: it becomes what is given, whole, and stays the same tag under another name. With <c>?preview=true</c>, says what that would do.</description></item>
/// <item><term>DELETE /transformation-tags/{id}</term><description>Deletes a tag. With <c>?preview=true</c>, says what that would do.</description></item>
/// </list>
/// <para>
/// The tags are read by everyone who is signed in and changed by an engineer, as the
/// transformations they mark are.
/// </para>
/// </remarks>
internal static class TransformationTagEndpoints
{
    public static void MapTransformationTagEndpoints(this IEndpointRouteBuilder api)
    {
        // Not under /transformations, where the word after it is the ID of one.
        var tags = api.MapGroup("/transformation-tags");
        tags.MapGet("/", ListAsync);
        tags.MapPost("/", CreateAsync);
        tags.MapGet("/{id:int}", GetAsync);
        tags.MapPut("/{id:int}", ChangeAsync);
        tags.MapDelete("/{id:int}", DeleteAsync);
    }

    private static async Task<IResult> ListAsync(
        HttpContext http, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken)
    {
        var tags = await new DataTransformationTagController(sql, clock).ListAsync(ApiUser.Context(http), cancellationToken);
        return Results.Ok(tags.Select(TransformationTagDto.From).ToArray());
    }

    private static async Task<IResult> GetAsync(
        int id, HttpContext http, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken)
    {
        var tag = await new DataTransformationTagController(sql, clock).FindAsync(id, ApiUser.Context(http), cancellationToken);
        return tag is null ? NoSuchTag(id) : Results.Ok(TransformationTagDto.From(tag));
    }

    private static async Task<IResult> CreateAsync(
        TransformationTagRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var controller = new DataTransformationTagController(sql, clock);
        var tag = request.ToTag();
        if (preview == true)
        {
            var plan = await controller.PlanCreateAsync(tag, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        var created = await controller.CreateAsync(tag, context, cancellationToken);
        return Results.Created($"{AbcDwApi.BasePath}/transformation-tags/{created.Id}", TransformationTagDto.From(created));
    }

    private static async Task<IResult> ChangeAsync(
        int id,
        TransformationTagRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var controller = new DataTransformationTagController(sql, clock);
        if (await controller.FindAsync(id, context, cancellationToken) is null)
        {
            return NoSuchTag(id);
        }

        var tag = request.ToTag(id);
        if (preview == true)
        {
            var plan = await controller.PlanChangeAsync(tag, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await controller.ChangeAsync(tag, context, cancellationToken);
        var changed = await controller.FindAsync(id, context, cancellationToken);
        return changed is null ? NoSuchTag(id) : Results.Ok(TransformationTagDto.From(changed));
    }

    private static async Task<IResult> DeleteAsync(
        int id, bool? preview, HttpContext http, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var controller = new DataTransformationTagController(sql, clock);
        if (await controller.FindAsync(id, context, cancellationToken) is null)
        {
            return NoSuchTag(id);
        }

        if (preview == true)
        {
            var plan = await controller.PlanDeleteAsync(id, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await controller.DeleteAsync(id, context, cancellationToken);
        return Results.NoContent();
    }

    private static IResult NoSuchTag(int id) => ApiErrors.NotFound($"There is no tag with the number {id}.");
}
