using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints for managing references and their rows.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /references</term><description>Lists the references, each with its description.</description></item>
/// <item><term>POST /references</term><description>Creates a reference, with a description or none, and with the foreign keys, checks, and indexes the request lists, all of it or nothing. AbcDw names them. <c>?preview=true</c> shows what that would do. <c>comment</c> in the body says why.</description></item>
/// <item><term>GET /references/{id}</term><description>Reads a reference's description, columns, key, indexes, foreign keys, and checks.</description></item>
/// <item><term>DELETE /references/{id}</term><description>Drops a reference, its history, and the history of its definition. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>PUT /references/{id}/description</term><description>Gives a reference another description, or none. <c>?preview=true</c> shows what that would do. <c>comment</c> in the body says why.</description></item>
/// <item><term>POST /references/{id}/columns</term><description>Adds, drops, and changes columns. <c>?preview=true</c> shows what that would do, and what it would cost the history. <c>comment</c> in the body says why.</description></item>
/// <item><term>POST /references/{id}/indexes</term><description>Gives the reference an index, ordered by the columns given and unique or not. AbcDw names it. <c>?preview=true</c> shows what that would do. <c>comment</c> in the body says why.</description></item>
/// <item><term>DELETE /references/{id}/indexes/{index}</term><description>Takes an index away, by the name the reference reports it under. <c>?preview=true</c> shows what that would do. <c>?comment=</c> says why.</description></item>
/// <item><term>POST /references/{id}/foreign-keys</term><description>Gives the reference a foreign key: columns of its own that refer to the key of another reference. AbcDw names it. <c>?preview=true</c> shows what that would do. <c>comment</c> in the body says why.</description></item>
/// <item><term>DELETE /references/{id}/foreign-keys/{foreignKey}</term><description>Takes a foreign key away, by the name the reference reports it under. <c>?preview=true</c> shows what that would do. <c>?comment=</c> says why.</description></item>
/// <item><term>POST /references/{id}/checks</term><description>Gives the reference a check: a condition every row is to meet. AbcDw names it. <c>?preview=true</c> shows what that would do. <c>comment</c> in the body says why.</description></item>
/// <item><term>DELETE /references/{id}/checks/{check}</term><description>Takes a check away, by the name the reference reports it under. <c>?preview=true</c> shows what that would do. <c>?comment=</c> says why.</description></item>
/// <item><term>GET /references/{id}/definition-changes</term><description>Reads what was done to the reference's definition, the latest first, each with who did it, when, why, and the columns it had from then on.</description></item>
/// <item><term>GET /references/{id}/rows</term><description>Reads a page of rows, with <c>limit</c>, <c>offset</c>, <c>sort</c>, and <c>filter</c>.</description></item>
/// <item><term>POST /references/{id}/rows</term><description>Adds rows.</description></item>
/// <item><term>PUT /references/{id}/rows</term><description>Adds rows, or changes the rows whose key is already there.</description></item>
/// <item><term>PATCH /references/{id}/rows</term><description>Changes one row, found by its key.</description></item>
/// <item><term>POST /references/{id}/rows/delete</term><description>Removes one row, found by its key.</description></item>
/// <item><term>POST /references/{id}/rows/import</term><description>Brings in many rows in one go, from the text of a file or from rows of cells: all of them or none. <c>?preview=true</c> says what that would do, or what keeps it from being done.</description></item>
/// <item><term>GET /references/{id}/rows/history</term><description>Reads the changes made to one row, newest first, with <c>key</c>, <c>limit</c>, and <c>offset</c>.</description></item>
/// <item><term>GET /references/{id}/changes</term><description>Reads the changes made to any row, newest first, with <c>limit</c> and <c>offset</c>.</description></item>
/// </list>
/// <para>
/// In a query string, <c>sort</c> is a list of column names separated by commas, each with a
/// leading <c>-</c> to sort from largest to smallest. <c>filter</c> can be given several times,
/// each as <c>column:operator:value</c> with an operator of <see cref="SqlFilterOperator"/>,
/// or as <c>column:operator</c> for the operators that take no value. <c>key</c> is given once
/// for each key column, as <c>column:value</c>.
/// </para>
/// </remarks>
internal static class ReferenceEndpoints
{
    public static void MapReferenceEndpoints(this IEndpointRouteBuilder api)
    {
        var references = api.MapGroup("/references");
        references.MapGet("/", ListAsync);
        references.MapPost("/", CreateAsync);
        references.MapGet("/{id}", GetAsync);
        references.MapDelete("/{id}", DropAsync);
        references.MapPut("/{id}/description", SetDescriptionAsync);
        references.MapPost("/{id}/columns", AlterAsync);
        references.MapPost("/{id}/indexes", AddIndexAsync);
        references.MapDelete("/{id}/indexes/{index}", DropIndexAsync);
        references.MapPost("/{id}/foreign-keys", AddForeignKeyAsync);
        references.MapDelete("/{id}/foreign-keys/{foreignKey}", DropForeignKeyAsync);
        references.MapPost("/{id}/checks", AddCheckAsync);
        references.MapDelete("/{id}/checks/{check}", DropCheckAsync);
        references.MapGet("/{id}/rows", GetRowsAsync);
        references.MapPost("/{id}/rows", InsertRowsAsync);
        references.MapPut("/{id}/rows", UpsertRowsAsync);
        references.MapPatch("/{id}/rows", UpdateRowAsync);
        references.MapPost("/{id}/rows/delete", DeleteRowAsync);
        references.MapPost("/{id}/rows/import", ImportRowsAsync);
        references.MapGet("/{id}/rows/history", GetRowHistoryAsync);
        references.MapGet("/{id}/changes", GetChangesAsync);
        references.MapGet("/{id}/definition-changes", GetDefinitionChangesAsync);
    }

    // References

    private static async Task<IResult> ListAsync(
        HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var references = await new ReferenceDataController(sql).ListAsync(ApiUser.Context(http), cancellationToken);
        return Results.Ok(references.Select(ReferenceSummaryDto.From));
    }

    private static async Task<IResult> GetAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var reference = await new ReferenceDataController(sql).GetAsync(id, ApiUser.Context(http), cancellationToken);
        return reference is null ? NoSuchReference(id) : Results.Ok(ReferenceDto.From(reference));
    }

    private static async Task<IResult> CreateAsync(
        ReferenceDto request, bool? preview, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var references = new ReferenceDataController(sql);
        var context = ApiUser.Context(http, request.Comment);
        var reference = request.ToReference();
        reference.Check();

        if (await references.GetAsync(reference.Id, context, cancellationToken) is not null)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "The change could not be made",
                detail: $"Reference '{reference.Id}' already exists.");
        }

        if (preview == true)
        {
            var plan = await references.PlanCreateAsync(reference, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await references.CreateAsync(reference, context, cancellationToken);
        var created = await references.GetAsync(reference.Id, context, cancellationToken);
        return Results.Created($"{AbcDwApi.BasePath}/references/{reference.Id}", ReferenceDto.From(created!));
    }

    private static async Task<IResult> SetDescriptionAsync(
        string id,
        SetDescriptionRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var references = new ReferenceDataController(sql);
        var context = ApiUser.Context(http, request.Comment);
        if (await references.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchReference(id);
        }

        if (preview == true)
        {
            var plan = await references.PlanSetDescriptionAsync(id, request.Description, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await references.SetDescriptionAsync(id, request.Description, context, cancellationToken);
        var described = await references.GetAsync(id, context, cancellationToken);
        return Results.Ok(ReferenceDto.From(described!));
    }

    private static async Task<IResult> AlterAsync(
        string id,
        AlterReferenceRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var references = new ReferenceDataController(sql);
        var context = ApiUser.Context(http, request.Comment);
        if (await references.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchReference(id);
        }

        var add = (request.Add ?? []).Select(column => column.ToColumn()).ToArray();
        var drop = (request.Drop ?? []).Select(name => new SqlColumnName(name)).ToArray();
        var change = (request.Change ?? []).Select(column => column.ToChange()).ToArray();
        if (add.Length == 0 && drop.Length == 0 && change.Length == 0)
        {
            return ApiErrors.BadRequest("No columns to add, to drop, or to change were given.");
        }

        if (preview == true)
        {
            // A preview shows the change as it would be made once the loss of history is
            // accepted, and says what that loss is. Whether to accept it is for the user to say.
            var loss = await references.GetHistoryLossAsync(id, change, context, cancellationToken);
            var plan = await references.PlanAlterAsync(
                id, add, drop, change, loseHistory: true, context, cancellationToken);
            var warnings = loss
                .Select(lost => $"{ReferenceDataController.DescribeHistoryLoss(lost)} and will be cleared from the history.")
                .ToArray();
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken, warnings));
        }

        await references.AlterAsync(id, add, drop, change, request.LoseHistory, context, cancellationToken);
        var altered = await references.GetAsync(id, context, cancellationToken);
        return Results.Ok(ReferenceDto.From(altered!));
    }

    // Indexes

    private static async Task<IResult> AddIndexAsync(
        string id,
        AddReferenceIndexRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var references = new ReferenceDataController(sql);
        var context = ApiUser.Context(http, request.Comment);
        if (await references.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchReference(id);
        }

        var columns = (request.Columns ?? []).Select(column => column.ToSort()).ToArray();
        if (preview == true)
        {
            var plan = await references.PlanAddIndexAsync(id, columns, request.IsUnique, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await references.AddIndexAsync(id, columns, request.IsUnique, context, cancellationToken);
        var indexed = await references.GetAsync(id, context, cancellationToken);
        return Results.Ok(ReferenceDto.From(indexed!));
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
        var references = new ReferenceDataController(sql);
        var context = ApiUser.Context(http, comment);
        if (await references.GetAsync(id, context, cancellationToken) is not { } reference)
        {
            return NoSuchReference(id);
        }

        if (reference.Indexes.All(existing => existing.Name != index))
        {
            return ApiErrors.NotFound($"Reference '{id}' has no index named '{index}'.");
        }

        if (preview == true)
        {
            var plan = await references.PlanDropIndexAsync(id, index, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await references.DropIndexAsync(id, index, context, cancellationToken);
        var remaining = await references.GetAsync(id, context, cancellationToken);
        return Results.Ok(ReferenceDto.From(remaining!));
    }

    // Foreign keys

    private static async Task<IResult> AddForeignKeyAsync(
        string id,
        AddReferenceForeignKeyRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var references = new ReferenceDataController(sql);
        var context = ApiUser.Context(http, request.Comment);
        if (await references.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchReference(id);
        }

        var columns = (request.Columns ?? []).Select(name => new SqlColumnName(name)).ToArray();
        var referencedId = request.ReferencedReference ?? "";
        var referencedColumns = request.ReferencedColumns?.Select(name => new SqlColumnName(name)).ToArray();
        if (preview == true)
        {
            var plan = await references.PlanAddForeignKeyAsync(
                id, columns, referencedId, referencedColumns, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await references.AddForeignKeyAsync(id, columns, referencedId, referencedColumns, context, cancellationToken);
        var referring = await references.GetAsync(id, context, cancellationToken);
        return Results.Ok(ReferenceDto.From(referring!));
    }

    private static async Task<IResult> DropForeignKeyAsync(
        string id,
        string foreignKey,
        bool? preview,
        string? comment,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var references = new ReferenceDataController(sql);
        var context = ApiUser.Context(http, comment);
        if (await references.GetAsync(id, context, cancellationToken) is not { } reference)
        {
            return NoSuchReference(id);
        }

        if (reference.ForeignKeys.All(existing => existing.Name != foreignKey))
        {
            return ApiErrors.NotFound($"Reference '{id}' has no foreign key named '{foreignKey}'.");
        }

        if (preview == true)
        {
            var plan = await references.PlanDropForeignKeyAsync(id, foreignKey, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await references.DropForeignKeyAsync(id, foreignKey, context, cancellationToken);
        var remaining = await references.GetAsync(id, context, cancellationToken);
        return Results.Ok(ReferenceDto.From(remaining!));
    }

    // Checks

    private static async Task<IResult> AddCheckAsync(
        string id,
        AddReferenceCheckRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var references = new ReferenceDataController(sql);
        var context = ApiUser.Context(http, request.Comment);
        if (await references.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchReference(id);
        }

        var condition = request.Condition.ToCondition();
        if (preview == true)
        {
            var plan = await references.PlanAddCheckAsync(id, condition, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await references.AddCheckAsync(id, condition, context, cancellationToken);
        var checkedReference = await references.GetAsync(id, context, cancellationToken);
        return Results.Ok(ReferenceDto.From(checkedReference!));
    }

    private static async Task<IResult> DropCheckAsync(
        string id,
        string check,
        bool? preview,
        string? comment,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var references = new ReferenceDataController(sql);
        var context = ApiUser.Context(http, comment);
        if (await references.GetAsync(id, context, cancellationToken) is not { } reference)
        {
            return NoSuchReference(id);
        }

        if (reference.Checks.All(existing => existing.Check.Name != check))
        {
            return ApiErrors.NotFound($"Reference '{id}' has no check named '{check}'.");
        }

        if (preview == true)
        {
            var plan = await references.PlanDropCheckAsync(id, check, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await references.DropCheckAsync(id, check, context, cancellationToken);
        var remaining = await references.GetAsync(id, context, cancellationToken);
        return Results.Ok(ReferenceDto.From(remaining!));
    }

    private static async Task<IResult> DropAsync(
        string id, bool? preview, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var references = new ReferenceDataController(sql);
        var context = ApiUser.Context(http);
        if (await references.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchReference(id);
        }

        if (preview == true)
        {
            return Results.Ok(await PreviewDto.OfAsync(
                sql, await references.PlanDropAsync(id, context, cancellationToken), context, cancellationToken));
        }

        await references.DropAsync(id, context, cancellationToken);
        return Results.NoContent();
    }

    // Rows

    private static async Task<IResult> GetRowsAsync(
        string id,
        string[]? filter,
        string? sort,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (await new ReferenceDataController(sql).GetAsync(id, context, cancellationToken) is not { } reference)
        {
            return NoSuchReference(id);
        }

        var (limit, offset) = RowRequests.ReadPage(http.Request);
        var query = new GetRowsQuery(reference.Table, limit, offset)
        {
            Filters = RowRequests.ReadFilters(filter, name => ColumnOf(reference, name)),
            Sorts = RowRequests.ReadSorts(sort),
        };
        return Results.Ok(RowSetDto.From(await sql.QueryAsync(query, context, cancellationToken)));
    }

    private static Task<IResult> InsertRowsAsync(
        string id, WriteRowsRequest request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
        WriteRowsAsync(
            id, request, (table, columns, rows) => new InsertRowsCommand(table, columns, rows), http, sql, cancellationToken);

    private static Task<IResult> UpsertRowsAsync(
        string id, WriteRowsRequest request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
        WriteRowsAsync(
            id, request, (table, columns, rows) => new UpsertRowsCommand(table, columns, rows), http, sql, cancellationToken);

    private static async Task<IResult> WriteRowsAsync(
        string id,
        WriteRowsRequest request,
        Func<SqlObjectName, SqlColumnName[], object?[][], ISqlCommand> command,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http, request.Comment);
        if (await new ReferenceDataController(sql).GetAsync(id, context, cancellationToken) is not { } reference)
        {
            return NoSuchReference(id);
        }

        var (columns, rows) = ReadRows(reference, request.Rows);
        await ChangeRowsAsync(reference, command(reference.Table, columns, rows), context, sql, cancellationToken);
        return Results.Ok(new RowsChangedDto(rows.Length));
    }

    private static async Task<IResult> UpdateRowAsync(
        string id, UpdateRowRequest request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http, request.Comment);
        if (await new ReferenceDataController(sql).GetAsync(id, context, cancellationToken) is not { } reference)
        {
            return NoSuchReference(id);
        }

        if (request.Values is not { Count: > 0 })
        {
            return ApiErrors.BadRequest("No values to change were given.");
        }

        var values = request.Values
            .Select(value => new SqlColumnValue(
                new SqlColumnName(value.Key), SqlValueJson.FromJson(value.Value, ColumnOf(reference, value.Key))))
            .ToArray();
        await ChangeRowsAsync(
            reference,
            new UpdateRowsCommand(reference.Table, values)
            {
                Filters = ReadKey(reference, request.Key),
                // The row may have been removed, or its key changed, since the user read it.
                ExpectedRowCount = 1,
            },
            context,
            sql,
            cancellationToken);
        return Results.Ok(new RowsChangedDto(1));
    }

    private static async Task<IResult> DeleteRowAsync(
        string id, DeleteRowRequest request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http, request.Comment);
        if (await new ReferenceDataController(sql).GetAsync(id, context, cancellationToken) is not { } reference)
        {
            return NoSuchReference(id);
        }

        await ChangeRowsAsync(
            reference,
            new DeleteRowsCommand(reference.Table) { Filters = ReadKey(reference, request.Key), ExpectedRowCount = 1 },
            context,
            sql,
            cancellationToken);
        return Results.Ok(new RowsChangedDto(1));
    }

    /// <summary>
    /// Runs a command that changes rows of a reference. A change that a check of the reference
    /// refuses is said in the words of the check.
    /// </summary>
    private static async Task ChangeRowsAsync(
        ReferenceData reference,
        ISqlCommand command,
        SqlContext context,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        try
        {
            await sql.ExecuteAsync(command, context, cancellationToken);
        }
        catch (SqlConstraintException refused) when (reference.InWords(refused) is var worded && worded != refused)
        {
            throw worded;
        }
    }

    // Importing

    private static async Task<IResult> ImportRowsAsync(
        string id,
        ImportRowsRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http, request.Comment);
        if (await new ReferenceDataController(sql).GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchReference(id);
        }

        var import = request.ToImport();
        var imports = new ReferenceDataImportController(sql);
        var result = preview == true
            ? await imports.CheckAsync(id, import, context, cancellationToken)
            : await imports.ImportAsync(id, import, context, cancellationToken);
        var answer = ImportRowsResultDto.From(import, result);

        // A preview that finds problems has done what it was asked. An import that finds them has not.
        return preview == true || result.Imported ? Results.Ok(answer) : NotImported(answer);
    }

    /// <summary>
    /// The response for an import that was not made: what is wrong first, in words, and the
    /// whole answer beside it, as <c>import</c>, with every problem.
    /// </summary>
    private static IResult NotImported(ImportRowsResultDto answer)
    {
        var first = answer.Problems[0];
        var others = answer.Problems.Count - 1;
        var detail =
            "Nothing was imported. " +
            (first.Line is { } line ? $"Line {line}: " : "") +
            first.Message +
            (others == 0 ? "" : others == 1 ? " There is 1 more problem." : $" There are {others} more problems.");
        return Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "The rows were not imported",
            detail: detail,
            extensions: new Dictionary<string, object?> { ["import"] = answer });
    }

    // Changes

    private static async Task<IResult> GetRowHistoryAsync(
        string id, string[]? key, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var references = new ReferenceDataController(sql);
        var context = ApiUser.Context(http);
        if (await references.GetAsync(id, context, cancellationToken) is not { } reference)
        {
            return NoSuchReference(id);
        }

        var (limit, offset) = RowRequests.ReadPage(http.Request);
        var values = (key ?? []).Select(text =>
        {
            var (column, value) = RowRequests.SplitOnce(text, "key", "column:value");
            return new SqlColumnValue(new SqlColumnName(column), SqlValueText.Read(value, ColumnOf(reference, column)));
        }).ToArray();
        var history = await references.GetRowHistoryAsync(
            id, values, limit, offset, newestFirst: true, context, cancellationToken);
        return Results.Ok(RowSetDto.From(history));
    }

    private static async Task<IResult> GetChangesAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var references = new ReferenceDataController(sql);
        var context = ApiUser.Context(http);
        if (await references.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchReference(id);
        }

        var (limit, offset) = RowRequests.ReadPage(http.Request);
        var changes = await references.GetChangesAsync(id, limit, offset, newestFirst: true, context, cancellationToken);
        return Results.Ok(RowSetDto.From(changes));
    }

    private static async Task<IResult> GetDefinitionChangesAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var references = new ReferenceDataController(sql);
        var context = ApiUser.Context(http);
        if (await references.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchReference(id);
        }

        var changes = await references.GetDefinitionChangesAsync(id, context, cancellationToken);
        return Results.Ok(changes.Select(ReferenceDefinitionChangeDto.From));
    }

    // Reading requests

    private static IResult NoSuchReference(string id) => ApiErrors.NotFound($"Reference '{id}' does not exist.");

    private static SqlColumn ColumnOf(ReferenceData reference, string name) =>
        reference.Columns.FirstOrDefault(column => column.Name.Name == name)
        ?? throw new ArgumentException($"Reference '{reference.Id}' has no column named '{name}'.");

    /// <summary>Reads the key of one row as a filter on each key column.</summary>
    private static SqlFilter[] ReadKey(ReferenceData reference, Dictionary<string, JsonElement>? key)
    {
        if (key is null
            || key.Count != reference.KeyColumns.Count
            || reference.KeyColumns.Any(column => !key.ContainsKey(column.Name)))
        {
            throw new ArgumentException(
                $"The key of a row of reference '{reference.Id}' needs one value for each key column: " +
                $"{string.Join(", ", reference.KeyColumns.Select(column => column.Name))}.");
        }

        return reference.KeyColumns
            .Select(column => new SqlFilter(
                column, SqlFilterOperator.Equal, SqlValueJson.FromJson(key[column.Name], ColumnOf(reference, column.Name))))
            .ToArray();
    }

    /// <summary>
    /// Reads rows given as objects into the columns they name, in table order, and one list
    /// of values per row.
    /// </summary>
    private static (SqlColumnName[] Columns, object?[][] Rows) ReadRows(
        ReferenceData reference, IReadOnlyList<Dictionary<string, JsonElement>>? rows)
    {
        if (rows is not { Count: > 0 })
        {
            throw new ArgumentException("No rows were given.");
        }

        var first = rows[0] ?? throw new ArgumentException("Row 1 is missing.");
        foreach (var name in first.Keys)
        {
            ColumnOf(reference, name);
        }

        var columns = reference.Columns.Where(column => first.ContainsKey(column.Name.Name)).ToArray();
        var values = new object?[rows.Count][];
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i] ?? throw new ArgumentException($"Row {i + 1} is missing.");
            if (row.Count != first.Count || columns.Any(column => !row.ContainsKey(column.Name.Name)))
            {
                throw new ArgumentException(
                    $"Row {i + 1} does not name the same columns as row 1: " +
                    $"{string.Join(", ", columns.Select(column => column.Name.Name))}.");
            }

            values[i] = columns.Select(column => SqlValueJson.FromJson(row[column.Name.Name], column)).ToArray();
        }

        return (columns.Select(column => column.Name).ToArray(), values);
    }
}
