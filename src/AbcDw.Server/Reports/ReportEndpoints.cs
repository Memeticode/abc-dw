using System.Text.Json;
using System.Text.Json.Nodes;
using AbcDw.Reporting;
using AbcDw.Semantic;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>
/// The reports over HTTP: each with its history, whether it holds against the semantic layer
/// as it is now, and the pages of data its queries give.
/// </summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /reports</term><description>The reports there are: the ID, the title, and the revision of each, and whether it holds.</description></item>
/// <item><term>GET /reports/{id}</term><description>One report: its revision, its definition, and what is wrong with it now, if anything.</description></item>
/// <item><term>PUT /reports/{id}</term><description>Registers a report, or gives it another definition. Carries <c>definition</c>, <c>basedOn</c>, and an optional <c>comment</c>.</description></item>
/// <item><term>DELETE /reports/{id}</term><description>Removes it. <c>?basedOn=</c> says the revision that is removed, and <c>?comment=</c> why.</description></item>
/// <item><term>GET /reports/{id}/history</term><description>Its history, the latest entry first.</description></item>
/// <item><term>POST /reports/describe</term><description>Checks a definition that is not saved, and saves nothing.</description></item>
/// <item><term>POST /reports/pages</term><description>Reads one page of the rows of a node of a query, of a kept report at the revision it was read at, or of a definition that is not saved.</description></item>
/// </list>
/// <para>
/// A report travels as <see cref="ReportDocument"/> writes it. A change says the revision it
/// was made from as <c>basedOn</c>, and a report that is to be new says none. A change made
/// from a revision that is no longer the latest is answered 409, with the revision the
/// report is at as <c>latest</c>. A report that does not hold is answered 400, with
/// everything that is wrong with it as <c>errors</c>.
/// </para>
/// <para>
/// A page is asked for with the ID of a query of the report, a node of it, and the rows the
/// node is under, each with the <c>identity</c> an earlier page gave it. Nothing else narrows
/// a page: what a person may not see is for the host to say, and a request that tries to
/// say anything of it is refused. A page that cannot be read is a problem with a <c>code</c>.
/// </para>
/// <para>
/// A page of a kept report says the <c>revision</c> the report was read at, so that what is
/// read is asked of the definition whoever asks is looking at. Saved again since, the page is
/// answered 409 with the code <c>ReportRevisionChanged</c>, the revision it said as
/// <c>requested</c>, and the one the report is at as <c>latest</c>.
/// </para>
/// <para>
/// A report can declare a parameter that whoever reads it sets, such as a period. What is
/// set travels with each page request as <c>values</c>, by the ID of the parameter, and is
/// never kept. <see cref="ReportDefinition.ContextOf"/> makes of it what the query is asked
/// under, on top of what the host narrows the page by, for a kept report and for one that is
/// not saved alike. Values that are not written as values, or are not of the report, are
/// answered 400 with <c>errors</c>, before anything is read. A query narrowed by a parameter
/// whose binding no longer holds is answered 409 with the code <c>ParameterNotBound</c> and
/// the <c>errors</c>, whether or not anything is set.
/// </para>
/// <para>
/// Everyone who is signed in reads the reports, checks a definition, reads pages, and saves
/// a report. Engineers remove one.
/// </para>
/// </remarks>
internal static class ReportEndpoints
{
    /// <summary>The code of a page that was asked of a revision the report is no longer at.</summary>
    private const string RevisionChanged = "ReportRevisionChanged";

    /// <summary>The code of a page of a query that a parameter of the report narrows, when what the parameter is bound to no longer holds.</summary>
    private const string ParameterNotBound = "ParameterNotBound";

    public static void MapReportEndpoints(this IEndpointRouteBuilder api)
    {
        var reports = api.MapGroup("/reports");
        reports.MapGet("/", GetAllAsync);
        reports.MapGet("/{id}", GetAsync);

        // A report shows nothing its reader could not ask the semantic layer for, so whoever is signed in saves one.
        reports.MapPut("/{id}", SaveAsync).WithMetadata(ApiAccess.Own);
        reports.MapDelete("/{id}", RemoveAsync);
        reports.MapGet("/{id}/history", GetHistoryAsync);

        // These two change nothing, and carry too much to be asked for with a GET.
        reports.MapPost("/describe", DescribeAsync).WithMetadata(ApiAccess.Own);
        reports.MapPost("/pages", GetPageAsync).WithMetadata(ApiAccess.Own);
    }

    private static JsonNode Json(string document) => JsonNode.Parse(document)!;

    private static JsonArray Errors(IEnumerable<ReportError> errors) => new(errors
        .Select(error =>
        {
            var said = new JsonObject { ["code"] = error.Code, ["path"] = error.Path };
            foreach (var (name, value) in new[] { ("element", error.Element), ("query", error.Query), ("node", error.Node) })
            {
                if (value is not null)
                {
                    said[name] = value;
                }
            }

            said["message"] = error.Message;
            return (JsonNode)said;
        })
        .ToArray());

    private static async Task<SemanticModel> ModelAsync(HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
        (await new SemanticController(sql).GetAsync(ApiUser.Context(http), cancellationToken)).Model;

    private static async Task<IResult> GetAllAsync(HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var kept = await new ReportController(sql).GetAllAsync(ApiUser.Context(http), cancellationToken);
        var model = await ModelAsync(http, sql, cancellationToken);
        return Results.Ok(kept.Select(report => new JsonObject
        {
            ["id"] = report.Definition.Id,
            ["title"] = report.Definition.Title,
            ["revision"] = report.Revision,
            ["holds"] = report.Definition.Describe(model).IsValid,
        }));
    }

    private static async Task<IResult> GetAsync(string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        if (await new ReportController(sql).GetAsync(id, ApiUser.Context(http), cancellationToken) is not { } kept)
        {
            return ApiErrors.NotFound($"There is no report '{id}'.");
        }

        var description = kept.Definition.Describe(await ModelAsync(http, sql, cancellationToken));
        return Results.Ok(new JsonObject
        {
            ["id"] = kept.Definition.Id,
            ["revision"] = kept.Revision,
            ["definition"] = Json(ReportDocument.Write(kept.Definition)),
            ["holds"] = description.IsValid,
            ["errors"] = Errors(description.Errors),
        });
    }

    private static async Task<IResult> SaveAsync(
        string id, JsonElement request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        if (request.ValueKind is not JsonValueKind.Object || !request.TryGetProperty("definition", out var definition))
        {
            return ApiErrors.BadRequest("The request carries no definition.");
        }

        int? basedOn = null;
        if (request.TryGetProperty("basedOn", out var from) && from.ValueKind is not JsonValueKind.Null)
        {
            if (from.ValueKind is not JsonValueKind.Number || !from.TryGetInt32(out var revision))
            {
                return ApiErrors.BadRequest(
                    "'basedOn' is the number of the revision the change was made from, as the report was read with. A report that is to be new says none.");
            }

            basedOn = revision;
        }

        if (ReportDocument.Read(definition.GetRawText(), out var unread) is not { } report)
        {
            return NotValid("The definition is not written as a report is.", unread);
        }

        if (report.Id != id)
        {
            return ApiErrors.BadRequest($"The definition is of '{report.Id}', and the address names '{id}'.");
        }

        var comment = request.TryGetProperty("comment", out var why) && why.ValueKind is JsonValueKind.String ? why.GetString() : null;
        ReportSaveResult result;
        try
        {
            result = await new ReportController(sql).SaveAsync(report, basedOn, ApiUser.Context(http, comment), cancellationToken);
        }
        catch (ReportConflictException conflict)
        {
            return Conflict(conflict);
        }

        return result.Saved is { } saved
            ? Results.Ok(new JsonObject
            {
                ["id"] = id,
                ["revision"] = saved.Revision,
                ["changed"] = result.IsChanged,
                ["definition"] = Json(ReportDocument.Write(saved.Definition)),
            })
            : NotValid("The report does not hold against the semantic layer as it is now, so it was not saved.", result.Errors);
    }

    private static async Task<IResult> RemoveAsync(
        string id, int? basedOn, string? comment, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        if (basedOn is not { } revision)
        {
            return ApiErrors.BadRequest("A removal says the revision of the report that is removed, as '?basedOn='.");
        }

        try
        {
            await new ReportController(sql).RemoveAsync(id, revision, ApiUser.Context(http, comment), cancellationToken);
        }
        catch (ReportConflictException conflict)
        {
            return conflict.Latest is null && conflict.BasedOn is not null && !await EverWasAsync(id, http, sql, cancellationToken)
                ? ApiErrors.NotFound($"There is no report '{id}'.")
                : Conflict(conflict);
        }

        return Results.NoContent();
    }

    private static async Task<bool> EverWasAsync(string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
        (await new ReportController(sql).GetRevisionsAsync(id, ApiUser.Context(http), cancellationToken)).Count > 0;

    private static async Task<IResult> GetHistoryAsync(string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var history = await new ReportController(sql).GetRevisionsAsync(id, ApiUser.Context(http), cancellationToken);
        return history.Count == 0
            ? ApiErrors.NotFound($"There never was a report '{id}'.")
            : Results.Ok(history.Select(entry => new JsonObject
            {
                ["revision"] = entry.Revision,
                ["change"] = entry.Change.ToString(),
                ["definition"] = entry.Document is null ? null : Json(entry.Document),
                ["changedAt"] = entry.ChangedAt,
                ["changedBy"] = entry.ChangedBy,
                ["comment"] = entry.Comment,
            }));
    }

    private static async Task<IResult> DescribeAsync(JsonElement request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        if (Said(request, "definition") is not { } said)
        {
            return ApiErrors.BadRequest("The request carries a definition to check, as 'definition', and nothing else.");
        }

        // What is wrong with the text and what is wrong with the report it says are answered alike: as a list of what to put right.
        if (ReportDocument.Read(said["definition"].GetRawText(), out var unread) is not { } report)
        {
            return Results.Ok(new JsonObject { ["holds"] = false, ["errors"] = Errors(unread), ["queries"] = new JsonArray() });
        }

        var description = report.Describe(await ModelAsync(http, sql, cancellationToken));
        return Results.Ok(new JsonObject
        {
            ["holds"] = description.IsValid,
            ["errors"] = Errors(description.Errors),
            ["queries"] = new JsonArray(description.Queries
                .Where(query => query.Description.IsValid)
                .Select(query => (JsonNode)new JsonObject
                {
                    ["id"] = query.Id,
                    ["description"] = Json(SemanticQueryDocument.Write(query.Description)),
                })
                .ToArray()),
        });
    }

    private static async Task<IResult> GetPageAsync(JsonElement request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        const string shape =
            "A page is asked for with 'report', the ID of a kept report, and 'revision', the revision it was read at, or with 'definition', " +
            "a report that is not saved, and with 'query', 'node', and optionally 'ancestors', 'offset', 'limit', 'version', and 'values', " +
            "what is set of the parameters the report declares. Nothing else is taken: what narrows a page beyond the rows it is under " +
            "and the parameters of its report is not for a request to say.";
        if (Said(request, "report", "revision", "definition", "query", "node", "ancestors", "offset", "limit", "version", "values") is not { } said
            || said.ContainsKey("report") == said.ContainsKey("definition")
            || Text(said, "query") is not { } queryId
            || Text(said, "node") is not { } node)
        {
            return ApiErrors.BadRequest(shape);
        }

        // What is set is read as it is written before anything else is, so that a request that is wrong reads nothing.
        var values = ReportValues.None;
        if (said.TryGetValue("values", out var set))
        {
            if (ReportValues.Read(set, out var unreadValues) is not { } readValues)
            {
                return NotValid("The values are not written as values are.", unreadValues);
            }

            values = readValues;
        }

        ReportDefinition report;
        if (said.TryGetValue("report", out var kept))
        {
            if (kept.ValueKind is not JsonValueKind.String)
            {
                return ApiErrors.BadRequest(shape);
            }

            if (!said.TryGetValue("revision", out var at) || at.ValueKind is not JsonValueKind.Number || !at.TryGetInt32(out var revision))
            {
                return ApiErrors.BadRequest(
                    "A page of a kept report says the revision the report was read at, as 'revision', a whole number: the one " +
                    "reading the report or listing the reports gave. Read the report first to learn it.");
            }

            // The report is read once, and the page is asked of what was read: never of a definition saved in between.
            if (await new ReportController(sql).GetAsync(kept.GetString()!, ApiUser.Context(http), cancellationToken) is not { } found)
            {
                return ApiErrors.NotFound($"There is no report '{kept.GetString()}'.");
            }

            if (found.Revision != revision)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status409Conflict,
                    title: "The page could not be read",
                    detail:
                        $"Report '{found.Definition.Id}' is at revision {found.Revision}, and the page was asked of revision {revision}. " +
                        "Read the report again, and ask for its pages from the top.",
                    extensions: new Dictionary<string, object?>
                    {
                        ["code"] = RevisionChanged,
                        ["report"] = found.Definition.Id,
                        ["requested"] = revision,
                        ["latest"] = found.Revision,
                    });
            }

            report = found.Definition;
        }
        else if (said.ContainsKey("revision"))
        {
            return ApiErrors.BadRequest("A definition that is not saved has no revision: leave 'revision' out, which is said with 'report'.");
        }
        else if (ReportDocument.Read(said["definition"].GetRawText(), out var unread) is { } given)
        {
            report = given;
        }
        else
        {
            return NotValid("The definition is not written as a report is.", unread);
        }

        if (report.Queries.FirstOrDefault(each => each.Id == queryId) is not { } query)
        {
            return ApiErrors.NotFound($"Report '{report.Id}' has no query '{queryId}'.");
        }

        // What the host narrows the page by comes first and stays whole. What is set of the report's parameters is added to it
        // by the report, which is the same for a kept report, one that is not saved, and whoever asks.
        var model = await ModelAsync(http, sql, cancellationToken);
        var asked = report.ContextOf(queryId, values, Context(http), model);
        if (asked.ValueErrors.Count > 0)
        {
            return NotValid($"The values cannot be used with report '{report.Id}'.", asked.ValueErrors);
        }

        if (asked.BindingErrors.Count > 0)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "The page could not be read",
                detail:
                    $"Query '{queryId}' of report '{report.Id}' is narrowed by a parameter of the report, and that does not hold against the " +
                    "semantic layer as it is now. The query is not read as if nothing narrowed it. To put it right, change the report.",
                extensions: new Dictionary<string, object?> { ["code"] = ParameterNotBound, ["errors"] = Errors(asked.BindingErrors) });
        }

        // The query says what kind of value each part of a row's identity is, which is how the rows sent back are read.
        var description = query.Query.Describe(model, asked.Context);
        var page = await new SemanticController(sql).ExecuteAsync(
            query.Query,
            asked.Context,
            new QueryPageRequest
            {
                Node = node,
                Ancestors = QueryPageJson.ReadAncestors(said.TryGetValue("ancestors", out var above) ? above : null, description.Root),
                Offset = Number(said, "offset") ?? 0,
                Limit = (int)Math.Clamp(Number(said, "limit") ?? 100, int.MinValue, int.MaxValue),
                Version = said.TryGetValue("version", out var seen) && seen.ValueKind is not JsonValueKind.Null
                    ? Text(said, "version") ?? throw new ArgumentException(shape)
                    : null,
            },
            ApiUser.Context(http),
            cancellationToken);
        if (page.Failure is not { } failure)
        {
            return Results.Ok(QueryPageJson.Write(page));
        }

        // What is wrong with the request is the client's to put right. Anything else is how things stand between the query and the data.
        var isRequest = failure.Code is QueryPageFailureCode.NodeNotFound or QueryPageFailureCode.InvalidPath;
        return Results.Problem(
            statusCode: isRequest ? StatusCodes.Status400BadRequest : StatusCodes.Status409Conflict,
            title: "The page could not be read",
            detail: failure.Message,
            extensions: QueryPageJson.Write(failure, withPhysical: ApiUser.RoleOf(http.User) >= UserRole.Engineer));
    }

    /// <summary>
    /// What narrows the pages of whoever asks, whatever the report says and whatever they
    /// set of its parameters. It is the host's to say and never the request's. Nothing
    /// restricts anyone yet, so it says nothing.
    /// </summary>
    private static QueryContext? Context(HttpContext http)
    {
        _ = http;
        return null;
    }

    /// <summary>What a request says, by name, or null when it is no object or says something that is not taken.</summary>
    private static Dictionary<string, JsonElement>? Said(JsonElement request, params string[] takes)
    {
        if (request.ValueKind is not JsonValueKind.Object)
        {
            return null;
        }

        var said = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var member in request.EnumerateObject())
        {
            if (!takes.Contains(member.Name) || !said.TryAdd(member.Name, member.Value))
            {
                return null;
            }
        }

        return takes.Length == 1 && !said.ContainsKey(takes[0]) ? null : said;
    }

    private static string? Text(Dictionary<string, JsonElement> said, string name) =>
        said.TryGetValue(name, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;

    /// <exception cref="ArgumentException">It is said, and is no whole number.</exception>
    private static long? Number(Dictionary<string, JsonElement> said, string name) =>
        !said.TryGetValue(name, out var value) ? null
        : value.ValueKind is JsonValueKind.Number && value.TryGetInt64(out var number) ? number
        : throw new ArgumentException($"'{name}' is a whole number.");

    private static IResult NotValid(string detail, IReadOnlyList<ReportError> errors) => Results.Problem(
        statusCode: StatusCodes.Status400BadRequest,
        title: "The request is not valid",
        detail: $"{detail} {errors.Count} {(errors.Count == 1 ? "thing is" : "things are")} wrong with it.",
        extensions: new Dictionary<string, object?> { ["errors"] = Errors(errors) });

    private static IResult Conflict(ReportConflictException conflict) => Results.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "The change could not be made",
        detail: conflict.Message,
        extensions: new Dictionary<string, object?> { ["basedOn"] = conflict.BasedOn, ["latest"] = conflict.Latest });
}
