namespace AbcDw.Semantic;

/// <summary>
/// The population of an entity as the model has it at one moment: the entity whose things it
/// is made of, and every field the entity says of all of them together.
/// </summary>
/// <remarks>
/// It is worked out from the definitions by <see cref="SemanticModel.ResolvePopulation"/> and
/// is never saved, so a change to a definition shows the next time it is worked out. A field
/// is worked out over whichever of the entity's things it is asked of: a count that is
/// declared for all calls is, asked of the hot ones, the number of those.
/// </remarks>
public sealed class ResolvedPopulation
{
    internal ResolvedPopulation(Entity entity)
    {
        var said = entity.UniversalPopulation;
        Entity = entity;
        Reference = PopulationRef.Universal(entity.Id);
        Label = said?.Name ?? entity.Label;
        SegmentFields = [.. (said?.SegmentFields ?? []).Select(field => new ResolvedField<PopulationSegmentField>(field, Reference, field.Expression is not null))];
        AttributeFields = [.. (said?.AttributeFields ?? []).Select(field => new ResolvedField<PopulationAttributeField>(field, Reference, field.Expression is not null))];
    }

    /// <summary>The reference that names the population.</summary>
    public PopulationRef Reference { get; }

    /// <summary>The entity whose things the population is made of.</summary>
    public Entity Entity { get; }

    /// <summary>The name to show for the population. Where the entity gives it none, it is the name of the entity.</summary>
    public string Label { get; }

    /// <summary>The segments, in the order they were declared.</summary>
    public IReadOnlyList<ResolvedField<PopulationSegmentField>> SegmentFields { get; }

    /// <summary>The attributes, in the order they were declared.</summary>
    public IReadOnlyList<ResolvedField<PopulationAttributeField>> AttributeFields { get; }

    /// <summary>The segment with an ID, or null when the population has none.</summary>
    public ResolvedField<PopulationSegmentField>? FindSegment(string id) =>
        SegmentFields.FirstOrDefault(each => each.Field.Id == id);

    /// <summary>The attribute with an ID, or null when the population has none.</summary>
    public ResolvedField<PopulationAttributeField>? FindAttribute(string id) =>
        AttributeFields.FirstOrDefault(each => each.Field.Id == id);
}

/// <summary>A field of a population, with where it comes from.</summary>
/// <typeparam name="TField">The kind of field: a segment or an attribute.</typeparam>
/// <param name="Field">The field, as it was declared.</param>
/// <param name="DeclaredBy">The population that declares it: the universal population of its entity.</param>
/// <param name="IsWorkedOut">
/// Whether the field has an expression that works it out. A field with none is described all
/// the same, and has nothing to be read from. That a field is worked out says how it is
/// meant, not that a database can supply it.
/// </param>
public sealed record ResolvedField<TField>(TField Field, PopulationRef DeclaredBy, bool IsWorkedOut)
    where TField : class;
