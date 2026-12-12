namespace AbcDw;

/// <summary>
/// A knowledge domain: a subject the objects of the ontology are filed under, such as sales,
/// accounting, or procurement, so that what belongs to one subject is found together.
/// </summary>
/// <remarks>
/// <para>
/// A domain is a subject and not a part of the organization. A department or a business unit
/// is something the business talks about, and so a population of the ontology.
/// </para>
/// <para>
/// An object can be filed under several domains, or under none. What it is filed under says
/// nothing of what it means: no population has other members for it, and no rule asks more.
/// A domain has to be there before an object is filed under it, and cannot be removed while
/// one is.
/// </para>
/// </remarks>
public sealed class OntologyDomain
{
    /// <summary>The longest <see cref="Name"/> allowed, in characters.</summary>
    public const int MaxNameLength = 200;

    /// <summary>The longest <see cref="Description"/> allowed, in characters.</summary>
    public const int MaxDescriptionLength = 2000;

    /// <summary>
    /// The domain's ID, a plain one as <see cref="OntologyId"/> describes, such as
    /// <c>sales</c>. It is set when the domain is added and cannot be changed afterwards.
    /// Domains are told apart from each other, not from the objects: a domain and a population
    /// can have the same ID.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>What the domain is called where it is shown to people, such as <c>Sales and Customer Management</c>.</summary>
    public required string Name { get; init; }

    /// <summary>What belongs to the domain, in a few sentences.</summary>
    public string? Description { get; init; }

    /// <summary>Checks that the domain can be added, as far as it can be told without the database.</summary>
    /// <exception cref="ArgumentException">
    /// The ID is not a plain one, there is no name, or the name or the description is too long.
    /// </exception>
    public void Check()
    {
        CheckId(Id);
        if (string.IsNullOrWhiteSpace(Name))
        {
            throw new ArgumentException($"Knowledge domain '{Id}' needs a name.");
        }

        if (Name.Trim().Length > MaxNameLength)
        {
            throw new ArgumentException(
                $"The name of knowledge domain '{Id}' has {Name.Trim().Length} characters. The most allowed is {MaxNameLength}.");
        }

        if (Description is { Length: > MaxDescriptionLength })
        {
            throw new ArgumentException(
                $"The description of knowledge domain '{Id}' has {Description.Length} characters. " +
                $"The most allowed is {MaxDescriptionLength}.");
        }
    }

    /// <summary>Checks that an ID can be the ID of a knowledge domain.</summary>
    /// <exception cref="ArgumentException">The ID is not a plain one.</exception>
    public static void CheckId(string id)
    {
        if (!OntologyId.IsPlain(id))
        {
            throw new ArgumentException(
                $"'{id}' cannot be the ID of a knowledge domain. It must be 1 to {OntologyId.MaxPlainLength} characters: " +
                $"{OntologyId.PlainRule}.");
        }
    }
}

/// <summary>A knowledge domain as it is kept: what it is, and who added and last changed it, and when.</summary>
/// <param name="Domain">The domain.</param>
/// <param name="CreatedAt">When it was added.</param>
/// <param name="CreatedBy">Who added it, when that was known.</param>
/// <param name="ChangedAt">When its name or its description was last changed, or when it was added.</param>
/// <param name="ChangedBy">Who changed it last, when that was known.</param>
public sealed record OntologyDomainState(
    OntologyDomain Domain, DateTimeOffset CreatedAt, string? CreatedBy, DateTimeOffset ChangedAt, string? ChangedBy);
