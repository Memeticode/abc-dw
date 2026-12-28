namespace AbcDw.Semantic;

/// <summary>
/// Reads and changes what the semantic layer holds: its entities, its populations, and their
/// mappings, each kept with a history of its own.
/// </summary>
/// <remarks>
/// <para>
/// Nothing is kept that does not hold together. A change is tried on everything the layer
/// holds first: an entity is not saved when a population would be left naming a field it no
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
/// broken: an entity that comes to say something of all its populations, and a population
/// that comes to say the same of itself. So each change holds the lock named <see cref="Lock"/>
/// from before it reads the layer until it has written, and a change that finds another under
/// way waits for it a short while.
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
    public async Task<SemanticLayer> GetAsync(SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireAsync(context, cancellationToken);
        var objects = (await RegistryRow.ReadAllAsync(sql, SemanticRegistry.Objects, [], [], context, cancellationToken))
            .Select(SemanticRegistry.ToObject)
            .OrderBy(kept => kept.Id, StringComparer.Ordinal)
            .ToLookup(kept => kept.Kind, kept => kept.Document);
        return new()
        {
            Model = new()
            {
                Entities = objects[SemanticObjectKind.Entity].Select(SemanticDocument.ReadEntity).ToArray(),
                Populations = objects[SemanticObjectKind.Population].Select(SemanticDocument.ReadPopulation).ToArray(),
            },
            EntityMappings = objects[SemanticObjectKind.EntityMapping].Select(SemanticDocument.ReadEntityMapping).ToArray(),
            PopulationMappings = objects[SemanticObjectKind.PopulationMapping].Select(SemanticDocument.ReadPopulationMapping).ToArray(),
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

    /// <summary>Registers an entity, or gives the entity of its ID this definition in place of the one it has.</summary>
    /// <remarks>
    /// What the entity says of its universal population is the one part that can be left as
    /// it is. A definition that leaves it out, with <see cref="Entity.UniversalPopulation"/>
    /// null, keeps what the entity of that ID says of it now, so a definition written by
    /// someone who does not know of it takes nothing away. A definition that states it puts
    /// it in the place of what is kept, and one that states it as saying nothing clears it.
    /// </remarks>
    /// <exception cref="ArgumentException">The semantic layer would not hold together with it.</exception>
    /// <exception cref="InvalidOperationException">Another change to the semantic layer is under way, and did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task SaveAsync(Entity entity, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        await using var only = await LockAsync(context, cancellationToken);
        var layer = await GetAsync(context, cancellationToken);
        if (entity.UniversalPopulation is null && layer.Model.FindEntity(entity.Id)?.UniversalPopulation is { } kept)
        {
            entity = entity.With(kept);
        }

        var changed = With(layer, model: new()
        {
            Entities = [.. layer.Model.Entities.Where(each => each.Id != entity.Id), entity],
            Populations = layer.Model.Populations,
        });
        changed.Check();
        await KeepAsync(SemanticObjectKind.Entity, entity.Id, SemanticDocument.Write(entity), context, cancellationToken);
    }

    /// <summary>Registers a population, or gives the population of its ID this definition in place of the one it has.</summary>
    /// <exception cref="ArgumentException">The semantic layer would not hold together with it.</exception>
    /// <exception cref="InvalidOperationException">Another change to the semantic layer is under way, and did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task SaveAsync(Population population, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(population);
        await using var only = await LockAsync(context, cancellationToken);
        var layer = await GetAsync(context, cancellationToken);
        var changed = With(layer, model: new()
        {
            Entities = layer.Model.Entities,
            Populations = [.. layer.Model.Populations.Where(each => each.Id != population.Id), population],
        });
        changed.Check();
        await KeepAsync(SemanticObjectKind.Population, population.Id, SemanticDocument.Write(population), context, cancellationToken);
    }

    /// <summary>
    /// Saves an entity together with where it is read from, as one change: its definition, and
    /// its mapping, or that it has none.
    /// </summary>
    /// <remarks>
    /// The two are kept as two objects, each with its history, and are checked and written
    /// together here. So a definition and a mapping that only hold together can be saved at
    /// once: a field that is added and read from a column, beside one that is taken away with
    /// the column it was read from, which no order of saving the two apart allows. Either both
    /// are written or neither is. What the entity says of its universal population is kept
    /// when it is left out, as <see cref="SaveAsync(Entity, SqlContext?, CancellationToken)"/> does.
    /// </remarks>
    /// <param name="entity">The definition.</param>
    /// <param name="mapping">Where the entity is read from, or null when it is read from nowhere, which takes a mapping it has away.</param>
    /// <param name="context">Who is saving it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <exception cref="ArgumentException">
    /// The mapping is of another entity, the semantic layer would not hold together with the
    /// two, or the mapping does not agree with its dataset as the database has it.
    /// </exception>
    /// <exception cref="InvalidOperationException">Another change to the semantic layer is under way, and did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task SaveWithMappingAsync(
        Entity entity, EntityMapping? mapping, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (mapping is not null && mapping.Entity != entity.Id)
        {
            throw new ArgumentException($"The mapping is of entity '{mapping.Entity}', and the definition is of entity '{entity.Id}'.");
        }

        await using var only = await LockAsync(context, cancellationToken);
        var layer = await GetAsync(context, cancellationToken);
        if (entity.UniversalPopulation is null && layer.Model.FindEntity(entity.Id)?.UniversalPopulation is { } kept)
        {
            entity = entity.With(kept);
        }

        var changed = new SemanticLayer
        {
            Model = new()
            {
                Entities = [.. layer.Model.Entities.Where(each => each.Id != entity.Id), entity],
                Populations = layer.Model.Populations,
            },
            EntityMappings = [.. layer.EntityMappings.Where(each => each.Entity != entity.Id), .. Some(mapping)],
            PopulationMappings = layer.PopulationMappings,
        };
        changed.Check();
        if (mapping is not null)
        {
            await mapping.CheckAgainstDatasetAsync(changed.Model, sql, context, cancellationToken);
        }

        await WriteAsync(
            [
                .. await KeepingAsync(SemanticObjectKind.Entity, entity.Id, SemanticDocument.Write(entity), context, cancellationToken),
                .. mapping is null
                    ? await ForgettingAsync(SemanticObjectKind.EntityMapping, entity.Id, context, cancellationToken)
                    : await KeepingAsync(SemanticObjectKind.EntityMapping, entity.Id, SemanticDocument.Write(mapping), context, cancellationToken),
            ],
            context,
            cancellationToken);
    }

    /// <summary>
    /// Saves a population together with where what it says is read from, as one change: its
    /// definition, and its mapping, or that it has none.
    /// </summary>
    /// <remarks>
    /// As <see cref="SaveWithMappingAsync(Entity, EntityMapping?, SqlContext?, CancellationToken)"/>
    /// does for an entity: the two stay two objects, each with its history, and either both
    /// are written or neither is.
    /// </remarks>
    /// <param name="population">The definition.</param>
    /// <param name="mapping">Where what it says is read from, or null when it is read from nowhere, which takes a mapping it has away.</param>
    /// <param name="context">Who is saving it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <exception cref="ArgumentException">
    /// The mapping is of another population, the semantic layer would not hold together with
    /// the two, or the mapping does not agree with its dataset as the database has it.
    /// </exception>
    /// <exception cref="InvalidOperationException">Another change to the semantic layer is under way, and did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task SaveWithMappingAsync(
        Population population,
        PopulationAggregateDatasetMapping? mapping,
        SqlContext? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(population);
        if (mapping is not null && mapping.Population != population.Id)
        {
            throw new ArgumentException(
                $"The mapping is of population '{mapping.Population}', and the definition is of population '{population.Id}'.");
        }

        await using var only = await LockAsync(context, cancellationToken);
        var layer = await GetAsync(context, cancellationToken);
        var changed = new SemanticLayer
        {
            Model = new()
            {
                Entities = layer.Model.Entities,
                Populations = [.. layer.Model.Populations.Where(each => each.Id != population.Id), population],
            },
            EntityMappings = layer.EntityMappings,
            PopulationMappings = [.. layer.PopulationMappings.Where(each => each.Population != population.Id), .. Some(mapping)],
        };
        changed.Check();
        if (mapping is not null)
        {
            await mapping.CheckAgainstDatasetAsync(changed.Model, sql, context, cancellationToken);
        }

        await WriteAsync(
            [
                .. await KeepingAsync(SemanticObjectKind.Population, population.Id, SemanticDocument.Write(population), context, cancellationToken),
                .. mapping is null
                    ? await ForgettingAsync(SemanticObjectKind.PopulationMapping, population.Id, context, cancellationToken)
                    : await KeepingAsync(
                        SemanticObjectKind.PopulationMapping, population.Id, SemanticDocument.Write(mapping), context, cancellationToken),
            ],
            context,
            cancellationToken);
    }

    /// <summary>Gives an entity a mapping, in place of the one it has when it has one.</summary>
    /// <exception cref="ArgumentException">
    /// The mapping breaks a rule, or does not agree with its dataset as the database has it.
    /// </exception>
    /// <exception cref="InvalidOperationException">Another change to the semantic layer is under way, and did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task SaveAsync(EntityMapping mapping, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        await using var only = await LockAsync(context, cancellationToken);
        var layer = await GetAsync(context, cancellationToken);
        await mapping.CheckAgainstDatasetAsync(layer.Model, sql, context, cancellationToken);
        await KeepAsync(SemanticObjectKind.EntityMapping, mapping.Entity, SemanticDocument.Write(mapping), context, cancellationToken);
    }

    /// <summary>Gives a population a mapping, in place of the one it has when it has one.</summary>
    /// <exception cref="ArgumentException">
    /// The mapping breaks a rule, or does not agree with its dataset as the database has it.
    /// </exception>
    /// <exception cref="InvalidOperationException">Another change to the semantic layer is under way, and did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task SaveAsync(
        PopulationAggregateDatasetMapping mapping, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        await using var only = await LockAsync(context, cancellationToken);
        var layer = await GetAsync(context, cancellationToken);
        await mapping.CheckAgainstDatasetAsync(layer.Model, sql, context, cancellationToken);
        await KeepAsync(SemanticObjectKind.PopulationMapping, mapping.Population, SemanticDocument.Write(mapping), context, cancellationToken);
    }

    /// <summary>Removes an object. Its history stays, with an entry that says it was removed.</summary>
    /// <param name="kind">The kind of the object.</param>
    /// <param name="id">Its ID: for a mapping, that of what it maps.</param>
    /// <param name="context">Who is removing it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the removal.</param>
    /// <exception cref="ArgumentException">
    /// There is no such object, or the semantic layer would not hold together without it:
    /// something names it, or it has a mapping.
    /// </exception>
    /// <exception cref="InvalidOperationException">Another change to the semantic layer is under way, and did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task RemoveAsync(
        SemanticObjectKind kind, string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await using var only = await LockAsync(context, cancellationToken);
        var layer = await GetAsync(context, cancellationToken);
        var what = $"{Named(kind)} '{id}'";
        var without = kind switch
        {
            SemanticObjectKind.Entity => With(layer, model: new()
            {
                Entities = layer.Model.Entities.Where(each => each.Id != id).ToArray(),
                Populations = layer.Model.Populations,
            }),
            SemanticObjectKind.Population => With(layer, model: new()
            {
                Entities = layer.Model.Entities,
                Populations = layer.Model.Populations.Where(each => each.Id != id).ToArray(),
            }),
            SemanticObjectKind.EntityMapping => new SemanticLayer
            {
                Model = layer.Model,
                EntityMappings = layer.EntityMappings.Where(each => each.Entity != id).ToArray(),
                PopulationMappings = layer.PopulationMappings,
            },
            _ => new SemanticLayer
            {
                Model = layer.Model,
                EntityMappings = layer.EntityMappings,
                PopulationMappings = layer.PopulationMappings.Where(each => each.Population != id).ToArray(),
            },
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

        await WriteAsync(removal, context, cancellationToken);
    }

    /// <summary>
    /// Removes an entity or a population together with its mapping, when it has one, as one
    /// change. The history of each stays, with an entry that says it was removed.
    /// </summary>
    /// <param name="kind">Whether it is an entity or a population.</param>
    /// <param name="id">Its ID.</param>
    /// <param name="context">Who is removing it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the removal.</param>
    /// <exception cref="ArgumentException">
    /// The kind is that of a mapping, there is no such object, or the semantic layer would not
    /// hold together without it, because something else names it.
    /// </exception>
    /// <exception cref="InvalidOperationException">Another change to the semantic layer is under way, and did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task RemoveWithMappingAsync(
        SemanticObjectKind kind, string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        if (kind is not (SemanticObjectKind.Entity or SemanticObjectKind.Population))
        {
            throw new ArgumentException("Only an entity or a population is removed together with its mapping.");
        }

        await using var only = await LockAsync(context, cancellationToken);
        var layer = await GetAsync(context, cancellationToken);
        var what = $"{Named(kind)} '{id}'";
        var mappingKind = kind is SemanticObjectKind.Entity ? SemanticObjectKind.EntityMapping : SemanticObjectKind.PopulationMapping;
        var without = new SemanticLayer
        {
            Model = new()
            {
                Entities = layer.Model.Entities.Where(each => kind is not SemanticObjectKind.Entity || each.Id != id).ToArray(),
                Populations = layer.Model.Populations.Where(each => kind is not SemanticObjectKind.Population || each.Id != id).ToArray(),
            },
            EntityMappings = layer.EntityMappings.Where(each => kind is not SemanticObjectKind.Entity || each.Entity != id).ToArray(),
            PopulationMappings = layer.PopulationMappings
                .Where(each => kind is not SemanticObjectKind.Population || each.Population != id).ToArray(),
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

        await WriteAsync([.. removal, .. await ForgettingAsync(mappingKind, id, context, cancellationToken)], context, cancellationToken);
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

    /// <summary>The layer with another model, and the mappings it had.</summary>
    private static SemanticLayer With(SemanticLayer layer, SemanticModel model) =>
        new() { Model = model, EntityMappings = layer.EntityMappings, PopulationMappings = layer.PopulationMappings };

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

    /// <summary>A mapping when there is one, for a list that holds it or nothing.</summary>
    private static T[] Some<T>(T? mapping)
        where T : class => mapping is null ? [] : [mapping];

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

    private static string Named(SemanticObjectKind kind) => kind switch
    {
        SemanticObjectKind.Entity => "entity",
        SemanticObjectKind.Population => "population",
        SemanticObjectKind.EntityMapping => "mapping of entity",
        _ => "mapping of population",
    };

    private Task RequireAsync(SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(sql, [SemanticRegistry.Objects, SemanticRegistry.Revisions], context, cancellationToken);
}
