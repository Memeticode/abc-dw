namespace AbcDw;

/// <summary>
/// The registered transformations and what the input of each reads, held together so that it
/// can be told what a transformation is built on, what is built on something, and in which
/// order transformations are to be refreshed.
/// </summary>
/// <remarks>
/// <para>
/// A transformation is one thing in the graph, however many SQL objects it has. What it reads
/// is a dataset of a data source, a table of a reference, or the table of another
/// transformation, each named by its relation. Datasets and references are only ever read:
/// nothing here refreshes them, so only transformations have something upstream of them and
/// a place in the order.
/// </para>
/// <para>
/// The graph is what was recorded when each transformation was registered, as
/// <see cref="DataTransformationController.GetGraphAsync"/> reads it. It holds no connection
/// and looks nothing up, so it does not notice what is registered or removed after it was read.
/// </para>
/// <para>
/// Transformations must not read each other in a circle, since none of them could then be
/// refreshed first. A graph can hold a circle all the same, so that a transformation that
/// would close one can be told before it is registered or changed: <see cref="With"/> gives
/// the graph as it would be, and <see cref="GetCycle(string)"/> says whether the
/// transformation would then read its own table through others. Only
/// <see cref="GetOrder()"/> cannot answer for a graph that holds a circle.
/// </para>
/// </remarks>
public sealed class DataTransformationGraph
{
    /// <summary>What each transformation reads, in name order, by the transformation's ID.</summary>
    private readonly SortedDictionary<string, DataTransformationDependency[]> _reads = new(StringComparer.Ordinal);

    /// <summary>The transformations that read a relation, in order of their IDs.</summary>
    private readonly Dictionary<SqlObjectName, string[]> _readers;

    /// <summary>Makes the graph of some transformations.</summary>
    /// <param name="reads">The ID of each transformation, with what its input reads.</param>
    public DataTransformationGraph(IReadOnlyDictionary<string, IReadOnlyList<DataTransformationDependency>> reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        foreach (var (id, read) in reads)
        {
            _reads[id] = InNameOrder(read).ToArray();
        }

        // The transformations are gone through in order of their IDs, so each list of readers is in that order.
        _readers = _reads
            .SelectMany(pair => pair.Value.Select(read => (read.Relation, Reader: pair.Key)))
            .GroupBy(pair => pair.Relation, pair => pair.Reader)
            .ToDictionary(group => group.Key, group => group.ToArray());
    }

    /// <summary>
    /// The graph as it would be if a transformation read what is given: with one more
    /// transformation when the graph has none of that ID, and with that transformation
    /// reading something else when it has. This graph is left as it is.
    /// </summary>
    /// <param name="transformationId">The ID of the transformation that is to be registered or changed.</param>
    /// <param name="reads">What its input would read.</param>
    public DataTransformationGraph With(string transformationId, IReadOnlyList<DataTransformationDependency> reads)
    {
        ArgumentNullException.ThrowIfNull(transformationId);
        ArgumentNullException.ThrowIfNull(reads);
        var changed = _reads.ToDictionary(
            pair => pair.Key, pair => (IReadOnlyList<DataTransformationDependency>)pair.Value, StringComparer.Ordinal);
        changed[transformationId] = reads;
        return new DataTransformationGraph(changed);
    }

    /// <summary>The IDs of the transformations, in order of the IDs.</summary>
    public IReadOnlyList<string> TransformationIds => _reads.Keys.ToArray();

    /// <summary>Whether the graph has a transformation of an ID.</summary>
    public bool Contains(string transformationId) => _reads.ContainsKey(transformationId);

    /// <summary>What a transformation reads: what is upstream of it.</summary>
    /// <param name="transformationId">The transformation.</param>
    /// <param name="transitive">
    /// False for what its own input reads, in name order. True to go on from there: what the
    /// transformations among those read, and so on, up to the datasets and references
    /// everything starts from. Each thing is listed once, the nearest first.
    /// </param>
    /// <exception cref="InvalidOperationException">The graph has no transformation of that ID.</exception>
    public IReadOnlyList<DataTransformationDependency> GetUpstream(string transformationId, bool transitive = false)
    {
        IReadOnlyList<DataTransformationDependency> level = ReadsOf(transformationId);
        if (!transitive)
        {
            return level;
        }

        var found = new List<DataTransformationDependency>();
        var seen = new HashSet<SqlObjectName>();
        while (level.Count > 0)
        {
            var reached = level.Where(read => seen.Add(read.Relation)).ToList();
            found.AddRange(reached);
            level = InNameOrder(reached
                .Where(read => read.Kind is DataTransformationDependencyKind.Transformation && Contains(read.Id))
                .SelectMany(read => _reads[read.Id])).ToList();
        }

        return found;
    }

    /// <summary>
    /// The transformations that read a relation: what is downstream of a dataset, of a table
    /// of a reference, or of the table of a transformation. With <paramref name="transitive"/>,
    /// this is what a change to it reaches.
    /// </summary>
    /// <param name="relation">The view of a dataset, a table of a reference, or the table of a transformation.</param>
    /// <param name="transitive">
    /// False for the transformations whose own input reads it, in order of their IDs. True to
    /// go on from there: the transformations that read those, and so on. Each is listed once,
    /// the nearest first.
    /// </param>
    /// <returns>The IDs of the transformations. Empty when nothing reads the relation.</returns>
    public IReadOnlyList<string> GetDownstream(SqlObjectName relation, bool transitive = false)
    {
        IReadOnlyList<string> level = ReadersOf(relation);
        if (!transitive)
        {
            return level;
        }

        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (level.Count > 0)
        {
            var reached = level.Where(seen.Add).ToList();
            found.AddRange(reached);
            level = reached
                .SelectMany(id => ReadersOf(DataTransformationInternalDefinition.OutputTableOf(id)))
                .Distinct()
                .Order(StringComparer.Ordinal)
                .ToList();
        }

        return found;
    }

    /// <summary>The transformations that read the table of a transformation: what is downstream of it.</summary>
    /// <param name="transformationId">The transformation.</param>
    /// <param name="transitive">As for a relation: false for those that read it themselves, true for all it reaches.</param>
    /// <exception cref="InvalidOperationException">The graph has no transformation of that ID.</exception>
    public IReadOnlyList<string> GetDownstream(string transformationId, bool transitive = false)
    {
        Require(transformationId);
        return GetDownstream(DataTransformationInternalDefinition.OutputTableOf(transformationId), transitive);
    }

    /// <summary>
    /// The order to refresh the transformations in: each after every transformation it reads.
    /// Where that leaves a choice, the one whose ID comes first is next, so the order is the
    /// same every time.
    /// </summary>
    /// <returns>The IDs of all the transformations.</returns>
    /// <exception cref="InvalidOperationException">
    /// Transformations read each other in a circle, so none of them can come first. The
    /// message names them.
    /// </exception>
    public IReadOnlyList<string> GetOrder() => GetOrder(_reads.Keys);

    /// <summary>
    /// The order to refresh some of the transformations in: each after every one of them that
    /// it reads, and the one whose ID comes first where that leaves a choice.
    /// </summary>
    /// <param name="transformationIds">The transformations to put in order.</param>
    /// <returns>The IDs that were given, each once.</returns>
    /// <exception cref="InvalidOperationException">
    /// The graph has no transformation of one of the IDs, or some of those that were given
    /// read each other in a circle. The message names them.
    /// </exception>
    /// <remarks>
    /// Only what the given transformations read of each other counts. So a circle among
    /// transformations that were not given does not stand in the way, and neither does what
    /// one of them reads through a transformation that was not given.
    /// </remarks>
    public IReadOnlyList<string> GetOrder(IEnumerable<string> transformationIds)
    {
        ArgumentNullException.ThrowIfNull(transformationIds);
        var among = new SortedSet<string>(transformationIds, StringComparer.Ordinal);
        foreach (var id in among)
        {
            Require(id);
        }

        var (ordered, left) = Sort(among);
        if (left.Count == 0)
        {
            return ordered;
        }

        throw new InvalidOperationException(
            $"The transformations cannot be put in order, because transformation {DescribeCycle(CircleAmong(left))}.");
    }

    /// <summary>
    /// Transformations that read each other in a circle, when there are any: each reads the
    /// table of the next, and the last reads the table of the first, which is the one whose
    /// ID comes first. Empty when there is no circle.
    /// </summary>
    /// <remarks>
    /// When there is more than one circle, this is one of them, and the same one every time.
    /// To tell whether one transformation is part of a circle, ask <see cref="GetCycle(string)"/>.
    /// </remarks>
    public IReadOnlyList<string> GetCycle() => CircleAmong(Sort(_reads.Keys).Left);

    /// <summary>
    /// The circle a transformation is part of, when it reads its own table through others or
    /// by itself: the transformation first, each reading the table of the next, and the last
    /// reading the table of the first. Empty when it is part of none.
    /// </summary>
    /// <param name="transformationId">The transformation.</param>
    /// <exception cref="InvalidOperationException">The graph has no transformation of that ID.</exception>
    /// <remarks>
    /// When it is part of more than one circle, this is the shortest, and the same one every
    /// time. A circle of other transformations that it only reads is not its own.
    /// </remarks>
    public IReadOnlyList<string> GetCycle(string transformationId)
    {
        Require(transformationId);

        // Outwards from the transformation, a step at a time, along what each reads. The
        // first way back to it is a shortest one.
        var reachedFrom = new Dictionary<string, string>(StringComparer.Ordinal);
        var toFollow = new Queue<string>([transformationId]);
        while (toFollow.TryDequeue(out var at))
        {
            foreach (var read in UpstreamOf(at))
            {
                if (read == transformationId)
                {
                    var back = new List<string> { at };
                    while (back[^1] != transformationId)
                    {
                        back.Add(reachedFrom[back[^1]]);
                    }

                    back.Reverse();
                    return back;
                }

                if (reachedFrom.TryAdd(read, at))
                {
                    toFollow.Enqueue(read);
                }
            }
        }

        return [];
    }

    /// <summary>
    /// A circle in words, for a message: the first of its transformations with what it reads,
    /// around to itself.
    /// </summary>
    internal static string DescribeCycle(IReadOnlyList<string> cycle) =>
        $"'{cycle[0]}' reads " + (cycle.Count == 1
            ? "its own table"
            : string.Join(", which reads ", cycle.Skip(1).Append(cycle[0]).Select(id => $"'{id}'")));

    /// <summary>One circle among the transformations that could not be placed in order, or none when all could.</summary>
    private IReadOnlyList<string> CircleAmong(SortedSet<string> left)
    {
        if (left.Count == 0)
        {
            return [];
        }

        // What cannot be placed reads something that cannot be placed either, so going from
        // one to the next always goes on, and has to come back to where it has been.
        var path = new List<string>();
        var at = left.Min!;
        while (!path.Contains(at))
        {
            path.Add(at);
            at = UpstreamOf(at).First(left.Contains);
        }

        var circle = path[path.IndexOf(at)..];
        var first = circle.IndexOf(circle.Min(StringComparer.Ordinal)!);
        return [.. circle[first..], .. circle[..first]];
    }

    /// <summary>
    /// Places some of the transformations in order, each after the ones of them it reads, and
    /// says which could not be placed because they read each other in a circle, or read one
    /// that does.
    /// </summary>
    private (List<string> Ordered, SortedSet<string> Left) Sort(IEnumerable<string> transformationIds)
    {
        var among = transformationIds.ToHashSet(StringComparer.Ordinal);
        var waitingFor = among.ToDictionary(id => id, id => UpstreamOf(id).Count(among.Contains), StringComparer.Ordinal);
        var ready = new SortedSet<string>(
            waitingFor.Where(pair => pair.Value == 0).Select(pair => pair.Key), StringComparer.Ordinal);
        var ordered = new List<string>();
        while (ready.Min is { } next)
        {
            ready.Remove(next);
            ordered.Add(next);
            foreach (var reader in ReadersOf(DataTransformationInternalDefinition.OutputTableOf(next)).Where(among.Contains))
            {
                if (--waitingFor[reader] == 0)
                {
                    ready.Add(reader);
                }
            }
        }

        var left = new SortedSet<string>(among, StringComparer.Ordinal);
        left.ExceptWith(ordered);
        return (ordered, left);
    }

    /// <summary>The transformations of the graph that a transformation's own input reads, in order of their IDs.</summary>
    private IEnumerable<string> UpstreamOf(string transformationId) => _reads[transformationId]
        .Where(read => read.Kind is DataTransformationDependencyKind.Transformation && Contains(read.Id))
        .Select(read => read.Id);

    private DataTransformationDependency[] ReadsOf(string transformationId)
    {
        Require(transformationId);
        return _reads[transformationId];
    }

    private void Require(string transformationId)
    {
        if (!Contains(transformationId))
        {
            throw new InvalidOperationException($"Transformation '{transformationId}' is not registered.");
        }
    }

    private string[] ReadersOf(SqlObjectName relation) => _readers.TryGetValue(relation, out var readers) ? readers : [];

    /// <summary>Each relation once, in the order what an input reads is listed in: by schema, then by name.</summary>
    private static IEnumerable<DataTransformationDependency> InNameOrder(IEnumerable<DataTransformationDependency> reads) => reads
        .DistinctBy(read => read.Relation)
        .OrderBy(read => read.Relation.Schema, StringComparer.Ordinal)
        .ThenBy(read => read.Relation.Name, StringComparer.Ordinal);
}
