namespace AbcDw.Semantic;

/// <summary>
/// Names one population: the universal population of an entity, or a population that was
/// defined under an ID of its own.
/// </summary>
/// <remarks>
/// <para>
/// Every entity has exactly one universal population, which holds every one of its things. It
/// is there from the moment the entity is defined and goes when the entity goes. It has no ID
/// of its own, so it is named by its entity: <c>{"universalOf": "call"}</c>. A population that
/// was defined is named by its ID: <c>{"population": "hot-leads"}</c>. A reference says
/// exactly one of the two.
/// </para>
/// <para>
/// The two are told apart by how they are named, never by what they hold. A named population
/// with no condition has the same members as the universal population of its entity and is
/// another population still, with fields and a mapping of its own.
/// </para>
/// </remarks>
public sealed record PopulationRef
{
    /// <summary>The ID of the entity whose universal population is meant. Null when a named population is meant.</summary>
    public string? UniversalOf { get; init; }

    /// <summary>The ID of the named population that is meant. Null when a universal population is meant.</summary>
    public string? Population { get; init; }

    /// <summary>The reference to the universal population of an entity.</summary>
    public static PopulationRef Universal(string entityId) => new() { UniversalOf = entityId };

    /// <summary>The reference to a named population.</summary>
    public static PopulationRef Named(string populationId) => new() { Population = populationId };

    /// <summary>Whether it names a universal population.</summary>
    public bool IsUniversal => UniversalOf is not null;

    /// <summary>
    /// What it names, as a message says it: <c>the universal population of entity 'call'</c>
    /// or <c>population 'hot-leads'</c>.
    /// </summary>
    public string InWords => UniversalOf is { } entity ? $"the universal population of entity '{entity}'" : $"population '{Population}'";

    /// <summary>Checks that the reference says one of the two, by an ID.</summary>
    /// <exception cref="ArgumentException">
    /// It names nothing, names both a universal population and a named one, or names what
    /// cannot be an ID. Whether the model has what it names is told by
    /// <see cref="SemanticModel.ResolvePopulation"/>.
    /// </exception>
    public void Check()
    {
        if (UniversalOf is null && Population is null)
        {
            throw new ArgumentException(
                "A reference to a population names nothing. It says universalOf with the ID of an entity, or population " +
                "with the ID of a population.");
        }

        if (UniversalOf is not null && Population is not null)
        {
            throw new ArgumentException(
                $"A reference to a population names both the universal population of entity '{UniversalOf}' and population " +
                $"'{Population}'. It says one of the two.");
        }

        if (UniversalOf is { } entity)
        {
            DefinitionRules.CheckId("the entity whose universal population a reference names", entity);
        }
        else
        {
            DefinitionRules.CheckId("the population a reference names", Population!);
        }
    }
}
