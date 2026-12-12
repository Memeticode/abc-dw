namespace AbcDw;

/// <summary>
/// An object of the ontology as it is registered: what its definition says now, which
/// revision of it that is, and who registered it, changed it last, and removed it, and when.
/// </summary>
/// <param name="Definition">
/// The definition as it is now. For an object that was removed, as it was when it was removed.
/// </param>
/// <param name="Revision">
/// How many times something was done to the object: 1 when it was registered, and one more
/// for each change, for its removal, and for each time it was registered again. It is the
/// number of the object's latest <see cref="OntologyRevision"/>.
/// </param>
/// <param name="CreatedAt">When the object was first registered.</param>
/// <param name="CreatedBy">Who first registered it, when that was known.</param>
/// <param name="ChangedAt">When something was last done to it.</param>
/// <param name="ChangedBy">Who did that, when that was known.</param>
/// <param name="RemovedAt">When it was removed, or null for an object that is there.</param>
/// <param name="RemovedBy">Who removed it, when that was known.</param>
/// <remarks>
/// An object that is removed keeps its ID and everything that was recorded of it. Nothing else
/// can be registered under its ID, and when it is registered again its history goes on from
/// where it stopped, with the removal in it.
/// </remarks>
public sealed record OntologyObjectState(
    OntologyObjectDefinition Definition,
    int Revision,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    DateTimeOffset? RemovedAt,
    string? RemovedBy)
{
    /// <summary>Whether the object was removed, and has not been registered again since.</summary>
    public bool IsRemoved => RemovedAt is not null;
}

/// <summary>An object of the ontology as it is listed: what it is and is filed under, without what its definition says.</summary>
/// <param name="Id">The object's ID.</param>
/// <param name="Kind">Which kind of object it is.</param>
/// <param name="Name">What it is called.</param>
/// <param name="Revision">The number of its latest revision.</param>
/// <param name="Domains">The IDs of the knowledge domains it is filed under, in order. None for an object that was removed.</param>
/// <param name="Tags">Its tags, in order. None for an object that was removed.</param>
/// <param name="ChangedAt">When something was last done to it.</param>
/// <param name="ChangedBy">Who did that, when that was known.</param>
/// <param name="RemovedAt">When it was removed, or null for an object that is there.</param>
public sealed record OntologyObjectSummary(
    string Id,
    OntologyObjectKind Kind,
    string Name,
    int Revision,
    IReadOnlyList<string> Domains,
    IReadOnlyList<string> Tags,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    DateTimeOffset? RemovedAt)
{
    /// <summary>Whether the object was removed, and has not been registered again since.</summary>
    public bool IsRemoved => RemovedAt is not null;
}
