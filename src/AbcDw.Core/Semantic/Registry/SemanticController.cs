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
/// </remarks>
public sealed class SemanticController(ISqlDbController sql)
{
    /// <summary>The schema the semantic layer is kept in, for the database to be set up with.</summary>
    public static AbcDwSchema OwnSchema { get; } = new(
        SemanticRegistry.Schema,
        AbcDwSchemaGroup.Catalog,
        "The semantic layer: its entities, its populations, and their mappings to datasets, each with every revision of it.");

    /// <summary>The tables the semantic layer is kept in, for the database to be set up with.</summary>
    public static IReadOnlyList<SqlTable> OwnTables => SemanticRegistry.Tables;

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
    /// <exception cref="ArgumentException">The semantic layer would not hold together with it.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task SaveAsync(Entity entity, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var layer = await GetAsync(context, cancellationToken);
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
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task SaveAsync(Population population, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(population);
        var layer = await GetAsync(context, cancellationToken);
        var changed = With(layer, model: new()
        {
            Entities = layer.Model.Entities,
            Populations = [.. layer.Model.Populations.Where(each => each.Id != population.Id), population],
        });
        changed.Check();
        await KeepAsync(SemanticObjectKind.Population, population.Id, SemanticDocument.Write(population), context, cancellationToken);
    }

    /// <summary>Gives an entity a mapping, in place of the one it has when it has one.</summary>
    /// <exception cref="ArgumentException">
    /// The mapping breaks a rule, or does not agree with its dataset as the database has it.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task SaveAsync(EntityMapping mapping, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        var layer = await GetAsync(context, cancellationToken);
        await mapping.CheckAgainstDatasetAsync(layer.Model, sql, context, cancellationToken);
        await KeepAsync(SemanticObjectKind.EntityMapping, mapping.Entity, SemanticDocument.Write(mapping), context, cancellationToken);
    }

    /// <summary>Gives a population a mapping, in place of the one it has when it has one.</summary>
    /// <exception cref="ArgumentException">
    /// The mapping breaks a rule, or does not agree with its dataset as the database has it.
    /// </exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task SaveAsync(
        PopulationAggregateDatasetMapping mapping, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mapping);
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
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the semantic layer are missing.</exception>
    public async Task RemoveAsync(
        SemanticObjectKind kind, string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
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

        var revisions = await GetRevisionsAsync(kind, id, context, cancellationToken);
        if (revisions.FirstOrDefault() is not { Change: not SemanticChange.Removed } latest)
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

        var removal = new SemanticRevision(
            kind, id, latest.Revision + 1, SemanticChange.Removed, null, DateTimeOffset.UtcNow, context?.User, context?.Comment);
        await sql.ExecuteAsync(
            new BatchCommand([SemanticRegistry.Forget(kind, id), SemanticRegistry.Record(removal)]), context, cancellationToken);
    }

    /// <summary>The layer with another model, and the mappings it had.</summary>
    private static SemanticLayer With(SemanticLayer layer, SemanticModel model) =>
        new() { Model = model, EntityMappings = layer.EntityMappings, PopulationMappings = layer.PopulationMappings };

    /// <summary>Keeps what an object says now and records it as the next entry of its history, unless it says that already.</summary>
    private async Task KeepAsync(
        SemanticObjectKind kind, string id, string document, SqlContext? context, CancellationToken cancellationToken)
    {
        var latest = (await GetRevisionsAsync(kind, id, context, cancellationToken)).FirstOrDefault();
        var isThere = latest is { Change: not SemanticChange.Removed };
        if (isThere && latest!.Document == document)
        {
            return;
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
        await sql.ExecuteAsync(
            new BatchCommand([SemanticRegistry.Keep(revision), SemanticRegistry.Record(revision)]), context, cancellationToken);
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
