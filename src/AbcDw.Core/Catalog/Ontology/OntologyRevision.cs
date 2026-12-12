namespace AbcDw;

/// <summary>
/// One entry in the record of what was done to an object of the ontology: that it was
/// registered, changed, removed, or registered again, by whom, when, and why, with the whole
/// definition as it was from then on.
/// </summary>
/// <param name="ObjectId">The object's ID.</param>
/// <param name="Revision">
/// Which entry of the object this is: 1 for its first, and one more for each that followed.
/// The number of an object's latest entry is the revision the object is at.
/// </param>
/// <param name="Kind">What was done.</param>
/// <param name="Definition">
/// Everything the definition said from then on: what the object is called, its documentation,
/// its knowledge domains and tags, and what it says of other objects. For an entry that says
/// the object was removed, the definition as it was when it went.
/// </param>
/// <param name="ChangeNumber">
/// Which change to the ontology made the entry, counted over all objects: the first change
/// ever made is 1. It puts the entries of different objects in the order they were made in.
/// </param>
/// <param name="ChangedAt">When it was done.</param>
/// <param name="ChangedBy">Who did it, when that was known.</param>
/// <param name="Comment">Why, as whoever did it said. Null when nothing was said.</param>
/// <remarks>
/// <para>
/// Every entry holds the whole definition and not only what differed, so that each can be
/// read by itself, and what a change did is told by setting its entry against the one before
/// it. A change to the knowledge domains or the tags is an entry like any other. A definition
/// that is saved as it already is makes none.
/// </para>
/// <para>
/// An entry is never changed, and the entries of an object stay when the object is removed.
/// The objects an entry names are named by their IDs, and an ID is never given to another
/// object. So what an old entry says can still be followed after what it names was changed or
/// removed.
/// </para>
/// <para>
/// The rules of a population or a relation are not part of its definition: each rule names
/// what it is about. So a rule that is added, changed, or removed is an entry of the rule, and
/// the revision of what it is about stays where it was.
/// </para>
/// </remarks>
public sealed record OntologyRevision(
    string ObjectId,
    int Revision,
    OntologyRevisionKind Kind,
    OntologyObjectDefinition Definition,
    long ChangeNumber,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    string? Comment);

/// <summary>What an entry in the record of an object of the ontology says was done.</summary>
public enum OntologyRevisionKind
{
    /// <summary>The object was registered. It is the first entry of an object.</summary>
    Registered,

    /// <summary>Something its definition says was changed.</summary>
    Changed,

    /// <summary>The object was removed. Its ID stays its own.</summary>
    Removed,

    /// <summary>The object was registered again after it had been removed.</summary>
    RegisteredAgain,
}
