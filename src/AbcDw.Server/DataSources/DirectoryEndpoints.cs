using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>
/// The endpoints for connections to directories, for the files of a data source that is a
/// directory, and for the datasets of files: registering one, and loading it.
/// </summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /directory-connections</term><description>Lists the connections to directories.</description></item>
/// <item><term>POST /directory-connections</term><description>Makes a connection to a directory. <c>?preview=true</c> shows what that would do. <c>?test=true</c> looks into the directory and makes nothing.</description></item>
/// <item><term>GET /directory-connections/{id}</term><description>Reads a connection.</description></item>
/// <item><term>GET /directory-connections/{id}/state</term><description>Looks into the directory of a connection: whether it can be read, the directories in it, and how many files it holds.</description></item>
/// <item><term>PUT /directory-connections/{id}</term><description>Changes which directory a connection goes to. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>DELETE /directory-connections/{id}</term><description>Drops a connection that no data source is a directory of. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>GET /administration/directories</term><description>Says whether the deployment limits which directories of the host a connection can be made to, to which, and the host's setting that does.</description></item>
/// <item><term>GET /data-sources/{id}/files</term><description>Lists the files the directory of a data source holds now, each with the dataset whose pattern takes it, when one does.</description></item>
/// <item><term>GET /data-sources/{id}/files/{name}/preview</term><description>Reads the start of a file as delimited text and keeps nothing: its columns, with the name and the kind of value each could have, and its first rows. <c>delimiter</c>, when left out, is found from the first line, <c>quote</c> is a double quote unless given, and none when given empty, <c>hasHeader</c> is true unless given, and <c>limit</c> is 50 unless given, at most 200.</description></item>
/// <item><term>POST /data-sources/{id}/file-datasets</term><description>Registers files of the directory as a dataset. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>GET /data-sources/{id}/datasets/{datasetId}/files</term><description>Reads how the files of a dataset are read, and its files, each new, loaded, changed since it was loaded, or gone.</description></item>
/// <item><term>GET /data-sources/{id}/datasets/{datasetId}/loads</term><description>Lists the loads of a dataset, the latest first.</description></item>
/// <item><term>POST /data-sources/{id}/datasets/{datasetId}/loads</term><description>Loads a dataset from its files and answers when the load has ended, with the load as it was recorded. <c>type</c> is <c>Incremental</c> unless given, or <c>Reload</c>, and <c>comment</c> says why.</description></item>
/// </list>
/// <para>
/// A data source that is a directory is created, read, and dropped as every data source is,
/// under <c>/data-sources</c>, and a dataset of files is read, described, and removed as every
/// dataset is. Registering one copies no rows: a load does.
/// </para>
/// <para>
/// A load that fails is answered like one that succeeds, with its <c>status</c> saying
/// <c>Failed</c> and its <c>error</c> why: it was run and recorded, and the dataset holds what
/// it held before. An incremental load copies the files that are new and those that changed
/// since they were copied, in place of what the dataset held of them. A reload copies every
/// file that is in the directory, in place of everything the dataset held.
/// </para>
/// <para>
/// Every endpoint answers 409 with the code <c>database-not-set-up</c> until the tables of the
/// registry have been created.
/// </para>
/// </remarks>
internal static class DirectoryEndpoints
{
    public static void MapDirectoryEndpoints(this IEndpointRouteBuilder api)
    {
        // The connections there are head the tree of data sources, which everyone who is signed in sees.
        var connections = api.MapGroup("/directory-connections").WithMetadata(ApiAccess.ShownToAll);
        connections.MapGet("/", ListConnectionsAsync);
        connections.MapPost("/", CreateConnectionAsync);
        connections.MapGet("/{id}", GetConnectionAsync);
        connections.MapGet("/{id}/state", GetConnectionStateAsync);
        connections.MapPut("/{id}", ChangeConnectionAsync);
        connections.MapDelete("/{id}", DropConnectionAsync);

        // Which directories of the host can be connected to says how the deployment is set up.
        api.MapGet("/administration/directories", GetAllowed).WithMetadata(ApiAccess.Administration);

        var sources = api.MapGroup("/data-sources");
        sources.MapGet("/{id}/files", ListFilesAsync);
        sources.MapGet("/{id}/files/{name}/preview", PreviewFileAsync);
        sources.MapPost("/{id}/file-datasets", RegisterAsync);
        sources.MapGet("/{id}/datasets/{datasetId}/files", GetDatasetFilesAsync);
        sources.MapGet("/{id}/datasets/{datasetId}/loads", GetLoadsAsync);
        sources.MapPost("/{id}/datasets/{datasetId}/loads", LoadAsync);
    }

    // Connections

    private static async Task<IResult> ListConnectionsAsync(
        HttpContext http, ISqlDbController sql, AllowedDirectories directories, CancellationToken cancellationToken)
    {
        var connections = await new DirectoryConnectionController(sql, directories)
            .ListAsync(ApiUser.Context(http), cancellationToken);
        return Results.Ok(connections.Select(DirectoryConnectionDto.From));
    }

    private static async Task<IResult> CreateConnectionAsync(
        CreateDirectoryConnectionRequest request,
        bool? preview,
        bool? test,
        HttpContext http,
        ISqlDbController sql,
        AllowedDirectories directories,
        CancellationToken cancellationToken)
    {
        var connections = new DirectoryConnectionController(sql, directories);
        var context = ApiUser.Context(http);
        var connection = new DirectoryConnection { Id = request.Id ?? "", Path = request.Path ?? "" };

        if (test == true)
        {
            return Results.Ok(DirectoryConnectionStateDto.From(connections.Test(connection)));
        }

        if (preview == true)
        {
            var plan = await connections.PlanCreateAsync(connection, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await connections.CreateAsync(connection, context, cancellationToken);
        return Results.Created(
            $"{AbcDwApi.BasePath}/directory-connections/{connection.Id}", DirectoryConnectionDto.From(connection));
    }

    private static async Task<IResult> GetConnectionAsync(
        string id, HttpContext http, ISqlDbController sql, AllowedDirectories directories, CancellationToken cancellationToken)
    {
        var connection = await new DirectoryConnectionController(sql, directories)
            .GetAsync(id, ApiUser.Context(http), cancellationToken);
        return connection is null ? NoSuchConnection(id) : Results.Ok(DirectoryConnectionDto.From(connection));
    }

    private static async Task<IResult> GetConnectionStateAsync(
        string id, HttpContext http, ISqlDbController sql, AllowedDirectories directories, CancellationToken cancellationToken)
    {
        var connections = new DirectoryConnectionController(sql, directories);
        var context = ApiUser.Context(http);
        if (await connections.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchConnection(id);
        }

        return Results.Ok(DirectoryConnectionStateDto.From(await connections.GetStateAsync(id, context, cancellationToken)));
    }

    private static async Task<IResult> ChangeConnectionAsync(
        string id,
        ChangeDirectoryConnectionRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        AllowedDirectories directories,
        CancellationToken cancellationToken)
    {
        var connections = new DirectoryConnectionController(sql, directories);
        var context = ApiUser.Context(http);
        if (await connections.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchConnection(id);
        }

        var connection = new DirectoryConnection { Id = id, Path = request.Path ?? "" };
        if (preview == true)
        {
            var plan = await connections.PlanChangeAsync(connection, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await connections.ChangeAsync(connection, context, cancellationToken);
        return Results.Ok(DirectoryConnectionDto.From(connection));
    }

    private static async Task<IResult> DropConnectionAsync(
        string id,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        AllowedDirectories directories,
        CancellationToken cancellationToken)
    {
        var connections = new DirectoryConnectionController(sql, directories);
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

    private static IResult GetAllowed(AllowedDirectories directories) =>
        Results.Ok(new AllowedDirectoriesDto(AllowedDirectories.Setting, directories.Limit.Count > 0, directories.Limit));

    // The files of a data source

    private static async Task<IResult> ListFilesAsync(
        string id, HttpContext http, ISqlDbController sql, AllowedDirectories directories, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (await new DataSourceController(sql).GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchSource(id);
        }

        var files = await new FileDatasetController(sql, directories).ListFilesAsync(id, context, cancellationToken);
        return Results.Ok(files.Select(SourceFileDto.From));
    }

    private static async Task<IResult> PreviewFileAsync(
        string id,
        string name,
        string? delimiter,
        string? quote,
        bool? hasHeader,
        int? limit,
        HttpContext http,
        ISqlDbController sql,
        AllowedDirectories directories,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (await new DataSourceController(sql).GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchSource(id);
        }

        var preview = await new FileDatasetController(sql, directories).PreviewAsync(
            id,
            name,
            FileText.DelimiterOf(delimiter),
            FileText.QuoteOf(quote),
            hasHeader ?? true,
            limit ?? 50,
            context,
            cancellationToken);
        return preview is null
            ? ApiErrors.NotFound($"The directory of data source '{id}' has no file named {name}.")
            : Results.Ok(FilePreviewDto.From(preview));
    }

    // Datasets of files

    private static async Task<IResult> RegisterAsync(
        string id,
        RegisterFileDatasetRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        AllowedDirectories directories,
        CancellationToken cancellationToken)
    {
        var sources = new DataSourceController(sql);
        var files = new FileDatasetController(sql, directories);
        var context = ApiUser.Context(http);
        if (await sources.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchSource(id);
        }

        var definition = request.ToDataset(id);
        if (preview == true)
        {
            var plan = await files.PlanRegisterAsync(definition, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await files.RegisterAsync(definition, context, cancellationToken);
        var registered = (await files.GetAsync(id, definition.Id, context, cancellationToken))!;
        return Results.Created(
            $"{AbcDwApi.BasePath}/data-sources/{id}/datasets/{definition.Id}",
            await FilesOfAsync(files, registered, context, cancellationToken));
    }

    private static async Task<IResult> GetDatasetFilesAsync(
        string id,
        string datasetId,
        HttpContext http,
        ISqlDbController sql,
        AllowedDirectories directories,
        CancellationToken cancellationToken)
    {
        var files = new FileDatasetController(sql, directories);
        var context = ApiUser.Context(http);
        return await files.GetAsync(id, datasetId, context, cancellationToken) is { } dataset
            ? Results.Ok(await FilesOfAsync(files, dataset, context, cancellationToken))
            : NoSuchDataset(id, datasetId);
    }

    /// <summary>
    /// How the files of a dataset are read, and its files as they are now. When the directory
    /// cannot be read, the files its loads copied come as they were then, with the reason.
    /// </summary>
    private static async Task<DatasetFilesDto> FilesOfAsync(
        FileDatasetController files, FileDataset dataset, SqlContext context, CancellationToken cancellationToken)
    {
        try
        {
            return DatasetFilesDto.From(
                dataset, await files.GetFilesAsync(dataset.SourceId, dataset.Id, context, cancellationToken), null);
        }
        catch (Exception unread) when (unread is IOException or InvalidOperationException)
        {
            return DatasetFilesDto.From(
                dataset, await files.GetCopiedFilesAsync(dataset.SourceId, dataset.Id, context, cancellationToken), unread.Message);
        }
    }

    private static async Task<IResult> GetLoadsAsync(
        string id,
        string datasetId,
        HttpContext http,
        ISqlDbController sql,
        AllowedDirectories directories,
        CancellationToken cancellationToken)
    {
        var files = new FileDatasetController(sql, directories);
        var context = ApiUser.Context(http);
        if (await files.GetAsync(id, datasetId, context, cancellationToken) is null)
        {
            return NoSuchDataset(id, datasetId);
        }

        return Results.Ok((await files.GetLoadsAsync(id, datasetId, context, cancellationToken)).Select(DatasetLoadDto.From));
    }

    private static async Task<IResult> LoadAsync(
        string id,
        string datasetId,
        StartDatasetLoadRequest request,
        HttpContext http,
        ISqlDbController sql,
        AllowedDirectories directories,
        CancellationToken cancellationToken)
    {
        var files = new FileDatasetController(sql, directories);
        var context = ApiUser.Context(http, request.Comment);
        if (await files.GetAsync(id, datasetId, context, cancellationToken) is null)
        {
            return NoSuchDataset(id, datasetId);
        }

        var load = await files.LoadAsync(
            id, datasetId, request.Type ?? DatasetLoadType.Incremental, context, cancellationToken: cancellationToken);
        return Results.Ok(DatasetLoadDto.From(load));
    }

    private static IResult NoSuchConnection(string id) => ApiErrors.NotFound($"Connection '{id}' does not exist.");

    private static IResult NoSuchSource(string id) => ApiErrors.NotFound($"Data source '{id}' does not exist.");

    private static IResult NoSuchDataset(string id, string datasetId) =>
        ApiErrors.NotFound($"Dataset '{datasetId}' of data source '{id}' is not registered as a dataset of files.");
}
