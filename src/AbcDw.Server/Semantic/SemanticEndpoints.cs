using System.Text.Json;
using System.Text.Json.Nodes;
using AbcDw.Semantic;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>
/// The semantic layer over HTTP: its populations and their mappings, each with its history,
/// and what can be asked of the data through them.
/// </summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /semantic</term><description>Everything the semantic layer holds. <c>?expressions=text</c> gives each expression as a line of text.</description></item>
/// <item><term>GET /semantic/functions</term><description>The functions an expression can apply.</description></item>
/// <item><term>GET /semantic/operations</term><description>What an expression can do with many entities, written after them with a dot: each with how it is written and what it does.</description></item>
/// <item><term>PUT /semantic/populations/{id}</term><description>Registers a population, or gives it another definition. The ID is its plural ID, such as <c>sales_orders</c>.</description></item>
/// <item><term>PUT /semantic/populations/{id}/mapping</term><description>Gives a population its mapping.</description></item>
/// <item><term>DELETE on each of those two</term><description>Removes it. <c>?comment=</c> says why, and for a population <c>?withMapping=true</c> takes its mapping along.</description></item>
/// <item><term>GET …/history on each of those two</term><description>Its history, the latest entry first. <c>?expressions=text</c> gives each expression as a line of text.</description></item>
/// <item><term>POST /semantic/queries/pages</term><description>A page of the answer to a query that is sent with the request: <c>query</c>, and optionally <c>node</c>, <c>ancestors</c>, <c>offset</c>, <c>limit</c>, <c>version</c>, and <c>total</c>.</description></item>
/// <item><term>POST /semantic/members/pages</term><description>A page of the entities of a population, as AbcDw lists them by itself: <c>source</c>, and optionally <c>filter</c>, <c>sorts</c>, <c>chosen</c>, <c>offset</c>, <c>limit</c>, and <c>total</c>.</description></item>
/// </list>
/// <para>
/// A definition or a mapping travels as <see cref="SemanticDocument"/> writes it. A PUT
/// carries it as <c>definition</c>, beside an optional <c>comment</c> that says why.
/// </para>
/// <para>
/// A PUT of a population can carry its mapping too, as <c>mapping</c>, and then saves the two as
/// one change, so that a definition and a mapping that only hold together can be saved at
/// once: a field that is added and read from a column, beside one that is taken away. A
/// <c>mapping</c> of null says it is read from nowhere, which takes a mapping it has away.
/// Left out, the mapping is left as it is. The two stay two objects, each with its history.
/// </para>
/// <para>
/// An expression travels as its tree, or as the line of text <see cref="ExpressionText"/>
/// gives, such as <c>equals(status, "open")</c> or <c>members().sum(amount)</c>. A PUT takes
/// either. Answers give the tree unless <c>expressions=text</c> asks for the line, which is
/// what the pages show and send. A population carries expressions: the formula of a field,
/// the expression of a field that leads to all or some of what another field leads to, and
/// what it says of all its entities together: its segments, its subsets, and its attributes.
/// </para>
/// <para>
/// A population goes by two IDs, and both stay as they were given. Its plural ID, such as
/// <c>sales_orders</c>, is its address here, what a query asks, and what a field that leads to
/// many of its entities names. Its singular ID, such as <c>sales_order</c>, is what a field
/// that leads to one of its entities names. A PUT gives a population its whole definition:
/// what it leaves out, the population has no longer.
/// </para>
/// <para>
/// The entities of a population are listed without a query being sent: AbcDw writes one from
/// the definition, a row for each entity with every field that has something to be read
/// from, and answers with a page of it in the same request. It is the report AbcDw
/// makes of a population by itself. A field that cannot be read is left out, and is
/// named under <c>leftOut</c> with why, so the list is asked for once. Each column says
/// whether it is a <c>key</c>, the <c>formula</c> that works it out when one does, and what
/// a condition on it compares, as <c>comparedBy</c>. What is asked for by name is never left
/// out: a <c>filter</c>, a field of <c>sorts</c>, or a segment of <c>chosen</c> that cannot be
/// read is a problem, as it is for a query.
/// </para>
/// <para>
/// Everyone who is signed in reads, and asks of the data. Engineers change. A mapping names
/// only data of the warehouse and of its sources, never a table AbcDw keeps of itself.
/// </para>
/// </remarks>
internal static class SemanticEndpoints
{
    public static void MapSemanticEndpoints(this IEndpointRouteBuilder api)
    {
        var semantic = api.MapGroup("/semantic");
        semantic.MapGet("/", GetAsync);
        semantic.MapGet("/functions", () => Results.Ok(ExpressionFunction.All.Select(function => new
        {
            id = function.Id, does = function.Does, isOfMany = function.IsOfMany,
        })));
        semantic.MapGet("/operations", () => Results.Ok(ExpressionOperation.All.Select(operation => new
        {
            id = operation.Id, written = operation.Written, does = operation.Does,
        })));

        foreach (var (kind, path) in new[]
                 {
                     (SemanticObjectKind.Population, "/populations/{id}"),
                     (SemanticObjectKind.PopulationMapping, "/populations/{id}/mapping"),
                 })
        {
            semantic.MapPut(path, (string id, JsonElement request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
                SaveAsync(kind, id, request, http, sql, cancellationToken));
            semantic.MapDelete(path, (string id, string? comment, bool? withMapping, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
                RemoveAsync(kind, id, comment, withMapping ?? false, http, sql, cancellationToken));
            semantic.MapGet(path + "/history", (string id, string? expressions, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
                GetHistoryAsync(kind, id, expressions, http, sql, cancellationToken));
        }

        // Asking changes nothing, and everyone who is signed in asks, though the query travels in the body of a POST.
        semantic.MapPost("/queries/pages", GetQueryPageAsync).WithMetadata(ApiAccess.Own);
        semantic.MapPost("/members/pages", GetMemberPageAsync).WithMetadata(ApiAccess.Own);
    }

    private static JsonNode Json(string document) => JsonNode.Parse(document)!;

    /// <summary>Whether expressions were asked for as lines of text and not as their trees.</summary>
    /// <exception cref="ArgumentException">They were asked for in a way there is not.</exception>
    private static bool AsText(string? expressions) => expressions switch
    {
        null or "tree" => false,
        "text" => true,
        _ => throw new ArgumentException($"Expressions are given as 'tree' or as 'text', not as '{expressions}'."),
    };

    private static async Task<IResult> GetAsync(
        string? expressions, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var asText = AsText(expressions);
        var layer = await new SemanticController(sql).GetAsync(ApiUser.Context(http), cancellationToken);
        return Results.Ok(new JsonObject
        {
            ["populations"] = new JsonArray(layer.Model.Populations
                .Select(each => Json(asText ? SemanticDocument.WriteForReading(each) : SemanticDocument.Write(each))).ToArray()),
            ["populationMappings"] = new JsonArray(layer.PopulationMappings.Select(each => Json(SemanticDocument.Write(each))).ToArray()),
        });
    }

    private static async Task<IResult> SaveAsync(
        SemanticObjectKind kind, string id, JsonElement request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        if (request.ValueKind is not JsonValueKind.Object || !request.TryGetProperty("definition", out var definition))
        {
            return ApiErrors.BadRequest("The request carries no definition.");
        }

        var comment = request.TryGetProperty("comment", out var why) && why.ValueKind is JsonValueKind.String ? why.GetString() : null;
        var context = ApiUser.Context(http, comment);
        var semantic = new SemanticController(sql);
        var text = definition.GetRawText();
        void Named(string inDefinition)
        {
            if (inDefinition != id)
            {
                throw new ArgumentException($"The definition is of '{inDefinition}', and the address names '{id}'.");
            }
        }

        // A definition can come with its mapping, and the two are then one change. A mapping
        // that is said to be null is none, and one that is not said is left as it is.
        var withMapping = request.TryGetProperty("mapping", out var mapping);
        var mappingText = mapping.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : mapping.GetRawText();
        if (withMapping && kind is not SemanticObjectKind.Population)
        {
            return ApiErrors.BadRequest("Only the definition of a population carries a mapping with it.");
        }

        switch (kind)
        {
            case SemanticObjectKind.Population:
                var population = SemanticDocument.ReadPopulation(text);
                Named(population.PluralId);
                if (withMapping)
                {
                    await semantic.SaveWithMappingAsync(
                        population, mappingText is null ? null : SemanticDocument.ReadPopulationMapping(mappingText), context, cancellationToken);
                }
                else
                {
                    await semantic.SaveAsync(population, context, cancellationToken);
                }

                break;
            default:
                var ofPopulation = SemanticDocument.ReadPopulationMapping(text);
                Named(ofPopulation.Population);
                await semantic.SaveAsync(ofPopulation, context, cancellationToken);
                break;
        }

        var latest = (await semantic.GetRevisionsAsync(kind, id, context, cancellationToken))[0];
        return Results.Ok(EntryOf(latest));
    }

    private static async Task<IResult> RemoveAsync(
        SemanticObjectKind kind, string id, string? comment, bool withMapping, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var semantic = new SemanticController(sql);
        if (!withMapping)
        {
            await semantic.RemoveAsync(kind, id, ApiUser.Context(http, comment), cancellationToken);
        }
        else if (kind is SemanticObjectKind.Population)
        {
            await semantic.RemoveWithMappingAsync(id, ApiUser.Context(http, comment), cancellationToken);
        }
        else
        {
            return ApiErrors.BadRequest("Only a population is removed together with its mapping.");
        }

        return Results.NoContent();
    }

    private static async Task<IResult> GetHistoryAsync(
        SemanticObjectKind kind, string id, string? expressions, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var asText = AsText(expressions);
        var history = await new SemanticController(sql).GetRevisionsAsync(kind, id, ApiUser.Context(http), cancellationToken);
        return history.Count == 0
            ? ApiErrors.NotFound($"The semantic layer never had such an object with the ID '{id}'.")
            : Results.Ok(history.Select(entry => EntryOf(
                asText && entry.Document is { } document ? entry with { Document = ForReading(kind, document) } : entry)));
    }

    /// <summary>
    /// A document of the history with its expressions as lines of text. It is given as it was
    /// written, also where a population is no longer written that way: what was kept is shown,
    /// and is not read as a definition is read now. A mapping holds no expression.
    /// </summary>
    private static string ForReading(SemanticObjectKind kind, string document) => kind switch
    {
        SemanticObjectKind.Population => SemanticDocument.WriteAsKeptForReading(document),
        _ => document,
    };

    private static JsonObject EntryOf(SemanticRevision entry) => new()
    {
        ["revision"] = entry.Revision,
        ["change"] = entry.Change.ToString(),
        ["definition"] = entry.Document is null ? null : Json(entry.Document),
        ["changedAt"] = entry.ChangedAt,
        ["changedBy"] = entry.ChangedBy,
        ["comment"] = entry.Comment,
    };

    /// <summary>
    /// Reads one page of the answer to a query: the rows of one of its nodes, under the rows
    /// above that the request names. The query is read as the consumer's role reads, with the
    /// keys it counts by made sure of, as every query of the semantic layer is.
    /// </summary>
    private static async Task<IResult> GetQueryPageAsync(JsonElement request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        const string shape =
            "A page is asked for with 'query', a query as it is written, and optionally 'node', the ID of the node to read, which is " +
            "the root when it is left out, 'ancestors', the rows the node is read under, 'offset', 'limit', 'version', and 'total', " +
            "true to count the rows in all. Nothing else is taken.";
        string[] takes = ["query", "node", "ancestors", "offset", "limit", "version", "total"];
        if (request.ValueKind is not JsonValueKind.Object
            || request.EnumerateObject().Any(member => !takes.Contains(member.Name))
            || !request.TryGetProperty("query", out var asked))
        {
            return ApiErrors.BadRequest(shape);
        }

        JsonElement? Said(string name) =>
            request.TryGetProperty(name, out var value) && value.ValueKind is not JsonValueKind.Null ? value : null;
        long Number(string name, long whenLeftOut) => Said(name) is not { } value ? whenLeftOut
            : value.ValueKind is JsonValueKind.Number && value.TryGetInt64(out var number) ? number
            : throw new ArgumentException($"'{name}' is a whole number.");
        string? Text(string name) => Said(name) is not { } value ? null
            : value.ValueKind is JsonValueKind.String ? value.GetString()
            : throw new ArgumentException($"'{name}' is a text.");
        var countsRows = Said("total") is { } total
            && (total.ValueKind is JsonValueKind.True or JsonValueKind.False ? total.GetBoolean() : throw new ArgumentException("'total' is true or false."));

        if (SemanticQueryDocument.ReadQuery(asked.GetRawText(), out var unread) is not { } query)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "The request is not valid",
                detail: "The query is not written as a query is.",
                extensions: new Dictionary<string, object?>
                {
                    ["errors"] = unread.Select(error => new { code = error.Code, path = error.Path, node = error.Node, message = error.Message }),
                });
        }

        // The query says what kind of value each part of a row's identity is, which is how the rows sent back are read.
        // The definitions are read once, for that and for the page.
        var context = ApiUser.Context(http);
        var semantic = new SemanticController(sql);
        var layer = await semantic.GetAsync(context, cancellationToken);
        var description = query.Describe(layer.Model, context: null);
        var page = await semantic.ExecuteAsync(
            layer,
            query,
            context: null,
            new QueryPageRequest
            {
                Node = Text("node") ?? query.Root.Id,
                Ancestors = QueryPageJson.ReadAncestors(Said("ancestors"), description.Root),
                Offset = Number("offset", 0),
                Limit = (int)Math.Clamp(Number("limit", 100), int.MinValue, int.MaxValue),
                Version = Text("version"),
                IncludeTotal = countsRows,
            },
            context,
            cancellationToken);
        if (page.Failure is not { } failure)
        {
            return Results.Ok(QueryPageJson.Write(page));
        }

        // What is wrong with the request is the client's to put right. Anything else is how things stand between the query and the data.
        var isRequest = failure.Code is QueryPageFailureCode.NodeNotFound or QueryPageFailureCode.InvalidPath or QueryPageFailureCode.InvalidQuery;
        return Results.Problem(
            statusCode: isRequest ? StatusCodes.Status400BadRequest : StatusCodes.Status409Conflict,
            title: "The page could not be read",
            detail: failure.Message,
            extensions: QueryPageJson.Write(failure, withPhysical: ApiUser.RoleOf(http.User) >= UserRole.Engineer));
    }

    /// <summary>
    /// Reads one page of the entities of a population as AbcDw lists them by itself. The query is
    /// written here, from the definition and the mapping as they are, and is read as any
    /// query is. A field of the list that cannot be read is left out and named with why, so
    /// one request gives the list as it can be read.
    /// </summary>
    private static async Task<IResult> GetMemberPageAsync(JsonElement request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        const string shape =
            "The entities of a population are asked for with 'source', written {\"population\": \"…\"} with the plural ID of the " +
            "population, and optionally 'filter', a condition an entity meets, 'sorts', as a node of a query writes them, 'chosen', " +
            "the value of each segment the entities are to have, by the ID of the segment, 'offset', 'limit', and 'total', true to " +
            "count the rows in all. Nothing else is taken.";
        string[] takes = ["source", "filter", "sorts", "chosen", "offset", "limit", "total"];
        if (request.ValueKind is not JsonValueKind.Object
            || request.EnumerateObject().Any(member => !takes.Contains(member.Name))
            || !request.TryGetProperty("source", out var source))
        {
            return ApiErrors.BadRequest(shape);
        }

        JsonElement? Said(string name) =>
            request.TryGetProperty(name, out var value) && value.ValueKind is not JsonValueKind.Null ? value : null;
        long Number(string name, long whenLeftOut) => Said(name) is not { } value ? whenLeftOut
            : value.ValueKind is JsonValueKind.Number && value.TryGetInt64(out var number) ? number
            : throw new ArgumentException($"'{name}' is a whole number.");
        var countsRows = Said("total") is { } total
            && (total.ValueKind is JsonValueKind.True or JsonValueKind.False ? total.GetBoolean() : throw new ArgumentException("'total' is true or false."));
        var chosen = Said("chosen");
        if (chosen is { ValueKind: not JsonValueKind.Object })
        {
            return ApiErrors.BadRequest(shape);
        }

        // What is said of the members is said as a node of a query says it, and is read as one: the population, the
        // condition, and the order. Which fields are shown is not for the request to say.
        var said = new JsonObject { ["id"] = MemberList.Node, ["kind"] = "members", ["source"] = JsonNode.Parse(source.GetRawText()) };
        foreach (var name in new[] { "filter", "sorts" })
        {
            if (Said(name) is { } value)
            {
                said[name] = JsonNode.Parse(value.GetRawText());
            }
        }

        if (SemanticQueryDocument.ReadQuery(new JsonObject { ["root"] = said }.ToJsonString(), out var unread) is not { } asked)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "The request is not valid",
                detail: "What is asked of the members is not written as a query writes it.",
                extensions: new Dictionary<string, object?>
                {
                    // Where something is wrong is told as it is in the request, which holds what a node holds at its top.
                    ["errors"] = unread.Select(error => new
                    {
                        code = error.Code, path = error.Path.Replace("$.root", "$", StringComparison.Ordinal), node = error.Node, message = error.Message,
                    }),
                });
        }

        var context = ApiUser.Context(http);
        var semantic = new SemanticController(sql);
        var layer = await semantic.GetAsync(context, cancellationToken);
        var segments = chosen?.EnumerateObject().Select(segment => segment.Name).ToArray() ?? [];
        if (MemberList.Of(layer, asked.Root.Source, asked.Root.Filter, asked.Root.Sorts, segments) is not { } list)
        {
            return ApiErrors.NotFound($"The semantic layer has no population '{asked.Root.Source.Population}'.");
        }

        // The values chosen are a row of the node that tells the members apart by those segments, each read as the
        // kind of value the segment is, which the query says.
        var description = list.Query.Describe(layer.Model, context: null);
        var page = await semantic.ExecuteAsync(
            list,
            context: null,
            new QueryPageRequest
            {
                Node = MemberList.Node,
                Ancestors = segments.Length == 0
                    ? []
                    : QueryPageJson.ReadAncestors(
                        JsonSerializer.SerializeToElement(new[] { new { node = MemberList.SegmentsNode, identity = chosen!.Value } }), description.Root),
                Offset = Number("offset", 0),
                Limit = (int)Math.Clamp(Number("limit", 100), int.MinValue, int.MaxValue),
                IncludeTotal = countsRows,
            },
            context,
            cancellationToken);
        var withPhysical = ApiUser.RoleOf(http.User) >= UserRole.Engineer;
        if (page.Page.Failure is { } failure)
        {
            // What is wrong with the request is the client's to put right. Anything else is how things stand between the list and the data.
            var isRequest = failure.Code is QueryPageFailureCode.InvalidPath or QueryPageFailureCode.InvalidQuery;
            return Results.Problem(
                statusCode: isRequest ? StatusCodes.Status400BadRequest : StatusCodes.Status409Conflict,
                title: "The page could not be read",
                detail: failure.Message,
                extensions: QueryPageJson.Write(failure, withPhysical));
        }

        // The page as any page of a query is written, with what the list says of each column, and of what it left out.
        var written = QueryPageJson.Write(page.Page);
        foreach (var column in written["columns"]!.AsArray())
        {
            var field = page.Fields.First(each => each.Id == column!["id"]!.GetValue<string>());
            if (field.IsKey)
            {
                column!["key"] = true;
            }

            if (field.Expression is { } expression)
            {
                column!["formula"] = ExpressionText.Write(expression);
            }

            if (field.Compared is { } compared)
            {
                column!["comparedBy"] = new JsonObject { ["path"] = compared.Path, ["kind"] = JsonNamingPolicy.CamelCase.ConvertName(compared.Kind.ToString()) };
            }
        }

        written["leftOut"] = new JsonArray(page.LeftOut
            .Select(left =>
            {
                var told = new JsonObject { ["field"] = left.Field, ["code"] = left.Code, ["message"] = left.Message };
                if (withPhysical && left.Physical is { } physical)
                {
                    told["physical"] = physical;
                }

                return (JsonNode)told;
            })
            .ToArray());
        return Results.Ok(written);
    }
}
