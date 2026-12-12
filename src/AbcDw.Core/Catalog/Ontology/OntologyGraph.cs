namespace AbcDw;

/// <summary>
/// What the definitions of the ontology say of each other, held together: which population is
/// a subset of which, which populations a relation runs between, what each rule is about, and
/// what it refers to. It tells what a population is a subset of and what is a subset of it,
/// what refers to an object, and what a change to an object reaches.
/// </summary>
/// <remarks>
/// <para>
/// Every object is one thing in the graph, and each thing a definition says of another object
/// is an <see cref="OntologyEdge"/> of one of four kinds. The kinds are kept apart because
/// they mean different things: only the subsets say who is a member of what, and only they
/// must not run in a circle. Relations may run in circles, and one may run from a population
/// to itself.
/// </para>
/// <para>
/// The graph holds what it was made of, as <see cref="OntologyController.GetGraphAsync"/>
/// reads it. It holds no connection and looks nothing up, so it does not notice what is
/// registered or removed after it was read. What an object is called, its documentation, its
/// knowledge domains, and its tags are no part of it: they say nothing of other objects.
/// </para>
/// <para>
/// A graph can hold a circle of subsets all the same, so that a definition that would close
/// one can be told before it is registered or changed: <see cref="With"/> gives the graph as
/// it would be, and <see cref="GetSubsetCycle"/> says whether the population would then be a
/// subset of itself. It can also name objects it does not hold, which lead nowhere.
/// </para>
/// </remarks>
public sealed class OntologyGraph
{
    private static readonly string[] None = [];

    /// <summary>What each object says of others, by its ID, in the order of the IDs.</summary>
    private readonly SortedDictionary<string, Node> _nodes = new(StringComparer.Ordinal);

    private readonly OntologyEdge[] _edges;
    private readonly Dictionary<string, string[]> _children;
    private readonly Dictionary<string, string[]> _outgoing;
    private readonly Dictionary<string, string[]> _incoming;
    private readonly Dictionary<string, string[]> _rules;
    private readonly Dictionary<string, string[]> _referrers;

    /// <summary>The objects one step from each object, along anything a definition says, either way, in order of their IDs.</summary>
    private readonly Dictionary<string, string[]> _near;

    /// <summary>Makes the graph of some definitions, taken as they are.</summary>
    /// <param name="definitions">The definitions. No two have the same ID.</param>
    /// <exception cref="ArgumentException">Two definitions have the same ID.</exception>
    public OntologyGraph(IEnumerable<OntologyObjectDefinition> definitions)
        : this((definitions ?? throw new ArgumentNullException(nameof(definitions))).Select(Node.Of))
    {
    }

    internal OntologyGraph(IEnumerable<Node> nodes)
    {
        foreach (var node in nodes)
        {
            if (!_nodes.TryAdd(node.Id, node))
            {
                throw new ArgumentException($"More than one object of the ontology has the ID '{node.Id}'.");
            }
        }

        // The objects are gone through in the order of their IDs, so each list below is in that order.
        _edges = _nodes.Values.SelectMany(EdgesOf).ToArray();
        _children = Index(OntologyEdgeKind.Subset, edge => edge.To, edge => edge.From);
        _outgoing = Index(OntologyEdgeKind.Relation, edge => edge.From, edge => edge.DefinedBy);
        _incoming = Index(OntologyEdgeKind.Relation, edge => edge.To, edge => edge.DefinedBy);
        _rules = Index(OntologyEdgeKind.RuleSubject, edge => edge.To, edge => edge.From);
        _referrers = Index(OntologyEdgeKind.RuleReference, edge => edge.To, edge => edge.From);

        // The objects an edge joins are near each other: its two ends, and the relation that says it.
        var near = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var edge in _edges)
        {
            var joined = new[] { edge.From, edge.To, edge.DefinedBy }.Distinct(StringComparer.Ordinal).Where(_nodes.ContainsKey).ToArray();
            foreach (var one in joined)
            {
                if (!near.TryGetValue(one, out var others))
                {
                    near[one] = others = new SortedSet<string>(StringComparer.Ordinal);
                }

                others.UnionWith(joined.Where(other => other != one));
            }
        }

        _near = near.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal);
    }

    /// <summary>
    /// The graph as it would be with a definition registered: with one more object when the
    /// graph has none of that ID, and with that object saying something else when it has.
    /// This graph is left as it is.
    /// </summary>
    public OntologyGraph With(OntologyObjectDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return new OntologyGraph(_nodes.Values.Where(node => node.Id != definition.Id).Append(Node.Of(definition)));
    }

    /// <summary>The graph as it would be without an object. This graph is left as it is.</summary>
    public OntologyGraph Without(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return new OntologyGraph(_nodes.Values.Where(node => node.Id != id));
    }

    /// <summary>The IDs of the objects, in order of the IDs.</summary>
    public IReadOnlyList<string> ObjectIds => _nodes.Keys.ToArray();

    /// <summary>
    /// Everything the definitions say of other objects: by the ID of the object that says it, and
    /// then as it was written.
    /// </summary>
    public IReadOnlyList<OntologyEdge> Edges => _edges;

    /// <summary>Whether the graph has an object of an ID.</summary>
    public bool Contains(string id) => _nodes.ContainsKey(id);

    /// <summary>Which kind of object an ID is the ID of.</summary>
    /// <exception cref="InvalidOperationException">The graph has no object of that ID.</exception>
    public OntologyObjectKind KindOf(string id) => Require(id).Kind;

    /// <summary>The IDs of the objects of one kind, in order of the IDs.</summary>
    public IReadOnlyList<string> GetIds(OntologyObjectKind kind) =>
        _nodes.Values.Where(node => node.Kind == kind).Select(node => node.Id).ToArray();

    // Subsets

    /// <summary>The populations a population is a direct subset of, in the order its definition lists them.</summary>
    /// <exception cref="InvalidOperationException">The graph has no population of that ID.</exception>
    public IReadOnlyList<string> GetParents(string populationId) => Require(populationId, OntologyObjectKind.Population).Parents;

    /// <summary>The populations that are direct subsets of a population, in order of their IDs.</summary>
    /// <exception cref="InvalidOperationException">The graph has no population of that ID.</exception>
    public IReadOnlyList<string> GetChildren(string populationId)
    {
        Require(populationId, OntologyObjectKind.Population);
        return _children.GetValueOrDefault(populationId, None);
    }

    /// <summary>
    /// Every population a population is a subset of, directly or through others: each once,
    /// the nearest first, and in order of their IDs where they are equally near.
    /// </summary>
    /// <exception cref="InvalidOperationException">The graph has no population of that ID.</exception>
    public IReadOnlyList<string> GetAncestors(string populationId)
    {
        Require(populationId, OntologyObjectKind.Population);
        return GraphWalk.Reach(ParentsOf(populationId), ParentsOf, InIdOrder, id => id);
    }

    /// <summary>
    /// Every population that is a subset of a population, directly or through others: each
    /// once, the nearest first, and in order of their IDs where they are equally near.
    /// </summary>
    /// <exception cref="InvalidOperationException">The graph has no population of that ID.</exception>
    public IReadOnlyList<string> GetDescendants(string populationId)
    {
        Require(populationId, OntologyObjectKind.Population);
        return GraphWalk.Reach(ChildrenOf(populationId), ChildrenOf, InIdOrder, id => id);
    }

    /// <summary>
    /// The circle of subsets a population is part of, when it is a subset of itself through
    /// others or by itself: the population first, each a subset of the next, and the last a
    /// subset of the first. Empty when it is part of none.
    /// </summary>
    /// <exception cref="InvalidOperationException">The graph has no population of that ID.</exception>
    /// <remarks>When it is part of more than one circle, this is the shortest, and the same one every time.</remarks>
    public IReadOnlyList<string> GetSubsetCycle(string populationId)
    {
        Require(populationId, OntologyObjectKind.Population);
        return GraphWalk.ShortestCircle(populationId, ParentsOf);
    }

    /// <summary>
    /// A circle of subsets in words, for a message: the first of its populations with what it is a
    /// subset of, around to itself.
    /// </summary>
    internal static string DescribeSubsetCycle(IReadOnlyList<string> cycle) =>
        $"'{cycle[0]}' is a subset of " + (cycle.Count == 1
            ? "itself"
            : string.Join(", which is a subset of ", cycle.Skip(1).Append(cycle[0]).Select(id => $"'{id}'")));

    // Relations

    /// <summary>
    /// The relations that run from a population, in order of their IDs. One that runs from it to
    /// itself is among them.
    /// </summary>
    /// <exception cref="InvalidOperationException">The graph has no population of that ID.</exception>
    public IReadOnlyList<string> GetOutgoingRelations(string populationId)
    {
        Require(populationId, OntologyObjectKind.Population);
        return _outgoing.GetValueOrDefault(populationId, None);
    }

    /// <summary>
    /// The relations that run to a population, in order of their IDs. One that runs from it to
    /// itself is among them.
    /// </summary>
    /// <exception cref="InvalidOperationException">The graph has no population of that ID.</exception>
    public IReadOnlyList<string> GetIncomingRelations(string populationId)
    {
        Require(populationId, OntologyObjectKind.Population);
        return _incoming.GetValueOrDefault(populationId, None);
    }

    // Rules

    /// <summary>The rules about an object, which is a population or a relation, in order of their IDs.</summary>
    /// <exception cref="InvalidOperationException">The graph has no object of that ID.</exception>
    public IReadOnlyList<string> GetRules(string subjectId)
    {
        Require(subjectId);
        return _rules.GetValueOrDefault(subjectId, None);
    }

    /// <summary>What a rule is about.</summary>
    /// <exception cref="InvalidOperationException">The graph has no rule of that ID.</exception>
    public string GetSubject(string ruleId) => Require(ruleId, OntologyObjectKind.Rule).Subject!;

    /// <summary>The objects a rule refers to, in the order its definition lists them. Its subject is not among them.</summary>
    /// <exception cref="InvalidOperationException">The graph has no rule of that ID.</exception>
    public IReadOnlyList<string> GetReferences(string ruleId) => Require(ruleId, OntologyObjectKind.Rule).References;

    /// <summary>The rules that refer to an object, in order of their IDs. The rules about it are not among them.</summary>
    /// <exception cref="InvalidOperationException">The graph has no object of that ID.</exception>
    public IReadOnlyList<string> GetReferrers(string id)
    {
        Require(id);
        return _referrers.GetValueOrDefault(id, None);
    }

    // What needs an object, and what a change to it reaches

    /// <summary>
    /// What other definitions say of an object: the subsets of a population, the relations
    /// that run from or to it, the rules about the object, and the rules that refer to it.
    /// While there is any of it the object cannot be removed, since a definition would then
    /// name something that is not there.
    /// </summary>
    /// <returns>The edges, by the ID of the object that says each. None when nothing else names the object.</returns>
    /// <exception cref="InvalidOperationException">The graph has no object of that ID.</exception>
    public IReadOnlyList<OntologyEdge> GetDependents(string id)
    {
        Require(id);
        return _edges
            .Where(edge => edge.DefinedBy != id && (edge.To == id || (edge.Kind is OntologyEdgeKind.Relation && edge.From == id)))
            .ToArray();
    }

    /// <summary>
    /// Every object that a change to an object reaches, because what it means rests on that
    /// object: each once, the nearest first, and in order of their IDs where they are equally
    /// near. The object itself is not among them.
    /// </summary>
    /// <exception cref="InvalidOperationException">The graph has no object of that ID.</exception>
    /// <remarks>
    /// <para>
    /// What rests on a population is its subsets, the relations that run from or to it, and
    /// the rules about it. What rests on a relation is the rules about it. What rests on a
    /// rule is what it is about, since the rule is part of what that is. And what rests on any
    /// object is the rules that refer to it. A change reaches all of that, and on from there.
    /// </para>
    /// <para>
    /// It says how far a change can be felt, not that anything has to be changed with it. What
    /// has to go first before an object can be removed is told by <see cref="GetDependents"/>.
    /// </para>
    /// </remarks>
    public IReadOnlyList<string> GetImpact(string id)
    {
        Require(id);
        return GraphWalk.Reach(RestingOn(id), RestingOn, InIdOrder, each => each).Where(reached => reached != id).ToArray();
    }

    // What is near an object

    /// <summary>
    /// An object with what is near it: the object first, and then every object within a number
    /// of steps of it, the nearest first, and in order of their IDs where they are equally near.
    /// </summary>
    /// <param name="id">The object in the middle.</param>
    /// <param name="steps">
    /// How far to go. With 1, it is what the object says something of and what says something
    /// of it. With 0, it is the object alone.
    /// </param>
    /// <exception cref="InvalidOperationException">The graph has no object of that ID.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The number of steps is negative.</exception>
    /// <remarks>
    /// A step goes along anything a definition says, either way: from a population to its
    /// parents and its subsets, to a relation that runs from or to it and to the population at
    /// its other end, to the rules about it and the rules that refer to it, and from a rule to
    /// what it is about and what it refers to. It is for looking at one part of the ontology
    /// without all of it, and <see cref="GetEdgesAmong"/> then tells what that part says.
    /// </remarks>
    public IReadOnlyList<string> GetNeighbourhood(string id, int steps = 1)
    {
        Require(id);
        ArgumentOutOfRangeException.ThrowIfNegative(steps);
        var found = new List<string> { id };
        var seen = new HashSet<string>(StringComparer.Ordinal) { id };
        IReadOnlyList<string> level = [id];
        for (var step = 0; step < steps && level.Count > 0; step++)
        {
            level = InIdOrder(level.SelectMany(at => _near.GetValueOrDefault(at, None))).Where(seen.Add).ToList();
            found.AddRange(level);
        }

        return found;
    }

    /// <summary>
    /// What the definitions say of each other among some objects: every edge that starts, ends,
    /// and is said within them, in the order of <see cref="Edges"/>.
    /// </summary>
    /// <param name="ids">The objects. One the graph does not hold has no edges.</param>
    public IReadOnlyList<OntologyEdge> GetEdgesAmong(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var among = ids.ToHashSet(StringComparer.Ordinal);
        return _edges
            .Where(edge => among.Contains(edge.From) && among.Contains(edge.To) && among.Contains(edge.DefinedBy))
            .ToArray();
    }

    // What is worth a second look

    /// <summary>
    /// What is worth a second look about an object, in words. Nothing is refused because of
    /// it: each is something that can be meant, and that is more often an oversight.
    /// </summary>
    /// <returns>The notes. None for an object nothing is to be said of, and for a relation or a rule.</returns>
    /// <exception cref="InvalidOperationException">The graph has no object of that ID.</exception>
    /// <remarks>
    /// A population that is declared exact has to have something to be exact about. With no
    /// parent and no rule it has nothing, and with one parent and no rule it is its parent
    /// under another name. It is noted and not refused, because a rule can only be registered
    /// once its population is. A parent that follows from another parent is noted too.
    /// </remarks>
    public IReadOnlyList<string> GetNotes(string id)
    {
        var node = Require(id);
        if (node.Kind is not OntologyObjectKind.Population)
        {
            return None;
        }

        var notes = new List<string>();
        if (node.Membership is OntologyMembershipKind.Exact && GetRules(id).Count == 0)
        {
            if (node.Parents.Count == 0)
            {
                notes.Add("It is declared exact and has no parent and no rule, so nothing says which things are its members.");
            }
            else if (node.Parents.Count == 1)
            {
                notes.Add(
                    $"It is declared exact with one parent and no rule, so it has exactly the members of '{node.Parents[0]}'.");
            }
        }

        foreach (var parent in node.Parents)
        {
            var through = node.Parents.FirstOrDefault(other => other != parent && AncestorsOf(other).Contains(parent));
            if (through is not null)
            {
                notes.Add($"It is a subset of '{parent}' already, through '{through}'.");
            }
        }

        return notes;
    }

    /// <summary>The parents of a population the graph holds. Anything else leads nowhere.</summary>
    private IReadOnlyList<string> ParentsOf(string id) =>
        _nodes.TryGetValue(id, out var node) && node.Kind is OntologyObjectKind.Population ? node.Parents : None;

    private string[] ChildrenOf(string id) => _children.GetValueOrDefault(id, None);

    private List<string> AncestorsOf(string id) => GraphWalk.Reach(ParentsOf(id), ParentsOf, InIdOrder, each => each);

    /// <summary>The objects whose meaning rests on an object, one step away.</summary>
    private IEnumerable<string> RestingOn(string id)
    {
        var resting = ChildrenOf(id)
            .Concat(_outgoing.GetValueOrDefault(id, None))
            .Concat(_incoming.GetValueOrDefault(id, None))
            .Concat(_rules.GetValueOrDefault(id, None))
            .Concat(_referrers.GetValueOrDefault(id, None));
        return _nodes.TryGetValue(id, out var node) && node.Kind is OntologyObjectKind.Rule ? resting.Append(node.Subject!) : resting;
    }

    private Node Require(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return _nodes.TryGetValue(id, out var node)
            ? node
            : throw new InvalidOperationException($"The ontology has no object '{id}'.");
    }

    private Node Require(string id, OntologyObjectKind kind)
    {
        var node = Require(id);
        return node.Kind == kind
            ? node
            : throw new InvalidOperationException(
                $"'{id}' is a {node.Kind.ToString().ToLowerInvariant()}, not a {kind.ToString().ToLowerInvariant()}.");
    }

    private Dictionary<string, string[]> Index(
        OntologyEdgeKind kind, Func<OntologyEdge, string> by, Func<OntologyEdge, string> what) => _edges
        .Where(edge => edge.Kind == kind)
        .GroupBy(by, what, StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => group.Distinct().ToArray(), StringComparer.Ordinal);

    private static IEnumerable<string> InIdOrder(IEnumerable<string> ids) => ids.Distinct().Order(StringComparer.Ordinal);

    private static IEnumerable<OntologyEdge> EdgesOf(Node node) => node.Kind switch
    {
        OntologyObjectKind.Population =>
            node.Parents.Select(parent => new OntologyEdge(OntologyEdgeKind.Subset, node.Id, parent, node.Id)),
        OntologyObjectKind.Relation => [new OntologyEdge(OntologyEdgeKind.Relation, node.Source!, node.Target!, node.Id)],
        _ =>
        [
            new OntologyEdge(OntologyEdgeKind.RuleSubject, node.Id, node.Subject!, node.Id),
            .. node.References.Select(reference => new OntologyEdge(OntologyEdgeKind.RuleReference, node.Id, reference, node.Id)),
        ],
    };

    /// <summary>What one object says of others, which is all the graph keeps of it.</summary>
    /// <param name="Id">The object's ID.</param>
    /// <param name="Kind">Which kind of object it is.</param>
    /// <param name="Parents">For a population, the populations it is a direct subset of, as listed. Empty for the others.</param>
    /// <param name="Membership">For a population, what its parents and rules say of its members.</param>
    /// <param name="Source">For a relation, the population it runs from.</param>
    /// <param name="Target">For a relation, the population it runs to.</param>
    /// <param name="Subject">For a rule, what it is about.</param>
    /// <param name="References">For a rule, what it refers to, as listed. Empty for the others.</param>
    internal sealed record Node(
        string Id,
        OntologyObjectKind Kind,
        IReadOnlyList<string> Parents,
        OntologyMembershipKind Membership,
        string? Source,
        string? Target,
        string? Subject,
        IReadOnlyList<string> References)
    {
        public static Node Of(OntologyObjectDefinition definition) => definition switch
        {
            OntologyPopulationDefinition population => Population(population.Id, population.SubsetOf.ToArray(), population.Membership),
            OntologyRelationDefinition relation => Relation(relation.Id, relation.Source, relation.Target),
            OntologyRuleDefinition rule => Rule(rule.Id, rule.Subject, rule.References.ToArray()),
            null => throw new ArgumentException("A graph cannot be made of a definition that is missing."),
            _ => throw new ArgumentException($"'{definition.Kind}' is not a kind of object of the ontology."),
        };

        public static Node Population(string id, IReadOnlyList<string> parents, OntologyMembershipKind membership) =>
            new(id, OntologyObjectKind.Population, parents, membership, null, null, null, []);

        public static Node Relation(string id, string source, string target) =>
            new(id, OntologyObjectKind.Relation, [], OntologyMembershipKind.Constrained, source, target, null, []);

        public static Node Rule(string id, string subject, IReadOnlyList<string> references) =>
            new(id, OntologyObjectKind.Rule, [], OntologyMembershipKind.Constrained, null, null, subject, references);
    }
}

/// <summary>One thing the definition of an object of the ontology says of another object.</summary>
/// <param name="Kind">What is said.</param>
/// <param name="From">Where the edge starts: the subset, the population the relation runs from, or the rule.</param>
/// <param name="To">
/// Where it ends: the population the subset is a subset of, the population the relation runs
/// to, what the rule is about, or what the rule refers to.
/// </param>
/// <param name="DefinedBy">
/// The object whose definition says it: the subset, the relation, or the rule. For a relation
/// that is neither end of the edge, and for the other kinds it is where the edge starts.
/// </param>
public sealed record OntologyEdge(OntologyEdgeKind Kind, string From, string To, string DefinedBy)
{
    /// <summary>
    /// What the edge says of one of the objects it joins, in words that speak of that object
    /// as "it", such as <c>population 'customer' is a subset of it</c>. It is how the reason
    /// an object cannot be removed is told.
    /// </summary>
    /// <param name="id">The object that is spoken of: where the edge ends, or an end of the relation.</param>
    public string DescribeFor(string id) => Kind switch
    {
        OntologyEdgeKind.Subset => $"population '{From}' is a subset of it",
        OntologyEdgeKind.Relation when From == id && To == id => $"relation '{DefinedBy}' runs from it to itself",
        OntologyEdgeKind.Relation when From == id => $"relation '{DefinedBy}' runs from it",
        OntologyEdgeKind.Relation => $"relation '{DefinedBy}' runs to it",
        OntologyEdgeKind.RuleSubject => $"rule '{From}' is about it",
        _ => $"rule '{From}' refers to it",
    };
}

/// <summary>The kinds of thing a definition of the ontology says of another object.</summary>
public enum OntologyEdgeKind
{
    /// <summary>A population is a subset of another. These never run in a circle.</summary>
    Subset,

    /// <summary>A relation runs from one population to another, or to the same one.</summary>
    Relation,

    /// <summary>A rule is about a population or a relation.</summary>
    RuleSubject,

    /// <summary>A rule refers to another object, of any kind.</summary>
    RuleReference,
}
