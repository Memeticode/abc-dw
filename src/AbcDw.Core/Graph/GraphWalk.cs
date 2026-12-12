namespace AbcDw;

/// <summary>
/// Going from one thing to the things it leads to, whatever the things are: everything that
/// can be reached from some of them, and the way from one back to itself.
/// </summary>
/// <remarks>
/// Each graph of AbcDw says in its own terms what leads to what: a transformation leads to what
/// its input reads, and a population to the populations it is a subset of. How such steps are
/// followed is the same for all of them, and is here.
/// </remarks>
internal static class GraphWalk
{
    /// <summary>
    /// Everything that can be reached from some things by going from each to what it leads to,
    /// and on from there: each thing once, the nearest first.
    /// </summary>
    /// <param name="first">What is one step away.</param>
    /// <param name="next">What a thing leads to.</param>
    /// <param name="inOrder">
    /// Puts things that are equally far away in the order they are to be listed in. It may be
    /// given a thing more than once.
    /// </param>
    /// <param name="keyOf">What tells one thing from another.</param>
    public static List<T> Reach<T, TKey>(
        IEnumerable<T> first,
        Func<T, IEnumerable<T>> next,
        Func<IEnumerable<T>, IEnumerable<T>> inOrder,
        Func<T, TKey> keyOf)
    {
        var found = new List<T>();
        var seen = new HashSet<TKey>();
        var level = inOrder(first).ToList();
        while (level.Count > 0)
        {
            var reached = level.Where(thing => seen.Add(keyOf(thing))).ToList();
            found.AddRange(reached);
            level = inOrder(reached.SelectMany(next)).ToList();
        }

        return found;
    }

    /// <summary>
    /// The shortest way from a thing back to itself: the thing first, each leading to the
    /// next, and the last leading to the first. Empty when no way leads back.
    /// </summary>
    /// <param name="start">The thing.</param>
    /// <param name="next">
    /// What a thing leads to. Where two ways back are equally short, the one that this order
    /// finds first is the answer, so it is the same one every time.
    /// </param>
    public static List<T> ShortestCircle<T>(T start, Func<T, IEnumerable<T>> next)
        where T : notnull
    {
        // Outwards from the thing, a step at a time. The first way back to it is a shortest one.
        var same = EqualityComparer<T>.Default;
        var reachedFrom = new Dictionary<T, T>();
        var toFollow = new Queue<T>([start]);
        while (toFollow.TryDequeue(out var at))
        {
            foreach (var to in next(at))
            {
                if (same.Equals(to, start))
                {
                    var back = new List<T> { at };
                    while (!same.Equals(back[^1], start))
                    {
                        back.Add(reachedFrom[back[^1]]);
                    }

                    back.Reverse();
                    return back;
                }

                if (reachedFrom.TryAdd(to, at))
                {
                    toFollow.Enqueue(to);
                }
            }
        }

        return [];
    }
}
