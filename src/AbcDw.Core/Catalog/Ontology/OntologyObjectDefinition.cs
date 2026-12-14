using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// What is written of one object of the business ontology, whatever its kind: its ID, what it
/// is called, its documentation, the knowledge domains it is filed under, and its tags.
/// </summary>
/// <remarks>
/// <para>
/// The ontology says what the business talks about, in the words of the business and apart
/// from where any data is kept. It is made of three kinds of object: a population
/// (<see cref="OntologyPopulationDefinition"/>), a relation between the members of two
/// populations (<see cref="OntologyRelationDefinition"/>), and a rule about a population or a
/// relation (<see cref="OntologyRuleDefinition"/>). There is no other kind: what is called an
/// entity or a class elsewhere is a population here.
/// </para>
/// <para>
/// This is a definition as a person writes it, and the only thing that is written.
/// <see cref="OntologyController"/> registers, changes, and removes definitions and keeps
/// every version of each, as <see cref="OntologyRevision"/> describes. What the definitions
/// say of each other is read as an <see cref="OntologyGraph"/>. What is registered is kept in
/// the <c>ontology</c> schema.
/// </para>
/// <para>
/// The knowledge domains and the tags of an object are for finding it. They say nothing about
/// who is a member of a population, what a relation holds between, or what a rule asks.
/// </para>
/// </remarks>
public abstract class OntologyObjectDefinition
{
    /// <summary>
    /// The longest <see cref="Name"/> allowed, in characters, and the longest
    /// <see cref="OntologyPopulationDefinition.SingularName"/>.
    /// </summary>
    public const int MaxNameLength = 200;

    /// <summary>The longest <see cref="Documentation"/> allowed, in characters.</summary>
    public const int MaxDocumentationLength = 100_000;

    /// <summary>The most knowledge domains one object can be filed under.</summary>
    public const int MaxDomains = 50;

    /// <summary>The most tags one object can have.</summary>
    public const int MaxTags = 50;

    /// <summary>The longest tag allowed, in characters.</summary>
    public const int MaxTagLength = 50;

    /// <summary>
    /// What a tag looks like: words of lower-case ASCII letters and digits, joined by single
    /// hyphens, such as <c>master-data</c>.
    /// </summary>
    public const string TagPattern = @"^[a-z0-9]+(-[a-z0-9]+)*\z";

    /// <summary>Which of the three kinds of object this is.</summary>
    public abstract OntologyObjectKind Kind { get; }

    /// <summary>
    /// The object's ID, written as <see cref="OntologyId"/> describes. No two objects of the
    /// ontology have the same ID, whatever their kinds. It is set when the object is
    /// registered and cannot be changed afterwards.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// What the object is called where it is shown to people. A population is called as the
    /// collection it is, in the plural, such as <c>Sales Orders</c>, and says what one of its
    /// members is called beside it, as its
    /// <see cref="OntologyPopulationDefinition.SingularName"/>.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// What the object means, written in Markdown: as much as it takes to say it, with its
    /// reasons, its limits, and examples. Null when nothing has been written yet.
    /// </summary>
    public string? Documentation { get; init; }

    /// <summary>
    /// The IDs of the knowledge domains the object is filed under, such as <c>sales</c> and
    /// <c>accounting</c>. A domain is a subject, not a part of the organization.
    /// </summary>
    public IReadOnlyList<string> Domains { get; init; } = [];

    /// <summary>Words the object can be found by, each written as <see cref="TagPattern"/> describes.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>How the object is written in messages, for example <c>population 'customer'</c>.</summary>
    public string Label => LabelOf(Kind, Id);

    /// <summary>How an object of a kind is written in messages, for example <c>population 'customer'</c>.</summary>
    public static string LabelOf(OntologyObjectKind kind, string id) => $"{kind.ToString().ToLowerInvariant()} '{id}'";

    /// <summary>
    /// Checks that the definition can be registered, as far as it can be told without the
    /// database. Whether what it names is there is not looked at.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The ID is not written as one of its kind, there is no name, the name or the
    /// documentation is too long, a knowledge domain or a tag is not written as one, is listed
    /// twice, or there are too many of them, or the definition breaks a rule of its kind.
    /// </exception>
    public void Check()
    {
        CheckId();
        CheckName(Name, "name");

        if (Documentation is { Length: > MaxDocumentationLength })
        {
            throw new ArgumentException(
                $"The documentation of {Label} has {Documentation.Length} characters. " +
                $"The most allowed is {MaxDocumentationLength}.");
        }

        CheckList(Domains, MaxDomains, "knowledge domains it is filed under");
        if (Domains.FirstOrDefault(domain => !OntologyId.IsPlain(domain)) is { } unwritable)
        {
            throw new ArgumentException(
                $"{Kind} '{Id}' cannot be filed under '{unwritable}'. The ID of a knowledge domain is 1 to " +
                $"{OntologyId.MaxPlainLength} characters: {OntologyId.PlainRule}.");
        }

        CheckList(Tags, MaxTags, "tags it has");
        if (Tags.FirstOrDefault(tag => !IsTag(tag)) is { } untaggable)
        {
            throw new ArgumentException(
                $"{Kind} '{Id}' cannot have the tag '{untaggable}'. A tag is 1 to {MaxTagLength} characters: " +
                "lower-case words of ASCII letters and digits, joined by single hyphens, such as 'master-data'.");
        }

        CheckKind();
    }

    /// <summary>Whether a word is written as a tag, and is no longer than <see cref="MaxTagLength"/>.</summary>
    public static bool IsTag(string? tag) =>
        !string.IsNullOrEmpty(tag) && tag.Length <= MaxTagLength && Regex.IsMatch(tag, TagPattern);

    /// <summary>
    /// The definition as it is registered: its name and its other short texts without blanks
    /// around them, its documentation with every line ending the same and nothing after its
    /// last line, and its knowledge domains and tags in order.
    /// </summary>
    /// <remarks>
    /// Two definitions that say the same are then the same, whatever order their domains and
    /// tags were given in. Nothing that says something is changed: an ID is never put right.
    /// </remarks>
    internal abstract OntologyObjectDefinition AsRegistered();

    /// <summary>Checks that the ID is written as one of an object of this kind.</summary>
    protected abstract void CheckId();

    /// <summary>Checks the rules of this kind of object, once those of every kind are met.</summary>
    protected abstract void CheckKind();

    /// <summary>Checks that the ID is a plain one, which is what a population and a rule have.</summary>
    protected void CheckPlainId()
    {
        if (!OntologyId.IsPlain(Id))
        {
            throw new ArgumentException(
                $"'{Id}' cannot be the ID of a {Kind.ToString().ToLowerInvariant()}. It must be 1 to " +
                $"{OntologyId.MaxPlainLength} characters: {OntologyId.PlainRule}.");
        }
    }

    /// <summary>Checks that a name is given and is no longer than <see cref="MaxNameLength"/>.</summary>
    /// <param name="name">The name, as it was written.</param>
    /// <param name="what">Which name it is, for a message, such as <c>name</c> or <c>singular name</c>.</param>
    /// <param name="says">
    /// What that name says, for the message that it is missing, such as <c>what one of its
    /// members is called</c>. Null for a name that needs no telling.
    /// </param>
    protected void CheckName(string? name, string what, string? says = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException($"{Kind} '{Id}' needs a {what}{(says is null ? "" : $", which says {says}")}.");
        }

        if (name.Trim().Length > MaxNameLength)
        {
            throw new ArgumentException(
                $"The {what} of {Label} has {name.Trim().Length} characters. The most allowed is {MaxNameLength}.");
        }
    }

    /// <summary>Checks that a list names nothing twice and is no longer than it may be.</summary>
    /// <param name="items">The list.</param>
    /// <param name="most">The most it may hold.</param>
    /// <param name="what">What the list is of, for a message, such as <c>tags it has</c>.</param>
    protected void CheckList(IReadOnlyList<string> items, int most, string what)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count > most)
        {
            throw new ArgumentException($"{Kind} '{Id}' lists {items.Count} {what}. The most allowed is {most}.");
        }

        if (items.Contains(null!))
        {
            throw new ArgumentException($"{Kind} '{Id}' lists something that is missing among the {what}.");
        }

        var listed = new HashSet<string>(StringComparer.Ordinal);
        if (items.FirstOrDefault(item => !listed.Add(item)) is { } twice)
        {
            throw new ArgumentException($"{Kind} '{Id}' lists '{twice}' more than once among the {what}.");
        }
    }

    /// <summary>Short text without the blanks around it.</summary>
    private protected static string Trimmed(string text) => OneLineEnding(text).Trim();

    /// <summary>
    /// Markdown with every line ending as LF, without empty lines before it and without blanks
    /// after it, or null when it says nothing.
    /// </summary>
    private protected static string? Markdown(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : OneLineEnding(text).TrimStart('\n').TrimEnd();

    /// <summary>The members of a set in one order, so that the order they were given in does not tell two sets apart.</summary>
    private protected static string[] InOrder(IEnumerable<string> items) => items.Order(StringComparer.Ordinal).ToArray();

    private static string OneLineEnding(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
}

/// <summary>The kinds of object the ontology is made of.</summary>
public enum OntologyObjectKind
{
    /// <summary>A collection of things the business talks about, such as customers or sales orders.</summary>
    Population,

    /// <summary>
    /// How the members of one population relate to the members of another, such as a customer
    /// placing a sales order.
    /// </summary>
    Relation,

    /// <summary>A statement that holds for the members of a population, or for what a relation relates.</summary>
    Rule,
}
