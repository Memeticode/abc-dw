namespace AbcDw.Semantic;

/// <summary>
/// A set of the things of one entity, taken together: the sales orders, the open sales
/// orders, the salespeople.
/// </summary>
/// <remarks>
/// <para>
/// An entity says what is known about one thing. A population says what is known about many
/// of them at once: what they come to together, with its attribute and relation fields, and
/// what they can be told apart by, with its segment fields. Each member still has every field
/// of the entity.
/// </para>
/// <para>
/// Which of the entity's things are members is said by its <see cref="Condition"/>: with
/// none, all of them are. Where anything is read from is no part of it: a population can be
/// defined before anything is mapped.
/// </para>
/// </remarks>
public sealed class Population
{
    /// <summary>
    /// A stable ID, by which fields, queries, and mappings name the population. It follows
    /// <see cref="DefinitionRules.IdPattern"/>.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// What the population is called where it is shown to people, when that is not its ID,
    /// such as <c>Open Sales Orders</c>.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>What the population is, and which things are in it, in a few sentences.</summary>
    public string? Description { get; init; }

    /// <summary>The name to show for the population: its <see cref="Name"/>, or its ID when it has none.</summary>
    public string Label => Name ?? Id;

    /// <summary>The ID of the entity whose things the population is comprised of.</summary>
    public required string ComprisedOf { get; init; }

    /// <summary>
    /// Which of the entity's things are members: an expression that is true or false for each
    /// one, such as the status being open. Null when all of them are members.
    /// </summary>
    /// <remarks>Whether it holds together is told against the model, by <see cref="SemanticModel.Check"/>.</remarks>
    public Expression? Condition { get; init; }

    /// <summary>What each member has that the population can be told apart by.</summary>
    public IReadOnlyList<PopulationSegmentField> SegmentFields { get; init; } = [];

    /// <summary>What is known about the population as a whole, as a value.</summary>
    public IReadOnlyList<PopulationAttributeField> AttributeFields { get; init; } = [];

    /// <summary>What is known about the population as a whole, as a thing or as several.</summary>
    public IReadOnlyList<PopulationRelationField> RelationFields { get; init; } = [];

    /// <summary>Checks the population, as far as the population alone can tell.</summary>
    /// <exception cref="ArgumentException">
    /// The ID, the name, or the description breaks a rule of <see cref="DefinitionRules"/>,
    /// the entity it is comprised of is not named by an ID, a field breaks a rule of its own,
    /// or two fields have the same ID. Whether the entities it names exist is not checked
    /// here: that takes the model as a whole.
    /// </exception>
    public void Check()
    {
        DefinitionRules.CheckId("a population", Id);
        var of = $"population '{Id}'";
        DefinitionRules.CheckName(of, Name);
        DefinitionRules.CheckDescription(of, Description);
        DefinitionRules.CheckId($"the entity that {of} is comprised of", ComprisedOf);

        var population = PopulationRef.Named(Id);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in SegmentFields)
        {
            field.Check(population);
            CheckIsNew(ids, field.Id);
        }

        foreach (var field in AttributeFields)
        {
            field.Check(population);
            CheckIsNew(ids, field.Id);
        }

        foreach (var field in RelationFields)
        {
            field.Check(population);
            CheckIsNew(ids, field.Id);
        }
    }

    private void CheckIsNew(HashSet<string> ids, string id)
    {
        if (!ids.Add(id))
        {
            throw new ArgumentException($"Population '{Id}' has more than one field with the ID '{id}'.");
        }
    }
}
