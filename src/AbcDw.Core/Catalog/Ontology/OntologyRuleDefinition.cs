namespace AbcDw;

/// <summary>
/// A rule: a statement, in the words of the business, that holds for the members of a
/// population or for what a relation relates, such as that every sales order must be
/// associated with a customer.
/// </summary>
/// <remarks>
/// <para>
/// A rule is an object of its own, with its own documentation and history, and is about one
/// thing, its <see cref="Subject"/>. The rules of a population or a relation are the rules
/// whose subject it is: the subject lists none, so what belongs to what is said once. The
/// subject is set when the rule is registered and cannot be changed afterwards.
/// </para>
/// <para>
/// A rule is words. Nothing runs it, and nothing is worked out from it: what data breaks it is
/// for a later piece to say, apart from the rule.
/// </para>
/// </remarks>
public sealed class OntologyRuleDefinition : OntologyObjectDefinition
{
    /// <summary>The longest <see cref="Statement"/> allowed, in characters.</summary>
    public const int MaxStatementLength = 2000;

    /// <summary>The most objects one rule can refer to.</summary>
    public const int MaxReferences = 100;

    /// <inheritdoc/>
    public override OntologyObjectKind Kind => OntologyObjectKind.Rule;

    /// <summary>The ID of the population or the relation the rule is about. A rule is not about a rule.</summary>
    public required string Subject { get; init; }

    /// <summary>
    /// What kind of rule this is, which its subject tells: a rule about a population says who
    /// its members are, and a rule about a relation says what must hold for the relation. It
    /// is read from how the subject's ID is written, so it is not written a second time.
    /// </summary>
    public OntologyRuleKind RuleKind =>
        OntologyId.IsOfRelation(Subject) ? OntologyRuleKind.RelationConstraint : OntologyRuleKind.Membership;

    /// <summary>
    /// What must hold, in one or a few sentences, such as <c>Every sales order must be associated
    /// with a customer.</c>
    /// </summary>
    public required string Statement { get; init; }

    /// <summary>
    /// The IDs of the other objects the rule speaks of, of any kind, in the order they were
    /// written, which says nothing. Its subject is not among them. To refer to another rule
    /// makes neither depend on the other.
    /// </summary>
    public IReadOnlyList<string> References { get; init; } = [];

    /// <inheritdoc/>
    protected override void CheckId() => CheckPlainId();

    /// <inheritdoc/>
    protected override void CheckKind()
    {
        if (!OntologyId.IsValid(Subject))
        {
            throw new ArgumentException(
                $"Rule '{Id}' cannot be about '{Subject}', which is not written as the ID of a population or a relation.");
        }

        if (Subject == Id)
        {
            throw new ArgumentException($"Rule '{Id}' cannot be about itself. A rule is about a population or a relation.");
        }

        if (string.IsNullOrWhiteSpace(Statement))
        {
            throw new ArgumentException($"Rule '{Id}' needs a statement that says what must hold.");
        }

        if (Statement.Trim().Length > MaxStatementLength)
        {
            throw new ArgumentException(
                $"The statement of rule '{Id}' has {Statement.Trim().Length} characters. " +
                $"The most allowed is {MaxStatementLength}.");
        }

        CheckList(References, MaxReferences, "objects it refers to");
        if (References.Contains(Id, StringComparer.Ordinal))
        {
            throw new ArgumentException($"Rule '{Id}' cannot refer to itself.");
        }

        if (References.Contains(Subject, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                $"Rule '{Id}' is about '{Subject}', so it does not also refer to it. Take it out of what the rule refers to.");
        }

        if (References.FirstOrDefault(reference => !OntologyId.IsValid(reference)) is { } unwritable)
        {
            throw new ArgumentException(
                $"Rule '{Id}' cannot refer to '{unwritable}', which is not written as the ID of an object of the ontology.");
        }
    }

    /// <inheritdoc/>
    internal override OntologyRuleDefinition AsRegistered() => new()
    {
        Id = Id,
        Name = Trimmed(Name),
        Documentation = Markdown(Documentation),
        Domains = InOrder(Domains),
        Tags = InOrder(Tags),
        Subject = Subject,
        Statement = Trimmed(Statement),
        References = References.ToArray(),
    };
}

/// <summary>The kinds of rule, told by what a rule is about.</summary>
public enum OntologyRuleKind
{
    /// <summary>A rule about a population: something that holds for each of its members.</summary>
    Membership,

    /// <summary>A rule about a relation: something that must hold for what it relates.</summary>
    RelationConstraint,
}
