using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints for transformations and for refreshing them.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /transformations</term><description>Lists the transformations, each with what its table holds, its latest execution, and how its validations stand.</description></item>
/// <item><term>POST /transformations/inspect</term><description>Says what a SELECT statement returns and reads, without registering anything. Given its incremental SQL as <c>incremental</c>, it also answers with the two queries that come of it, <c>fullSql</c> and <c>incrementalSql</c>.</description></item>
/// <item><term>POST /transformations/inspect/rows</term><description>Runs such a statement and answers with the first rows it returns, <c>limit</c> of them (50 unless given), and how many it returns in all. With <c>incrementalQuery</c> true, <c>incremental</c>, and the <c>id</c> of a registered transformation, it runs the incremental query against that transformation's table as it is.</description></item>
/// <item><term>GET /transformations/inspect/readable</term><description>Lists everything such a statement may read, each with its columns: what is offered while SQL is written.</description></item>
/// <item><term>POST /transformations</term><description>Registers a transformation, which starts with one validation, that its table has rows. Its SQL may hold the tags of incremental SQL, each with its piece in <c>incremental</c>. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>GET /transformations/{id}</term><description>Reads a transformation: its definition, what it reads, what reads it, how it stands, how its validations stand, and what no longer agrees with the database.</description></item>
/// <item><term>PUT /transformations/{id}</term><description>Changes a transformation. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>DELETE /transformations/{id}</term><description>Removes a transformation. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>PUT /transformations/{id}/tags</term><description>Marks it with the tags of the numbers in <c>tagIds</c>, and with no others, and leaves its definition as it is. <c>?preview=true</c> shows what that would do. <c>comment</c> in the body says why. The tags themselves have endpoints of their own, which <see cref="TransformationTagEndpoints"/> lists.</description></item>
/// <item><term>POST /transformations/{id}/indexes</term><description>Gives its table an index, ordered by the columns given. AbcDw names it. <c>?preview=true</c> shows what that would do. <c>comment</c> in the body says why.</description></item>
/// <item><term>DELETE /transformations/{id}/indexes/{index}</term><description>Takes an index away, by the name the transformation reports it under. <c>?preview=true</c> shows what that would do. <c>?comment=</c> says why.</description></item>
/// <item><term>POST /transformations/{id}/constraints</term><description>Gives its table a constraint: <c>kind</c> <c>Unique</c> with the <c>columns</c> that are to be unique together, or <c>Check</c> with the <c>condition</c> every row is to meet. AbcDw names it. Refused when rows of the table break it. <c>?preview=true</c> shows what that would do. <c>comment</c> in the body says why.</description></item>
/// <item><term>DELETE /transformations/{id}/constraints/{constraint}</term><description>Takes a constraint away, by the name the transformation reports it under. <c>?preview=true</c> shows what that would do. <c>?comment=</c> says why.</description></item>
/// <item><term>GET /transformations/{id}/graph</term><description>Reads the chains a transformation is part of: everything it is built on, every transformation built on it, and which reads which.</description></item>
/// <item><term>GET /transformations/{id}/revisions</term><description>Lists its revisions, the newest first: the SQL of each, who made it, when and why, and its columns where they were kept.</description></item>
/// <item><term>GET /transformations/{id}/changes</term><description>Lists what was done to it, the latest first: that it was registered and each change, also one to the name or the description alone, each with who, when, and why, what it was called from then on, and the revision it was at.</description></item>
/// <item><term>GET /transformations/{id}/rows</term><description>Reads a page of the rows its table holds, with <c>limit</c>, <c>offset</c>, <c>sort</c>, and <c>filter</c> as for a dataset's rows.</description></item>
/// <item><term>GET /transformations/{id}/executions</term><description>Reads a page of its executions, the newest first, with <c>limit</c> (50 unless given) and <c>offset</c>.</description></item>
/// <item><term>GET /transformation-graph</term><description>Reads every transformation with everything any of them reads, and which reads which.</description></item>
/// <item><term>GET /transformation-graph/datasets/{sourceId}/{datasetId}</term><description>Reads what is built on a dataset of a data source: the dataset, the transformations that read it, every transformation built on those, and which reads which.</description></item>
/// <item><term>GET /transformation-graph/sources/{sourceId}</term><description>Reads what is built on a data source: its datasets that a transformation reads, those transformations, every transformation built on them, and which reads which.</description></item>
/// <item><term>GET /transformation-graph/references/{id}</term><description>Reads what is built on a reference: its table, the table that records its changes when a transformation reads that, the transformations that read them or refer to the reference by a foreign key, every transformation built on those, and which reads which.</description></item>
/// <item><term>GET /refreshes</term><description>Reads a page of the refresh runs, the newest first, with <c>limit</c> and <c>offset</c>.</description></item>
/// <item><term>POST /refreshes</term><description>Starts a refresh run, of everything or of the transformations the request names, with what they read (<c>withUpstream</c>) and what reads them (<c>withDownstream</c>) where it asks, and answers 202 with the run as it was recorded. Its <c>type</c> is <c>Incremental</c>, which it is when left out, or <c>Reload</c>. The run goes on in the host.</description></item>
/// <item><term>GET /refreshes/{id}</term><description>Reads a run as it stands.</description></item>
/// <item><term>POST /refreshes/{id}/cancel</term><description>Asks for a run to be cancelled, whichever process runs it, and answers 202 with the run.</description></item>
/// </list>
/// <para>
/// The validations of a transformation have endpoints of their own, which
/// <see cref="ValidationEndpoints"/> lists.
/// </para>
/// <para>
/// Who registered, changed, or refreshed is the user of the request as the server knows it,
/// never something the request says. A refresh that cannot start, because another is going
/// on, is answered 409 with the run that is in the way named.
/// </para>
/// </remarks>
internal static class TransformationEndpoints
{
    private const int DefaultLimit = 50;

    public static void MapTransformationEndpoints(this IEndpointRouteBuilder api)
    {
        var transformations = api.MapGroup("/transformations");
        transformations.MapGet("/", ListAsync);
        transformations.MapPost("/inspect", InspectAsync);
        transformations.MapPost("/inspect/rows", PreviewRowsAsync);
        transformations.MapGet("/inspect/readable", ListReadableAsync);
        transformations.MapPost("/", RegisterAsync);
        transformations.MapGet("/{id}", GetAsync);
        transformations.MapPut("/{id}", ChangeAsync);
        transformations.MapDelete("/{id}", RemoveAsync);
        transformations.MapPut("/{id}/tags", SetTagsAsync);
        transformations.MapGet("/{id}/graph", GetGraphAsync);
        transformations.MapGet("/{id}/revisions", ListRevisionsAsync);
        transformations.MapGet("/{id}/changes", ListChangesAsync);
        transformations.MapGet("/{id}/rows", GetRowsAsync);
        transformations.MapPost("/{id}/indexes", AddIndexAsync);
        transformations.MapDelete("/{id}/indexes/{index}", DropIndexAsync);
        transformations.MapPost("/{id}/constraints", AddConstraintAsync);
        transformations.MapDelete("/{id}/constraints/{constraint}", DropConstraintAsync);
        transformations.MapGet("/{id}/executions", ListExecutionsAsync);

        // Not under /transformations, where the word after it is the ID of one.
        api.MapGet("/transformation-graph", GetWholeGraphAsync);
        api.MapGet("/transformation-graph/datasets/{sourceId}/{datasetId}", GetDatasetGraphAsync);
        api.MapGet("/transformation-graph/sources/{sourceId}", GetSourceGraphAsync);
        api.MapGet("/transformation-graph/references/{id}", GetReferenceGraphAsync);

        var refreshes = api.MapGroup("/refreshes");
        refreshes.MapGet("/", ListRunsAsync);
        refreshes.MapPost("/", StartRefreshAsync);
        refreshes.MapGet("/{id:guid}", GetRunAsync);
        refreshes.MapPost("/{id:guid}/cancel", CancelRunAsync);
    }

    // Transformations

    private static async Task<IResult> ListAsync(HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var refreshes = new DataRefreshController(sql);
        var list = new List<TransformationSummaryDto>();
        var controller = new DataTransformationController(sql);
        var transformations = await controller.ListAsync(context, cancellationToken);

        // The tags, and which transformation is marked with which, are read once as well.
        var tags = await new DataTransformationTagController(sql).ListAsync(context, cancellationToken);
        var marked = await controller.GetTagIdsAsync(context, cancellationToken);

        // How the validations of all of them stand is read once, and one without any is not among them.
        var validations = await new DataValidationController(sql).GetSummariesAsync(
            DataValidationSubjectKind.Transformation, context, cancellationToken);
        foreach (var each in transformations)
        {
            var state = await refreshes.GetStateAsync(each.Id, context, cancellationToken);
            list.Add(new TransformationSummaryDto(
                each.Id,
                each.Name,
                each.Description,
                each.Revision,
                PublicationDto.From(state.Publication),
                RefreshExecutionDto.From(state.LatestExecution),
                ValidationSummaryDto.From(validations.GetValueOrDefault(each.Id, DataValidationSummary.None)),
                TableClearedDto.From(state.Cleared),
                TransformationMarkDto.Of(tags, marked.GetValueOrDefault(each.Id, []))));
        }

        return Results.Ok(list);
    }

    private static async Task<IResult> InspectAsync(
        InspectTransformationRequest request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        // With its incremental SQL given, the tags and the pieces have to go together before the database is asked.
        var fragments = request.Fragments();
        if (fragments.Count > 0)
        {
            DataTransformationIncrementalFragment.Check(request.Id, request.Sql ?? "", fragments);
        }

        var inspection = await new DataTransformationController(sql).InspectAsync(
            request.Sql ?? "", ApiUser.Context(http), cancellationToken);
        return Results.Ok(TransformationInspectionDto.From(inspection, request.Sql ?? "", fragments));
    }

    private static async Task<IResult> ListReadableAsync(HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
        Results.Ok((await new DataTransformationController(sql).GetReadableAsync(ApiUser.Context(http), cancellationToken))
            .Select(TransformationReadableDto.From)
            .ToArray());

    private static async Task<IResult> PreviewRowsAsync(
        InspectTransformationRequest request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var (limit, _) = RowRequests.ReadPage(http.Request);
        var transformations = new DataTransformationController(sql);
        return Results.Ok(RowSetDto.From(request.IncrementalQuery == true
            ? await transformations.PreviewIncrementalRowsAsync(
                request.Id ?? "", request.Sql ?? "", request.Fragments(), limit, ApiUser.Context(http), cancellationToken)
            : await transformations.PreviewRowsAsync(request.Sql ?? "", limit, ApiUser.Context(http), cancellationToken)));
    }

    private static async Task<IResult> GetRowsAsync(
        string id, string[]? filter, string? sort, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var transformations = new DataTransformationController(sql);
        var context = ApiUser.Context(http);
        if (await transformations.GetAsync(id, context, cancellationToken) is not { } transformation)
        {
            return NoSuchTransformation(id);
        }

        var (limit, offset) = RowRequests.ReadPage(http.Request);
        var filters = RowRequests.ReadFilters(
            filter,
            name => transformation.TableColumns.FirstOrDefault(column => column.Name.Name == name)
                ?? throw new ArgumentException($"Transformation '{id}' has no column named '{name}'."));
        return Results.Ok(RowSetDto.From(await transformations.GetRowsAsync(
            id, limit, offset, RowRequests.ReadSorts(sort), filters, context, cancellationToken)));
    }

    private static async Task<IResult> RegisterAsync(
        TransformationRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var transformations = new DataTransformationController(sql);
        var context = ApiUser.Context(http, request.Comment);
        var transformation = request.ToTransformation();
        if (preview == true)
        {
            var plan = await transformations.PlanRegisterAsync(transformation, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await transformations.RegisterAsync(transformation, context, cancellationToken);
        return Results.Created(
            $"{AbcDwApi.BasePath}/transformations/{transformation.Id}",
            await DescribeAsync(sql, transformation.Id, context, cancellationToken));
    }

    private static async Task<IResult> GetAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
        await DescribeAsync(sql, id, ApiUser.Context(http), cancellationToken) is { } transformation
            ? Results.Ok(transformation)
            : NoSuchTransformation(id);

    private static async Task<IResult> GetWholeGraphAsync(HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
        Results.Ok(TransformationGraphDto.Of(
            await new DataTransformationController(sql).GetGraphAsync(ApiUser.Context(http), cancellationToken)));

    private static async Task<IResult> GetGraphAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var graph = await new DataTransformationController(sql).GetGraphAsync(ApiUser.Context(http), cancellationToken);
        return graph.Contains(id) ? Results.Ok(TransformationGraphDto.From(graph, id)) : NoSuchTransformation(id);
    }

    private static async Task<IResult> GetDatasetGraphAsync(
        string sourceId, string datasetId, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (await new DataSourceController(sql).GetDatasetAsync(sourceId, datasetId, context, cancellationToken) is not { } dataset)
        {
            return ApiErrors.NotFound($"Dataset '{datasetId}' of data source '{sourceId}' is not registered.");
        }

        var graph = await new DataTransformationController(sql).GetGraphAsync(context, cancellationToken);
        return Results.Ok(TransformationGraphDto.Below(
            graph, [new DataTransformationDependency(DataTransformationDependencyKind.SourceDataset, dataset.Relation)]));
    }

    private static async Task<IResult> GetSourceGraphAsync(
        string sourceId, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (await new DataSourceController(sql).GetAsync(sourceId, context, cancellationToken) is null)
        {
            return ApiErrors.NotFound($"Data source '{sourceId}' does not exist.");
        }

        var graph = await new DataTransformationController(sql).GetGraphAsync(context, cancellationToken);
        return Results.Ok(TransformationGraphDto.BelowSource(graph, sourceId));
    }

    private static async Task<IResult> GetReferenceGraphAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (await new ReferenceDataController(sql).GetAsync(id, context, cancellationToken) is null)
        {
            return ApiErrors.NotFound($"Reference '{id}' does not exist.");
        }

        var graph = await new DataTransformationController(sql).GetGraphAsync(context, cancellationToken);
        return Results.Ok(TransformationGraphDto.BelowReference(graph, id));
    }

    private static async Task<IResult> ListRevisionsAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var revisions = await new DataTransformationController(sql).GetRevisionsAsync(id, ApiUser.Context(http), cancellationToken);
        return revisions.Count > 0
            ? Results.Ok(revisions.Select(TransformationRevisionDto.From).ToArray())
            : NoSuchTransformation(id);
    }

    private static async Task<IResult> ListChangesAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var transformations = new DataTransformationController(sql);
        var context = ApiUser.Context(http);
        var changes = await transformations.GetChangesAsync(id, context, cancellationToken);
        var columns = (await transformations.GetAsync(id, context, cancellationToken))?.TableColumns ?? [];
        return changes.Count > 0
            ? Results.Ok(changes.Select(change => TransformationChangeDto.From(change, columns)).ToArray())
            : NoSuchTransformation(id);
    }

    private static async Task<IResult> ChangeAsync(
        string id,
        TransformationRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var transformations = new DataTransformationController(sql);
        var context = ApiUser.Context(http, request.Comment);
        if (await transformations.GetAsync(id, context, cancellationToken) is not { } current)
        {
            return NoSuchTransformation(id);
        }

        // A preview shows what a change would clear, whether or not that was allowed yet.
        var transformation = request.ToTransformation(id);
        if (preview == true)
        {
            var (plan, clearing) = await transformations.PlanChangeWithClearingAsync(
                transformation, clearTable: true, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(
                sql, plan, context, cancellationToken, clearing?.Describe(current.TableColumns)));
        }

        await transformations.ChangeAsync(transformation, request.ClearTable == true, context, cancellationToken);
        return Results.Ok(await DescribeAsync(sql, id, context, cancellationToken));
    }

    private static async Task<IResult> SetTagsAsync(
        string id,
        SetTransformationTagsRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var transformations = new DataTransformationController(sql);
        var context = ApiUser.Context(http, request.Comment);
        if (await transformations.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchTransformation(id);
        }

        var tagIds = request.TagIds ?? [];
        if (preview == true)
        {
            var plan = await transformations.PlanSetTagsAsync(id, tagIds, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await transformations.SetTagsAsync(id, tagIds, context, cancellationToken);
        return Results.Ok(await DescribeAsync(sql, id, context, cancellationToken));
    }

    // Indexes

    private static async Task<IResult> AddIndexAsync(
        string id,
        AddTransformationIndexRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var transformations = new DataTransformationController(sql);
        var context = ApiUser.Context(http, request.Comment);
        if (await transformations.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchTransformation(id);
        }

        var columns = (request.Columns ?? [])
            .Select(column => new SqlSort(new SqlColumnName(column.Name), column.IsDescending))
            .ToArray();
        if (preview == true)
        {
            var plan = await transformations.PlanAddIndexAsync(id, columns, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await transformations.AddIndexAsync(id, columns, context, cancellationToken);
        return Results.Ok(await DescribeAsync(sql, id, context, cancellationToken));
    }

    private static async Task<IResult> DropIndexAsync(
        string id,
        string index,
        bool? preview,
        string? comment,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var transformations = new DataTransformationController(sql);
        var context = ApiUser.Context(http, comment);
        if (await transformations.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchTransformation(id);
        }

        if ((await transformations.GetIndexesAsync(id, context, cancellationToken)).All(existing => existing.Name != index))
        {
            return ApiErrors.NotFound($"The table of transformation '{id}' has no index named '{index}'.");
        }

        if (preview == true)
        {
            var plan = await transformations.PlanDropIndexAsync(id, index, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await transformations.DropIndexAsync(id, index, context, cancellationToken);
        return Results.Ok(await DescribeAsync(sql, id, context, cancellationToken));
    }

    // Constraints

    private static async Task<IResult> AddConstraintAsync(
        string id,
        AddTransformationConstraintRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var transformations = new DataTransformationController(sql);
        var context = ApiUser.Context(http, request.Comment);
        if (await transformations.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchTransformation(id);
        }

        BatchCommand plan;
        var columns = (request.Columns ?? []).Select(column => new SqlColumnName(column)).ToArray();
        if (request.Kind is DataTransformationConstraintKind.Unique)
        {
            plan = await transformations.PlanAddUniqueConstraintAsync(id, columns, context, cancellationToken);
        }
        else if (request.Kind is DataTransformationConstraintKind.ForeignKey)
        {
            var target = request.Target
                ?? throw new ArgumentException("A foreign key needs what it refers to: a reference or a transformation.");
            plan = await transformations.PlanAddForeignKeyAsync(
                id,
                columns,
                target.Kind,
                target.Id,
                target.Columns?.Select(column => new SqlColumnName(column)).ToArray(),
                context,
                cancellationToken);
        }
        else
        {
            var condition = (request.Condition ?? throw new ArgumentException("A check needs its condition: what every row is to meet."))
                .ToCondition();
            plan = await transformations.PlanAddCheckAsync(id, condition, context, cancellationToken);
        }

        if (preview == true)
        {
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await sql.ExecuteAsync(plan, context, cancellationToken);
        return Results.Ok(await DescribeAsync(sql, id, context, cancellationToken));
    }

    private static async Task<IResult> DropConstraintAsync(
        string id,
        string constraint,
        bool? preview,
        string? comment,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var transformations = new DataTransformationController(sql);
        var context = ApiUser.Context(http, comment);
        if (await transformations.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchTransformation(id);
        }

        if ((await transformations.GetConstraintsAsync(id, context, cancellationToken)).All(existing => existing.Name != constraint))
        {
            return ApiErrors.NotFound($"The table of transformation '{id}' has no constraint named '{constraint}'.");
        }

        if (preview == true)
        {
            var plan = await transformations.PlanDropConstraintAsync(id, constraint, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await transformations.DropConstraintAsync(id, constraint, context, cancellationToken);
        return Results.Ok(await DescribeAsync(sql, id, context, cancellationToken));
    }

    private static async Task<IResult> RemoveAsync(
        string id, bool? preview, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var transformations = new DataTransformationController(sql);
        var context = ApiUser.Context(http);
        if (await transformations.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchTransformation(id);
        }

        if (preview == true)
        {
            var plan = await transformations.PlanRemoveAsync(id, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await transformations.RemoveAsync(id, context, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ListExecutionsAsync(
        string id, int? limit, int? offset, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (await new DataTransformationController(sql).GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchTransformation(id);
        }

        var page = await new DataRefreshController(sql).ListExecutionsAsync(
            id, limit ?? DefaultLimit, offset ?? 0, context, cancellationToken);
        return Results.Ok(new RefreshPageDto<RefreshExecutionDto>(
            page.Items.Select(execution => RefreshExecutionDto.From(execution)!).ToArray(), page.TotalCount));
    }

    /// <summary>Everything the API tells of one transformation, or null when it is not registered.</summary>
    private static async Task<TransformationDto?> DescribeAsync(
        ISqlDbController sql, string id, SqlContext context, CancellationToken cancellationToken)
    {
        var transformations = new DataTransformationController(sql);
        if (await transformations.GetAsync(id, context, cancellationToken) is not { } transformation)
        {
            return null;
        }

        var graph = await transformations.GetGraphAsync(context, cancellationToken);
        var refreshes = new DataRefreshController(sql);
        var state = await refreshes.GetStateAsync(id, context, cancellationToken);
        return new TransformationDto(
            transformation.Id,
            transformation.Name,
            transformation.Description,
            transformation.InputSql,
            transformation.Columns.Select(ColumnDto.From).ToArray(),
            transformation.MergeKeyColumns.Select(column => column.Name).ToArray(),
            transformation.IdentityColumn?.Name,
            (await transformations.GetIndexesAsync(id, context, cancellationToken)).Select(TransformationIndexDto.From).ToArray(),
            (await transformations.GetConstraintsAsync(id, context, cancellationToken))
                .Select(constraint => TransformationConstraintDto.From(constraint, transformation.TableColumns))
                .ToArray(),
            transformation.Revision,
            RelationNameDto.From(DataTransformationInternalDefinition.OutputTableOf(id)),
            (await transformations.GetDependenciesAsync(id, context, cancellationToken)).Select(TransformationReadDto.From).ToArray(),
            graph.Contains(id) ? graph.GetDownstream(id) : [],
            PublicationDto.From(state.Publication),
            RefreshExecutionDto.From(state.LatestExecution),
            ValidationSummaryDto.From(await new DataValidationController(sql).GetSummaryAsync(
                DataValidationSubject.Transformation(id), context, cancellationToken)),
            await transformations.GetProblemsAsync(id, context, cancellationToken),
            TableClearedDto.From(state.Cleared),
            transformation.IncrementalFragments.Select(IncrementalFragmentDto.From).ToArray(),
            transformation.IncrementalSql?.Trim(),
            transformation.FullSql,
            TransformationMarkDto.Of(
                await new DataTransformationTagController(sql).ListAsync(context, cancellationToken), transformation.TagIds ?? []),
            (await refreshes.GetEarlierValuesAsync(id, context, cancellationToken)).Select(EarlierValueDto.From).ToArray());
    }

    private static IResult NoSuchTransformation(string id) => ApiErrors.NotFound($"There is no transformation '{id}'.");

    // Refreshes

    private static async Task<IResult> ListRunsAsync(
        int? limit, int? offset, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var page = await new DataRefreshController(sql).ListRunsAsync(
            limit ?? DefaultLimit, offset ?? 0, ApiUser.Context(http), cancellationToken);
        return Results.Ok(new RefreshPageDto<RefreshRunDto>(page.Items.Select(RefreshRunDto.From).ToArray(), page.TotalCount));
    }

    private static async Task<IResult> StartRefreshAsync(
        StartRefreshRequest request, HttpContext http, HostedRefreshRuns runs, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http, request.Comment);
        var all = request.All == true;
        var named = request.TransformationIds ?? [];
        if (all == named.Count > 0)
        {
            return ApiErrors.BadRequest(all
                ? "The request says to refresh everything and also names transformations. It has to say one of the two."
                : "The request names no transformation and does not say to refresh everything. It has to say one of the two.");
        }

        // The request ends when the run has been recorded. The run does not end with it.
        // A request that does not say is one for an incremental refresh.
        var type = request.Type ?? DataRefreshType.Incremental;
        var run = await runs.StartAsync(refreshes => all
            ? refreshes.StartAllAsync(type, context: context, cancellationToken: cancellationToken)
            : refreshes.StartManyAsync(
                named,
                request.WithUpstream == true,
                request.WithDownstream == true,
                type,
                context: context,
                cancellationToken: cancellationToken));
        return Results.Accepted($"{AbcDwApi.BasePath}/refreshes/{run.Id}", RefreshRunDto.From(run));
    }

    private static async Task<IResult> GetRunAsync(
        Guid id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
        await new DataRefreshController(sql).GetRunAsync(id, ApiUser.Context(http), cancellationToken) is { } run
            ? Results.Ok(RefreshRunDto.From(run))
            : ApiErrors.NotFound($"There is no refresh run {id}.");

    private static async Task<IResult> CancelRunAsync(
        Guid id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
        await new DataRefreshController(sql).RequestCancelAsync(id, ApiUser.Context(http), cancellationToken) is { } run
            ? Results.Accepted($"{AbcDwApi.BasePath}/refreshes/{run.Id}", RefreshRunDto.From(run))
            : ApiErrors.NotFound($"There is no refresh run {id}.");
}
