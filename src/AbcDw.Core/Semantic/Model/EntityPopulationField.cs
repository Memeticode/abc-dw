namespace AbcDw.Semantic;

/// <summary>
/// Something that is known about each entity of a population, as many entities of a
/// population: the sales orders of a customer, the lines of a sales order, the open orders of
/// a customer.
/// </summary>
/// <remarks>
/// <para>
/// The field is the other side of an <see cref="EntityRelationField"/>: the sales orders of a
/// customer are the sales orders whose customer it is. So it states nothing new and is never
/// mapped. It names the population whose entities it leads to and the relation field of
/// theirs that leads back, and can say which of them it leads to, with a <see cref="Filter"/>:
/// the open orders of a customer are its orders whose status is open.
/// </para>
/// <para>
/// What it leads to is many entities, so an expression cannot follow it to one of their fields.
/// It can only take something that is said of all of them together, such as their count or
/// their total amount, which is one value again.
/// </para>
/// </remarks>
public sealed class EntityPopulationField
{
    /// <summary>
    /// A stable ID, by which expressions name the field. No other field of the entity has it.
    /// It follows <see cref="DefinitionRules.IdPattern"/>.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>What the field is called where it is shown to people, when that is not its ID.</summary>
    public string? Name { get; init; }

    /// <summary>What the field means, in a few sentences.</summary>
    public string? Description { get; init; }

    /// <summary>The name to show for the field: its <see cref="Name"/>, or its ID when it has none.</summary>
    public string Label => Name ?? Id;

    /// <summary>The plural ID of the population whose entities the field leads to, such as <c>sales_orders</c>.</summary>
    public required string Target { get; init; }

    /// <summary>
    /// The ID of the relation field that leads back: an entity field of the population the
    /// field leads to, which says for each of its entities which one of these it belongs to.
    /// </summary>
    public required string Relation { get; init; }

    /// <summary>
    /// Which of the entities that lead back the field leads to: an expression about one of them
    /// that is true or false, such as its status being open. Null when it leads to all of them.
    /// </summary>
    /// <remarks>Whether it holds together is told against the model, by <see cref="SemanticModel.Check"/>.</remarks>
    public Expression? Filter { get; init; }

    /// <summary>Checks the field, as far as the field alone can tell.</summary>
    /// <param name="entityId">The ID of the entity the field is part of, which messages name.</param>
    /// <exception cref="ArgumentException">
    /// The ID, the name, or the description breaks a rule of <see cref="DefinitionRules"/>, or
    /// the population or the relation field is not named by an ID. Whether there is such a
    /// population, whether that relation field leads back here, and whether the filter can be
    /// read is not checked here.
    /// </exception>
    public void Check(string entityId)
    {
        DefinitionRules.CheckId($"a field of entity '{entityId}'", Id);
        var of = $"field '{Id}' of entity '{entityId}'";
        DefinitionRules.CheckName(of, Name);
        DefinitionRules.CheckDescription(of, Description);
        DefinitionRules.CheckId($"the population that {of} leads to", Target);
        DefinitionRules.CheckId($"the relation field that leads back to {of}", Relation);
    }
}
