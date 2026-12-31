namespace AbcDw.Semantic;

/// <summary>
/// Entities of one kind that the business keeps track of, taken together: the customers, the
/// sales orders, the products. One of them is an entity, with an identity of its own.
/// </summary>
/// <remarks>
/// <para>
/// A population goes by two IDs. Its <see cref="PluralId"/> names all of them, as in
/// <c>sales_orders</c>: it is what the population is addressed by, what a query asks, and what
/// a field that leads to many of them names. Its <see cref="SingularId"/> names one of them,
/// as in <c>sales_order</c>: it is what a field that leads to one of them names. Both are
/// given once and stay.
/// </para>
/// <para>
/// A population says what is known about one of its entities, with its entity fields, and how
/// one is told from another, with its key fields. An entity field is one of three things. An
/// <see cref="EntityAttributeField"/> is a value, an <see cref="EntityRelationField"/> leads to
/// one entity of a population, and an <see cref="EntityPopulationField"/> leads to many. The
/// entity fields share their IDs: no two have the same one, whatever they are.
/// </para>
/// <para>
/// It also says what is known about all of them together, with its population fields: the
/// segments they can be told apart by, the subsets that hold some of them, and the attributes
/// that are worked out for them together. Such a field is worked out over the members at hand
/// each time it is asked: the same count is the number of all calls when it is asked of all
/// of them, the number of hot calls when it is asked of those, and the number of a person's
/// calls when it is asked of the calls a person leads to. Those fields are of all and not of
/// one, so they do not share their IDs with the entity fields: a segment <c>status</c> can be
/// drawn from the field <c>status</c>.
/// </para>
/// <para>
/// Where the entities are read from is no part of it: that is for a mapping to say, and a
/// population can be defined before anything is mapped. Some of its entities are no
/// population of their own: they are a subset, a field of this one, or are said by a
/// condition where they are meant, as what an expression takes of them with <c>where</c>,
/// or the filter of a node of a query or of a measure.
/// </para>
/// </remarks>
public sealed record Population
{
    /// <summary>
    /// The stable ID of one of them, such as <c>sales_order</c>, by which a field that leads to
    /// one of them names what it leads to. It follows <see cref="DefinitionRules.IdPattern"/>.
    /// </summary>
    public required string SingularId { get; init; }

    /// <summary>
    /// The stable ID of all of them, such as <c>sales_orders</c>, by which the population is
    /// addressed and by which queries, mappings, and fields that lead to many of them name it.
    /// It follows <see cref="DefinitionRules.IdPattern"/>.
    /// </summary>
    public required string PluralId { get; init; }

    /// <summary>
    /// What one of them is called where it is shown to people, when that is not the singular
    /// ID, such as <c>Sales Order</c>.
    /// </summary>
    public string? SingularName { get; init; }

    /// <summary>
    /// What all of them are called where they are shown to people, when that is not the plural
    /// ID, such as <c>Sales Orders</c>.
    /// </summary>
    public string? PluralName { get; init; }

    /// <summary>What the population is, in a few sentences.</summary>
    public string? Description { get; init; }

    /// <summary>The name to show for one of them: the <see cref="SingularName"/>, or the singular ID when there is none.</summary>
    public string SingularLabel => SingularName ?? SingularId;

    /// <summary>The name to show for all of them: the <see cref="PluralName"/>, or the plural ID when there is none.</summary>
    public string PluralLabel => PluralName ?? PluralId;

    /// <summary>The reference that names the population.</summary>
    public PopulationRef Reference => PopulationRef.Of(PluralId);

    /// <summary>
    /// The IDs of the entity fields that together tell one entity from another, such as the
    /// order number of a sales order. A key field is an attribute field that holds one value,
    /// or a relation field: a stock position is told apart by its warehouse and its product.
    /// </summary>
    public required IReadOnlyList<string> KeyFields { get; init; }

    /// <summary>
    /// The ID of the attribute field that stands for one entity where it is shown to people,
    /// such as the name of a customer, which says more to them than the number that tells it
    /// apart. Where a field of another population leads to one of these, this is what is
    /// shown of it. Null when nothing stands for it but its key.
    /// </summary>
    public string? RepresentationField { get; init; }

    /// <summary>What is known about each entity as a value.</summary>
    public IReadOnlyList<EntityAttributeField> EntityAttributeFields { get; init; } = [];

    /// <summary>What is known about each entity as one entity of a population.</summary>
    public IReadOnlyList<EntityRelationField> EntityRelationFields { get; init; } = [];

    /// <summary>What is known about each entity as many entities of a population.</summary>
    public IReadOnlyList<EntityPopulationField> EntityPopulationFields { get; init; } = [];

    /// <summary>
    /// The IDs of the entity fields in the order they are shown in, which runs across the three
    /// kinds: a relation field can stand between two attribute fields. It is for showing
    /// only, and nothing is read by it. A field it leaves out comes after those it lists:
    /// attribute fields first, then relation fields, then population fields, each as its own
    /// list has them. Null when the fields are shown that way throughout.
    /// </summary>
    public IReadOnlyList<string>? EntityFieldOrder { get; init; }

    /// <summary>What each entity has that all of them can be told apart by.</summary>
    public IReadOnlyList<PopulationSegmentField> PopulationSegmentFields { get; init; } = [];

    /// <summary>Some of them, each said once and taken of whichever of them are at hand.</summary>
    public IReadOnlyList<PopulationSubsetField> PopulationSubsetFields { get; init; } = [];

    /// <summary>What is known as a value about all of them together, and about any part of them.</summary>
    public IReadOnlyList<PopulationAttributeField> PopulationAttributeFields { get; init; } = [];

    /// <summary>
    /// The IDs of the population fields in the order they are shown in, which runs across
    /// segments, subsets, and attributes. It is for showing only. A field it leaves out comes
    /// after those it lists: segments first, then subsets, then attributes, each as its own
    /// list has them. Null when the fields are shown that way throughout.
    /// </summary>
    public IReadOnlyList<string>? PopulationFieldOrder { get; init; }

    /// <summary>The segment with an ID, or null when the population has none.</summary>
    public PopulationSegmentField? FindSegment(string id) => PopulationSegmentFields.FirstOrDefault(each => each.Id == id);

    /// <summary>The subset with an ID, or null when the population has none.</summary>
    public PopulationSubsetField? FindSubset(string id) => PopulationSubsetFields.FirstOrDefault(each => each.Id == id);

    /// <summary>The attribute of all of them with an ID, or null when the population has none.</summary>
    public PopulationAttributeField? FindAttribute(string id) => PopulationAttributeFields.FirstOrDefault(each => each.Id == id);

    /// <summary>
    /// The attribute a name stands for in the expression of one of the population's
    /// attributes or subsets, where the name stands outside every pair of brackets that is
    /// about one entity, those of an operation and of a function that makes one of many: the
    /// attribute of that ID. Null where there is none, and the name is a field of the entity,
    /// as it is everywhere else. An attribute's own ID is the field of the entity that goes
    /// by it, where there is one: an attribute is worked out from others, and not from itself.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="within">The ID of the attribute whose expression it stands in.</param>
    public PopulationAttributeField? FindAttributeNamed(string name, string within) =>
        name == within
        && (EntityAttributeFields.Any(each => each.Id == name)
            || EntityRelationFields.Any(each => each.Id == name)
            || EntityPopulationFields.Any(each => each.Id == name))
            ? null
            : FindAttribute(name);

    /// <summary>Checks the population, as far as the population alone can tell.</summary>
    /// <exception cref="ArgumentException">
    /// An ID, a name, or the description breaks a rule of <see cref="DefinitionRules"/>, a
    /// field breaks a rule of its own, two entity fields or two population fields have the
    /// same ID, there is no key field, a key field is listed twice, is no entity field, holds a
    /// list, a map, or JSON, is worked out by an expression, or leads to many, the
    /// representation field is no attribute field or holds a list, a map, or JSON, or a field
    /// order lists a field twice or something that is no field of its kind. Whether what the
    /// fields lead to exists is not checked here: that takes the other populations. Whether
    /// the expressions hold together is told against the model, by <see cref="SemanticModel.Check"/>.
    /// </exception>
    public void Check()
    {
        DefinitionRules.CheckId("a population", PluralId);
        DefinitionRules.CheckId($"an entity of population '{PluralId}'", SingularId);
        var all = Reference.InWords;
        var one = $"entity '{SingularId}'";
        DefinitionRules.CheckName(all, PluralName);
        DefinitionRules.CheckName(one, SingularName);
        DefinitionRules.CheckDescription(all, Description);

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in EntityAttributeFields)
        {
            field.Check(SingularId);
            CheckIsNew(ids, field.Id);
        }

        foreach (var field in EntityRelationFields)
        {
            field.Check(SingularId);
            CheckIsNew(ids, field.Id);
        }

        foreach (var field in EntityPopulationFields)
        {
            field.Check(SingularId);
            CheckIsNew(ids, field.Id);
        }

        if (KeyFields.Count == 0)
        {
            throw new ArgumentException($"Entity '{SingularId}' needs at least one key field, to tell one of them from another.");
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in KeyFields)
        {
            if (!keys.Add(key))
            {
                throw new ArgumentException($"Entity '{SingularId}' lists key field '{key}' more than once.");
            }

            if (EntityAttributeFields.FirstOrDefault(field => field.Id == key) is { } attribute)
            {
                if (!attribute.IsSingle)
                {
                    throw new ArgumentException(
                        $"Field '{key}' of entity '{SingularId}' cannot be a key field because it holds a list or a map.");
                }

                if (attribute.Kind is ValueKind.JSON)
                {
                    throw new ArgumentException(
                        $"Field '{key}' of entity '{SingularId}' cannot be a key field because it holds JSON, which is never looked into.");
                }

                if (attribute.Expression is not null)
                {
                    throw new ArgumentException(
                        $"Field '{key}' of entity '{SingularId}' cannot be a key field because an expression works it out. A key " +
                        "field is read from the dataset, which is what tells one row from another.");
                }
            }
            else if (EntityPopulationFields.Any(field => field.Id == key))
            {
                throw new ArgumentException(
                    $"Field '{key}' of entity '{SingularId}' cannot be a key field because it leads to many.");
            }
            else if (!EntityRelationFields.Any(field => field.Id == key))
            {
                throw new ArgumentException($"Entity '{SingularId}' has no field with the ID '{key}' to use as a key field.");
            }
        }

        if (RepresentationField is { } shown)
        {
            if (EntityAttributeFields.FirstOrDefault(field => field.Id == shown) is not { } attribute)
            {
                throw new ArgumentException(
                    EntityRelationFields.Any(field => field.Id == shown) || EntityPopulationFields.Any(field => field.Id == shown)
                        ? $"Field '{shown}' of entity '{SingularId}' cannot be its representation field because it leads to something " +
                          "else. What stands for one of the entity is a value of its own."
                        : $"Entity '{SingularId}' has no field with the ID '{shown}' to use as its representation field.");
            }

            if (!attribute.IsSingle || attribute.Kind is ValueKind.JSON)
            {
                throw new ArgumentException(
                    $"Field '{shown}' of entity '{SingularId}' cannot be its representation field because it holds " +
                    $"{(attribute.IsSingle ? "JSON, which is never looked into" : "a list or a map")}. What stands for one of " +
                    "the entity is one plain value.");
            }
        }

        DefinitionRules.CheckFieldOrder(one, EntityFieldOrder, ids);

        var ofAll = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in PopulationSegmentFields)
        {
            field.Check(Reference);
            CheckIsNewOfAll(ofAll, field.Id);
        }

        foreach (var field in PopulationSubsetFields)
        {
            field.Check(Reference);
            CheckIsNewOfAll(ofAll, field.Id);
        }

        foreach (var field in PopulationAttributeFields)
        {
            field.Check(Reference);
            CheckIsNewOfAll(ofAll, field.Id);
        }

        DefinitionRules.CheckFieldOrder(all, PopulationFieldOrder, ofAll);
    }

    private void CheckIsNew(HashSet<string> ids, string id)
    {
        if (!ids.Add(id))
        {
            throw new ArgumentException($"Entity '{SingularId}' has more than one field with the ID '{id}'.");
        }
    }

    private void CheckIsNewOfAll(HashSet<string> ids, string id)
    {
        if (!ids.Add(id))
        {
            throw new ArgumentException($"Population '{PluralId}' has more than one field with the ID '{id}'.");
        }
    }
}
