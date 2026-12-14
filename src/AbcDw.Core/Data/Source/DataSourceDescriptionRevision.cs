namespace AbcDw;

/// <summary>
/// One revision of the description of a data source, or of one of its datasets: what it said
/// from then on, who made it, when, and why. Every revision is kept, and none is ever changed.
/// </summary>
/// <remarks>
/// <para>
/// A description is the users' own, and is kept in the registry. The comment the database that
/// supplies a dataset's rows may keep with the relation behind it is the source's: it is read
/// there, as it is each time, and is never written by AbcDw.
/// </para>
/// <para>
/// The revisions of each source, and of each dataset, are numbered from 1 in the order they
/// were made. The description it has now is what its latest revision says, as
/// <see cref="CurrentOf"/> works out. A source or a dataset that was given one when it was
/// made has that as its first revision.
/// </para>
/// </remarks>
/// <param name="SourceId">The ID of the data source.</param>
/// <param name="DatasetId">The ID of the dataset it describes, or null when it describes the data source itself.</param>
/// <param name="Revision">Which revision of the description it is, from 1.</param>
/// <param name="Description">
/// What the description said from then on, or null when this revision took it away. It keeps to
/// <see cref="DescriptionRules"/>.
/// </param>
/// <param name="ChangedAt">When the revision was made.</param>
/// <param name="ChangedBy">Who made it, when that is known.</param>
/// <param name="Comment">Why it was made, when whoever made it said so.</param>
public sealed record DataSourceDescriptionRevision(
    string SourceId,
    string? DatasetId,
    int Revision,
    string? Description,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    string? Comment)
{
    /// <summary>
    /// The description that what the revisions are of has now: what the latest of them says.
    /// Null when there are none, or the latest took the description away.
    /// </summary>
    /// <param name="revisions">The revisions of the description of one source, or of one dataset, in any order.</param>
    public static string? CurrentOf(IEnumerable<DataSourceDescriptionRevision> revisions) =>
        revisions.MaxBy(revision => revision.Revision)?.Description;
}
