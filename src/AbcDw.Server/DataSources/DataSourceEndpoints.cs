using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints for managing data sources and the datasets registered under them.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /data-sources</term><description>Lists the data sources, each with the IDs of its datasets and the relation each reads.</description></item>
/// <item><term>POST /data-sources</term><description>Creates a data source, which reads this database or one database on a connection. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>GET /data-sources/{id}</term><description>Reads a data source and its datasets.</description></item>
/// <item><term>GET /data-sources/{id}/state</term><description>Reaches the database of a linked source and says whether it answered.</description></item>
/// <item><term>DELETE /data-sources/{id}</term><description>Drops a data source that has no datasets. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>GET /data-sources/{id}/relations</term><description>Lists the relations that can be registered under the data source.</description></item>
/// <item><term>GET /data-sources/{id}/relations/{schema}/{name}/columns</term><description>Reads the columns of such a relation, with the kind each would have and the comment its database keeps with each.</description></item>
/// <item><term>GET /data-sources/{id}/relations/{schema}/{name}/constraints</term><description>Reads the constraints of such a relation, as the database that holds it has them, in order of their names.</description></item>
/// <item><term>GET /data-sources/{id}/relations/{schema}/{name}/indexes</term><description>Reads the indexes of such a relation, as the database that holds it has them, in order of their names.</description></item>
/// <item><term>GET /data-sources/{id}/relations/{schema}/{name}/rows</term><description>Reads a page of such a relation's rows without registering it, with <c>limit</c>, <c>offset</c>, and <c>sort</c> as for a dataset's rows.</description></item>
/// <item><term>POST /data-sources/{id}/dataset-batches</term><description>Registers several relations at once, each under its name in lower case and with every column that can be used. All are registered or none. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>POST /data-sources/{id}/datasets</term><description>Registers a relation as a dataset. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>GET /data-sources/{id}/datasets/{datasetId}</term><description>Reads a dataset, and what no longer agrees with the database. Each column has the comment users gave it and the one the source keeps with it, and the columns of the backing relation that the dataset does not have come with it.</description></item>
/// <item><term>PUT /data-sources/{id}/datasets/{datasetId}/columns/{column}/comment</term><description>Gives a column of the dataset a comment of the users' own, or takes it away when <c>text</c> is empty, as a new revision. <c>?preview=true</c> shows what that would do. <c>comment</c> in the body says why.</description></item>
/// <item><term>GET /data-sources/{id}/datasets/{datasetId}/column-comments</term><description>Reads every revision of the comments users gave the dataset's columns, the latest first.</description></item>
/// <item><term>GET /data-sources/{id}/datasets/{datasetId}/rows</term><description>Reads a page of the dataset's rows through its view. <c>limit</c> (50 unless given, at most 1000) and <c>offset</c> page through them, <c>sort</c> orders them, as <c>column</c> or <c>-column</c>, several separated by commas, and <c>filter</c>, which can be given more than once, keeps the rows that meet it, as <c>column:operator:value</c> or <c>column:IsNull</c>, as for a reference's rows.</description></item>
/// <item><term>DELETE /data-sources/{id}/datasets/{datasetId}</term><description>Removes a dataset. <c>?preview=true</c> shows what that would do.</description></item>
/// </list>
/// <para>
/// Registering a dataset records it and creates the view that transformations read, as one
/// change. It copies no rows. Every endpoint answers 409 with the code
/// <c>database-not-set-up</c> until the tables of the registry have been created.
/// </para>
/// <para>
/// Constraints and indexes are read where the relation is, each time they are asked for, and
/// nothing is recorded of them. A dataset's view has none of its own, so those behind a
/// dataset are read by the relation that supplies its rows. For a source on another server
/// that needs more of the database than a connection does, as
/// <c>GET /administration/database/connection-kinds</c> tells, and the two endpoints answer
/// 409 with the reason while it is missing.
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
        sources.MapGet("/{id}/state", GetStateAsync);
        sources.MapDelete("/{id}", DropAsync);
        sources.MapGet("/{id}/relations", GetRelationsAsync);
        sources.MapGet("/{id}/relations/{schema}/{name}/columns", GetRelationColumnsAsync);
        sources.MapGet("/{id}/relations/{schema}/{name}/constraints", GetRelationConstraintsAsync);
        sources.MapGet("/{id}/relations/{schema}/{name}/indexes", GetRelationIndexesAsync);
        sources.MapGet("/{id}/relations/{schema}/{name}/rows", GetRelationRowsAsync);
        sources.MapPost("/{id}/dataset-batches", RegisterManyAsync);
        sources.MapPost("/{id}/datasets", RegisterAsync);
        sources.MapGet("/{id}/datasets/{datasetId}", GetDatasetAsync);
        sources.MapPut("/{id}/datasets/{datasetId}/columns/{column}/comment", SetColumnCommentAsync);
        sources.MapGet("/{id}/datasets/{datasetId}/column-comments", GetColumnCommentsAsync);
        sources.MapGet("/{id}/datasets/{datasetId}/rows", GetRowsAsync);
        sources.MapDelete("/{id}/datasets/{datasetId}", RemoveAsync);
    }

    // Data sources

    private static async Task<IResult> ListAsync(HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        var list = await sources.ListAsync(context, cancellationToken);
        var datasets = await sources.ListDatasetNamesAsync(context, cancellationToken);
        return Results.Ok(list.Select(source => new DataSourceSummaryDto(
            source.Id,
            source.Type,
            source.Schema,
            source.ConnectionId,
            source.Database,
            datasets[source.Id].Count(),
            datasets[source.Id]
                .Select(dataset => new DatasetNameDto(dataset.Id, RelationNameDto.From(dataset.BackingRelation)))
                .ToArray())));
    }

    private static async Task<IResult> CreateAsync(
        CreateDataSourceRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        var source = new DataSource
        {
            Id = request.Id ?? "",
            ConnectionId = string.IsNullOrEmpty(request.ConnectionId) ? null : request.ConnectionId,
            Database = string.IsNullOrEmpty(request.Database) ? null : request.Database,
        };

        if (preview == true)
        {
            var plan = await sources.PlanCreateAsync(source, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await sources.CreateAsync(source, context, cancellationToken);
        return Results.Created($"{AbcDwApi.BasePath}/data-sources/{source.Id}", DataSourceDto.From(source, []));
    }

    private static async Task<IResult> GetStateAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        if (await sources.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchSource(id);
        }

        return Results.Ok(DataSourceStateDto.From(await sources.GetStateAsync(id, context, cancellationToken)));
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
        if (await sources.GetAsync(id, context, cancellationToken) is not { } source)
        {
            return NoSuchSource(id);
        }

        var relations = await sources.GetRegistrableRelationsAsync(source, context, cancellationToken);
        return Results.Ok(relations.Select(RelationDto.From));
    }

    private static async Task<IResult> GetRelationColumnsAsync(
        string id, string schema, string name, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        if (await sources.GetAsync(id, context, cancellationToken) is not { } source)
        {
            return NoSuchSource(id);
        }

        var columns = await sources.GetRelationColumnsAsync(
            source, new SqlObjectName(schema, name), context, cancellationToken);
        return columns is null
            ? ApiErrors.NotFound($"There is no table or view {schema}.{name}.")
            : Results.Ok(columns.Select(RelationColumnDto.From));
    }

    private static async Task<IResult> GetRelationConstraintsAsync(
        string id, string schema, string name, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        if (await sources.GetAsync(id, context, cancellationToken) is not { } source)
        {
            return NoSuchSource(id);
        }

        var constraints = await sources.GetRelationConstraintsAsync(
            source, new SqlObjectName(schema, name), context, cancellationToken);
        return constraints is null
            ? ApiErrors.NotFound($"There is no table or view {schema}.{name}.")
            : Results.Ok(constraints.Select(RelationConstraintDto.From));
    }

    private static async Task<IResult> GetRelationIndexesAsync(
        string id, string schema, string name, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        if (await sources.GetAsync(id, context, cancellationToken) is not { } source)
        {
            return NoSuchSource(id);
        }

        var indexes = await sources.GetRelationIndexesAsync(
            source, new SqlObjectName(schema, name), context, cancellationToken);
        return indexes is null
            ? ApiErrors.NotFound($"There is no table or view {schema}.{name}.")
            : Results.Ok(indexes.Select(RelationIndexDto.From));
    }

    private static async Task<IResult> GetRelationRowsAsync(
        string id,
        string schema,
        string name,
        string? sort,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        if (await sources.GetAsync(id, context, cancellationToken) is not { } source)
        {
            return NoSuchSource(id);
        }

        var (limit, offset) = RowRequests.ReadPage(http.Request);
        var rows = await sources.GetRelationRowsAsync(
            source, new SqlObjectName(schema, name), limit, offset, RowRequests.ReadSorts(sort), context, cancellationToken);
        return rows is null
            ? ApiErrors.NotFound($"There is no table or view {schema}.{name}.")
            : Results.Ok(RowSetDto.From(rows));
    }

    // Datasets

    private static async Task<IResult> RegisterManyAsync(
        string id,
        RegisterDatasetsRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        if (await sources.GetAsync(id, context, cancellationToken) is not { } source)
        {
            return NoSuchSource(id);
        }

        var relations = (request.Relations ?? []).Select(relation => relation.ToName()).ToArray();
        if (preview == true)
        {
            var plan = await sources.PlanRegisterManyAsync(id, relations, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await sources.RegisterManyAsync(id, relations, context, cancellationToken);
        return Results.Ok(DataSourceDto.From(source, await sources.ListDatasetsAsync(id, context, cancellationToken)));
    }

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
        var columns = (request.Columns ?? []).Select(column => new SqlColumnName(column ?? "")).ToArray();

        if (preview == true)
        {
            var plan = await sources.PlanRegisterAsync(id, datasetId, backing, columns, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await sources.RegisterAsync(id, datasetId, backing, columns, context, cancellationToken);
        var registered = await sources.GetDatasetAsync(id, datasetId, context, cancellationToken);
        return Results.Created(
            $"{AbcDwApi.BasePath}/data-sources/{id}/datasets/{datasetId}",
            await DescribeAsync(sources, registered!, context, cancellationToken));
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

        return Results.Ok(await DescribeAsync(sources, dataset, context, cancellationToken));
    }

    /// <summary>
    /// A dataset as it was registered, with what no longer agrees with the database, the comment
    /// users gave each column and the one the source keeps with it, and the columns of the
    /// relation it reads that it does not have.
    /// </summary>
    private static async Task<DatasetDto> DescribeAsync(
        DataSourceController sources, SourceDataset dataset, SqlContext context, CancellationToken cancellationToken)
    {
        var problems = await sources.GetProblemsAsync(dataset, context, cancellationToken);

        // The columns behind the dataset are read where the rows are, as they are now. When
        // they cannot be, the problems say why, and the dataset is shown as it was registered.
        IReadOnlyList<SqlRelationColumn>? backing = null;
        if (await sources.GetAsync(dataset.SourceId, context, cancellationToken) is { } source)
        {
            try
            {
                backing = await sources.GetRelationColumnsAsync(source, dataset.BackingRelation, context, cancellationToken);
            }
            catch (InvalidOperationException)
            {
                // The other server did not answer. The problems say so.
            }
        }

        var comments = await sources.GetColumnCommentsAsync(dataset.SourceId, dataset.Id, context, cancellationToken);
        return DatasetDto.From(dataset, problems, backing, SourceDatasetColumnComment.CurrentOf(comments));
    }

    private static async Task<IResult> SetColumnCommentAsync(
        string id,
        string datasetId,
        string column,
        SetDatasetColumnCommentRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http, request.Comment);
        if (await sources.GetDatasetAsync(id, datasetId, context, cancellationToken) is not { } dataset)
        {
            return NoSuchDataset(id, datasetId);
        }

        // The column is part of the address, so one the dataset does not have is not found.
        if (dataset.Columns.All(registered => registered.Name.Name != column))
        {
            return ApiErrors.NotFound($"Dataset '{datasetId}' of data source '{id}' has no column named '{column}'.");
        }

        if (preview == true)
        {
            var plan = await sources.PlanSetColumnCommentAsync(
                id, datasetId, new SqlColumnName(column), request.Text, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await sources.SetColumnCommentAsync(id, datasetId, new SqlColumnName(column), request.Text, context, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> GetColumnCommentsAsync(
        string id, string datasetId, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        if (await sources.GetDatasetAsync(id, datasetId, context, cancellationToken) is null)
        {
            return NoSuchDataset(id, datasetId);
        }

        var comments = await sources.GetColumnCommentsAsync(id, datasetId, context, cancellationToken);
        return Results.Ok(comments.Select(DatasetColumnCommentDto.From));
    }

    private static async Task<IResult> GetRowsAsync(
        string id,
        string datasetId,
        string[]? filter,
        string? sort,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var context = ApiUser.Context(http);
        if (await sources.GetDatasetAsync(id, datasetId, context, cancellationToken) is not { } dataset)
        {
            return NoSuchDataset(id, datasetId);
        }

        var (limit, offset) = RowRequests.ReadPage(http.Request);
        var filters = RowRequests.ReadFilters(
            filter,
            name => dataset.Columns.FirstOrDefault(column => column.Name.Name == name)
                ?? throw new ArgumentException($"Dataset '{datasetId}' of data source '{id}' has no column named '{name}'."));
        var rows = await sources.GetRowsAsync(
            dataset, limit, offset, RowRequests.ReadSorts(sort), filters, context, cancellationToken);
        return Results.Ok(RowSetDto.From(rows));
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
