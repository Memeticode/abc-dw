namespace AbcDw.Semantic;

/// <summary>
/// A population as the model has it at one moment: the entity whose things it is made of,
/// which of them are members, and every field it has, its own and the ones it inherits, each
/// with the population that declares it.
/// </summary>
/// <remarks>
/// <para>
/// It is worked out from the definitions by <see cref="SemanticModel.ResolvePopulation"/> and
/// is never saved, so a change to a definition shows the next time it is worked out. The
/// universal population of an entity has the fields its entity says of it. A named population
/// has those first, and then its own, each in the order they were declared. Its fields that
/// lead to things are its own alone.
/// </para>
/// <para>
/// An inherited field is the field itself, not a copy with a value of its own. It is worked
/// out over the members of the population it is asked of: a count that is declared for all
/// calls is, asked of the hot leads, the number of hot leads.
/// </para>
/// </remarks>
public sealed class ResolvedPopulation
{
    internal ResolvedPopulation(Entity entity, Population? named)
    {
        var universal = PopulationRef.Universal(entity.Id);
        var said = entity.UniversalPopulation;
        var inherits = named is not null;

        Entity = entity;
        Reference = named is null ? universal : PopulationRef.Named(named.Id);
        Label = named is null ? said?.Name ?? entity.Label : named.Label;
        Condition = named?.Condition;
        SegmentFields =
        [
            .. (said?.SegmentFields ?? []).Select(field =>
                new ResolvedField<PopulationSegmentField>(field, universal, inherits, field.Expression is not null)),
            .. (named?.SegmentFields ?? []).Select(field =>
                new ResolvedField<PopulationSegmentField>(field, Reference, IsInherited: false, field.Expression is not null)),
        ];
        AttributeFields =
        [
            .. (said?.AttributeFields ?? []).Select(field =>
                new ResolvedField<PopulationAttributeField>(field, universal, inherits, field.Expression is not null)),
            .. (named?.AttributeFields ?? []).Select(field =>
                new ResolvedField<PopulationAttributeField>(field, Reference, IsInherited: false, field.Expression is not null)),
        ];
        RelationFields =
        [
            .. (named?.RelationFields ?? []).Select(field =>
                new ResolvedField<PopulationRelationField>(field, Reference, IsInherited: false, IsWorkedOut: false)),
        ];
    }

    /// <summary>The reference that names the population.</summary>
    public PopulationRef Reference { get; }

    /// <summary>The entity whose things the population is made of.</summary>
    public Entity Entity { get; }

    /// <summary>
    /// The name to show for the population. For a universal population that has none, it is
    /// the name of its entity.
    /// </summary>
    public string Label { get; }

    /// <summary>
    /// Which of the entity's things are members: an expression that is true or false for each
    /// one. Null when all of them are, which is so for every universal population and for a
    /// named population with no condition.
    /// </summary>
    public Expression? Condition { get; }

    /// <summary>The segments, inherited ones first.</summary>
    public IReadOnlyList<ResolvedField<PopulationSegmentField>> SegmentFields { get; }

    /// <summary>The attributes, inherited ones first.</summary>
    public IReadOnlyList<ResolvedField<PopulationAttributeField>> AttributeFields { get; }

    /// <summary>The fields that lead to things. A named population's own: none is inherited, and a universal population has none.</summary>
    public IReadOnlyList<ResolvedField<PopulationRelationField>> RelationFields { get; }

    /// <summary>The segment with an ID, or null when the population has none.</summary>
    public ResolvedField<PopulationSegmentField>? FindSegment(string id) =>
        SegmentFields.FirstOrDefault(each => each.Field.Id == id);

    /// <summary>The attribute with an ID, or null when the population has none.</summary>
    public ResolvedField<PopulationAttributeField>? FindAttribute(string id) =>
        AttributeFields.FirstOrDefault(each => each.Field.Id == id);

    /// <summary>The field that leads to things with an ID, or null when the population has none.</summary>
    public ResolvedField<PopulationRelationField>? FindRelation(string id) =>
        RelationFields.FirstOrDefault(each => each.Field.Id == id);
}

/// <summary>A field of a population, with where it comes from.</summary>
/// <typeparam name="TField">The kind of field: a segment, an attribute, or one that leads to things.</typeparam>
/// <param name="Field">The field, as it was declared.</param>
/// <param name="DeclaredBy">The population that declares it: the one asked about, or the universal population of its entity.</param>
/// <param name="IsInherited">Whether the population asked about has it from the universal population of its entity, and did not declare it itself.</param>
/// <param name="IsWorkedOut">
/// Whether the field has an expression that works it out. A field with none is described all
/// the same, and has to be read from a mapping. That a field is worked out says how it is
/// meant, not that a database can supply it.
/// </param>
public sealed record ResolvedField<TField>(TField Field, PopulationRef DeclaredBy, bool IsInherited, bool IsWorkedOut)
    where TField : class;
