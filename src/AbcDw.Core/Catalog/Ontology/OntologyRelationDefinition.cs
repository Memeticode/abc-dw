namespace AbcDw;

/// <summary>
/// A relation: how the members of one population relate to the members of another, such as a
/// customer placing a sales order. It runs one way, from its source to its target.
/// </summary>
/// <remarks>
/// <para>
/// What a relation runs between is said by its ID and nowhere else: the ID is the ID of its
/// source, what it says of the source, and the ID of its target, joined by two hyphens, such
/// as <c>customer--places--sales-order</c>. So the ID cannot say one thing and the relation
/// another, and since an ID is never changed, neither are the two populations: a relation
/// between others is another relation.
/// </para>
/// <para>
/// Relations may run in circles, and one may run from a population to itself, as when an
/// employee manages employees. Nothing is worked out from a relation: not the one that runs
/// back, not how many members relate to how many, and not which members relate. What must hold
/// for it is said in the <see cref="OntologyRuleDefinition"/>s whose subject it is.
/// </para>
/// </remarks>
public sealed class OntologyRelationDefinition : OntologyObjectDefinition
{
    /// <inheritdoc/>
    public override OntologyObjectKind Kind => OntologyObjectKind.Relation;

    /// <summary>
    /// The ID of the population the relation runs from, which is the first part of its ID. Empty
    /// when the ID is not one of a relation.
    /// </summary>
    public string Source => Parts?.Source ?? "";

    /// <summary>
    /// What the relation says of its source, which is the middle part of its ID, such as
    /// <c>places</c>. Empty when the ID is not one of a relation.
    /// </summary>
    public string Predicate => Parts?.Predicate ?? "";

    /// <summary>
    /// The ID of the population the relation runs to, which is the last part of its ID. Empty when
    /// the ID is not one of a relation.
    /// </summary>
    public string Target => Parts?.Target ?? "";

    /// <summary>The three parts of the ID, or null when it is not the ID of a relation.</summary>
    private (string Source, string Predicate, string Target)? Parts => Id is null ? null : OntologyId.SplitRelation(Id);

    /// <inheritdoc/>
    protected override void CheckId()
    {
        if (!OntologyId.IsOfRelation(Id))
        {
            throw new ArgumentException(
                $"'{Id}' cannot be the ID of a relation. It must be {OntologyId.RelationRule}. Each of the three is 1 to " +
                $"{OntologyId.MaxPlainLength} characters: {OntologyId.PlainRule}.");
        }
    }

    /// <inheritdoc/>
    protected override void CheckKind()
    {
    }

    /// <inheritdoc/>
    internal override OntologyRelationDefinition AsRegistered() => new()
    {
        Id = Id,
        Name = Trimmed(Name),
        Documentation = Markdown(Documentation),
        Domains = InOrder(Domains),
        Tags = InOrder(Tags),
    };
}
