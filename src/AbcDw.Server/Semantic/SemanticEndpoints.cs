using System.Text.Json;
using System.Text.Json.Nodes;
using AbcDw.Semantic;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>
/// The semantic layer over HTTP: its entities, its populations, and their mappings, each with
/// its history, and what can be asked of the data through them.
/// </summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /semantic</term><description>Everything the semantic layer holds. <c>?expressions=text</c> gives each expression as a line of text.</description></item>
/// <item><term>GET /semantic/functions</term><description>The functions an expression can apply.</description></item>
/// <item><term>PUT /semantic/entities/{id}</term><description>Registers an entity, or gives it another definition.</description></item>
/// <item><term>PUT /semantic/populations/{id}</term><description>Registers a population, or gives it another definition.</description></item>
/// <item><term>PUT /semantic/entities/{id}/mapping</term><description>Gives an entity its mapping.</description></item>
/// <item><term>PUT /semantic/populations/{id}/mapping</term><description>Gives a population its mapping.</description></item>
/// <item><term>DELETE on each of those four</term><description>Removes it. <c>?comment=</c> says why, and for an entity or a population <c>?withMapping=true</c> takes its mapping along.</description></item>
/// <item><term>GET …/history on each of those four</term><description>Its history, the latest entry first. <c>?expressions=text</c> gives each expression as a line of text.</description></item>
/// <item><term>GET /semantic/populations/{id}/values</term><description>What a population says of its members: <c>attributes</c>, and <c>at=segment:value</c> for each segment to narrow by.</description></item>
/// <item><term>GET /semantic/populations/{id}/segments/{segment}/values</term><description>The values a segment has: <c>limit</c>, <c>offset</c>.</description></item>
/// <item><term>POST /semantic/queries/pages</term><description>A page of the answer to a query that is sent with the request: <c>query</c>, and optionally <c>node</c>, <c>ancestors</c>, <c>offset</c>, <c>limit</c>, <c>version</c>, and <c>total</c>.</description></item>
/// <item><term>POST /semantic/members/pages</term><description>A page of the members of a population, as AbcDw lists them by itself: <c>source</c>, and optionally <c>filter</c>, <c>sorts</c>, <c>chosen</c>, <c>offset</c>, <c>limit</c>, and <c>total</c>.</description></item>
/// </list>
/// <para>
/// A definition or a mapping travels as <see cref="SemanticDocument"/> writes it. A PUT
/// carries it as <c>definition</c>, beside an optional <c>comment</c> that says why.
/// </para>
/// <para>
/// A PUT of an entity or of a population can carry its mapping too, as <c>mapping</c>, and
/// then saves the two as one change, so that a definition and a mapping that only hold
/// together can be saved at once: a field that is added and read from a column, beside one
/// that is taken away. A <c>mapping</c> of null says it is read from nowhere, which takes a
/// mapping it has away. Left out, the mapping is left as it is. The two stay two objects,
/// each with its history.
/// </para>
/// <para>
/// An expression travels as its tree, or as the line of text <see cref="ExpressionText"/>
/// gives, such as <c>equals(status, "open")</c>. A PUT takes either. Answers give the tree
/// unless <c>expressions=text</c> asks for the line, which is what the pages show and send.
/// A population carries expressions, and so does what an entity says of its universal population.
/// </para>
/// <para>
/// A PUT gives an object its whole definition, with one part that can be left as it is: what
/// an entity says of its universal population. A definition of an entity that leaves
/// <c>universalPopulation</c> out keeps what is kept of it, so a client that does not know of
/// it takes nothing away. Stating it replaces it, <c>{}</c> clears it, and null is refused,
/// since it could be meant either way.
/// </para>
/// <para>
/// The members of a population are listed without a query being sent: AbcDw writes one from
/// the definition, a row for each member with every field of their entity that has something
/// to be read from, and answers with a page of it in the same request. It is the report
/// AbcDw makes of a population by itself. A field that cannot be read is left out, and is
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

        foreach (var (kind, path) in new[]
                 {
                     (SemanticObjectKind.Entity, "/entities/{id}"),
                     (SemanticObjectKind.Population, "/populations/{id}"),
                     (SemanticObjectKind.EntityMapping, "/entities/{id}/mapping"),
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
        semantic.MapGet("/populations/{id}/values", GetValuesAsync);
        semantic.MapGet("/populations/{id}/segments/{segment}/values", GetSegmentValuesAsync);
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
            ["entities"] = new JsonArray(layer.Model.Entities
                .Select(each => Json(asText ? SemanticDocument.WriteForReading(each) : SemanticDocument.Write(each))).ToArray()),
            ["populations"] = new JsonArray(layer.Model.Populations
                .Select(each => Json(asText ? SemanticDocument.WriteForReading(each) : SemanticDocument.Write(each))).ToArray()),
            ["entityMappings"] = new JsonArray(layer.EntityMappings.Select(each => Json(SemanticDocument.Write(each))).ToArray()),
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
        if (withMapping && kind is not (SemanticObjectKind.Entity or SemanticObjectKind.Population))
        {
            return ApiErrors.BadRequest("Only the definition of an entity or of a population carries a mapping with it.");
        }

        switch (kind)
        {
            case SemanticObjectKind.Entity:
                var entity = SemanticDocument.ReadEntity(text);
                Named(entity.Id);
                if (withMapping)
                {
                    await semantic.SaveWithMappingAsync(
                        entity, mappingText is null ? null : SemanticDocument.ReadEntityMapping(mappingText), context, cancellationToken);
                }
                else
                {
                    await semantic.SaveAsync(entity, context, cancellationToken);
                }

                break;
            case SemanticObjectKind.Population:
                var population = SemanticDocument.ReadPopulation(text);
                Named(population.Id);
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
            case SemanticObjectKind.EntityMapping:
                var ofEntity = SemanticDocument.ReadEntityMapping(text);
                Named(ofEntity.Entity);
                await semantic.SaveAsync(ofEntity, context, cancellationToken);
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
        if (withMapping)
        {
            await semantic.RemoveWithMappingAsync(kind, id, ApiUser.Context(http, comment), cancellationToken);
        }
        else
        {
            await semantic.RemoveAsync(kind, id, ApiUser.Context(http, comment), cancellationToken);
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

    /// <summary>A document with its expressions as lines of text. A mapping holds none, and is given as it is.</summary>
    private static string ForReading(SemanticObjectKind kind, string document) => kind switch
    {
        SemanticObjectKind.Entity => SemanticDocument.WriteForReading(SemanticDocument.ReadEntity(document)),
        SemanticObjectKind.Population => SemanticDocument.WriteForReading(SemanticDocument.ReadPopulation(document)),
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

    /// <summary>What a query string gives as <c>name:value</c>, once for each name.</summary>
    private static Dictionary<string, string> Pairs(string what, string[]? given)
    {
        var pairs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in given ?? [])
        {
            var at = pair.IndexOf(':');
            if (at <= 0 || !pairs.TryAdd(pair[..at], pair[(at + 1)..]))
            {
                throw new ArgumentException($"'{pair}' is not a {what} to ask with. Write it as name:value, once for each name.");
            }
        }

        return pairs;
    }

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
        var context = ApiUser.Context(http);
        var semantic = new SemanticController(sql);
        var description = query.Describe((await semantic.GetAsync(context, cancellationToken)).Model, context: null);
        var page = await semantic.ExecuteAsync(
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
    /// Reads one page of the members of a population as AbcDw lists them by itself. The query
    /// is written here, from the definition and the mapping as they are, and is read as any
    /// query is. A field of the list that cannot be read is left out and named with why, so
    /// one request gives the list as it can be read.
    /// </summary>
    private static async Task<IResult> GetMemberPageAsync(JsonElement request, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        const string shape =
            "The members of a population are asked for with 'source', the population, written {\"universalOf\": \"…\"} for every thing of " +
            "an entity or {\"population\": \"…\"}, and optionally 'filter', a condition a member meets, 'sorts', as a node of a query " +
            "writes them, 'chosen', the value of each segment the members are to have, by the ID of the segment, 'offset', 'limit', " +
            "and 'total', true to count the rows in all. Nothing else is taken.";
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
            return ApiErrors.NotFound(asked.Root.Source.UniversalOf is { } entity
                ? $"The semantic layer has no entity '{entity}'."
                : $"The semantic layer has no population '{asked.Root.Source.Population}'.");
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

    private static async Task<IResult> GetValuesAsync(
        string id, string[]? attributes, string[]? at, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var layer = await new SemanticController(sql).GetAsync(context, cancellationToken);
        if (MappingOf(layer, id, out var mapping) is { } refusal)
        {
            return refusal;
        }

        var query = new PopulationAttributeValuesQuery
        {
            Population = id, Attributes = attributes ?? [], Segments = Pairs("value of a segment", at),
        };
        var rows = await sql.QueryAsync(query.ToRowsQuery(layer.Model, mapping!), context, cancellationToken);
        return Results.Ok(Values(query.Read(mapping!, rows)));
    }

    private static async Task<IResult> GetSegmentValuesAsync(
        string id, string segment, int? limit, int? offset, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var layer = await new SemanticController(sql).GetAsync(context, cancellationToken);
        if (MappingOf(layer, id, out var mapping) is { } refusal)
        {
            return refusal;
        }

        var query = new PopulationSegmentValuesQuery
        {
            Population = id, Segment = segment, Limit = limit ?? PopulationSegmentValuesQuery.MaxLimit, Offset = offset ?? 0,
        };
        var rows = await sql.QueryAsync(query.ToRowsQuery(layer.Model, mapping!), context, cancellationToken);
        return Results.Ok(new JsonObject
        {
            ["values"] = new JsonArray(query.Read(rows).Select(SqlValueJson.ToJson).ToArray()),
            ["total"] = rows.TotalRowCount,
        });
    }

    /// <summary>The mapping of a population, or why there is none to read from.</summary>
    private static IResult? MappingOf(SemanticLayer layer, string population, out PopulationAggregateDatasetMapping? mapping)
    {
        mapping = layer.PopulationMappings.FirstOrDefault(each => each.Population == population);
        if (layer.Model.FindPopulation(population) is null)
        {
            return ApiErrors.NotFound($"The semantic layer has no population '{population}'.");
        }

        return mapping is null
            ? ApiErrors.BadRequest($"Population '{population}' has no mapping, so nothing it says can be read.")
            : null;
    }

    private static JsonObject Values(IReadOnlyDictionary<string, object?> values) =>
        new(values.Select(pair => KeyValuePair.Create(pair.Key, SqlValueJson.ToJson(pair.Value))));
}
