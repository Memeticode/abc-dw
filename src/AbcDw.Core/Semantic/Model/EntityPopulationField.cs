namespace AbcDw.Semantic;

/// <summary>
/// Something that is known about each entity of a population, as many entities of a
/// population: the sales orders of a customer, the lines of a sales order, the open orders of
/// a customer.
/// </summary>
/// <remarks>
/// <para>
/// The field has one source, and says which. With a <see cref="Relation"/> it is the other
/// side of an <see cref="EntityRelationField"/>: the sales orders of a customer are the sales
/// orders whose customer it is. So it states nothing new and is never mapped. It names the
/// population whose entities it leads to and the relation field of theirs that leads back,
/// and leads to every one of them.
/// </para>
/// <para>
/// With an <see cref="Expression"/> it is worked out from another field of the entity that
/// leads to many, and leads to all or some of what that one leads to: the open orders of a
/// customer as <c>orders.open-orders</c>, the subset the sales orders say of themselves
/// taken of this customer's orders, or as <c>orders.where(is-open)</c>. It then has no
/// relation field of its own: the expression says all of it.
/// </para>
/// <para>
/// What it leads to is many entities, so an expression cannot follow it to one of their fields.
/// It can take something that is said of all of them together, such as their total amount,
/// some of them, as a subset of their population says or a condition does, or what an
/// operation makes of them, such as their count: <c>orders.total-amount</c>,
/// <c>orders.open-orders</c>, <c>orders.where(is-open).count()</c>.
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
    /// Null when an <see cref="Expression"/> says which entities the field leads to.
    /// </summary>
    public string? Relation { get; init; }

    /// <summary>
    /// The entities the field leads to, worked out from another field of the entity that
    /// leads to many: an expression about one entity that gives many entities of
    /// <see cref="Target"/>, such as <c>orders.open-orders</c> or <c>orders.where(is-open)</c>.
    /// Null when a <see cref="Relation"/> leads back.
    /// </summary>
    /// <remarks>Whether it gives that is told against the model, by <see cref="SemanticModel.Check"/>.</remarks>
    public Expression? Expression { get; init; }

    /// <summary>Checks the field, as far as the field alone can tell.</summary>
    /// <param name="entityId">The ID of the entity the field is part of, which messages name.</param>
    /// <exception cref="ArgumentException">
    /// The ID, the name, or the description breaks a rule of <see cref="DefinitionRules"/>, the
    /// population or the relation field is not named by an ID, or the field says neither a
    /// relation field nor an expression or says both. Whether there is such a population,
    /// whether that relation field leads back here, and whether the expression can be read is
    /// not checked here.
    /// </exception>
    public void Check(string entityId)
    {
        DefinitionRules.CheckId($"a field of entity '{entityId}'", Id);
        var of = $"field '{Id}' of entity '{entityId}'";
        DefinitionRules.CheckName(of, Name);
        DefinitionRules.CheckDescription(of, Description);
        DefinitionRules.CheckId($"the population that {of} leads to", Target);

        if ((Relation is null) == (Expression is null))
        {
            throw new ArgumentException(
                $"Field '{Id}' of entity '{entityId}' must say where the entities it leads to come from: either the relation " +
                "field that leads back to it or an expression, and not both.");
        }

        if (Relation is { } relation)
        {
            DefinitionRules.CheckId($"the relation field that leads back to {of}", relation);
        }
    }
}
