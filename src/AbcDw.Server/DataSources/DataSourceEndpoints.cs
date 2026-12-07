using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints for managing data sources and the datasets registered under them.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /data-sources</term><description>Lists the data sources.</description></item>
/// <item><term>POST /data-sources</term><description>Creates a data source.</description></item>
/// <item><term>GET /data-sources/{id}</term><description>Reads a data source and its datasets.</description></item>
/// <item><term>DELETE /data-sources/{id}</term><description>Drops a data source that has no datasets. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>GET /data-sources/{id}/relations</term><description>Lists the relations that can be registered under the data source.</description></item>
/// <item><term>GET /data-sources/{id}/relations/{schema}/{name}/columns</term><description>Reads the columns of such a relation, with the kind each would have.</description></item>
/// <item><term>POST /data-sources/{id}/datasets</term><description>Registers a relation as a dataset. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>GET /data-sources/{id}/datasets/{datasetId}</term><description>Reads a dataset, and what no longer agrees with the database.</description></item>
/// <item><term>DELETE /data-sources/{id}/datasets/{datasetId}</term><description>Removes a dataset. <c>?preview=true</c> shows what that would do.</description></item>
/// </list>
/// <para>
/// Registering a dataset records it and creates the view that transformations read, as one
/// change. It copies no rows. Every endpoint answers 409 with the code
/// <c>database-not-set-up</c> until the tables of the registry have been created.
/// </para>
/// </remarks>
internal static class DataSourceEndpoints
{
    public static void MapDataSourceEndpoints(this IEndpointRouteBuilder api)
    {
        var sources = api.MapGroup("/data-sources");
        sources.MapGet("/", ListAsync);
        sources.MapPost("/", CreateAsync);
        sources.MapGet("/{id}", GetAsync);
        sources.MapDelete("/{id}", DropAsync);
        sources.MapGet("/{id}/relations", GetRelationsAsync);
        sources.MapGet("/{id}/relations/{schema}/{name}/columns", GetRelationColumnsAsync);
        sources.MapPost("/{id}/datasets", RegisterAsync);
        sources.MapGet("/{id}/datasets/{datasetId}", GetDatasetAsync);
        sources.MapDelete("/{id}/datasets/{datasetId}", RemoveAsync);
    }

    // Data sources

    private static async Task<IResult> ListAsync(HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        var list = await sources.ListAsync(context, cancellationToken);
        var counts = await sources.CountDatasetsAsync(context, cancellationToken);
        return Results.Ok(list.Select(source => new DataSourceSummaryDto(
            source.Id, source.Type, source.Schema, counts.GetValueOrDefault(source.Id))));
    }

    private static async Task<IResult> CreateAsync(
        CreateDataSourceRequest request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var source = new DataSource { Id = request.Id ?? "" };
        await new DataSourceController(sql).CreateAsync(source, ApiUser.Context(http), cancellationToken);
        return Results.Created($"{AbcDwApi.BasePath}/data-sources/{source.Id}", DataSourceDto.From(source, []));
    }

    private static async Task<IResult> GetAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        if (await sources.GetAsync(id, context, cancellationToken) is not { } source)
        {
            return NoSuchSource(id);
        }

        return Results.Ok(DataSourceDto.From(source, await sources.ListDatasetsAsync(id, context, cancellationToken)));
    }

    private static async Task<IResult> DropAsync(
        string id, bool? preview, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        if (await sources.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchSource(id);
        }

        if (preview == true)
        {
            var plan = await sources.PlanDropAsync(id, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await sources.DropAsync(id, context, cancellationToken);
        return Results.NoContent();
    }

    // What can be registered

    private static async Task<IResult> GetRelationsAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        if (await sources.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchSource(id);
        }

        var relations = await sources.GetRegistrableRelationsAsync(context, cancellationToken);
        return Results.Ok(relations.Select(RelationDto.From));
    }

    private static async Task<IResult> GetRelationColumnsAsync(
        string id, string schema, string name, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        if (await sources.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchSource(id);
        }

        var columns = await sources.GetRelationColumnsAsync(new SqlObjectName(schema, name), context, cancellationToken);
        return columns is null
            ? ApiErrors.NotFound($"There is no table or view {schema}.{name}.")
            : Results.Ok(columns.Select(RelationColumnDto.From));
    }

    // Datasets

    private static async Task<IResult> RegisterAsync(
        string id,
        RegisterDatasetRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        if (await sources.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchSource(id);
        }

        if (request.BackingRelation is null)
        {
            return ApiErrors.BadRequest("The relation the dataset is to read was not given.");
        }

        var datasetId = request.Id ?? "";
        var backing = request.BackingRelation.ToName();
        var columns = (request.Columns ?? []).Select(column => column.ToChoice()).ToArray();

        if (preview == true)
        {
            var plan = await sources.PlanRegisterAsync(id, datasetId, backing, columns, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await sources.RegisterAsync(id, datasetId, backing, columns, context, cancellationToken);
        var registered = await sources.GetDatasetAsync(id, datasetId, context, cancellationToken);
        return Results.Created(
            $"{AbcDwApi.BasePath}/data-sources/{id}/datasets/{datasetId}", DatasetDto.From(registered!, []));
    }

    private static async Task<IResult> GetDatasetAsync(
        string id, string datasetId, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        if (await sources.GetDatasetAsync(id, datasetId, context, cancellationToken) is not { } dataset)
        {
            return NoSuchDataset(id, datasetId);
        }

        return Results.Ok(DatasetDto.From(dataset, await sources.GetProblemsAsync(dataset, context, cancellationToken)));
    }

    private static async Task<IResult> RemoveAsync(
        string id, string datasetId, bool? preview, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        if (await sources.GetDatasetAsync(id, datasetId, context, cancellationToken) is null)
        {
            return NoSuchDataset(id, datasetId);
        }

        if (preview == true)
        {
            var plan = await sources.PlanRemoveAsync(id, datasetId, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await sources.RemoveAsync(id, datasetId, context, cancellationToken);
        return Results.NoContent();
    }

    private static IResult NoSuchSource(string id) => ApiErrors.NotFound($"Data source '{id}' does not exist.");

    private static IResult NoSuchDataset(string id, string datasetId) =>
        ApiErrors.NotFound($"Dataset '{datasetId}' of data source '{id}' is not registered.");
}
