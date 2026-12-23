namespace AbcDw.Semantic;

/// <summary>
/// A kind of thing the business keeps track of, each one with an identity of its own: a
/// customer, a sales order, a product.
/// </summary>
/// <remarks>
/// <para>
/// An entity says what is known about one of them, with its fields, and how one is told from
/// another, with its key fields. Where they are read from is no part of it: that is for a
/// mapping to say, and an entity can be defined before anything is mapped.
/// </para>
/// <para>
/// A field is one of three things. An <see cref="EntityAttributeField"/> is a value, an
/// <see cref="EntityRelationField"/> leads to one of another entity, and an
/// <see cref="EntityPopulationField"/> leads to a population. The fields of an entity share
/// their IDs: no two have the same one, whatever they are.
/// </para>
/// </remarks>
public sealed class Entity
{
    /// <summary>
    /// A stable ID, by which fields, populations, and mappings name the entity. It follows
    /// <see cref="DefinitionRules.IdPattern"/>.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// What one of the entity is called where it is shown to people, when that is not its ID,
    /// such as <c>Sales Order</c>.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>What the entity is, in a few sentences.</summary>
    public string? Description { get; init; }

    /// <summary>The name to show for the entity: its <see cref="Name"/>, or its ID when it has none.</summary>
    public string Label => Name ?? Id;

    /// <summary>What is known about each one as a value.</summary>
    public IReadOnlyList<EntityAttributeField> AttributeFields { get; init; } = [];

    /// <summary>What is known about each one as another thing.</summary>
    public IReadOnlyList<EntityRelationField> RelationFields { get; init; } = [];

    /// <summary>What is known about each one as a population.</summary>
    public IReadOnlyList<EntityPopulationField> PopulationFields { get; init; } = [];

    /// <summary>
    /// The IDs of the fields that together tell one of the entity from another, such as the
    /// order number of a sales order. A key field is an attribute field that holds one value,
    /// or a relation field: a stock position is told apart by its warehouse and its product.
    /// </summary>
    public required IReadOnlyList<string> KeyFields { get; init; }

    /// <summary>Checks the entity, as far as the entity alone can tell.</summary>
    /// <exception cref="ArgumentException">
    /// The ID, the name, or the description breaks a rule of <see cref="DefinitionRules"/>, a
    /// field breaks a rule of its own, two fields have the same ID, there is no key field, or
    /// a key field is listed twice, is no field of the entity, holds a list, a map, or JSON, or
    /// leads to a population. Whether what the fields lead to exists is not checked here: that
    /// takes the other entities and the populations.
    /// </exception>
    public void Check()
    {
        DefinitionRules.CheckId("an entity", Id);
        var of = $"entity '{Id}'";
        DefinitionRules.CheckName(of, Name);
        DefinitionRules.CheckDescription(of, Description);

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in AttributeFields)
        {
            field.Check(Id);
            CheckIsNew(ids, field.Id);
        }

        foreach (var field in RelationFields)
        {
            field.Check(Id);
            CheckIsNew(ids, field.Id);
        }

        foreach (var field in PopulationFields)
        {
            field.Check(Id);
            CheckIsNew(ids, field.Id);
        }

        if (KeyFields.Count == 0)
        {
            throw new ArgumentException($"Entity '{Id}' needs at least one key field, to tell one of them from another.");
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in KeyFields)
        {
            if (!keys.Add(key))
            {
                throw new ArgumentException($"Entity '{Id}' lists key field '{key}' more than once.");
            }

            if (AttributeFields.FirstOrDefault(field => field.Id == key) is { } attribute)
            {
                if (!attribute.IsSingle)
                {
                    throw new ArgumentException(
                        $"Field '{key}' of entity '{Id}' cannot be a key field because it holds a list or a map.");
                }

                if (attribute.Kind is ValueKind.JSON)
                {
                    throw new ArgumentException(
                        $"Field '{key}' of entity '{Id}' cannot be a key field because it holds JSON, which is never looked into.");
                }
            }
            else if (PopulationFields.Any(field => field.Id == key))
            {
                throw new ArgumentException(
                    $"Field '{key}' of entity '{Id}' cannot be a key field because it leads to a population.");
            }
            else if (!RelationFields.Any(field => field.Id == key))
            {
                throw new ArgumentException($"Entity '{Id}' has no field with the ID '{key}' to use as a key field.");
            }
        }
    }

    private void CheckIsNew(HashSet<string> ids, string id)
    {
        if (!ids.Add(id))
        {
            throw new ArgumentException($"Entity '{Id}' has more than one field with the ID '{id}'.");
        }
    }
}
