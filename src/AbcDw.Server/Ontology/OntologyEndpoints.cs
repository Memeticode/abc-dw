using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AbcDw.Server;

/// <summary>The endpoints for the business ontology: its objects, its knowledge domains and tags, and its graph.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /ontology</term><description>Says what the ontology holds, in numbers, and how many changes were made to it.</description></item>
/// <item><term>GET /ontology/objects</term><description>Lists the objects, or finds them: <c>search</c> for words, <c>kind</c>, <c>domain</c>, and <c>tag</c> to narrow it, <c>removed=true</c> for the removed ones as well, and <c>limit</c> and <c>offset</c> for a part of what was found.</description></item>
/// <item><term>POST /ontology/objects</term><description>Registers a population, a relation, or a rule, as the <c>kind</c> of the request says. A <c>comment</c> says why. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>GET /ontology/objects/{id}</term><description>Reads an object: its definition, the revision it is at, what other objects say of it, and what is worth a second look.</description></item>
/// <item><term>PUT /ontology/objects/{id}</term><description>Changes an object. <c>fromRevision</c> says which revision the change was made from, and a <c>comment</c> why. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>DELETE /ontology/objects/{id}</term><description>Removes an object that no other definition names. <c>?comment=</c> says why, and <c>?fromRevision=</c> which revision was looked at. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>GET /ontology/objects/{id}/revisions</term><description>Reads what was done to it, the latest first, each time with the whole definition from then on.</description></item>
/// <item><term>GET /ontology/objects/{id}/rule-revisions</term><description>Reads what was done to the rules about it, the latest first, also to the rules that were removed since. Its own revisions say nothing of its rules.</description></item>
/// <item><term>GET /ontology/objects/{id}/dependents</term><description>Reads what other definitions say of it, which is what stands in the way of removing it.</description></item>
/// <item><term>GET /ontology/objects/{id}/impact</term><description>Lists every object that a change to it reaches, the nearest first.</description></item>
/// <item><term>GET /ontology/graph</term><description>Reads what the definitions say of each other: all of it, or with <c>focus</c> the part within <c>steps</c> steps of one object (1 unless given).</description></item>
/// <item><term>GET /ontology/domains</term><description>Lists the knowledge domains, each with how many objects are filed under it.</description></item>
/// <item><term>POST /ontology/domains</term><description>Adds a knowledge domain. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>GET /ontology/domains/{id}</term><description>Reads a knowledge domain.</description></item>
/// <item><term>PUT /ontology/domains/{id}</term><description>Changes what a knowledge domain is called and described as. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>DELETE /ontology/domains/{id}</term><description>Removes a knowledge domain that nothing is filed under. <c>?preview=true</c> shows what that would do.</description></item>
/// <item><term>GET /ontology/tags</term><description>Lists the tags, each with how many objects have it.</description></item>
/// </list>
/// <para>
/// An object of any kind is under <c>/ontology/objects</c>, since an ID names one object
/// whatever its kind. What a relation runs between is its ID, so a relation is registered by
/// its ID alone.
/// </para>
/// <para>
/// A change that the ontology as it is now refuses is answered 409 with the reason: an object
/// that is named by others and is to be removed, a parent that is not there, a circle of
/// subsets, or a change that another change got in before. Who registered, changed, or
/// removed is the user of the request as the server knows it, never something the request
/// says. Why is what the request says in its comment, and is kept with the revision.
/// </para>
/// </remarks>
internal static class OntologyEndpoints
{
    /// <summary>The furthest a part of the graph can be asked to reach from the object in its middle.</summary>
    private const int MaxSteps = 5;

    public static void MapOntologyEndpoints(this IEndpointRouteBuilder api)
    {
        var ontology = api.MapGroup("/ontology");
        ontology.MapGet("/", GetOverviewAsync);
        ontology.MapGet("/graph", GetGraphAsync);
        ontology.MapGet("/tags", ListTagsAsync);

        var objects = ontology.MapGroup("/objects");
        objects.MapGet("/", ListAsync);
        objects.MapPost("/", RegisterAsync);
        objects.MapGet("/{id}", GetAsync);
        objects.MapPut("/{id}", ChangeAsync);
        objects.MapDelete("/{id}", RemoveAsync);
        objects.MapGet("/{id}/revisions", ListRevisionsAsync);
        objects.MapGet("/{id}/rule-revisions", ListRuleRevisionsAsync);
        objects.MapGet("/{id}/dependents", ListDependentsAsync);
        objects.MapGet("/{id}/impact", ListImpactAsync);

        var domains = ontology.MapGroup("/domains");
        domains.MapGet("/", ListDomainsAsync);
        domains.MapPost("/", AddDomainAsync);
        domains.MapGet("/{id}", GetDomainAsync);
        domains.MapPut("/{id}", ChangeDomainAsync);
        domains.MapDelete("/{id}", RemoveDomainAsync);
    }

    // The ontology as a whole

    private static async Task<IResult> GetOverviewAsync(HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var ontology = new OntologyController(sql);
        var objects = await ontology.ListAsync(context: context, cancellationToken: cancellationToken);
        return Results.Ok(new OntologyOverviewDto(
            await ontology.GetChangeNumberAsync(context, cancellationToken),
            objects.Count(listed => listed.Kind is OntologyObjectKind.Population),
            objects.Count(listed => listed.Kind is OntologyObjectKind.Relation),
            objects.Count(listed => listed.Kind is OntologyObjectKind.Rule),
            (await ontology.ListDomainsAsync(context, cancellationToken)).Count,
            objects.SelectMany(listed => listed.Tags).Distinct(StringComparer.Ordinal).Count()));
    }

    private static async Task<IResult> GetGraphAsync(
        string? focus, int? steps, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var ontology = new OntologyController(sql);
        if (focus is not null && !OntologyId.IsValid(focus))
        {
            return ApiErrors.BadRequest($"'{focus}' is not written as the ID of an object of the ontology.");
        }

        if (steps is < 0 or > MaxSteps)
        {
            return ApiErrors.BadRequest($"A part of the graph reaches from 0 to {MaxSteps} steps from its object, and {steps} is neither.");
        }

        var graph = await ontology.GetGraphAsync(context, cancellationToken);
        if (focus is not null && !graph.Contains(focus))
        {
            return NoSuchObject(focus);
        }

        var ids = focus is null ? graph.ObjectIds : graph.GetNeighbourhood(focus, steps ?? 1);
        var edges = focus is null ? graph.Edges : graph.GetEdgesAmong(ids);
        var known = await ReadKnownAsync(ontology, context, cancellationToken);
        return Results.Ok(new OntologyGraphDto(
            focus,

            // In the order the graph gives them, which for a part is the nearest first.
            ids.Select(id => OntologyRelatedDto.Of([id], known)[0]).ToArray(),
            edges.Select(OntologyEdgeDto.Of).ToArray()));
    }

    private static async Task<IResult> ListTagsAsync(HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var objects = await new OntologyController(sql).ListAsync(
            context: ApiUser.Context(http), cancellationToken: cancellationToken);
        return Results.Ok(objects
            .SelectMany(listed => listed.Tags)
            .GroupBy(tag => tag, StringComparer.Ordinal)
            .OrderBy(tag => tag.Key, StringComparer.Ordinal)
            .Select(tag => new OntologyTagDto(tag.Key, tag.Count()))
            .ToArray());
    }

    // Objects

    private static async Task<IResult> ListAsync(
        string? search,
        string? kind,
        string? domain,
        string? tag,
        bool? removed,
        int? limit,
        int? offset,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        if (limit is < 1)
        {
            return ApiErrors.BadRequest($"The limit is at least 1, and {limit} is not.");
        }

        if (offset is < 0)
        {
            return ApiErrors.BadRequest($"The offset cannot be negative, and {offset} is.");
        }

        // A kind is read whatever its capitals, as it is in the body of a request.
        OntologyObjectKind? only = null;
        if (!string.IsNullOrWhiteSpace(kind))
        {
            if (!Enum.TryParse<OntologyObjectKind>(kind, ignoreCase: true, out var named)
                || !Enum.IsDefined(named)
                || int.TryParse(kind, out _))
            {
                return ApiErrors.BadRequest(
                    $"'{kind}' is not a kind of object of the ontology. The kinds are Population, Relation, and Rule.");
            }

            only = named;
        }

        var found = await new OntologyController(sql).SearchAsync(
            new OntologySearchQuery { Text = search, Kind = only, Domain = domain, Tag = tag, IncludeRemoved = removed == true },
            ApiUser.Context(http),
            cancellationToken);
        return Results.Ok(new OntologyListDto(
            found.Skip(offset ?? 0).Take(limit ?? int.MaxValue).Select(OntologyListItemDto.From).ToArray(), found.Count));
    }

    private static async Task<IResult> RegisterAsync(
        OntologyObjectRequest request, bool? preview, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http, request.Comment);
        if (request.Kind is not { } kind)
        {
            return ApiErrors.BadRequest(
                "The request does not say which kind of object to register. Its kind is Population, Relation, or Rule.");
        }

        var ontology = new OntologyController(sql);
        var definition = request.ToDefinition(kind, request.Id ?? "");
        if (preview == true)
        {
            var plan = await ontology.PlanRegisterAsync(definition, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(
                sql, plan, context, cancellationToken, await NotesWithAsync(ontology, definition, context, cancellationToken)));
        }

        await ontology.RegisterAsync(definition, context, cancellationToken);
        return Results.Created(
            $"{AbcDwApi.BasePath}/ontology/objects/{definition.Id}",
            await DescribeAsync(ontology, definition.Id, context, cancellationToken));
    }

    private static async Task<IResult> GetAsync(string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
        await DescribeAsync(new OntologyController(sql), id, ApiUser.Context(http), cancellationToken) is { } described
            ? Results.Ok(described)
            : NoSuchObject(id);

    private static async Task<IResult> ChangeAsync(
        string id,
        OntologyObjectRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http, request.Comment);
        var ontology = new OntologyController(sql);
        if (await ontology.GetAsync(id, context, cancellationToken) is not { } state)
        {
            return NoSuchObject(id);
        }

        if (request.Id is { } named && named != id)
        {
            return ApiErrors.BadRequest(
                $"The request is for '{id}' and says it is of '{named}'. The ID of an object cannot be changed.");
        }

        // A request that names no kind means the one the object has. One that names another is
        // refused where the change is planned, with the reason.
        var definition = request.ToDefinition(request.Kind ?? state.Definition.Kind, id);
        if (preview == true)
        {
            var plan = await ontology.PlanChangeAsync(definition, request.FromRevision, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(
                sql, plan, context, cancellationToken, await NotesWithAsync(ontology, definition, context, cancellationToken)));
        }

        await ontology.ChangeAsync(definition, request.FromRevision, context, cancellationToken);
        return Results.Ok(await DescribeAsync(ontology, id, context, cancellationToken));
    }

    private static async Task<IResult> RemoveAsync(
        string id,
        bool? preview,
        string? comment,
        int? fromRevision,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http, comment);
        var ontology = new OntologyController(sql);
        if (await ontology.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchObject(id);
        }

        if (preview == true)
        {
            var plan = await ontology.PlanRemoveAsync(id, fromRevision, context, cancellationToken);
            return Results.Ok(await PreviewDto.OfAsync(sql, plan, context, cancellationToken));
        }

        await ontology.RemoveAsync(id, fromRevision, context, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ListRevisionsAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var ontology = new OntologyController(sql);
        var revisions = (await ontology.ListRevisionsAsync(id, context, cancellationToken)).Select(OntologyRevisionDto.From).ToArray();
        if (revisions.Length == 0)
        {
            return NoSuchObject(id);
        }

        var known = await ReadKnownAsync(ontology, context, cancellationToken);
        return Results.Ok(new OntologyRevisionsDto(
            revisions, OntologyRelatedDto.Of(revisions.SelectMany(revision => revision.Definition.Names()), known)));
    }

    private static async Task<IResult> ListRuleRevisionsAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var ontology = new OntologyController(sql);
        if (await ontology.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchObject(id);
        }

        var revisions = (await ontology.ListRuleRevisionsAsync(id, context, cancellationToken))
            .Select(OntologyRevisionDto.From)
            .ToArray();
        var known = await ReadKnownAsync(ontology, context, cancellationToken);

        // The rules are among what the answer names, so that each can be shown as it is called now.
        return Results.Ok(new OntologyRevisionsDto(
            revisions,
            OntologyRelatedDto.Of(
                revisions.SelectMany(revision => revision.Definition.Names().Append(revision.Definition.Id)), known)));
    }

    private static async Task<IResult> ListDependentsAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var ontology = new OntologyController(sql);
        if (await ontology.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchObject(id);
        }

        // Nothing says anything of an object that was removed.
        var graph = await ontology.GetGraphAsync(context, cancellationToken);
        var dependents = graph.Contains(id) ? graph.GetDependents(id) : [];
        var known = await ReadKnownAsync(ontology, context, cancellationToken);
        return Results.Ok(new OntologyDependentsDto(
            dependents
                .Select(edge => new OntologyDependentDto(edge.Kind, edge.From, edge.To, edge.DefinedBy, edge.DescribeFor(id)))
                .ToArray(),
            OntologyRelatedDto.Of(dependents.Select(edge => edge.DefinedBy), known)));
    }

    private static async Task<IResult> ListImpactAsync(
        string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var ontology = new OntologyController(sql);
        if (await ontology.GetAsync(id, context, cancellationToken) is null)
        {
            return NoSuchObject(id);
        }

        var graph = await ontology.GetGraphAsync(context, cancellationToken);
        var reached = graph.Contains(id) ? graph.GetImpact(id) : [];
        var known = await ReadKnownAsync(ontology, context, cancellationToken);

        // The nearest first, as the graph gives them.
        return Results.Ok(reached.Select(each => OntologyRelatedDto.Of([each], known)[0]).ToArray());
    }

    // Knowledge domains

    private static async Task<IResult> ListDomainsAsync(HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var ontology = new OntologyController(sql);
        var filed = await CountFiledAsync(ontology, context, cancellationToken);
        return Results.Ok((await ontology.ListDomainsAsync(context, cancellationToken))
            .Select(domain => OntologyDomainDto.From(domain, filed.GetValueOrDefault(domain.Domain.Id)))
            .ToArray());
    }

    private static async Task<IResult> AddDomainAsync(
        OntologyDomainRequest request, bool? preview, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var ontology = new OntologyController(sql);
        var domain = new OntologyDomain { Id = request.Id ?? "", Name = request.Name ?? "", Description = request.Description };
        if (preview == true)
        {
            return Results.Ok(await PreviewDto.OfAsync(
                sql, await ontology.PlanAddDomainAsync(domain, context, cancellationToken), context, cancellationToken));
        }

        await ontology.AddDomainAsync(domain, context, cancellationToken);
        return Results.Created(
            $"{AbcDwApi.BasePath}/ontology/domains/{domain.Id}", await DescribeDomainAsync(ontology, domain.Id, context, cancellationToken));
    }

    private static async Task<IResult> GetDomainAsync(string id, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken) =>
        await DescribeDomainAsync(new OntologyController(sql), id, ApiUser.Context(http), cancellationToken) is { } domain
            ? Results.Ok(domain)
            : NoSuchDomain(id);

    private static async Task<IResult> ChangeDomainAsync(
        string id,
        OntologyDomainRequest request,
        bool? preview,
        HttpContext http,
        ISqlDbController sql,
        CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var ontology = new OntologyController(sql);
        if (await ontology.GetDomainAsync(id, context, cancellationToken) is null)
        {
            return NoSuchDomain(id);
        }

        if (request.Id is { } named && named != id)
        {
            return ApiErrors.BadRequest(
                $"The request is for '{id}' and says it is of '{named}'. The ID of a knowledge domain cannot be changed.");
        }

        var domain = new OntologyDomain { Id = id, Name = request.Name ?? "", Description = request.Description };
        if (preview == true)
        {
            return Results.Ok(await PreviewDto.OfAsync(
                sql, await ontology.PlanChangeDomainAsync(domain, context, cancellationToken), context, cancellationToken));
        }

        await ontology.ChangeDomainAsync(domain, context, cancellationToken);
        return Results.Ok(await DescribeDomainAsync(ontology, id, context, cancellationToken));
    }

    private static async Task<IResult> RemoveDomainAsync(
        string id, bool? preview, HttpContext http, ISqlDbController sql, CancellationToken cancellationToken)
    {
        var context = ApiUser.Context(http);
        var ontology = new OntologyController(sql);
        if (await ontology.GetDomainAsync(id, context, cancellationToken) is null)
        {
            return NoSuchDomain(id);
        }

        if (preview == true)
        {
            return Results.Ok(await PreviewDto.OfAsync(
                sql, await ontology.PlanRemoveDomainAsync(id, context, cancellationToken), context, cancellationToken));
        }

        await ontology.RemoveDomainAsync(id, context, cancellationToken);
        return Results.NoContent();
    }

    // What the answers are made of

    /// <summary>Everything the API tells of one object, or null when no object ever had the ID.</summary>
    private static async Task<OntologyObjectDto?> DescribeAsync(
        OntologyController ontology, string id, SqlContext context, CancellationToken cancellationToken)
    {
        if (await ontology.GetAsync(id, context, cancellationToken) is not { } state)
        {
            return null;
        }

        // What other objects say of it, which nothing does of one that was removed.
        OntologyLinksDto? links = null;
        IReadOnlyList<string> notes = [];
        if (!state.IsRemoved)
        {
            var graph = await ontology.GetGraphAsync(context, cancellationToken);
            if (graph.Contains(id))
            {
                links = OntologyLinksDto.Of(graph, id);
                notes = graph.GetNotes(id);
            }
        }

        var definition = OntologyDefinitionDto.From(state.Definition);
        var known = await ReadKnownAsync(ontology, context, cancellationToken);
        return new OntologyObjectDto(
            definition,
            state.Revision,
            state.CreatedAt,
            state.CreatedBy,
            state.ChangedAt,
            state.ChangedBy,
            state.RemovedAt,
            state.RemovedBy,
            links,
            notes,
            OntologyRelatedDto.Of([.. definition.Names(), .. links?.Names() ?? []], known));
    }

    /// <summary>
    /// What is worth a second look about an object as a definition would make it, for the
    /// preview of registering or changing it. None for a definition the graph cannot take.
    /// </summary>
    private static async Task<IReadOnlyList<string>> NotesWithAsync(
        OntologyController ontology, OntologyObjectDefinition definition, SqlContext context, CancellationToken cancellationToken)
    {
        var graph = (await ontology.GetGraphAsync(context, cancellationToken)).With(definition);
        return graph.GetNotes(definition.Id);
    }

    /// <summary>What every object is called, also the ones that were removed, by its ID.</summary>
    private static async Task<Dictionary<string, OntologySearchResult>> ReadKnownAsync(
        OntologyController ontology, SqlContext context, CancellationToken cancellationToken) =>
        (await ontology.SearchAsync(new OntologySearchQuery { IncludeRemoved = true }, context, cancellationToken))
        .ToDictionary(found => found.Object.Id, StringComparer.Ordinal);

    /// <summary>How many objects are filed under each knowledge domain that has any.</summary>
    private static async Task<Dictionary<string, int>> CountFiledAsync(
        OntologyController ontology, SqlContext context, CancellationToken cancellationToken) =>
        (await ontology.ListAsync(context: context, cancellationToken: cancellationToken))
        .SelectMany(listed => listed.Domains)
        .GroupBy(domain => domain, StringComparer.Ordinal)
        .ToDictionary(domain => domain.Key, domain => domain.Count(), StringComparer.Ordinal);

    private static async Task<OntologyDomainDto?> DescribeDomainAsync(
        OntologyController ontology, string id, SqlContext context, CancellationToken cancellationToken) =>
        await ontology.GetDomainAsync(id, context, cancellationToken) is { } domain
            ? OntologyDomainDto.From(domain, (await CountFiledAsync(ontology, context, cancellationToken)).GetValueOrDefault(id))
            : null;

    private static IResult NoSuchObject(string id) => ApiErrors.NotFound($"The ontology has no object '{id}'.");

    private static IResult NoSuchDomain(string id) => ApiErrors.NotFound($"There is no knowledge domain '{id}'.");
}
