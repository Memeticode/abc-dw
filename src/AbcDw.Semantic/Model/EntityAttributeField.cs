namespace AbcDw.Semantic;

/// <summary>
/// Something that is known about each one of an entity, as a value: the date a sales order
/// was placed, the name of a customer, the tags of a product.
/// </summary>
/// <remarks>
/// The field says what the value is, with its <see cref="Kind"/> and its <see cref="Forms"/>.
/// Which column the value is read from is no part of it: that is for a mapping to say.
/// </remarks>
public sealed class EntityAttributeField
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

    /// <summary>The kind of the value.</summary>
    public required ValueKind Kind { get; init; }

    /// <summary>
    /// The forms the value is held in, the outermost first: none for one value, a list for a
    /// list of values, a list and a list for a list of lists.
    /// </summary>
    public IReadOnlyList<ValueForm> Forms { get; init; } = [];

    /// <summary>Whether the field holds one value: no list and no map.</summary>
    public bool IsSingle => Forms.Count == 0;

    /// <summary>Checks the field, as far as the field alone can tell.</summary>
    /// <param name="entityId">The ID of the entity the field is part of, which messages name.</param>
    /// <exception cref="ArgumentException">
    /// The ID, the name, or the description breaks a rule of <see cref="DefinitionRules"/>, or
    /// the kind or one of the forms does not exist.
    /// </exception>
    public void Check(string entityId)
    {
        DefinitionRules.CheckId($"a field of entity '{entityId}'", Id);
        var of = $"field '{Id}' of entity '{entityId}'";
        DefinitionRules.CheckName(of, Name);
        DefinitionRules.CheckDescription(of, Description);

        if (!Enum.IsDefined(Kind))
        {
            throw new ArgumentException($"Field '{Id}' of entity '{entityId}' has a kind of value that does not exist.");
        }

        if (Forms.Any(form => !Enum.IsDefined(form)))
        {
            throw new ArgumentException($"Field '{Id}' of entity '{entityId}' is held in a form that does not exist.");
        }
    }
}
