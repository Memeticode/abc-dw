namespace AbcDw.Semantic;

/// <summary>
/// Something that is known about a population as a whole, as a thing or as several: the top
/// salesperson among the salespeople, or the top five.
/// </summary>
/// <remarks>
/// It is to a population what an <see cref="EntityRelationField"/> is to one of an entity,
/// with one difference: it can hold several of the entity it leads to, in the
/// <see cref="Forms"/> a <see cref="PopulationAttributeField"/> holds values in. With no form
/// it leads to one, and with a list to several in an order.
/// </remarks>
public sealed class PopulationRelationField
{
    /// <summary>
    /// A stable ID, by which queries, expressions, and mappings name the field. No other field
    /// of the population has it. It follows <see cref="DefinitionRules.IdPattern"/>.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>What the field is called where it is shown to people, when that is not its ID.</summary>
    public string? Name { get; init; }

    /// <summary>What the field means, in a few sentences.</summary>
    public string? Description { get; init; }

    /// <summary>The name to show for the field: its <see cref="Name"/>, or its ID when it has none.</summary>
    public string Label => Name ?? Id;

    /// <summary>
    /// The ID of the entity the field leads to. It can be the entity the population is
    /// comprised of, as with the top salesperson among the salespeople.
    /// </summary>
    public required string Target { get; init; }

    /// <summary>
    /// The forms the things are held in, the outermost first: none for one of the entity, a
    /// list for several in an order.
    /// </summary>
    public IReadOnlyList<ValueForm> Forms { get; init; } = [];

    /// <summary>Whether the field leads to one of the entity: no list and no map.</summary>
    public bool IsSingle => Forms.Count == 0;

    /// <summary>Checks the field, as far as the field alone can tell.</summary>
    /// <param name="population">The population that declares the field, which messages name.</param>
    /// <exception cref="ArgumentException">
    /// The ID, the name, or the description breaks a rule of <see cref="DefinitionRules"/>,
    /// what the field leads to is not named by an ID, or one of the forms does not exist.
    /// Whether an entity has that ID is not checked here.
    /// </exception>
    public void Check(PopulationRef population)
    {
        ArgumentNullException.ThrowIfNull(population);
        DefinitionRules.CheckId($"a field of {population.InWords}", Id);
        var of = $"field '{Id}' of {population.InWords}";
        DefinitionRules.CheckName(of, Name);
        DefinitionRules.CheckDescription(of, Description);
        DefinitionRules.CheckId($"the entity that {of} leads to", Target);

        if (Forms.Any(form => !Enum.IsDefined(form)))
        {
            throw new ArgumentException($"Field '{Id}' of {population.InWords} is held in a form that does not exist.");
        }
    }
}
