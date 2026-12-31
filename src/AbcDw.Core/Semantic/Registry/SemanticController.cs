namespace AbcDw.Semantic;

/// <summary>
/// Reads and changes what the semantic layer holds: its populations and their mappings, each
/// kept with a history of its own.
/// </summary>
/// <remarks>
/// <para>
/// Nothing is kept that does not hold together. A change is tried on everything the layer
/// holds first: a population is not saved when another would be left naming a field it no
/// longer has, and nothing is removed while something names it. A mapping is also checked
/// against its dataset as the database has it.
/// </para>
/// <para>
/// Each object keeps its history: what it said after each time it was registered or changed,
/// and that it was removed, with who did it, when, and why. Saving what an object says
/// already does nothing, and is no entry.
/// </para>
/// <para>
/// One change is made at a time, whichever host makes it. A change is checked against
/// everything the layer holds, so two changes that each hold alone could together leave it
/// broken: a population that comes to read a field of another, and that other losing the field.
/// So each change holds the lock named <see cref="Lock"/> from before it reads the layer
/// until it has written, and a change that finds another under way waits for it a short while.
/// </para>
/// </remarks>
public sealed partial class SemanticController(ISqlDbController sql)
{
    /// <summary>The name of the lock a change to the semantic layer holds while it is checked and written.</summary>
    public const string Lock = "abcdw_semantic_layer";

    /// <summary>How long a change waits for another that is under way before it gives up.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <summary>Reads everything the semantic layer holds now.</summary>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    /// <exception cref="InvalidOperationException">
    /// A definition the database keeps is not what a definition is written as now: an earlier
    /// version of AbcDw kept it. The message says what it holds and what to write in its place.
    /// </exception>
    public async Task<SemanticLayer> GetAsync(SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireAsync(context, cancellationToken);
        var objects = (await RegistryRow.ReadAllAsync(sql, SemanticRegistry.Objects, [], [], context, cancellationToken))
            .Where(SemanticRegistry.IsKept)
            .Select(SemanticRegistry.ToObject)
            .OrderBy(kept => kept.Id, StringComparer.Ordinal)
            .ToLookup(kept => kept.Kind, kept => kept.Document);

        // What is kept was written by the application, so one that does not read is of an earlier version: it is told as
        // that, with what the reader says of it, and nothing of it is passed over or read as something else.
        static T Kept<T>(string document, Func<string, T> read)
        {
            try
            {
                return read(document);
            }
            catch (ArgumentException refusal)
            {
                throw new InvalidOperationException(
                    "The semantic layer this database keeps holds a definition that is not written as one is now, so the layer " +
                    $"is not read. {refusal.Message} An earlier version of AbcDw kept it that way. The README says, under 'An " +
                    "older development database', how such a layer is cleared.",
                    refusal);
            }
        }

        return new()
        {
            Model = new()
            {
                Populations = objects[SemanticObjectKind.Population].Select(document => Kept(document, SemanticDocument.ReadPopulation)).ToArray(),
            },
            PopulationMappings = objects[SemanticObjectKind.PopulationMapping]
                .Select(document => Kept(document, SemanticDocument.ReadPopulationMapping))
                .ToArray(),
        };
    }

    /// <summary>Reads the history of one object, the latest entry first. Empty when there never was such an object.</summary>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task<IReadOnlyList<SemanticRevision>> GetRevisionsAsync(
        SemanticObjectKind kind, string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireAsync(context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql, SemanticRegistry.Revisions, SemanticRegistry.Is(kind, id), SemanticRegistry.LatestFirst, context, cancellationToken);
        return rows.Select(SemanticRegistry.ToRevision).ToArray();
    }

    /// <summary>
    /// Registers a population, or gives the population of its plural ID this definition in
    /// place of the one it has.
    /// </summary>
    /// <remarks>
    /// The definition is the whole of it: what it leaves out, the population has no longer.
    /// Both IDs stay as they were given. The plural ID is what says which population is
    /// meant, and the singular ID of a population there is cannot be changed, since the
    /// fields that lead to one of its entities name it.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// The definition gives a population there is another singular ID, or the semantic layer
    /// would not hold together with it.
    /// </exception>
    /// <exception cref="InvalidOperationException">Another change to the semantic layer is under way, and did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task SaveAsync(Population population, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(population);
        await using var only = await LockAsync(context, cancellationToken);
        var layer = await GetAsync(context, cancellationToken);
        CheckKeepsItsSingularId(population, layer);
        var changed = new SemanticLayer { Model = With(layer.Model, population), PopulationMappings = layer.PopulationMappings };
        changed.Check();
        await KeepAsync(SemanticObjectKind.Population, population.PluralId, SemanticDocument.Write(population), context, cancellationToken);
    }

    /// <summary>
    /// Saves a population together with where it is read from, as one change: its definition,
    /// and its mapping, or that it has none.
    /// </summary>
    /// <remarks>
    /// The two are kept as two objects, each with its history, and are checked and written
    /// together here. So a definition and a mapping that only hold together can be saved at
    /// once: a field that is added and read from a column, beside one that is taken away with
    /// the column it was read from, which no order of saving the two apart allows. Either both
    /// are written or neither is.
    /// </remarks>
    /// <param name="population">The definition.</param>
    /// <param name="mapping">Where the population is read from, or null when it is read from nowhere, which takes a mapping it has away.</param>
    /// <param name="context">Who is saving it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <exception cref="ArgumentException">
    /// The mapping is of another population, the definition gives a population there is another
    /// singular ID, the semantic layer would not hold together with the two, or the mapping
    /// does not agree with its dataset as the database has it.
    /// </exception>
    /// <exception cref="InvalidOperationException">Another change to the semantic layer is under way, and did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task SaveWithMappingAsync(
        Population population, PopulationMapping? mapping, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(population);
        if (mapping is not null && mapping.Population != population.PluralId)
        {
            throw new ArgumentException(
                $"The mapping is of population '{mapping.Population}', and the definition is of population '{population.PluralId}'.");
        }

        await using var only = await LockAsync(context, cancellationToken);
        var layer = await GetAsync(context, cancellationToken);
        CheckKeepsItsSingularId(population, layer);
        var changed = new SemanticLayer
        {
            Model = With(layer.Model, population),
            PopulationMappings = mapping is null
                ? [.. layer.PopulationMappings.Where(each => each.Population != population.PluralId)]
                : [.. layer.PopulationMappings.Where(each => each.Population != population.PluralId), mapping],
        };
        changed.Check();
        if (mapping is not null)
        {
            await mapping.CheckAgainstDatasetAsync(changed.Model, sql, context, cancellationToken);
        }

        await WriteAsync(
            [
                .. await KeepingAsync(
                    SemanticObjectKind.Population, population.PluralId, SemanticDocument.Write(population), context, cancellationToken),
                .. mapping is null
                    ? await ForgettingAsync(SemanticObjectKind.PopulationMapping, population.PluralId, context, cancellationToken)
                    : await KeepingAsync(
                        SemanticObjectKind.PopulationMapping, population.PluralId, SemanticDocument.Write(mapping), context, cancellationToken),
            ],
            context,
            cancellationToken);
    }

    /// <summary>Gives a population a mapping, in place of the one it has when it has one.</summary>
    /// <exception cref="ArgumentException">
    /// The mapping breaks a rule, or does not agree with its dataset as the database has it.
    /// </exception>
    /// <exception cref="InvalidOperationException">Another change to the semantic layer is under way, and did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task SaveAsync(PopulationMapping mapping, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        await using var only = await LockAsync(context, cancellationToken);
        var layer = await GetAsync(context, cancellationToken);
        await mapping.CheckAgainstDatasetAsync(layer.Model, sql, context, cancellationToken);
        await KeepAsync(SemanticObjectKind.PopulationMapping, mapping.Population, SemanticDocument.Write(mapping), context, cancellationToken);
    }

    /// <summary>Removes an object. Its history stays, with an entry that says it was removed.</summary>
    /// <param name="kind">The kind of the object.</param>
    /// <param name="id">Its ID: the plural ID of the population, and for a mapping, that of the population it maps.</param>
    /// <param name="context">Who is removing it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the removal.</param>
    /// <exception cref="ArgumentException">
    /// There is no such object, or the semantic layer would not hold together without it:
    /// something names it, or it has a mapping.
    /// </exception>
    /// <exception cref="InvalidOperationException">Another change to the semantic layer is under way, and did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public Task RemoveAsync(SemanticObjectKind kind, string id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        RemoveAsync(kind, id, withMapping: false, context, cancellationToken);

    /// <summary>
    /// Removes a population together with its mapping, when it has one, as one change. The
    /// history of each stays, with an entry that says it was removed.
    /// </summary>
    /// <param name="id">The plural ID of the population.</param>
    /// <param name="context">Who is removing it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the removal.</param>
    /// <exception cref="ArgumentException">
    /// There is no such population, or the semantic layer would not hold together without it,
    /// because something else names it.
    /// </exception>
    /// <exception cref="InvalidOperationException">Another change to the semantic layer is under way, and did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public Task RemoveWithMappingAsync(string id, SqlContext? context = null, CancellationToken cancellationToken = default) =>
        RemoveAsync(SemanticObjectKind.Population, id, withMapping: true, context, cancellationToken);

    private async Task RemoveAsync(SemanticObjectKind kind, string id, bool withMapping, SqlContext? context, CancellationToken cancellationToken)
    {
        await using var only = await LockAsync(context, cancellationToken);
        var layer = await GetAsync(context, cancellationToken);
        var what = $"{Named(kind)} '{id}'";
        var isPopulation = kind is SemanticObjectKind.Population;
        var without = new SemanticLayer
        {
            Model = isPopulation ? new() { Populations = layer.Model.Populations.Where(each => each.PluralId != id).ToArray() } : layer.Model,
            PopulationMappings = isPopulation && !withMapping
                ? layer.PopulationMappings
                : layer.PopulationMappings.Where(each => each.Population != id).ToArray(),
        };

        var removal = await ForgettingAsync(kind, id, context, cancellationToken);
        if (removal.Count == 0)
        {
            throw new ArgumentException($"The semantic layer has no {what}.");
        }

        try
        {
            without.Check();
        }
        catch (ArgumentException refusal)
        {
            throw new ArgumentException($"{char.ToUpperInvariant(what[0])}{what[1..]} cannot be removed while something names it. {refusal.Message}");
        }

        await WriteAsync(
            withMapping ? [.. removal, .. await ForgettingAsync(SemanticObjectKind.PopulationMapping, id, context, cancellationToken)] : removal,
            context,
            cancellationToken);
    }

    /// <summary>
    /// Takes the lock a change holds while it is checked and written, waiting a short while
    /// for a change that is under way. The caller disposes it to let it go.
    /// </summary>
    /// <exception cref="InvalidOperationException">The other change did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    private async Task<ISqlLock> LockAsync(SqlContext? context, CancellationToken cancellationToken)
    {
        // Said first, so that a database that was never set up says that and not that it is busy.
        await RequireAsync(context, cancellationToken);

        // The lock is not waited for by the database: it is asked for again until it is had.
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (await sql.TryLockAsync(Lock, cancellationToken) is { } held)
            {
                return held;
            }

            if (waited.Elapsed > Patience)
            {
                throw new InvalidOperationException(
                    "The semantic layer is being changed by someone else at this moment. Nothing was changed: try again.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(40), cancellationToken);
        }
    }

    /// <summary>Checks that a definition leaves the singular ID of the population of its plural ID as it was given.</summary>
    /// <exception cref="ArgumentException">It gives another one.</exception>
    private static void CheckKeepsItsSingularId(Population population, SemanticLayer layer)
    {
        if (layer.Model.FindByPlural(population.PluralId) is { } kept && kept.SingularId != population.SingularId)
        {
            throw new ArgumentException(
                $"One of population '{population.PluralId}' goes by the ID '{kept.SingularId}', and the definition says " +
                $"'{population.SingularId}'. An ID stays as it was given, since fields that lead to one of them name it.");
        }
    }

    /// <summary>The model with a population in the place of the one of its plural ID, or added to it.</summary>
    private static SemanticModel With(SemanticModel model, Population population) =>
        new() { Populations = [.. model.Populations.Where(each => each.PluralId != population.PluralId), population] };

    /// <summary>Keeps what an object says now and records it as the next entry of its history, unless it says that already.</summary>
    private async Task KeepAsync(
        SemanticObjectKind kind, string id, string document, SqlContext? context, CancellationToken cancellationToken) =>
        await WriteAsync(await KeepingAsync(kind, id, document, context, cancellationToken), context, cancellationToken);

    /// <summary>Makes what a change wrote down to be written, all of it or none. A change that has nothing to write writes nothing.</summary>
    private async Task WriteAsync(IReadOnlyList<ISqlCommand> commands, SqlContext? context, CancellationToken cancellationToken)
    {
        if (commands.Count > 0)
        {
            await sql.ExecuteAsync(new BatchCommand(commands), context, cancellationToken);
        }
    }

    /// <summary>
    /// What keeping what an object says now takes: what it says, and the next entry of its
    /// history. Nothing when it says that already.
    /// </summary>
    private async Task<IReadOnlyList<ISqlCommand>> KeepingAsync(
        SemanticObjectKind kind, string id, string document, SqlContext? context, CancellationToken cancellationToken)
    {
        var latest = (await GetRevisionsAsync(kind, id, context, cancellationToken)).FirstOrDefault();
        var isThere = latest is { Change: not SemanticChange.Removed };
        if (isThere && latest!.Document == document)
        {
            return [];
        }

        var revision = new SemanticRevision(
            kind,
            id,
            (latest?.Revision ?? 0) + 1,
            isThere ? SemanticChange.Changed : SemanticChange.Registered,
            document,
            DateTimeOffset.UtcNow,
            context?.User,
            context?.Comment);
        return [SemanticRegistry.Keep(revision), SemanticRegistry.Record(revision)];
    }

    /// <summary>
    /// What taking an object away takes: that it is kept no longer, and the entry of its
    /// history that says so. Nothing when there is no such object.
    /// </summary>
    private async Task<IReadOnlyList<ISqlCommand>> ForgettingAsync(
        SemanticObjectKind kind, string id, SqlContext? context, CancellationToken cancellationToken)
    {
        var latest = (await GetRevisionsAsync(kind, id, context, cancellationToken)).FirstOrDefault();
        if (latest is not { Change: not SemanticChange.Removed })
        {
            return [];
        }

        var removal = new SemanticRevision(
            kind, id, latest.Revision + 1, SemanticChange.Removed, null, DateTimeOffset.UtcNow, context?.User, context?.Comment);
        return [SemanticRegistry.Forget(kind, id), SemanticRegistry.Record(removal)];
    }

    private static string Named(SemanticObjectKind kind) => kind is SemanticObjectKind.Population ? "population" : "mapping of population";

    private Task RequireAsync(SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(sql, [SemanticRegistry.Objects, SemanticRegistry.Revisions], context, cancellationToken);
}
