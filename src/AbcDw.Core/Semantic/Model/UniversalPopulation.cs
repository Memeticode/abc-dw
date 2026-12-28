namespace AbcDw.Semantic;

/// <summary>
/// What an entity says of its universal population: the population of every one of its
/// things, which the entity has from the moment it is defined.
/// </summary>
/// <remarks>
/// <para>
/// It holds what is worth saying of all the things of the entity and of any part of them: the
/// segments they can be told apart by, and the attributes that are worked out for them
/// together. Every named population of the entity has these fields too, and adds its own. Such
/// a field is worked out over the members at hand each time it is asked: the same count is
/// the number of all calls when it is asked of the universal population, and the number of
/// hot leads when it is asked of the hot leads.
/// </para>
/// <para>
/// It is part of its entity: it has no ID and no condition, it is saved and removed with the
/// entity, and it is named by the entity, as a <see cref="PopulationRef"/> does. An entity that
/// says nothing here has its universal population all the same, with no fields.
/// </para>
/// <para>
/// It has no fields that lead to things. Those are a named population's own and are not
/// inherited.
/// </para>
/// </remarks>
public sealed class UniversalPopulation
{
    /// <summary>
    /// What the universal population is called where it is shown to people, such as
    /// <c>All Calls</c>. It is for showing only: nothing names the population by it.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>What the universal population is, in a few sentences.</summary>
    public string? Description { get; init; }

    /// <summary>What each thing of the entity has that every population of the entity can be told apart by.</summary>
    public IReadOnlyList<PopulationSegmentField> SegmentFields { get; init; } = [];

    /// <summary>What is known as a value about the things of the entity together, and about the members of each of its populations.</summary>
    public IReadOnlyList<PopulationAttributeField> AttributeFields { get; init; } = [];

    /// <summary>
    /// The IDs of the fields in the order they are shown in, which runs across segments and
    /// attributes. It is for showing only. A field it leaves out comes after those it lists:
    /// segments first, then attributes, each as its own list has them. Null when the fields
    /// are shown that way throughout.
    /// </summary>
    public IReadOnlyList<string>? FieldOrder { get; init; }

    /// <summary>Whether it says nothing at all, which is the same as the entity not stating it.</summary>
    public bool IsEmpty => Name is null && Description is null && SegmentFields.Count == 0 && AttributeFields.Count == 0;

    /// <summary>Checks what the entity says of its universal population, as far as that alone can tell.</summary>
    /// <param name="entityId">The ID of the entity it is part of, which messages name.</param>
    /// <exception cref="ArgumentException">
    /// The name or the description breaks a rule of <see cref="DefinitionRules"/>, a field
    /// breaks a rule of its own, two fields have the same ID, or the field order lists a field
    /// twice or something that is no field of it. Whether the expressions hold
    /// together is told against the model, by <see cref="SemanticModel.Check"/>.
    /// </exception>
    public void Check(string entityId)
    {
        var population = PopulationRef.Universal(entityId);
        DefinitionRules.CheckName(population.InWords, Name);
        DefinitionRules.CheckDescription(population.InWords, Description);

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in SegmentFields)
        {
            field.Check(population);
            CheckIsNew(ids, field.Id, entityId);
        }

        foreach (var field in AttributeFields)
        {
            field.Check(population);
            CheckIsNew(ids, field.Id, entityId);
        }

        DefinitionRules.CheckFieldOrder(population.InWords, FieldOrder, ids);
    }

    private static void CheckIsNew(HashSet<string> ids, string id, string entityId)
    {
        if (!ids.Add(id))
        {
            throw new ArgumentException(
                $"The universal population of entity '{entityId}' has more than one field with the ID '{id}'.");
        }
    }
}
