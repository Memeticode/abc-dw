namespace AbcDw;

/// <summary>
/// Finds objects of the ontology by words: in their IDs, their names, the singular names of
/// populations, the statements of rules, their tags, the knowledge domains they are filed
/// under, and their documentation.
/// </summary>
/// <remarks>
/// <para>
/// The search is plain. A word is found where a text holds it, whatever its capitals, also in
/// the middle of another word, and an object is found when it holds every word somewhere. No
/// word is taken for another that sounds or means alike, and nothing is ranked by how often
/// it is said.
/// </para>
/// <para>
/// What is found comes in an order that tells how it was found: an object whose ID is what
/// was asked for first, then the ones with the words in their ID, in their name, in their
/// singular name, in their statement, in a tag, in a knowledge domain, and last the ones that
/// only say them in their documentation. An object is placed by the word it holds least
/// plainly, and objects that are found alike come in order of their IDs.
/// </para>
/// <para>
/// The words are compared here and not by the database, whose own comparison of text differs
/// from engine to engine. So the same search finds the same objects in the same order every
/// time and on every engine.
/// </para>
/// </remarks>
public static class OntologySearch
{
    /// <summary>How many characters of a text are shown on each side of a word that was found in it.</summary>
    public const int ExcerptContext = 60;

    /// <summary>Finds the objects that a search asks for among the ones given.</summary>
    /// <param name="entries">The objects to look through, each with its texts.</param>
    /// <param name="query">What to look for.</param>
    /// <returns>What was found, in the order the class describes. Everything that passes the query's filters when it has no words.</returns>
    /// <exception cref="ArgumentException">The query breaks a rule that <see cref="OntologySearchQuery.Check"/> checks.</exception>
    public static IReadOnlyList<OntologySearchResult> Find(IEnumerable<OntologySearchEntry> entries, OntologySearchQuery query)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(query);
        query.Check();
        var words = query.Words;
        var whole = (query.Text ?? "").Trim();

        var found = new List<OntologySearchResult>();
        foreach (var entry in entries)
        {
            var listed = entry.Object;
            if ((listed.IsRemoved && !query.IncludeRemoved)
                || (query.Kind is { } kind && listed.Kind != kind)
                || (query.Domain is { } domain && !listed.Domains.Contains(domain, StringComparer.Ordinal))
                || (query.Tag is { } tag && !listed.Tags.Contains(tag, StringComparer.Ordinal)))
            {
                continue;
            }

            if (words.Count == 0)
            {
                found.Add(new OntologySearchResult(listed, entry.SingularName, entry.Subject, entry.Statement, null, null));
                continue;
            }

            // Each word is found where it is said most plainly, and the object is placed by the word it says least plainly.
            var places = words.Select(word => WhereFound(entry, word)).ToArray();
            if (places.Any(place => place is null))
            {
                continue;
            }

            var match = string.Equals(whole, listed.Id, StringComparison.OrdinalIgnoreCase)
                ? OntologyMatch.ExactId
                : places.Max()!.Value;
            var shown = match switch
            {
                OntologyMatch.Statement => entry.Statement,
                OntologyMatch.Documentation => entry.Documentation,
                _ => null,
            };
            found.Add(new OntologySearchResult(
                listed,
                entry.SingularName,
                entry.Subject,
                entry.Statement,
                match,
                shown is null ? null : Excerpt(shown, words[Array.IndexOf(places, match)])));
        }

        return found
            .OrderBy(result => result.Match is { } match ? (int)match : -1)
            .ThenBy(result => result.Object.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Where an object says a word most plainly, or null when it does not say it.</summary>
    private static OntologyMatch? WhereFound(OntologySearchEntry entry, string word)
    {
        var listed = entry.Object;
        if (Says(listed.Id, word))
        {
            return OntologyMatch.Id;
        }

        if (Says(listed.Name, word))
        {
            return OntologyMatch.Name;
        }

        if (Says(entry.SingularName, word))
        {
            return OntologyMatch.SingularName;
        }

        if (Says(entry.Statement, word))
        {
            return OntologyMatch.Statement;
        }

        if (listed.Tags.Any(tag => Says(tag, word)))
        {
            return OntologyMatch.Tag;
        }

        if (listed.Domains.Any(domain => Says(domain, word)) || entry.DomainNames.Any(name => Says(name, word)))
        {
            return OntologyMatch.Domain;
        }

        return Says(entry.Documentation, word) ? OntologyMatch.Documentation : null;
    }

    private static bool Says(string? text, string word) => text?.Contains(word, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// The part of a text around the first place it says a word, on one line, with a mark at
    /// each end where more of the text goes on.
    /// </summary>
    private static string Excerpt(string text, string word)
    {
        var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase);
        var from = Math.Max(0, at - ExcerptContext);
        var to = Math.Min(text.Length, at + word.Length + ExcerptContext);

        // A character that takes two places is not cut in half.
        if (from > 0 && char.IsLowSurrogate(text[from]))
        {
            from--;
        }

        if (to < text.Length && char.IsLowSurrogate(text[to]))
        {
            to++;
        }

        var part = string.Join(' ', text[from..to].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return (from > 0 ? "…" : "") + part + (to < text.Length ? "…" : "");
    }
}

/// <summary>What to look for among the objects of the ontology.</summary>
public sealed record OntologySearchQuery
{
    /// <summary>The longest <see cref="Text"/> allowed, in characters.</summary>
    public const int MaxTextLength = 500;

    /// <summary>
    /// The words to find, set apart by blanks. An object is found when it says every one of
    /// them somewhere. Null, or nothing but blanks, to find every object the rest lets through.
    /// </summary>
    public string? Text { get; init; }

    /// <summary>The kind of object to find, or null for every kind.</summary>
    public OntologyObjectKind? Kind { get; init; }

    /// <summary>The ID of a knowledge domain the objects have to be filed under, or null for any and none.</summary>
    public string? Domain { get; init; }

    /// <summary>A tag the objects have to have, or null for any and none.</summary>
    public string? Tag { get; init; }

    /// <summary>
    /// True to find the objects that were removed as well. Such an object is found by its ID,
    /// its name, and its documentation: its tags, its knowledge domains, the singular name of
    /// a population, and the statement of a rule went with it.
    /// </summary>
    public bool IncludeRemoved { get; init; }

    /// <summary>The words of <see cref="Text"/>, each once, as they were written.</summary>
    public IReadOnlyList<string> Words => (Text ?? "")
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    /// <summary>Checks that the search can be made.</summary>
    /// <exception cref="ArgumentException">The text is too long, or the kind is not one there is.</exception>
    public void Check()
    {
        if (Text is { Length: > MaxTextLength })
        {
            throw new ArgumentException(
                $"The text to search for has {Text.Length} characters. The most allowed is {MaxTextLength}.");
        }

        if (Kind is { } kind && !Enum.IsDefined(kind))
        {
            throw new ArgumentException($"'{kind}' is not a kind of object of the ontology.");
        }
    }
}

/// <summary>An object of the ontology with the texts a search looks through.</summary>
/// <param name="Object">The object as it is listed: its ID, its name, its knowledge domains, and its tags.</param>
/// <param name="SingularName">For a population that is there, what one of its members is called. Null otherwise.</param>
/// <param name="Subject">For a rule that is there, what it is about. Null otherwise.</param>
/// <param name="Statement">For a rule that is there, what it says must hold. Null otherwise.</param>
/// <param name="Documentation">Its documentation, or null when it has none or it is not to be looked through.</param>
/// <param name="DomainNames">What the knowledge domains it is filed under are called.</param>
public sealed record OntologySearchEntry(
    OntologyObjectSummary Object,
    string? SingularName,
    string? Subject,
    string? Statement,
    string? Documentation,
    IReadOnlyList<string> DomainNames);

/// <summary>An object a search found, and how it was found.</summary>
/// <param name="Object">The object as it is listed.</param>
/// <param name="SingularName">For a population that is there, what one of its members is called. Null otherwise.</param>
/// <param name="Subject">For a rule that is there, what it is about. Null otherwise.</param>
/// <param name="Statement">For a rule that is there, what it says must hold. Null otherwise.</param>
/// <param name="Match">Where the words were found, or null when the search had no words.</param>
/// <param name="Excerpt">
/// For words found in the statement or the documentation, the text around the first of them.
/// Null otherwise.
/// </param>
public sealed record OntologySearchResult(
    OntologyObjectSummary Object, string? SingularName, string? Subject, string? Statement, OntologyMatch? Match, string? Excerpt);

/// <summary>Where a search found its words in an object, from the plainest to the least plain.</summary>
public enum OntologyMatch
{
    /// <summary>What was asked for is the object's ID.</summary>
    ExactId,

    /// <summary>Every word is in the ID.</summary>
    Id,

    /// <summary>Every word is in the ID or the name.</summary>
    Name,

    /// <summary>A word is in the singular name of the population, and none is said less plainly.</summary>
    SingularName,

    /// <summary>A word is in the statement of the rule, and none is said less plainly.</summary>
    Statement,

    /// <summary>A word is in a tag, and none is said less plainly.</summary>
    Tag,

    /// <summary>A word is in the ID or the name of a knowledge domain the object is filed under, and none is said less plainly.</summary>
    Domain,

    /// <summary>A word is in the documentation and nowhere plainer.</summary>
    Documentation,
}
