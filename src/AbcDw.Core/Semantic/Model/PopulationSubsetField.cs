namespace AbcDw.Semantic;

/// <summary>
/// Some of the members of a population, said once so that it can be asked wherever the
/// members are: the open orders among the sales orders.
/// </summary>
/// <remarks>
/// <para>
/// A subset is a field of its population and nothing more: it has no record, no mapping, and
/// no fields of its own. Its <see cref="Expression"/> starts from the members at hand and
/// takes some of them, as <c>members().where(is-open)</c> does, so it is taken of whichever
/// members it is asked of: of all the sales orders it is every open order, of the orders of a
/// customer it is that customer's open orders, and of the orders a row has it is the open
/// ones among those. It never brings back a member that was left out before it.
/// </para>
/// <para>
/// It is written after what gives the members, as an attribute is: <c>members().open-orders</c>,
/// <c>orders.open-orders.total-amount</c>. What the population says of all its members is
/// then said of the subset, worked out over those members alone.
/// </para>
/// </remarks>
public sealed class PopulationSubsetField
{
    /// <summary>
    /// A stable ID, by which expressions name the field. No other field of the population has
    /// it, whether a segment, an attribute, or another subset. It follows
    /// <see cref="DefinitionRules.IdPattern"/>.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>What the field is called where it is shown to people, when that is not its ID.</summary>
    public string? Name { get; init; }

    /// <summary>What the field means, in a few sentences.</summary>
    public string? Description { get; init; }

    /// <summary>The name to show for the field: its <see cref="Name"/>, or its ID when it has none.</summary>
    public string Label => Name ?? Id;

    /// <summary>
    /// The plural ID of the population whose entities the subset holds, such as
    /// <c>sales-orders</c>. For now that is the population that declares it: a subset is some
    /// of its own members.
    /// </summary>
    public required string Target { get; init; }

    /// <summary>
    /// Which of the members at hand it holds: an expression that gives many entities of the
    /// population, such as <c>members().where(is-open)</c>.
    /// </summary>
    /// <remarks>Whether it gives that is told against the model, by <see cref="SemanticModel.Check"/>.</remarks>
    public required Expression Expression { get; init; }

    /// <summary>Checks the field, as far as the field alone can tell.</summary>
    /// <param name="population">The population that declares the field, which messages name.</param>
    /// <exception cref="ArgumentException">
    /// The ID, the name, or the description breaks a rule of <see cref="DefinitionRules"/>, the
    /// population it holds entities of is not named by an ID, or is another than the one that
    /// declares it.
    /// </exception>
    public void Check(PopulationRef population)
    {
        ArgumentNullException.ThrowIfNull(population);
        DefinitionRules.CheckId($"a field of {population.InWords}", Id);
        var of = $"field '{Id}' of {population.InWords}";
        DefinitionRules.CheckName(of, Name);
        DefinitionRules.CheckDescription(of, Description);
        DefinitionRules.CheckId($"the population that {of} holds entities of", Target);

        if (Target != population.Population)
        {
            throw new ArgumentException(
                $"Field '{Id}' of {population.InWords} holds entities of population '{Target}'. A subset is some of the " +
                "members of its own population, for now.");
        }
    }
}
