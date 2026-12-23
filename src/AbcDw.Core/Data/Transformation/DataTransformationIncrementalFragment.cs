using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// A piece of SQL that stands in the SQL of a transformation only when the transformation is
/// refreshed incrementally. The SQL has a tag where the piece belongs: <c>{incremental}</c>, or
/// <c>{incremental:name}</c> for a transformation that has more than one piece.
/// </summary>
/// <param name="Name">
/// The name of the tag the piece stands for, or the empty text for the tag without a name,
/// <c>{incremental}</c>. A name has 1 to <see cref="MaxNameLength"/> lower-case ASCII letters,
/// digits, and underscores.
/// </param>
/// <param name="Sql">
/// The piece, in the database engine's own SQL: usually a condition with the word that joins it
/// to what stands before the tag, such as <c>WHERE</c> or <c>AND</c>. It may read the
/// transformation's own table, which is how it tells what the table already holds.
/// </param>
/// <remarks>
/// <para>
/// One text gives two queries. The full query is the SQL with every tag left out, and is what
/// a refresh reads to bring the table to everything the input returns. The incremental query
/// is the SQL with each tag replaced by its piece, and returns only the rows that are to be
/// added to the table or changed in it. So the columns, the tables, and the joins are written
/// once, and the two queries cannot come to differ in them.
/// </para>
/// <para>
/// A tag is replaced as text, wherever it stands: nothing of the SQL is understood here, and
/// what comes of it is for the database to judge. A tag may stand in the SQL more than once,
/// and is replaced by the same piece each time. Either every tag is replaced or none is.
/// </para>
/// </remarks>
public sealed partial record DataTransformationIncrementalFragment(string Name, string Sql)
{
    /// <summary>The longest name a tag can have, in characters.</summary>
    public const int MaxNameLength = 40;

    /// <summary>The tag without a name.</summary>
    public const string PlainTag = "{incremental}";

    /// <summary>How a tag is written, for a message that refuses one that is not.</summary>
    private const string HowATagIsWritten =
        "A tag is written {incremental}, or {incremental:name} with a name of up to 40 lower-case letters, digits, and underscores.";

    /// <summary>The tag the piece stands for, as it is written in the SQL.</summary>
    public string Tag => TagOf(Name);

    /// <summary>The tag of a name, as it is written in the SQL: <c>{incremental}</c> for the empty name.</summary>
    public static string TagOf(string name) => string.IsNullOrEmpty(name) ? PlainTag : $"{{incremental:{name}}}";

    /// <summary>Anything in braces that starts with the word, on one line: a tag, or what was meant to be one.</summary>
    [GeneratedRegex(@"\{\s*incremental\b[^{}\r\n]*\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LikeATag();

    /// <summary>A tag as it is to be written, with its name when it has one.</summary>
    [GeneratedRegex(@"^\{incremental(?::(?<name>[a-z0-9_]+))?\}$", RegexOptions.CultureInvariant)]
    private static partial Regex ATag();

    /// <summary>The name of the tag that a piece of text is, or null when the text is no tag.</summary>
    private static string? NameOfTag(string text) =>
        ATag().Match(text) is { Success: true } tag && tag.Groups["name"].Length <= MaxNameLength
            ? tag.Groups["name"].Value
            : null;

    /// <summary>
    /// The names of the tags a text holds, each once, in the order they first stand in it. The
    /// tag without a name is the empty name. Empty for a text without tags.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The text holds something that was meant to be a tag and is not written as one, such as
    /// <c>{incremental[sales]}</c> or <c>{Incremental}</c>.
    /// </exception>
    public static IReadOnlyList<string> TagsIn(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var names = new List<string>();
        foreach (Match found in LikeATag().Matches(sql))
        {
            var name = NameOfTag(found.Value)
                ?? throw new ArgumentException($"'{found.Value}' is not a tag that can be read. {HowATagIsWritten}");
            if (!names.Contains(name))
            {
                names.Add(name);
            }
        }

        return names;
    }

    /// <summary>
    /// The full query of a text: the text with every tag left out. A tag gives way to as many
    /// blanks as it had characters, so that every other character keeps its place, and a fault
    /// the database finds in the query is at the same place in the text.
    /// </summary>
    public static string FullSqlOf(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        return LikeATag().Replace(sql, found => NameOfTag(found.Value) is null ? found.Value : new string(' ', found.Length));
    }

    /// <summary>
    /// The incremental query of a text: the text with each tag replaced by the piece that
    /// stands for it. A piece is put on lines of its own, without the blanks around it, so
    /// that it is not joined to the word before it and a comment that ends it does not reach
    /// what follows the tag. A tag no piece stands for is left out.
    /// </summary>
    public static string IncrementalSqlOf(string sql, IReadOnlyList<DataTransformationIncrementalFragment> fragments)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(fragments);
        return LikeATag().Replace(sql, found => NameOfTag(found.Value) switch
        {
            null => found.Value,
            var name when fragments.FirstOrDefault(fragment => fragment.Name == name) is { } fragment => $"\n{fragment.Sql.Trim()}\n",
            _ => new string(' ', found.Length),
        });
    }

    /// <summary>
    /// The pieces as they are recorded: in the order their tags first stand in the SQL, each
    /// without the blanks around it. So two definitions with the same SQL and the same pieces
    /// are the same, in whatever order the pieces were given.
    /// </summary>
    /// <param name="sql">The SQL of the transformation, which has passed <see cref="Check"/> with the pieces.</param>
    /// <param name="fragments">The pieces.</param>
    public static IReadOnlyList<DataTransformationIncrementalFragment> InOrder(
        string sql, IReadOnlyList<DataTransformationIncrementalFragment> fragments)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        var tags = TagsIn(sql).ToList();
        return fragments
            .OrderBy(fragment => tags.IndexOf(fragment.Name))
            .Select(fragment => new DataTransformationIncrementalFragment(fragment.Name, fragment.Sql.Trim()))
            .ToArray();
    }

    /// <summary>
    /// Checks that the tags of a transformation's SQL and its pieces go together: every tag has
    /// its piece and every piece its tag.
    /// </summary>
    /// <param name="id">The transformation's ID, for the messages, or null for a definition that has none yet.</param>
    /// <param name="sql">The SQL of the transformation.</param>
    /// <param name="fragments">Its pieces. None for a transformation that is not refreshed incrementally.</param>
    /// <exception cref="ArgumentException">
    /// The SQL holds something that was meant to be a tag and is not written as one, a piece has
    /// a name a tag cannot have, two pieces have the same name, a piece is empty or holds a tag
    /// itself, the SQL has a tag no piece stands for, or a piece stands for a tag the SQL does
    /// not have.
    /// </exception>
    public static void Check(string? id, string sql, IReadOnlyList<DataTransformationIncrementalFragment> fragments)
    {
        ArgumentNullException.ThrowIfNull(fragments);

        // A definition that is still being written has no ID to be told by.
        var it = string.IsNullOrEmpty(id) ? "the transformation" : $"transformation '{id}'";
        var It = string.IsNullOrEmpty(id) ? "The transformation" : $"Transformation '{id}'";
        IReadOnlyList<string> tags;
        try
        {
            tags = TagsIn(sql);
        }
        catch (ArgumentException unreadable)
        {
            throw new ArgumentException($"The SQL of {it} cannot be used. {unreadable.Message}");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fragment in fragments)
        {
            var name = fragment.Name ?? "";
            if (name.Length > 0 && NameOfTag(TagOf(name)) is null)
            {
                throw new ArgumentException(
                    $"{It} cannot have incremental SQL for a tag named '{name}'. A name has 1 to " +
                    $"{MaxNameLength} lower-case letters, digits, and underscores, and is left out for the tag {PlainTag}.");
            }

            if (!names.Add(name))
            {
                throw new ArgumentException($"{It} has incremental SQL for the tag {TagOf(name)} more than once.");
            }

            if (string.IsNullOrWhiteSpace(fragment.Sql))
            {
                throw new ArgumentException($"The incremental SQL of {it} for the tag {TagOf(name)} is empty.");
            }

            if (LikeATag().Match(fragment.Sql) is { Success: true } nested)
            {
                throw new ArgumentException(
                    $"The incremental SQL of {it} for the tag {TagOf(name)} holds a tag itself, " +
                    $"'{nested.Value}'. A tag stands in the SQL of the transformation and nowhere else.");
            }
        }

        if (tags.FirstOrDefault(tag => !names.Contains(tag)) is { } untold)
        {
            throw new ArgumentException(
                $"The SQL of {it} has the tag {TagOf(untold)}, and the transformation has no " +
                "incremental SQL for it. Give the SQL that is to stand there in an incremental refresh, or take the tag out.");
        }

        if (fragments.FirstOrDefault(fragment => !tags.Contains(fragment.Name ?? "")) is { } unplaced)
        {
            throw new ArgumentException(
                $"{It} has incremental SQL for the tag {unplaced.Tag}, which its SQL does not have. " +
                "Put the tag where that SQL belongs, or take the incremental SQL out.");
        }
    }
}
