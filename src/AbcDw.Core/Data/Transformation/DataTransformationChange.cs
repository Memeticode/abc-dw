namespace AbcDw;

/// <summary>
/// One entry in the record of what was done to a transformation: that it was registered or
/// changed, that its table was given an index or a constraint or lost one, or that it was given
/// tags or lost some, by whom, when, and why, with
/// what it was called and which revision of its definition it was at from then on.
/// </summary>
/// <param name="TransformationId">The transformation's ID.</param>
/// <param name="Sequence">
/// Which entry of the transformation this is: 1 for its first, and one more for each that followed.
/// </param>
/// <param name="Kind">What was done.</param>
/// <param name="Name">What the transformation was called from then on. Null when it had no name but its ID.</param>
/// <param name="Description">What it was said to be for from then on.</param>
/// <param name="Revision">
/// The revision its definition was at from then on. An entry with a higher revision than the
/// one before it changed the SQL or the columns, and one with the same revision left them as
/// they were.
/// </param>
/// <param name="ChangedAt">When it was done.</param>
/// <param name="ChangedBy">Who did it, when that was known.</param>
/// <param name="Comment">Why, as whoever did it said. Null when nothing was said.</param>
/// <remarks>
/// <para>
/// An entry says which revision the transformation was at and does not hold the SQL and the
/// columns of it: those are kept with the revision, as a <see cref="DataTransformationRevision"/>,
/// which is never changed. So what a change did is told by setting its entry against the one
/// before it, and, when the revision is another, the two revisions against each other. A
/// change to the name or the description is an entry like a change to the SQL or the
/// columns, and makes no revision.
/// </para>
/// <para>
/// An entry is never changed. The entries of a transformation go when it is removed, with
/// everything else that is recorded of it, so that it was removed is no entry.
/// </para>
/// </remarks>
public sealed record DataTransformationChange(
    string TransformationId,
    int Sequence,
    DataTransformationChangeKind Kind,
    string? Name,
    string? Description,
    int Revision,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    string? Comment)
{
    /// <summary>
    /// The index an entry of the kind <see cref="DataTransformationChangeKind.IndexAdded"/> or
    /// <see cref="DataTransformationChangeKind.IndexDropped"/> is about. Null for an entry of
    /// another kind.
    /// </summary>
    public DataTransformationIndex? Index { get; init; }

    /// <summary>
    /// The constraint an entry of the kind <see cref="DataTransformationChangeKind.ConstraintAdded"/>
    /// or <see cref="DataTransformationChangeKind.ConstraintDropped"/> is about. Null for an
    /// entry of another kind.
    /// </summary>
    public DataTransformationConstraint? Constraint { get; init; }

    /// <summary>
    /// The transformations whose tables the change cleared, its own first, for a change its
    /// table could not take with its rows in it. Empty for a change that left the rows where they were.
    /// </summary>
    public IReadOnlyList<string> ClearedTables { get; init; } = [];

    /// <summary>
    /// The tags the transformation was given by what the entry says was done, by the names
    /// they had then, in order of those names. A tag may have another name since, or be
    /// deleted. Empty for an entry that gave it none.
    /// </summary>
    /// <remarks>
    /// An entry of any kind can give tags and take them: one that says the transformation was
    /// registered or changed does when the tags were said with the definition, and one of the
    /// kind <see cref="DataTransformationChangeKind.TagsChanged"/> did nothing else.
    /// </remarks>
    public IReadOnlyList<string> TagsAdded { get; init; } = [];

    /// <summary>
    /// The tags that were taken from the transformation by what the entry says was done, by
    /// the names they had then, in order of those names. Empty for an entry that took none.
    /// </summary>
    public IReadOnlyList<string> TagsRemoved { get; init; } = [];

    /// <summary>The entry that says a transformation was registered or changed, and is from then on as given.</summary>
    /// <param name="transformation">The transformation as it is from then on, with the revision it is then at.</param>
    /// <param name="sequence">Which entry of the transformation it is.</param>
    /// <param name="kind">What was done.</param>
    /// <param name="at">When it was done.</param>
    /// <param name="context">Who did it and why, or null when that is not known.</param>
    public static DataTransformationChange Of(
        DataTransformation transformation, int sequence, DataTransformationChangeKind kind, DateTimeOffset at, SqlContext? context)
    {
        ArgumentNullException.ThrowIfNull(transformation);
        return new DataTransformationChange(
            transformation.Id,
            sequence,
            kind,
            transformation.Name,
            transformation.Description,
            transformation.Revision,
            at,
            context?.User,
            context?.Comment);
    }

    /// <summary>
    /// The entry that stands for a transformation none were recorded of, because it was
    /// registered before changes were kept: what it is called, at the revision it is at, as
    /// of when that revision was made, by whoever made it and for the reason they gave.
    /// </summary>
    /// <param name="transformation">The transformation as it is listed now.</param>
    /// <param name="revision">The revision it is at.</param>
    /// <remarks>
    /// What the transformation was called before that is not known. Its earlier revisions are
    /// kept all the same, each with who made it, when, and why.
    /// </remarks>
    public static DataTransformationChange Unrecorded(DataTransformationSummary transformation, DataTransformationRevision revision)
    {
        ArgumentNullException.ThrowIfNull(transformation);
        ArgumentNullException.ThrowIfNull(revision);
        return new DataTransformationChange(
            transformation.Id,
            1,
            DataTransformationChangeKind.Existing,
            transformation.Name,
            transformation.Description,
            revision.Revision,
            revision.CreatedAt,
            revision.CreatedBy,
            revision.Comment);
    }

    /// <summary>
    /// Whether two definitions of one transformation differ in something an entry records:
    /// the name, the description, or the revision, which is another when the SQL or the
    /// columns are.
    /// </summary>
    public static bool Differ(DataTransformation one, DataTransformation other)
    {
        ArgumentNullException.ThrowIfNull(one);
        ArgumentNullException.ThrowIfNull(other);
        return one.Name != other.Name || one.Description != other.Description || one.Revision != other.Revision;
    }
}

/// <summary>What an entry in the record of a transformation's changes says was done.</summary>
public enum DataTransformationChangeKind
{
    /// <summary>
    /// Nothing was done: the transformation was there already when its changes began to be
    /// kept, and the entry says what it was then. It is the first entry of such a transformation.
    /// </summary>
    Existing,

    /// <summary>The transformation was registered. It is the first entry of a transformation.</summary>
    Registered,

    /// <summary>Its name, its description, its SQL, or its columns were changed.</summary>
    Changed,

    /// <summary>Its table was given an index. The transformation is otherwise as it was.</summary>
    IndexAdded,

    /// <summary>An index was taken away from its table. The transformation is otherwise as it was.</summary>
    IndexDropped,

    /// <summary>Its table was given a constraint. The transformation is otherwise as it was.</summary>
    ConstraintAdded,

    /// <summary>A constraint was taken away from its table. The transformation is otherwise as it was.</summary>
    ConstraintDropped,

    /// <summary>
    /// It was given tags, or tags were taken from it, also by a tag it was marked with being
    /// deleted. The transformation is otherwise as it was.
    /// </summary>
    TagsChanged,
}
