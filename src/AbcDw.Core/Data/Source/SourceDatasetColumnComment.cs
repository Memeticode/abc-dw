namespace AbcDw;

/// <summary>
/// One revision of the comment that users gave a column of a dataset: what it said from then
/// on, who gave it, when, and why. Every revision is kept, and none is ever changed.
/// </summary>
/// <remarks>
/// <para>
/// This comment is the users' own, and is kept in the registry. It is not the comment the
/// database that supplies the rows may keep with the column: that one is the source's, is read
/// where the rows are, as it is each time, and is never written by AbcDw.
/// </para>
/// <para>
/// A column's revisions are numbered from 1 in the order they were made. The comment the column
/// has now is what its latest revision says, as <see cref="CurrentOf"/> works out.
/// </para>
/// </remarks>
/// <param name="SourceId">The ID of the data source the dataset belongs to.</param>
/// <param name="DatasetId">The ID of the dataset.</param>
/// <param name="Column">The column of the dataset it is about.</param>
/// <param name="Revision">Which revision of the column's comment it is, from 1.</param>
/// <param name="Text">
/// What the comment said from then on, or null when this revision took it away. At most
/// <see cref="SqlColumnRules.MaxCommentLength"/> characters.
/// </param>
/// <param name="ChangedAt">When the revision was made.</param>
/// <param name="ChangedBy">Who made it, when that is known.</param>
/// <param name="Comment">Why it was made, when whoever made it said so.</param>
public sealed record SourceDatasetColumnComment(
    string SourceId,
    string DatasetId,
    SqlColumnName Column,
    int Revision,
    string? Text,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    string? Comment)
{
    /// <summary>
    /// The comment each column has now, by the column's name: what the latest of its revisions
    /// says. A column whose latest revision took its comment away has none, and is left out.
    /// </summary>
    /// <param name="revisions">Revisions of the columns of one dataset, in any order.</param>
    public static IReadOnlyDictionary<string, string> CurrentOf(IEnumerable<SourceDatasetColumnComment> revisions) =>
        revisions
            .GroupBy(revision => revision.Column.Name, StringComparer.Ordinal)
            .Select(column => column.MaxBy(revision => revision.Revision)!)
            .Where(latest => latest.Text is not null)
            .ToDictionary(latest => latest.Column.Name, latest => latest.Text!, StringComparer.Ordinal);
}
