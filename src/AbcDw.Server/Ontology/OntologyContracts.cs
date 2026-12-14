namespace AbcDw.Server;

// The JSON documents of the ontology endpoints.

/// <summary>
/// An object of the ontology to register, or what one that is there is to become. A request
/// says what its kind of object can say, and nothing else.
/// </summary>
/// <param name="Kind">
/// Population, Relation, or Rule. It has to be said to register an object. An object that is
/// changed keeps the kind it has.
/// </param>
/// <param name="Id">
/// The object's ID. For a relation it is the ID of its source, what it says of the source,
/// and the ID of its target, joined by two hyphens. For a change it is the one in the path.
/// </param>
/// <param name="Name">What the object is called. A population is called in the plural, as the collection it is.</param>
/// <param name="Documentation">What it means, in Markdown.</param>
/// <param name="Domains">The IDs of the knowledge domains it is filed under.</param>
/// <param name="Tags">Its tags.</param>
/// <param name="SingularName">For a population, what one of its members is called. A population has to say it.</param>
/// <param name="SubsetOf">For a population, the IDs of the populations it is a direct subset of.</param>
/// <param name="Membership">For a population, Constrained or Exact. Constrained when the request does not say.</param>
/// <param name="Subject">For a rule, the ID of the population or the relation it is about.</param>
/// <param name="Statement">For a rule, what must hold.</param>
/// <param name="References">For a rule, the IDs of the other objects it speaks of.</param>
/// <param name="FromRevision">
/// For a change, the revision of the object the change was made from. The change is refused
/// when the object is at another by now. Left out, it is made whatever revision the object is at.
/// </param>
/// <param name="Comment">Why the object is registered or changed. It is kept with the revision, and is no part of the object.</param>
public sealed record OntologyObjectRequest(
    OntologyObjectKind? Kind,
    string? Id,
    string? Name,
    string? Documentation = null,
    IReadOnlyList<string>? Domains = null,
    IReadOnlyList<string>? Tags = null,
    string? SingularName = null,
    IReadOnlyList<string>? SubsetOf = null,
    OntologyMembershipKind? Membership = null,
    string? Subject = null,
    string? Statement = null,
    IReadOnlyList<string>? References = null,
    int? FromRevision = null,
    string? Comment = null)
{
    /// <summary>The definition the request holds.</summary>
    /// <param name="kind">The kind of object it is of.</param>
    /// <param name="id">The ID of the object.</param>
    /// <exception cref="ArgumentException">The request says something that an object of that kind does not say.</exception>
    public OntologyObjectDefinition ToDefinition(OntologyObjectKind kind, string id)
    {
        var word = kind.ToString().ToLowerInvariant();
        void Refuse(bool said, string property, string of)
        {
            if (said)
            {
                throw new ArgumentException($"'{property}' is said of a {of}, not of a {word}.");
            }
        }

        if (kind is not OntologyObjectKind.Population)
        {
            Refuse(!string.IsNullOrWhiteSpace(SingularName), "singularName", "population");
            Refuse(SubsetOf is { Count: > 0 }, "subsetOf", "population");
            Refuse(Membership is not null, "membership", "population");
        }

        if (kind is not OntologyObjectKind.Rule)
        {
            Refuse(!string.IsNullOrWhiteSpace(Subject), "subject", "rule");
            Refuse(!string.IsNullOrWhiteSpace(Statement), "statement", "rule");
            Refuse(References is { Count: > 0 }, "references", "rule");
        }

        return kind switch
        {
            OntologyObjectKind.Population => new OntologyPopulationDefinition
            {
                Id = id,
                Name = Name ?? "",
                SingularName = SingularName ?? "",
                Documentation = Documentation,
                Domains = Domains ?? [],
                Tags = Tags ?? [],
                SubsetOf = SubsetOf ?? [],
                Membership = Membership ?? OntologyMembershipKind.Constrained,
            },
            OntologyObjectKind.Relation => new OntologyRelationDefinition
            {
                Id = id,
                Name = Name ?? "",
                Documentation = Documentation,
                Domains = Domains ?? [],
                Tags = Tags ?? [],
            },
            OntologyObjectKind.Rule => new OntologyRuleDefinition
            {
                Id = id,
                Name = Name ?? "",
                Documentation = Documentation,
                Domains = Domains ?? [],
                Tags = Tags ?? [],
                Subject = Subject ?? "",
                Statement = Statement ?? "",
                References = References ?? [],
            },
            _ => throw new ArgumentException($"'{kind}' is not a kind of object of the ontology."),
        };
    }
}

/// <summary>What the definition of an object says. What its kind does not say is left out.</summary>
/// <param name="Id">The object's ID.</param>
/// <param name="Kind">Population, Relation, or Rule.</param>
/// <param name="Name">What it is called. A population is called in the plural, as the collection it is.</param>
/// <param name="Documentation">What it means, in Markdown, or null when nothing was written.</param>
/// <param name="Domains">The IDs of the knowledge domains it is filed under, in order.</param>
/// <param name="Tags">Its tags, in order.</param>
/// <param name="SingularName">For a population, what one of its members is called.</param>
/// <param name="SubsetOf">For a population, the populations it is a direct subset of, in the order they were written.</param>
/// <param name="Membership">For a population, Constrained or Exact.</param>
/// <param name="Source">For a relation, the population it runs from, which its ID says.</param>
/// <param name="Predicate">For a relation, what it says of its source, which its ID says.</param>
/// <param name="Target">For a relation, the population it runs to, which its ID says.</param>
/// <param name="Subject">For a rule, what it is about.</param>
/// <param name="RuleKind">For a rule, Membership when it is about a population and RelationConstraint when it is about a relation.</param>
/// <param name="Statement">For a rule, what must hold.</param>
/// <param name="References">For a rule, the other objects it speaks of, in the order they were written.</param>
public sealed record OntologyDefinitionDto(
    string Id,
    OntologyObjectKind Kind,
    string Name,
    string? Documentation,
    IReadOnlyList<string> Domains,
    IReadOnlyList<string> Tags,
    string? SingularName,
    IReadOnlyList<string>? SubsetOf,
    OntologyMembershipKind? Membership,
    string? Source,
    string? Predicate,
    string? Target,
    string? Subject,
    OntologyRuleKind? RuleKind,
    string? Statement,
    IReadOnlyList<string>? References)
{
    public static OntologyDefinitionDto From(OntologyObjectDefinition definition)
    {
        var population = definition as OntologyPopulationDefinition;
        var relation = definition as OntologyRelationDefinition;
        var rule = definition as OntologyRuleDefinition;
        return new(
            definition.Id,
            definition.Kind,
            definition.Name,
            definition.Documentation,
            definition.Domains,
            definition.Tags,
            population?.SingularName,
            population?.SubsetOf,
            population?.Membership,
            relation?.Source,
            relation?.Predicate,
            relation?.Target,
            rule?.Subject,
            rule?.RuleKind,
            rule?.Statement,
            rule?.References);
    }

    /// <summary>The IDs of the other objects the definition names: its parents, the two ends of a relation, and what a rule is about and refers to.</summary>
    public IEnumerable<string> Names() =>
    [
        .. SubsetOf ?? [],
        .. Source is null ? [] : new[] { Source, Target! },
        .. Subject is null ? [] : new[] { Subject },
        .. References ?? [],
    ];
}

/// <summary>An object that an answer names: enough of it to show and to lead to it.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="Kind">Population, Relation, or Rule. Null when no object ever had the ID.</param>
/// <param name="Name">What it is called. Its ID when it is not known.</param>
/// <param name="Statement">For a rule that is there, what must hold.</param>
/// <param name="IsRemoved">True when it was removed, which an old revision can still name.</param>
public sealed record OntologyRelatedDto(string Id, OntologyObjectKind? Kind, string Name, string? Statement, bool IsRemoved)
{
    /// <summary>What the objects of some IDs are, each once, from what is known of every object.</summary>
    public static OntologyRelatedDto[] Of(IEnumerable<string> ids, IReadOnlyDictionary<string, OntologySearchResult> known) => ids
        .Distinct(StringComparer.Ordinal)
        .Order(StringComparer.Ordinal)
        .Select(id => known.TryGetValue(id, out var found)
            ? new OntologyRelatedDto(id, found.Object.Kind, found.Object.Name, found.Statement, found.Object.IsRemoved)
            : new OntologyRelatedDto(id, null, id, null, false))
        .ToArray();
}

/// <summary>
/// What other objects say of an object, and what follows from what it says: all of it worked
/// out from the definitions, none of it written. Each is a list of IDs.
/// </summary>
/// <param name="Children">For a population, the populations that are direct subsets of it.</param>
/// <param name="Ancestors">For a population, everything it is a subset of, directly or through others, the nearest first.</param>
/// <param name="Descendants">For a population, everything that is a subset of it, the nearest first.</param>
/// <param name="OutgoingRelations">For a population, the relations that run from it.</param>
/// <param name="IncomingRelations">For a population, the relations that run to it.</param>
/// <param name="Rules">The rules about it.</param>
/// <param name="Referrers">The rules that refer to it.</param>
public sealed record OntologyLinksDto(
    IReadOnlyList<string> Children,
    IReadOnlyList<string> Ancestors,
    IReadOnlyList<string> Descendants,
    IReadOnlyList<string> OutgoingRelations,
    IReadOnlyList<string> IncomingRelations,
    IReadOnlyList<string> Rules,
    IReadOnlyList<string> Referrers)
{
    public static OntologyLinksDto Of(OntologyGraph graph, string id)
    {
        var isPopulation = graph.KindOf(id) is OntologyObjectKind.Population;
        return new(
            isPopulation ? graph.GetChildren(id) : [],
            isPopulation ? graph.GetAncestors(id) : [],
            isPopulation ? graph.GetDescendants(id) : [],
            isPopulation ? graph.GetOutgoingRelations(id) : [],
            isPopulation ? graph.GetIncomingRelations(id) : [],
            graph.GetRules(id),
            graph.GetReferrers(id));
    }

    /// <summary>Every ID in the lists.</summary>
    public IEnumerable<string> Names() =>
        [.. Children, .. Ancestors, .. Descendants, .. OutgoingRelations, .. IncomingRelations, .. Rules, .. Referrers];
}

/// <summary>An object of the ontology as it is registered, with what the graph tells of it.</summary>
/// <param name="Definition">What its definition says now. For an object that was removed, what it said when it went.</param>
/// <param name="Revision">The revision it is at: how many times something was done to it.</param>
/// <param name="CreatedAt">When it was first registered.</param>
/// <param name="CreatedBy">Who first registered it.</param>
/// <param name="ChangedAt">When something was last done to it.</param>
/// <param name="ChangedBy">Who did that.</param>
/// <param name="RemovedAt">When it was removed, or null for an object that is there.</param>
/// <param name="RemovedBy">Who removed it.</param>
/// <param name="Links">What other objects say of it. Null for an object that was removed, of which nothing says anything.</param>
/// <param name="Notes">What is worth a second look about it, in words, such as an exact population with nothing to be exact about.</param>
/// <param name="Related">Every other object the answer names, each once, with what it is called.</param>
public sealed record OntologyObjectDto(
    OntologyDefinitionDto Definition,
    int Revision,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    DateTimeOffset? RemovedAt,
    string? RemovedBy,
    OntologyLinksDto? Links,
    IReadOnlyList<string> Notes,
    IReadOnlyList<OntologyRelatedDto> Related);

/// <summary>An object as it is listed or found: what it is, and for a search how it was found.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="Kind">Population, Relation, or Rule.</param>
/// <param name="Name">What it is called.</param>
/// <param name="Revision">The revision it is at.</param>
/// <param name="Domains">The IDs of the knowledge domains it is filed under.</param>
/// <param name="Tags">Its tags.</param>
/// <param name="ChangedAt">When something was last done to it.</param>
/// <param name="ChangedBy">Who did that.</param>
/// <param name="RemovedAt">When it was removed, or null for an object that is there.</param>
/// <param name="SingularName">For a population that is there, what one of its members is called.</param>
/// <param name="Source">For a relation, the population it runs from.</param>
/// <param name="Predicate">For a relation, what it says of its source.</param>
/// <param name="Target">For a relation, the population it runs to.</param>
/// <param name="Subject">For a rule that is there, what it is about.</param>
/// <param name="RuleKind">For a rule that is there, Membership or RelationConstraint.</param>
/// <param name="Statement">For a rule that is there, what must hold.</param>
/// <param name="Match">
/// Where the words of a search were found, from the plainest to the least plain: ExactId, Id,
/// Name, SingularName, Statement, Tag, Domain, Documentation. Null when no words were asked for.
/// </param>
/// <param name="Excerpt">For words found in the statement or the documentation, the text around the first of them.</param>
public sealed record OntologyListItemDto(
    string Id,
    OntologyObjectKind Kind,
    string Name,
    int Revision,
    IReadOnlyList<string> Domains,
    IReadOnlyList<string> Tags,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    DateTimeOffset? RemovedAt,
    string? SingularName,
    string? Source,
    string? Predicate,
    string? Target,
    string? Subject,
    OntologyRuleKind? RuleKind,
    string? Statement,
    OntologyMatch? Match,
    string? Excerpt)
{
    public static OntologyListItemDto From(OntologySearchResult found)
    {
        var listed = found.Object;
        var ends = listed.Kind is OntologyObjectKind.Relation ? OntologyId.SplitRelation(listed.Id) : null;
        return new(
            listed.Id,
            listed.Kind,
            listed.Name,
            listed.Revision,
            listed.Domains,
            listed.Tags,
            listed.ChangedAt,
            listed.ChangedBy,
            listed.RemovedAt,
            found.SingularName,
            ends?.Source,
            ends?.Predicate,
            ends?.Target,
            found.Subject,
            found.Subject is null
                ? null
                : OntologyId.IsOfRelation(found.Subject) ? OntologyRuleKind.RelationConstraint : OntologyRuleKind.Membership,
            found.Statement,
            found.Match,
            found.Excerpt);
    }
}

/// <summary>Objects that were listed or found: the ones asked for, and how many there are in all.</summary>
/// <param name="Items">The objects, the plainest finds first, and in order of their IDs otherwise.</param>
/// <param name="TotalCount">How many were found, before <c>limit</c> and <c>offset</c> were applied.</param>
public sealed record OntologyListDto(IReadOnlyList<OntologyListItemDto> Items, int TotalCount);

/// <summary>One entry in the record of what was done to an object, with the whole definition as it was from then on.</summary>
/// <param name="Revision">Which entry of the object it is: 1 for its first.</param>
/// <param name="Kind">Registered, Changed, Removed, or RegisteredAgain.</param>
/// <param name="Definition">What the definition said from then on. For a removal, what it said when it went.</param>
/// <param name="Document">
/// The same definition as text that is written the same way every time, so that two entries
/// can be set against each other line by line.
/// </param>
/// <param name="ChangeNumber">Which change to the ontology made the entry, counted over all objects.</param>
/// <param name="ChangedAt">When it was done.</param>
/// <param name="ChangedBy">Who did it.</param>
/// <param name="Comment">Why, when that was said.</param>
public sealed record OntologyRevisionDto(
    int Revision,
    OntologyRevisionKind Kind,
    OntologyDefinitionDto Definition,
    string Document,
    long ChangeNumber,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    string? Comment)
{
    public static OntologyRevisionDto From(OntologyRevision revision) => new(
        revision.Revision,
        revision.Kind,
        OntologyDefinitionDto.From(revision.Definition),
        OntologyDocument.Write(revision.Definition),
        revision.ChangeNumber,
        revision.ChangedAt,
        revision.ChangedBy,
        revision.Comment);
}

/// <summary>What was done to an object, the latest first.</summary>
/// <param name="Revisions">The entries.</param>
/// <param name="Related">
/// Every other object an entry names, each once, with what it is called now. One that was
/// removed since is among them, and says so.
/// </param>
public sealed record OntologyRevisionsDto(IReadOnlyList<OntologyRevisionDto> Revisions, IReadOnlyList<OntologyRelatedDto> Related);

/// <summary>Something another definition says of an object, which stands in the way of removing it.</summary>
/// <param name="Kind">Subset, Relation, RuleSubject, or RuleReference.</param>
/// <param name="From">Where it starts: the subset, the population the relation runs from, or the rule.</param>
/// <param name="To">Where it ends.</param>
/// <param name="DefinedBy">The object whose definition says it, which is the one to remove or change first.</param>
/// <param name="Says">The same in words, such as <c>rule 'customer-has-ordered' is about it</c>.</param>
public sealed record OntologyDependentDto(OntologyEdgeKind Kind, string From, string To, string DefinedBy, string Says);

/// <summary>What other definitions say of an object.</summary>
/// <param name="Dependents">Each thing that is said. None when the object can be removed.</param>
/// <param name="Related">The objects that say them, each once, with what it is called.</param>
public sealed record OntologyDependentsDto(IReadOnlyList<OntologyDependentDto> Dependents, IReadOnlyList<OntologyRelatedDto> Related);

/// <summary>A part of the graph of the ontology, or all of it.</summary>
/// <param name="Focus">The object the part is around, or null for the whole graph.</param>
/// <param name="Nodes">The objects: with a focus that one first and then the nearest first, and otherwise in order of their IDs.</param>
/// <param name="Edges">What their definitions say of each other. With a focus, only what is said among the objects of the part.</param>
public sealed record OntologyGraphDto(string? Focus, IReadOnlyList<OntologyRelatedDto> Nodes, IReadOnlyList<OntologyEdgeDto> Edges);

/// <summary>One thing a definition says of another object.</summary>
/// <param name="Kind">Subset, Relation, RuleSubject, or RuleReference.</param>
/// <param name="From">Where it starts: the subset, the population the relation runs from, or the rule.</param>
/// <param name="To">Where it ends: the parent, the population the relation runs to, what the rule is about, or what it refers to.</param>
/// <param name="DefinedBy">The object whose definition says it. For a relation that is the relation, which is neither end.</param>
public sealed record OntologyEdgeDto(OntologyEdgeKind Kind, string From, string To, string DefinedBy)
{
    public static OntologyEdgeDto Of(OntologyEdge edge) => new(edge.Kind, edge.From, edge.To, edge.DefinedBy);
}

/// <summary>What the ontology holds, in numbers.</summary>
/// <param name="ChangeNumber">How many changes were made to it. While it stays the same, what was read of the ontology still holds.</param>
/// <param name="Populations">How many populations there are.</param>
/// <param name="Relations">How many relations.</param>
/// <param name="Rules">How many rules.</param>
/// <param name="Domains">How many knowledge domains.</param>
/// <param name="Tags">How many different tags the objects have.</param>
public sealed record OntologyOverviewDto(long ChangeNumber, int Populations, int Relations, int Rules, int Domains, int Tags);

/// <summary>A knowledge domain to add, or what one that is there is to be called.</summary>
/// <param name="Id">Its ID, a plain one. For a change it is the one in the path.</param>
/// <param name="Name">What it is called.</param>
/// <param name="Description">What belongs to it, in a few sentences.</param>
public sealed record OntologyDomainRequest(string? Id, string? Name, string? Description = null);

/// <summary>A knowledge domain, and how much is filed under it.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="Name">What it is called.</param>
/// <param name="Description">What belongs to it.</param>
/// <param name="CreatedAt">When it was added.</param>
/// <param name="CreatedBy">Who added it.</param>
/// <param name="ChangedAt">When it was last changed.</param>
/// <param name="ChangedBy">Who changed it last.</param>
/// <param name="Objects">How many objects are filed under it. It can be removed when that is none.</param>
public sealed record OntologyDomainDto(
    string Id,
    string Name,
    string? Description,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    int Objects)
{
    public static OntologyDomainDto From(OntologyDomainState state, int objects) => new(
        state.Domain.Id,
        state.Domain.Name,
        state.Domain.Description,
        state.CreatedAt,
        state.CreatedBy,
        state.ChangedAt,
        state.ChangedBy,
        objects);
}

/// <summary>A tag, and how many objects have it.</summary>
public sealed record OntologyTagDto(string Tag, int Objects);
