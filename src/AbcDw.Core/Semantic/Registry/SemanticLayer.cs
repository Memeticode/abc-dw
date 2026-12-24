namespace AbcDw.Semantic;

/// <summary>
/// Everything the semantic layer holds at one moment: the model, and the mapping of each
/// entity and of each population that has one.
/// </summary>
public sealed class SemanticLayer
{
    /// <summary>The entities and the populations.</summary>
    public SemanticModel Model { get; init; } = new();

    /// <summary>The mappings of entities, at most one for each.</summary>
    public IReadOnlyList<EntityMapping> EntityMappings { get; init; } = [];

    /// <summary>The mappings of populations, at most one for each.</summary>
    public IReadOnlyList<PopulationAggregateDatasetMapping> PopulationMappings { get; init; } = [];

    /// <summary>Checks the model, and every mapping against it, as far as can be told without the database.</summary>
    /// <exception cref="ArgumentException">
    /// The model breaks a rule of <see cref="SemanticModel.Check"/>, a mapping breaks one of its
    /// own, or an entity or a population has more than one mapping.
    /// </exception>
    public void Check()
    {
        Model.Check();
        foreach (var mapping in EntityMappings)
        {
            mapping.Check(Model);
        }

        foreach (var mapping in PopulationMappings)
        {
            mapping.Check(Model);
        }

        if (EntityMappings.GroupBy(mapping => mapping.Entity).FirstOrDefault(group => group.Count() > 1) is { } entity)
        {
            throw new ArgumentException($"Entity '{entity.Key}' has more than one mapping.");
        }

        if (PopulationMappings.GroupBy(mapping => mapping.Population).FirstOrDefault(group => group.Count() > 1) is { } population)
        {
            throw new ArgumentException($"Population '{population.Key}' has more than one mapping.");
        }
    }
}

/// <summary>The kinds of object the semantic layer keeps, each with a history of its own.</summary>
public enum SemanticObjectKind
{
    /// <summary>An <see cref="Semantic.Entity"/>, by its ID.</summary>
    Entity,

    /// <summary>A <see cref="Semantic.Population"/>, by its ID.</summary>
    Population,

    /// <summary>The <see cref="Semantic.EntityMapping"/> of an entity, by the entity's ID.</summary>
    EntityMapping,

    /// <summary>The <see cref="PopulationAggregateDatasetMapping"/> of a population, by the population's ID.</summary>
    PopulationMapping,
}

/// <summary>What was done to an object of the semantic layer.</summary>
public enum SemanticChange
{
    /// <summary>It was registered: there was none of its kind and ID.</summary>
    Registered,

    /// <summary>It was given another definition in place of the one it had.</summary>
    Changed,

    /// <summary>It was removed.</summary>
    Removed,
}

/// <summary>One entry in the history of an object of the semantic layer.</summary>
/// <param name="Kind">The kind of the object.</param>
/// <param name="Id">The ID of the object: for a mapping, that of what it maps.</param>
/// <param name="Revision">The number of the entry: 1 for the first, and one more each time.</param>
/// <param name="Change">What was done.</param>
/// <param name="Document">What the object said after it, as <see cref="SemanticDocument"/> writes it. Null when it was removed.</param>
/// <param name="ChangedAt">When.</param>
/// <param name="ChangedBy">Who did it, or null when that is not known.</param>
/// <param name="Comment">Why, in the words of who did it, or null when none were given.</param>
public sealed record SemanticRevision(
    SemanticObjectKind Kind,
    string Id,
    int Revision,
    SemanticChange Change,
    string? Document,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    string? Comment);
