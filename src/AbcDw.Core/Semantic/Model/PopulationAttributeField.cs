namespace AbcDw.Semantic;

/// <summary>
/// Something that is known about a population as a whole, as a value: how many sales orders
/// there are, their total amount, the five largest amounts among them.
/// </summary>
/// <remarks>
/// It is one value for all the members together, not one for each, and it can be said again
/// for the members under each value of a <see cref="PopulationSegmentField"/>. The field says
/// what the value is, with its <see cref="Kind"/> and its <see cref="Forms"/>. A field with
/// an <see cref="Expression"/> is worked out from what the members have. A field with none
/// is read from a mapping, which is where anything too hard to say as an expression goes.
/// </remarks>
public sealed class PopulationAttributeField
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

    /// <summary>The kind of the value.</summary>
    public required ValueKind Kind { get; init; }

    /// <summary>
    /// The forms the value is held in, the outermost first: none for one value, a list for a
    /// list of values, a list and a list for a list of lists.
    /// </summary>
    public IReadOnlyList<ValueForm> Forms { get; init; } = [];

    /// <summary>Whether the field holds one value: no list and no map.</summary>
    public bool IsSingle => Forms.Count == 0;

    /// <summary>
    /// How the value is worked out from what the members have, such as the sum of their
    /// amounts. Null when it is not worked out but read from a mapping.
    /// </summary>
    /// <remarks>Whether it gives what the field says is told against the model, by <see cref="SemanticModel.Check"/>.</remarks>
    public Expression? Expression { get; init; }

    /// <summary>Checks the field, as far as the field alone can tell.</summary>
    /// <param name="population">The population that declares the field, which messages name.</param>
    /// <exception cref="ArgumentException">
    /// The ID, the name, or the description breaks a rule of <see cref="DefinitionRules"/>, or
    /// the kind or one of the forms does not exist.
    /// </exception>
    public void Check(PopulationRef population)
    {
        ArgumentNullException.ThrowIfNull(population);
        DefinitionRules.CheckId($"a field of {population.InWords}", Id);
        var of = $"field '{Id}' of {population.InWords}";
        DefinitionRules.CheckName(of, Name);
        DefinitionRules.CheckDescription(of, Description);

        if (!Enum.IsDefined(Kind))
        {
            throw new ArgumentException($"Field '{Id}' of {population.InWords} has a kind of value that does not exist.");
        }

        if (Forms.Any(form => !Enum.IsDefined(form)))
        {
            throw new ArgumentException($"Field '{Id}' of {population.InWords} is held in a form that does not exist.");
        }
    }
}
