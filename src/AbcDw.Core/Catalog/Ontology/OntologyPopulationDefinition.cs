namespace AbcDw;

/// <summary>
/// A population: a collection of things the business talks about, such as parties, customers,
/// sales orders, or products.
/// </summary>
/// <remarks>
/// <para>
/// A population has two names. Its <see cref="OntologyObjectDefinition.Name"/> is the
/// population's own, in the plural: <c>Sales Orders</c>. Its <see cref="SingularName"/> says
/// what one of its members is called: <c>Sales Order</c>. Both are written, and neither is
/// worked out from the other: <c>People</c> are each a <c>Person</c>.
/// </para>
/// <para>
/// A population can be a subset of others: every customer is a party. It can have several
/// parents, and populations can overlap: a party can be a customer, a supplier, and an
/// employee at once. No population can be a subset of itself through others, so the subsets
/// never run in a circle.
/// </para>
/// <para>
/// The rules of a population are the <see cref="OntologyRuleDefinition"/>s whose subject it
/// is. They are not listed here: a rule names what it is about, and that is the one place
/// where it is said.
/// </para>
/// <para>
/// What a population's parents and rules say of its members is declared, as its
/// <see cref="Membership"/> tells. Nobody works out who the members are from it.
/// </para>
/// </remarks>
public sealed class OntologyPopulationDefinition : OntologyObjectDefinition
{
    /// <summary>The most populations one population can be a direct subset of.</summary>
    public const int MaxParents = 50;

    /// <inheritdoc/>
    public override OntologyObjectKind Kind => OntologyObjectKind.Population;

    /// <summary>
    /// What one member of the population is called, such as <c>Sales Order</c> for the
    /// population that is called <c>Sales Orders</c>. It is the name to use where one member
    /// is spoken of, as in what a relation is called: <c>Customer places Sales Order</c>.
    /// </summary>
    /// <remarks>
    /// Nothing checks that it is the singular of the <see cref="OntologyObjectDefinition.Name"/>,
    /// and the two can be the same word, as they are for <c>Aircraft</c>.
    /// </remarks>
    public required string SingularName { get; init; }

    /// <summary>
    /// The IDs of the populations this one is a direct subset of: its parents, in the order
    /// they were written, which says nothing. What it is a subset of through them is not
    /// written here: <see cref="OntologyGraph.GetAncestors"/> works that out.
    /// </summary>
    public IReadOnlyList<string> SubsetOf { get; init; } = [];

    /// <summary>What the parents and the rules of the population say of its members.</summary>
    public OntologyMembershipKind Membership { get; init; } = OntologyMembershipKind.Constrained;

    /// <inheritdoc/>
    protected override void CheckId() => CheckPlainId();

    /// <inheritdoc/>
    protected override void CheckKind()
    {
        CheckName(SingularName, "singular name", "what one of its members is called");
        CheckList(SubsetOf, MaxParents, "populations it is a subset of");
        if (SubsetOf.Contains(Id, StringComparer.Ordinal))
        {
            throw new ArgumentException($"Population '{Id}' cannot be a subset of itself.");
        }

        if (SubsetOf.FirstOrDefault(parent => !OntologyId.IsPlain(parent)) is { } unwritable)
        {
            throw new ArgumentException(
                $"Population '{Id}' cannot be a subset of '{unwritable}', which is not written as the ID of a population.");
        }

        if (!Enum.IsDefined(Membership))
        {
            throw new ArgumentException($"Population '{Id}' has a kind of membership that does not exist.");
        }
    }

    /// <inheritdoc/>
    internal override OntologyPopulationDefinition AsRegistered() => new()
    {
        Id = Id,
        Name = Trimmed(Name),
        SingularName = Trimmed(SingularName),
        Documentation = Markdown(Documentation),
        Domains = InOrder(Domains),
        Tags = InOrder(Tags),
        SubsetOf = SubsetOf.ToArray(),
        Membership = Membership,
    };
}

/// <summary>What the parents and the rules of a population say of who its members are.</summary>
/// <remarks>
/// Either way it is exact only as far as its parents are: a population that is exact under a
/// parent that is constrained is told apart within that parent, and no further.
/// </remarks>
public enum OntologyMembershipKind
{
    /// <summary>
    /// Every member is a member of each parent and meets each rule of the population. Something
    /// that is all of that is not thereby a member: there is more to being one than is written.
    /// A population without parents and rules says nothing of its members this way.
    /// </summary>
    Constrained,

    /// <summary>
    /// The members are exactly the things that are members of each parent and meet each rule
    /// of the population: whatever is all of that is a member.
    /// </summary>
    Exact,
}
