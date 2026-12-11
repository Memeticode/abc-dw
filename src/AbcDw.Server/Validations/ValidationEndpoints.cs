using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints for the validations of a transformation.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /transformations/{id}/validations</term><description>Lists its validations, each with the check that holds for it, and how they stand taken together. <c>?removed=true</c> lists the ones that were removed as well.</description></item>
/// <item><term>POST /transformations/{id}/validations/inspect</term><description>Says what a SELECT statement returns and reads, and whether it can be a validation of the transformation at the <c>level</c> the request names, without saving anything.</description></item>
/// <item><term>POST /transformations/{id}/validations/inspect/rows</term><description>Runs such a statement and answers with the first rows it returns, <c>limit</c> of them (50 unless given), which are what fails now, and how many there are in all.</description></item>
/// <item><term>POST /transformations/{id}/validations</term><description>Adds a validation, which gets the next number. Its <c>level</c> is Row unless the request says Aggregate. A <c>comment</c> says why. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>POST /transformations/{id}/validations/check</term><description>Checks every validation now, and answers with the list as it stands then.</description></item>
/// <item><term>GET /transformations/{id}/validations/{number}</term><description>Reads a validation: its definition, what its view returns and reads, how it stands, and what no longer agrees with the database.</description></item>
/// <item><term>PUT /transformations/{id}/validations/{number}</term><description>Changes a validation. A <c>comment</c> says why. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>DELETE /transformations/{id}/validations/{number}</term><description>Removes a validation. <c>?comment=</c> says why. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>POST /transformations/{id}/validations/{number}/check</term><description>Checks a validation now, and answers with what was found.</description></item>
/// <item><term>GET /transformations/{id}/validations/{number}/rows</term><description>Reads a page of the rows it returns now, which are what fails it, with <c>limit</c>, <c>offset</c>, <c>sort</c>, and <c>filter</c> as for a dataset's rows.</description></item>
/// <item><term>GET /transformations/{id}/validations/{number}/checks</term><description>Reads a page of the checks that were made of it, the newest first, with <c>limit</c> (50 unless given) and <c>offset</c>.</description></item>
/// <item><term>GET /transformations/{id}/validations/{number}/changes</term><description>Reads what was done to it, the latest first: that it was added, each change, and that it was removed, each with who, when, and why, and with the validation as it was from then on.</description></item>
/// <item><term>GET /transformations/{id}/executions/{executionId}/validations</term><description>Lists the validations that were checked when an execution of a refresh run had published the transformation's rows, each with what was found then.</description></item>
/// </list>
/// <para>
/// A transformation has a validation from the moment it is registered: number 1, an aggregate
/// one that says whether its table has rows. It can be changed and removed like the others.
/// </para>
/// <para>
/// A check answers when the rows have been counted, which a validation is given five minutes
/// for. A validation that fails or could not be checked is an answer and not an error. Nothing
/// about a validation can be changed, and no check asked for, while a refresh runs: that is
/// answered 409, and the refresh checks the validations of what it publishes itself.
/// </para>
/// <para>
/// Who added, changed, removed, or checked is the user of the request as the server knows it,
/// never something the request says. Why is what the request says in its comment, and is
/// kept with the change. A validation that is removed keeps its changes, and so they are
/// read by its number as before. A change to the name, the description, or the severity is
/// kept like a change to the SQL, and saving a validation as it already is keeps nothing.
/// </para>
/// </remarks>
internal static class ValidationEndpoints
{
    private const int DefaultLimit = 50;

    public static void MapValidationEndpoints(this IEndpointRouteBuilder api)
    {
        var validations = api.MapGroup("/transformations/{id}/validations");
        validations.MapGet("/", ListAsync);
        validations.MapPost("/inspect", InspectAsync);
        validations.MapPost("/inspect/rows", PreviewRowsAsync);
        validations.MapPost("/", AddAsync);
        validations.MapPost("/check", CheckAllAsync);
        validations.MapGet("/{number:int}", GetAsync);
        validations.MapPut("/{number:int}", ChangeAsync);
        validations.MapDelete("/{number:int}", RemoveAsync);
        validations.MapPost("/{number:int}/check", CheckAsync);
        validations.MapGet("/{number:int}/rows", GetRowsAsync);
        validations.MapGet("/{number:int}/checks", ListChecksAsync);
        validations.MapGet("/{number:int}/changes", ListChangesAsync);

        api.MapGet("/transformations/{id}/executions/{executionId:guid}/validations", ListOfExecutionAsync);
    }

    private static DataValidationSubject SubjectOf(string id) => DataValidationSubject.Transformation(id);

    private static async Task<IResult> ListAsync(
        string id, bool? removed, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (!await IsRegisteredAsync(sql, id, context, cancellationToken))
        {
            return NoSuchTransformation(id);
        }

        return Results.Ok(ValidationListDto.From(await new DataValidationController(sql).ListAsync(
            SubjectOf(id), includeRemoved: removed == true, context, cancellationToken)));
    }

    private static async Task<IResult> InspectAsync(
        string id, InspectValidationRequest request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (!await IsRegisteredAsync(sql, id, context, cancellationToken))
        {
            return NoSuchTransformation(id);
        }

        return Results.Ok(ValidationInspectionDto.From(await new DataValidationController(sql).InspectAsync(
            SubjectOf(id), request.Level ?? DataValidationLevel.Row, request.Sql ?? "", context, cancellationToken)));
    }

    private static async Task<IResult> PreviewRowsAsync(
        string id, InspectValidationRequest request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (!await IsRegisteredAsync(sql, id, context, cancellationToken))
        {
            return NoSuchTransformation(id);
        }

        var (limit, _) = RowRequests.ReadPage(http.Request);
        return Results.Ok(RowSetDto.From(await new DataValidationController(sql).PreviewRowsAsync(
            SubjectOf(id), request.Level ?? DataValidationLevel.Row, request.Sql ?? "", limit, context, cancellationToken)));
    }

    private static async Task<IResult> AddAsync(
        string id,
        ValidationRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http, request.Comment);
        if (!await IsRegisteredAsync(sql, id, context, cancellationToken))
        {
            return NoSuchTransformation(id);
        }

        var validations = new DataValidationController(sql);
        var validation = request.ToValidation(id);
        if (preview == true)
        {
            var (_, plan) = await validations.PlanAddAsync(validation, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        var added = await validations.AddAsync(validation, context, cancellationToken);
        return Results.Created(
            $"{AbcDwApi.BasePath}/transformations/{id}/validations/{added.Number}",
            await DescribeAsync(validations, id, added.Number, context, cancellationToken));
    }

    private static async Task<IResult> CheckAllAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (!await IsRegisteredAsync(sql, id, context, cancellationToken))
        {
            return NoSuchTransformation(id);
        }

        var validations = new DataValidationController(sql);
        await validations.CheckAllAsync(SubjectOf(id), context, cancellationToken);
        return Results.Ok(ValidationListDto.From(
            await validations.ListAsync(SubjectOf(id), includeRemoved: false, context, cancellationToken)));
    }

    private static async Task<IResult> GetAsync(
        string id, int number, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (!await IsRegisteredAsync(sql, id, context, cancellationToken))
        {
            return NoSuchTransformation(id);
        }

        return await DescribeAsync(new DataValidationController(sql), id, number, context, cancellationToken) is { } validation
            ? Results.Ok(validation)
            : NoSuchValidation(id, number);
    }

    private static async Task<IResult> ChangeAsync(
        string id,
        int number,
        ValidationRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http, request.Comment);
        var validations = new DataValidationController(sql);
        if (await FindAsync(validations, sql, id, number, context, cancellationToken) is { } missing)
        {
            return missing;
        }

        // A request that names no level means the one the validation has. One that names
        // another is refused where the change is planned, with the reason.
        var current = await validations.GetAsync(SubjectOf(id), number, context, cancellationToken);
        var validation = request.ToValidation(id, number, current?.Validation.Level ?? DataValidationLevel.Row);
        if (preview == true)
        {
            var plan = await validations.PlanChangeAsync(validation, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await validations.ChangeAsync(validation, context, cancellationToken);
        return Results.Ok(await DescribeAsync(validations, id, number, context, cancellationToken));
    }

    private static async Task<IResult> RemoveAsync(
        string id,
        int number,
        bool? preview,
        string? comment,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http, comment);
        var validations = new DataValidationController(sql);
        if (await FindAsync(validations, sql, id, number, context, cancellationToken) is { } missing)
        {
            return missing;
        }

        if (preview == true)
        {
            var plan = await validations.PlanRemoveAsync(SubjectOf(id), number, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await validations.RemoveAsync(SubjectOf(id), number, context, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> CheckAsync(
        string id, int number, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var validations = new DataValidationController(sql);
        if (await FindAsync(validations, sql, id, number, context, cancellationToken) is { } missing)
        {
            return missing;
        }

        return Results.Ok(ValidationCheckDto.From(
            await validations.CheckAsync(SubjectOf(id), number, context, cancellationToken)));
    }

    private static async Task<IResult> GetRowsAsync(
        string id,
        int number,
        string[]? filter,
        string? sort,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var validations = new DataValidationController(sql);
        if (await FindAsync(validations, sql, id, number, context, cancellationToken) is { } missing)
        {
            return missing;
        }

        var (limit, offset) = RowRequests.ReadPage(http.Request);

        // A filter is read as the kind of value its column holds, which the view says. A view
        // that is gone has no columns, and reading its rows then says that it is gone.
        var view = await validations.ReadViewAsync(SubjectOf(id), number, context, cancellationToken);
        var filters = view is null
            ? []
            : RowRequests.ReadFilters(
                filter,
                name => view.Columns.FirstOrDefault(column => column.Name.Name == name)
                    ?? throw new ArgumentException(
                        $"Validation {number} of transformation '{id}' returns no column named '{name}'."));
        return Results.Ok(RowSetDto.From(await validations.GetRowsAsync(
            SubjectOf(id), number, limit, offset, RowRequests.ReadSorts(sort), filters, context, cancellationToken)));
    }

    private static async Task<IResult> ListChecksAsync(
        string id,
        int number,
        int? limit,
        int? offset,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var validations = new DataValidationController(sql);
        if (await FindAsync(validations, sql, id, number, context, cancellationToken) is { } missing)
        {
            return missing;
        }

        var page = await validations.ListChecksAsync(
            SubjectOf(id), number, limit ?? DefaultLimit, offset ?? 0, context, cancellationToken);
        return Results.Ok(new RefreshPageDto<ValidationCheckDto>(
            page.Items.Select(check => ValidationCheckDto.From(check)!).ToArray(), page.TotalCount));
    }

    private static async Task<IResult> ListChangesAsync(
        string id, int number, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var validations = new DataValidationController(sql);
        if (await FindAsync(validations, sql, id, number, context, cancellationToken) is { } missing)
        {
            return missing;
        }

        return Results.Ok((await validations.ListChangesAsync(SubjectOf(id), number, context, cancellationToken))
            .Select(ValidationChangeDto.From)
            .ToArray());
    }

    private static async Task<IResult> ListOfExecutionAsync(
        string id, Guid executionId, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        if (!await IsRegisteredAsync(sql, id, context, cancellationToken))
        {
            return NoSuchTransformation(id);
        }

        // What each validation is called is what it is called now, also when it was removed since.
        var validations = new DataValidationController(sql);
        var subject = SubjectOf(id);
        var known = (await validations.ListAsync(subject, includeRemoved: true, context, cancellationToken))
            .ToDictionary(each => each.Validation.Number);
        return Results.Ok((await validations.ListChecksOfExecutionAsync(executionId, context, cancellationToken))
            .Where(check => check.Subject == subject && known.ContainsKey(check.Number))
            .Select(check => ValidationListItemDto.From(known[check.Number], check))
            .ToArray());
    }

    /// <summary>Everything the API tells of one validation, or null when the transformation never had one of that number.</summary>
    private static async Task<ValidationDto?> DescribeAsync(
        DataValidationController validations, string id, int number, SqlContext context, CancellationToken cancellationToken)
    {
        var subject = SubjectOf(id);
        if (await validations.GetAsync(subject, number, context, cancellationToken) is not { } state)
        {
            return null;
        }

        // A view the model cannot describe is told of among the problems.
        DataValidationInspection? view = null;
        try
        {
            view = await validations.ReadViewAsync(subject, number, context, cancellationToken);
        }
        catch (NotSupportedException)
        {
        }

        var validation = state.Validation;
        return new ValidationDto(
            id,
            validation.Number,
            validation.Name,
            validation.Description,
            validation.Level,
            validation.Severity,
            validation.Sql,
            validation.Revision,
            RelationNameDto.From(DataValidationView.Of(validation).Name),
            state.CreatedAt,
            state.CreatedBy,
            state.ChangedAt,
            state.ChangedBy,
            state.RemovedAt,
            state.RemovedBy,
            (view?.Columns ?? []).Select(ColumnDto.From).ToArray(),
            (view?.Dependencies ?? []).Select(TransformationReadDto.From).ToArray(),
            ValidationCheckDto.From(state.Check),
            await validations.GetProblemsAsync(subject, number, context, cancellationToken));
    }

    /// <summary>
    /// The answer that says the transformation or its validation is not there, or null when
    /// both are. A validation that was removed counts as there: what can no longer be done
    /// with it is refused where it is done, with the reason.
    /// </summary>
    private static async Task<IResult?> FindAsync(
        DataValidationController validations,
        ISqlDbController sql,
        string id,
        int number,
        SqlContext context,
        CancellationToken cancellationToken)
    {
        if (!await IsRegisteredAsync(sql, id, context, cancellationToken))
        {
            return NoSuchTransformation(id);
        }

        return await validations.GetAsync(SubjectOf(id), number, context, cancellationToken) is null
            ? NoSuchValidation(id, number)
            : null;
    }

    private static async Task<bool> IsRegisteredAsync(
        ISqlDbController sql, string id, SqlContext context, CancellationToken cancellationToken) =>
        await new DataTransformationController(sql).GetAsync(id, context, cancellationToken) is not null;

    private static IResult NoSuchTransformation(string id) => ApiErrors.NotFound($"There is no transformation '{id}'.");

    private static IResult NoSuchValidation(string id, int number) =>
        ApiErrors.NotFound($"Transformation '{id}' has no validation {number}.");
}
