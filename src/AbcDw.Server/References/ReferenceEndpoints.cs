using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints for managing references and their rows.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /references</term><description>Lists the references.</description></item>
/// <item><term>POST /references</term><description>Creates a reference. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>GET /references/{id}</term><description>Reads a reference's columns and key.</description></item>
/// <item><term>DELETE /references/{id}</term><description>Drops a reference and its history. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>POST /references/{id}/columns</term><description>Adds, drops, and changes columns. <c>?preview=true</c> shows what that would do, and what it would cost the history.</description></item>
/// <item><term>GET /references/{id}/rows</term><description>Reads a page of rows, with <c>limit</c>, <c>offset</c>, <c>sort</c>, and <c>filter</c>.</description></item>
/// <item><term>POST /references/{id}/rows</term><description>Adds rows.</description></item>
/// <item><term>PUT /references/{id}/rows</term><description>Adds rows, or changes the rows whose key is already there.</description></item>
/// <item><term>PATCH /references/{id}/rows</term><description>Changes one row, found by its key.</description></item>
/// <item><term>POST /references/{id}/rows/delete</term><description>Removes one row, found by its key.</description></item>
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
    /// <summary>How many rows a page has when the request does not say.</summary>
    public const int DefaultLimit = 50;

    public static void MapReferenceEndpoints(this IEndpointRouteBuilder api)
    {
        var references = api.MapGroup("/references");
        references.MapGet("/", ListAsync);
        references.MapPost("/", CreateAsync);
        references.MapGet("/{id}", GetAsync);
        references.MapDelete("/{id}", DropAsync);
        references.MapPost("/{id}/columns", AlterAsync);
        references.MapGet("/{id}/rows", GetRowsAsync);
        references.MapPost("/{id}/rows", InsertRowsAsync);
        references.MapPut("/{id}/rows", UpsertRowsAsync);
        references.MapPatch("/{id}/rows", UpdateRowAsync);
        references.MapPost("/{id}/rows/delete", DeleteRowAsync);
        references.MapGet("/{id}/rows/history", GetRowHistoryAsync);
        references.MapGet("/{id}/changes", GetChangesAsync);
    }

    // References

    private static async Task<IResult> ListAsync(
        HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var ids = await new ReferenceDataController(sql).ListAsync(ApiUser.Context(http), cancellationToken);
        return Results.Ok(ids.Select(id => new ReferenceSummaryDto(id)));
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
        var context = ApiUser.Context(http);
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
            return await PreviewAsync(references.PlanCreate(reference), context, sql, cancellationToken);
        }

        await references.CreateAsync(reference, context, cancellationToken);
        var created = await references.GetAsync(reference.Id, context, cancellationToken);
        return Results.Created($"{AbcDwApi.BasePath}/references/{reference.Id}", ReferenceDto.From(created!));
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
        var context = ApiUser.Context(http);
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
            return await PreviewAsync(plan, context, sql, cancellationToken, warnings);
        }

        await references.AlterAsync(id, add, drop, change, request.LoseHistory, context, cancellationToken);
        var altered = await references.GetAsync(id, context, cancellationToken);
        return Results.Ok(ReferenceDto.From(altered!));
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
            return await PreviewAsync(references.PlanDrop(id), context, sql, cancellationToken);
        }

        await references.DropAsync(id, context, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> PreviewAsync(
        BatchCommand plan,
        SqlContext context,
        ISqlDbController sql,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? warnings = null)
    {
        var preview = await sql.QueryAsync(new PreviewBatchQuery(plan.Commands), context, cancellationToken);
        return Results.Ok(PreviewDto.From(preview, warnings));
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

        var (limit, offset) = ReadPage(http.Request);
        var query = new GetRowsQuery(reference.Table, limit, offset)
        {
            Filters = (filter ?? []).Select(text => ReadFilter(reference, text)).ToArray(),
            Sorts = ReadSorts(sort),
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
        await sql.ExecuteAsync(command(reference.Table, columns, rows), context, cancellationToken);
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
        await sql.ExecuteAsync(
            new UpdateRowsCommand(reference.Table, values)
            {
                Filters = ReadKey(reference, request.Key),
                // The row may have been removed, or its key changed, since the user read it.
                ExpectedRowCount = 1,
            },
            context,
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

        await sql.ExecuteAsync(
            new DeleteRowsCommand(reference.Table) { Filters = ReadKey(reference, request.Key), ExpectedRowCount = 1 },
            context,
            cancellationToken);
        return Results.Ok(new RowsChangedDto(1));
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

        var (limit, offset) = ReadPage(http.Request);
        var values = (key ?? []).Select(text =>
        {
            var (column, value) = SplitOnce(text, "key", "column:value");
            return new SqlColumnValue(new SqlColumnName(column), SqlValueJson.FromText(value, ColumnOf(reference, column)));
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

        var (limit, offset) = ReadPage(http.Request);
        var changes = await references.GetChangesAsync(id, limit, offset, newestFirst: true, context, cancellationToken);
        return Results.Ok(RowSetDto.From(changes));
    }

    // Reading requests

    private static IResult NoSuchReference(string id) => ApiErrors.NotFound($"Reference '{id}' does not exist.");

    private static SqlColumn ColumnOf(ReferenceData reference, string name) =>
        reference.Columns.FirstOrDefault(column => column.Name.Name == name)
        ?? throw new ArgumentException($"Reference '{reference.Id}' has no column named '{name}'.");

    private static (int Limit, int Offset) ReadPage(HttpRequest request) =>
        (ReadWholeNumber(request, "limit", DefaultLimit), ReadWholeNumber(request, "offset", 0));

    private static int ReadWholeNumber(HttpRequest request, string name, int whenMissing)
    {
        var text = request.Query[name].ToString();
        if (text.Length == 0)
        {
            return whenMissing;
        }

        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new ArgumentException($"'{name}' must be a whole number, but it is '{text}'.");
    }

    /// <summary>Reads a sort such as <c>label,-rank</c>.</summary>
    private static SqlSort[] ReadSorts(string? sort) => (sort ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(part => part.StartsWith('-')
            ? new SqlSort(new SqlColumnName(part[1..]), Descending: true)
            : new SqlSort(new SqlColumnName(part)))
        .ToArray();

    /// <summary>Reads a filter such as <c>label:Contains:nor</c> or <c>rank:IsNull</c>.</summary>
    private static SqlFilter ReadFilter(ReferenceData reference, string text)
    {
        var (name, rest) = SplitOnce(text, "filter", "column:operator:value");
        var separator = rest.IndexOf(':');
        var operatorName = separator < 0 ? rest : rest[..separator];
        if (!Enum.TryParse<SqlFilterOperator>(operatorName, ignoreCase: true, out var filterOperator)
            || !Enum.IsDefined(filterOperator)
            || int.TryParse(operatorName, out _))
        {
            throw new ArgumentException(
                $"'{operatorName}' is not a filter operator. The operators are: " +
                $"{string.Join(", ", Enum.GetNames<SqlFilterOperator>())}.");
        }

        var column = ColumnOf(reference, name);
        if (filterOperator is SqlFilterOperator.IsNull or SqlFilterOperator.IsNotNull)
        {
            return new SqlFilter(column.Name, filterOperator);
        }

        if (separator < 0)
        {
            throw new ArgumentException($"The filter '{text}' needs a value, as column:operator:value.");
        }

        // A text search compares with text, whatever the column holds; the model then says
        // whether the column can be searched that way.
        var value = rest[(separator + 1)..];
        return new SqlFilter(
            column.Name,
            filterOperator,
            filterOperator is SqlFilterOperator.Contains or SqlFilterOperator.StartsWith
                ? value
                : SqlValueJson.FromText(value, column));
    }

    /// <summary>Splits text at its first colon.</summary>
    private static (string Before, string After) SplitOnce(string text, string what, string form)
    {
        var separator = text.IndexOf(':');
        return separator > 0
            ? (text[..separator], text[(separator + 1)..])
            : throw new ArgumentException($"The {what} '{text}' must be given as {form}.");
    }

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
