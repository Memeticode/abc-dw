using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints for the tags transformations can be marked with.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /transformation-tags</term><description>Lists the tags, in order of their names, each with how many transformations are marked with it.</description></item>
/// <item><term>POST /transformation-tags</term><description>Creates a tag, and answers with it under the number it was given. With <c>?preview=true</c>, says what that would do.</description></item>
/// <item><term>GET /transformation-tags/{id}</term><description>Reads one tag, by its number.</description></item>
/// <item><term>PUT /transformation-tags/{id}</term><description>Changes a tag: it becomes what is given, whole, and stays the same tag under another name. With <c>?preview=true</c>, says what that would do.</description></item>
/// <item><term>DELETE /transformation-tags/{id}</term><description>Deletes a tag, and takes it from the transformations that are marked with it. With <c>?preview=true</c>, says what that would do, and which transformations lose it, as a warning.</description></item>
/// </list>
/// <para>
/// A transformation is marked with tags where it is registered and changed, and by an endpoint
/// of its own, which <see cref="TransformationEndpoints"/> lists.
/// </para>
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
        var context = ApiUser.Context(http);
        var controller = new DataTransformationTagController(sql, clock);
        var tags = await controller.ListAsync(context, cancellationToken);
        var counts = await controller.CountTransformationsAsync(context, cancellationToken);
        return Results.Ok(tags.Select(tag => TransformationTagDto.From(tag, counts)).ToArray());
    }

    private static async Task<IResult> GetAsync(
        int id, HttpContext http, ISqlDbController sql, TimeProvider clock, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var controller = new DataTransformationTagController(sql, clock);
        var tag = await controller.FindAsync(id, context, cancellationToken);
        return tag is null
            ? NoSuchTag(id)
            : Results.Ok(TransformationTagDto.From(tag, await controller.CountTransformationsAsync(context, cancellationToken)));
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
        return Results.Created(
            $"{AbcDwApi.BasePath}/transformation-tags/{created.Id}",
            TransformationTagDto.From(created, new Dictionary<int, int>()));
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
        return changed is null
            ? NoSuchTag(id)
            : Results.Ok(TransformationTagDto.From(changed, await controller.CountTransformationsAsync(context, cancellationToken)));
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
            // What deleting it costs beyond the tag itself: the transformations that lose it.
            var marked = (await new DataTransformationController(sql).GetTagIdsAsync(context, cancellationToken))
                .Where(each => each.Value.Contains(id))
                .Select(each => each.Key)
                .Order(StringComparer.Ordinal)
                .ToArray();
            string[] warnings = marked.Length == 0
                ? []
                : [$"{(marked.Length == 1 ? "1 transformation is" : $"{marked.Length} transformations are")} marked with it, and " +
                   $"{(marked.Length == 1 ? "loses" : "lose")} it: {string.Join(", ", marked)}."];
            var plan = await controller.PlanDeleteAsync(id, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken, warnings));
        }

        await controller.DeleteAsync(id, context, cancellationToken);
        return Results.NoContent();
    }

    private static IResult NoSuchTag(int id) => ApiErrors.NotFound($"There is no tag with the number {id}.");
}
