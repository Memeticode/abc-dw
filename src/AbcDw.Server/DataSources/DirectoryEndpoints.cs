using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>
/// The endpoints for connections to directories, for what a directory of one holds, and for
/// the files and the loads of a data source of files.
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
/// <item><term>GET /directory-connections/{id}/contents</term><description>Reads what a directory of a connection holds now: the directories in it, and its files, each with the data source that reads it, when one does. <c>directory</c> says which, as the names of the directories on the way from the connection's with a <c>/</c> between them, and is the connection's directory itself when left out. For engineers.</description></item>
/// <item><term>GET /directory-connections/{id}/files/{name}/preview</term><description>Reads the start of a file of such a directory as delimited text and keeps nothing: its columns, with the name and the kind of value each could have, and its first rows. <c>directory</c> is as for the contents, <c>delimiter</c>, when left out, is found from the first line, <c>quote</c> is a double quote unless given, and none when given empty, <c>hasHeader</c> is true unless given, and <c>limit</c> is 50 unless given, at most 200. For engineers.</description></item>
/// <item><term>GET /data-sources/{id}/files</term><description>Reads how the files of a data source of files are read, and its files, each new, loaded, changed since it was loaded, or gone.</description></item>
/// <item><term>GET /data-sources/{id}/loads</term><description>Lists the loads of a data source of files, the latest first.</description></item>
/// <item><term>POST /data-sources/{id}/loads</term><description>Loads a data source of files from its files and answers when the load has ended, with the load as it was recorded. <c>type</c> is <c>Incremental</c> unless given, or <c>Reload</c>, and <c>comment</c> says why.</description></item>
/// </list>
/// <para>
/// A data source of files is one feed: the files of one directory that one pattern takes, read
/// one way into one table. It is made with <c>POST /data-sources</c>, which takes its
/// directory and, under <c>files</c>, which files it reads and how, and it is read and dropped
/// as every data source is. Its table is its one dataset, has the source's ID, and goes when
/// the source is dropped. Making the source copies no rows: a load does.
/// </para>
/// <para>
/// A load that fails is answered like one that succeeds, with its <c>status</c> saying
/// <c>Failed</c> and its <c>error</c> why: it was run and recorded, and the source's table
/// holds what it held before. An incremental load copies the files that are new and those that
/// changed since they were copied, in place of what the table held of them. A reload copies
/// every file that is in the directory, in place of everything the table held.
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

        // What a directory holds, and what a file of it says, is for those who make data sources of them.
        api.MapGet("/directory-connections/{id}/contents", GetContentsAsync).WithMetadata(ApiAccess.Administration);
        api.MapGet("/directory-connections/{id}/files/{name}/preview", PreviewFileAsync)
            .WithMetadata(ApiAccess.Administration);

        var sources = api.MapGroup("/data-sources");
        sources.MapGet("/{id}/files", GetFilesAsync);

        // A check reads files no load has copied yet, and says what is in them where something is wrong.
        sources.MapGet("/{id}/files/check", CheckFilesAsync).WithMetadata(ApiAccess.Administration);
        sources.MapPut("/{id}/folders", SetFoldersAsync);
        sources.MapGet("/{id}/loads", GetLoadsAsync);
        sources.MapPost("/{id}/loads", LoadAsync);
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

    // What a directory of a connection holds

    private static async Task<IResult> GetContentsAsync(
        string id,
        string? directory,
        HttpContext http,
        ISqlDbController sql,
        AllowedDirectories directories,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (await new DirectoryConnectionController(sql, directories).GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchConnection(id);
        }

        var files = new FileSourceController(sql, directories);
        var where = directory ?? "";
        return Results.Ok(new DirectoryContentsDto(
            where,
            await files.ListDirectoriesAsync(id, where, context, cancellationToken),
            (await files.ListFilesAsync(id, where, context, cancellationToken)).Select(DirectoryFileDto.From).ToArray()));
    }

    private static async Task<IResult> PreviewFileAsync(
        string id,
        string name,
        string? directory,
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
        if (await new DirectoryConnectionController(sql, directories).GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchConnection(id);
        }

        var preview = await new FileSourceController(sql, directories).PreviewAsync(
            id,
            directory ?? "",
            name,
            FileText.DelimiterOf(delimiter),
            FileText.QuoteOf(quote),
            hasHeader ?? true,
            limit ?? 50,
            context,
            cancellationToken);
        return preview is null
            ? ApiErrors.NotFound(
                (string.IsNullOrEmpty(directory)
                    ? $"The directory of connection '{id}'"
                    : $"Directory {directory} of connection '{id}'") +
                $" has no file named {name}.")
            : Results.Ok(FilePreviewDto.From(preview));
    }

    // The files and the loads of a data source of files

    private static async Task<IResult> GetFilesAsync(
        string id, HttpContext http, ISqlDbController sql, AllowedDirectories directories, CancellationToken cancellationToken)
    {
        var files = new FileSourceController(sql, directories);
        var context = ApiUser.Context(http);
        return await files.GetAsync(id, context, cancellationToken) is { } definition
            ? Results.Ok(await FilesOfAsync(files, definition, context, cancellationToken))
            : NoSuchFileSource(id);
    }

    /// <summary>
    /// How the files of a data source are read, and its files as they are now. When the
    /// directory cannot be read, the files its loads copied come as they were then, with the reason.
    /// </summary>
    private static async Task<DatasetFilesDto> FilesOfAsync(
        FileSourceController files, FileSource definition, SqlContext context, CancellationToken cancellationToken)
    {
        // Where the source reads as it is now, which cannot be said while it names a variable there is none of.
        FileSourcePlaces? now = null;
        try
        {
            now = await files.GetPlacesAsync(definition.SourceId, context, cancellationToken);
        }
        catch (InvalidOperationException)
        {
        }

        try
        {
            return DatasetFilesDto.From(
                definition, await files.GetFilesAsync(definition.SourceId, context, cancellationToken), null, now);
        }
        catch (Exception unread) when (unread is IOException or InvalidOperationException)
        {
            return DatasetFilesDto.From(
                definition, await files.GetCopiedFilesAsync(definition.SourceId, context, cancellationToken), unread.Message, now);
        }
    }

    private static async Task<IResult> CheckFilesAsync(
        string id,
        DatasetLoadType? type,
        HttpContext http,
        ISqlDbController sql,
        AllowedDirectories directories,
        CancellationToken cancellationToken)
    {
        var files = new FileSourceController(sql, directories);
        var context = ApiUser.Context(http);
        if (await files.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchFileSource(id);
        }

        var checks = await files.CheckAsync(id, type ?? DatasetLoadType.Incremental, context, cancellationToken);
        return Results.Ok(checks.Select(FileCheckDto.From));
    }

    private static async Task<IResult> SetFoldersAsync(
        string id,
        SetFileSourceFoldersRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        AllowedDirectories directories,
        CancellationToken cancellationToken)
    {
        var files = new FileSourceController(sql, directories);
        var context = ApiUser.Context(http);
        if (await files.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchFileSource(id);
        }

        var folders = SetFileSourceFoldersRequest.FoldersOf(request.Archive, request.Rejected);
        if (preview == true)
        {
            var plan = await files.PlanSetFoldersAsync(id, folders, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await files.SetFoldersAsync(id, folders, context, cancellationToken);
        return Results.Ok(new FileSourceFoldersDto(folders.Archive, folders.Rejected));
    }

    private static async Task<IResult> GetLoadsAsync(
        string id, HttpContext http, ISqlDbController sql, AllowedDirectories directories, CancellationToken cancellationToken)
    {
        var files = new FileSourceController(sql, directories);
        var context = ApiUser.Context(http);
        if (await files.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchFileSource(id);
        }

        return Results.Ok((await files.GetLoadsAsync(id, context, cancellationToken)).Select(DatasetLoadDto.From));
    }

    private static async Task<IResult> LoadAsync(
        string id,
        StartDatasetLoadRequest request,
        HttpContext http,
        ISqlDbController sql,
        AllowedDirectories directories,
        CancellationToken cancellationToken)
    {
        var files = new FileSourceController(sql, directories);
        var context = ApiUser.Context(http, request.Comment);
        if (await files.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchFileSource(id);
        }

        var load = await files.LoadAsync(
            id, request.Type ?? DatasetLoadType.Incremental, context, cancellationToken: cancellationToken);
        return Results.Ok(DatasetLoadDto.From(load));
    }

    private static IResult NoSuchConnection(string id) => ApiErrors.NotFound($"Connection '{id}' does not exist.");

    private static IResult NoSuchFileSource(string id) =>
        ApiErrors.NotFound($"There is no data source of files '{id}'.");
}
