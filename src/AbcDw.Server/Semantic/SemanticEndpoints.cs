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
/// <item><term>DELETE on each of those four</term><description>Removes it. <c>?comment=</c> says why.</description></item>
/// <item><term>GET …/history on each of those four</term><description>Its history, the latest entry first. <c>?expressions=text</c> gives each expression as a line of text.</description></item>
/// <item><term>GET /semantic/entities/{id}/things</term><description>The things of an entity, from its mapping: <c>fields</c>, <c>where=field:value</c>, <c>filter=field:operator:value</c>, <c>sort=field,-field</c>, <c>limit</c>, <c>offset</c>.</description></item>
/// <item><term>GET /semantic/populations/{id}/values</term><description>What a population says of its members: <c>attributes</c>, and <c>at=segment:value</c> for each segment to narrow by.</description></item>
/// <item><term>GET /semantic/populations/{id}/segments/{segment}/values</term><description>The values a segment has: <c>limit</c>, <c>offset</c>.</description></item>
/// </list>
/// <para>
/// A definition or a mapping travels as <see cref="SemanticDocument"/> writes it. A PUT
/// carries it as <c>definition</c>, beside an optional <c>comment</c> that says why.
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
            semantic.MapDelete(path, (string id, string? comment, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
                RemoveAsync(kind, id, comment, http, sql, cancellationToken));
            semantic.MapGet(path + "/history", (string id, string? expressions, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
                GetHistoryAsync(kind, id, expressions, http, sql, cancellationToken));
        }

        semantic.MapGet("/entities/{id}/things", GetThingsAsync);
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

        switch (kind)
        {
            case SemanticObjectKind.Entity:
                var entity = SemanticDocument.ReadEntity(text);
                Named(entity.Id);
                await semantic.SaveAsync(entity, context, cancellationToken);
                break;
            case SemanticObjectKind.Population:
                var population = SemanticDocument.ReadPopulation(text);
                Named(population.Id);
                await semantic.SaveAsync(population, context, cancellationToken);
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
        SemanticObjectKind kind, string id, string? comment, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        await new SemanticController(sql).RemoveAsync(kind, id, ApiUser.Context(http, comment), cancellationToken);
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

    private static async Task<IResult> GetThingsAsync(
        string id, string[]? fields, string[]? where, string[]? filter, string? sort, int? limit, int? offset,
        HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var layer = await new SemanticController(sql).GetAsync(context, cancellationToken);
        if (layer.Model.FindEntity(id) is null)
        {
            return ApiErrors.NotFound($"The semantic layer has no entity '{id}'.");
        }

        var mapping = layer.EntityMappings.FirstOrDefault(each => each.Entity == id)
            ?? throw new ArgumentException($"Entity '{id}' has no mapping, so its things cannot be read.");
        var query = new EntityFieldValuesQuery
        {
            Entity = id,
            Fields = fields ?? [],
            Where = Pairs("value of a field", where),
            // Written as the filters and the sort of every other page of rows are, with fields where those name columns.
            Filters = (filter ?? [])
                .Select(text => RowRequests.ReadFilterParts(text, "field"))
                .Select(parts => new EntityFieldFilter(parts.Name, parts.Operator, parts.Value))
                .ToArray(),
            Sorts = RowRequests.ReadSorts(sort).Select(each => new EntityFieldSort(each.Column.Name, each.Descending)).ToArray(),
            Limit = limit ?? 100,
            Offset = offset ?? 0,
        };
        var rows = await sql.QueryAsync(query.ToRowsQuery(layer.Model, mapping), context, cancellationToken);
        return Results.Ok(new JsonObject
        {
            ["things"] = new JsonArray(query.Read(mapping, rows).Select(thing => (JsonNode)Values(thing)).ToArray()),
            ["total"] = rows.TotalRowCount,
        });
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
