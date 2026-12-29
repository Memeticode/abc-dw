namespace AbcDw.Semantic;

/// <summary>
/// Names one population: every thing of an entity, taken together.
/// </summary>
/// <remarks>
/// Every entity has exactly one population, its universal population, which holds every one
/// of its things. It is there from the moment the entity is defined and goes when the entity
/// goes. It has no ID of its own, so it is named by its entity:
/// <c>{"universalOf": "call"}</c>. Some of an entity's things are no population of their own:
/// they are said by a condition where they are meant, as the filter of a field, of a node of
/// a query, or of a measure.
/// </remarks>
public sealed record PopulationRef
{
    /// <summary>The ID of the entity whose universal population is meant.</summary>
    public string? UniversalOf { get; init; }

    /// <summary>The reference to the universal population of an entity.</summary>
    public static PopulationRef Universal(string entityId) => new() { UniversalOf = entityId };

    /// <summary>What it names, as a message says it: <c>the universal population of entity 'call'</c>.</summary>
    public string InWords => $"the universal population of entity '{UniversalOf}'";

    /// <summary>Checks that the reference names an entity by an ID.</summary>
    /// <exception cref="ArgumentException">
    /// It names nothing, or names what cannot be an ID. Whether the model has the entity it
    /// names is told by <see cref="SemanticModel.ResolvePopulation"/>.
    /// </exception>
    public void Check()
    {
        if (UniversalOf is not { } entity)
        {
            throw new ArgumentException("A reference to a population names nothing. It says universalOf with the ID of an entity.");
        }

        DefinitionRules.CheckId("the entity whose universal population a reference names", entity);
    }
}
