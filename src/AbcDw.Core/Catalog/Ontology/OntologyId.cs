using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// How the IDs of the ontology are written. A plain ID is lower-case words joined by single
/// hyphens, such as <c>sales-order</c>. The ID of a relation is three plain IDs joined by two
/// hyphens, such as <c>customer--places--sales-order</c>: its source, what it says of the
/// source, and its target.
/// </summary>
/// <remarks>
/// <para>
/// A population, a rule, and a knowledge domain have a plain ID. Two hyphens in a row are in
/// the ID of a relation and nowhere else, so an ID tells by itself whether it is one of a
/// relation, and the three parts of such an ID are found again without doubt.
/// </para>
/// <para>
/// An ID of the ontology is no SQL name: it names no table and no column, so the rules for
/// those do not hold for it. It has no capitals, so that it is the same ID to a database that
/// tells capitals apart and to one that does not. An ID is compared as it is written and is
/// never put right on the way: one that breaks a rule is refused.
/// </para>
/// </remarks>
public static class OntologyId
{
    /// <summary>The longest plain ID allowed, in characters.</summary>
    /// <remarks>
    /// It is as long as it can be for two IDs of relations to be the key of one row on every
    /// engine: SQL Server keeps a key in at most 900 bytes, which is 450 characters, and two
    /// IDs of <see cref="MaxLength"/> characters come to 440.
    /// </remarks>
    public const int MaxPlainLength = 72;

    /// <summary>What joins the three parts of the ID of a relation.</summary>
    public const string RelationSeparator = "--";

    /// <summary>
    /// The longest ID there can be, which is one of a relation: three plain IDs of the longest
    /// kind and what joins them.
    /// </summary>
    public const int MaxLength = (3 * MaxPlainLength) + (2 * 2);

    /// <summary>
    /// What a plain ID looks like: words of lower-case ASCII letters and digits, joined by
    /// single hyphens, the first word starting with a letter.
    /// </summary>
    public const string PlainPattern = @"^[a-z][a-z0-9]*(-[a-z0-9]+)*\z";

    /// <summary>The rule for a plain ID in words, to end a message with.</summary>
    internal const string PlainRule =
        "lower-case words of ASCII letters and digits, joined by single hyphens and starting with a letter, such as " +
        "'sales-order'";

    /// <summary>The rule for the ID of a relation in words, to end a message with.</summary>
    internal const string RelationRule =
        "the ID of its source, what it says of the source, and the ID of its target, joined by '--', such as " +
        "'customer--places--sales-order'";

    /// <summary>Whether an ID is written as a plain one, and is no longer than <see cref="MaxPlainLength"/>.</summary>
    public static bool IsPlain(string? id) =>
        !string.IsNullOrEmpty(id) && id.Length <= MaxPlainLength && Regex.IsMatch(id, PlainPattern);

    /// <summary>
    /// Whether an ID is written as one of a relation: three plain IDs joined by <see
    /// cref="RelationSeparator"/>.
    /// </summary>
    public static bool IsOfRelation(string? id) => id is not null && SplitRelation(id) is not null;

    /// <summary>Whether an ID is written as one an object of the ontology can have: a plain one, or one of a relation.</summary>
    public static bool IsValid(string? id) => IsPlain(id) || IsOfRelation(id);

    /// <summary>The ID of the relation that says something of a source about a target.</summary>
    /// <param name="source">The ID of the population the relation starts from.</param>
    /// <param name="predicate">What the relation says of the source, as a plain ID, such as <c>places</c>.</param>
    /// <param name="target">The ID of the population the relation goes to.</param>
    /// <remarks>The parts are joined as they are. Whether what comes of it is an ID is told by <see cref="IsOfRelation"/>.</remarks>
    public static string OfRelation(string source, string predicate, string target) =>
        string.Join(RelationSeparator, source, predicate, target);

    /// <summary>The three parts of the ID of a relation, or null when the ID is not written as one.</summary>
    public static (string Source, string Predicate, string Target)? SplitRelation(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var parts = id.Split(RelationSeparator);
        return parts.Length == 3 && parts.All(IsPlain) ? (parts[0], parts[1], parts[2]) : null;
    }
}
