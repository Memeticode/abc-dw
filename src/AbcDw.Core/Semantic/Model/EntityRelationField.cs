namespace AbcDw.Semantic;

/// <summary>
/// Something that is known about each entity of a population, as one entity of a population:
/// the customer of a sales order, the product of a stock position.
/// </summary>
/// <remarks>
/// <para>
/// The field leads to exactly one entity of the other population. That is what lets an
/// expression follow it to that one's fields, as in the country of the customer of a sales
/// order, without ever counting a sales order twice.
/// </para>
/// <para>
/// The other side, the sales orders of a customer, is many entities and so is no relation
/// field: it is an <see cref="EntityPopulationField"/> of the customer, which names this field.
/// </para>
/// </remarks>
public sealed class EntityRelationField
{
    /// <summary>
    /// A stable ID, by which expressions and mappings name the field. No other field of the
    /// entity has it. It follows <see cref="DefinitionRules.IdPattern"/>.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>What the field is called where it is shown to people, when that is not its ID.</summary>
    public string? Name { get; init; }

    /// <summary>What the field means, in a few sentences.</summary>
    public string? Description { get; init; }

    /// <summary>The name to show for the field: its <see cref="Name"/>, or its ID when it has none.</summary>
    public string Label => Name ?? Id;

    /// <summary>
    /// The singular ID of the population the field leads to one entity of, such as
    /// <c>customer</c>. It can be the population the field is part of, as with the manager of
    /// an employee.
    /// </summary>
    public required string Target { get; init; }

    /// <summary>Checks the field, as far as the field alone can tell.</summary>
    /// <param name="entityId">The ID of the entity the field is part of, which messages name.</param>
    /// <exception cref="ArgumentException">
    /// The ID, the name, or the description breaks a rule of <see cref="DefinitionRules"/>, or
    /// what the field leads to is not named by an ID. Whether a population has that singular
    /// ID is not checked here.
    /// </exception>
    public void Check(string entityId)
    {
        DefinitionRules.CheckId($"a field of entity '{entityId}'", Id);
        var of = $"field '{Id}' of entity '{entityId}'";
        DefinitionRules.CheckName(of, Name);
        DefinitionRules.CheckDescription(of, Description);
        DefinitionRules.CheckId($"the entity that {of} leads to", Target);
    }
}
