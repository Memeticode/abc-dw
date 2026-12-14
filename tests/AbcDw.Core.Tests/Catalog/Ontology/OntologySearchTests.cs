using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Catalog.Ontology;

/// <summary>
/// Finding objects of the ontology by words: where a word counts as found, that every word
/// has to be found, the order of what is found, and what is shown of the text around a word.
/// </summary>
public sealed class OntologySearchTests
{
    private static readonly DateTimeOffset Then = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private static OntologySearchEntry Entry(
        string id,
        OntologyObjectKind kind = OntologyObjectKind.Population,
        string? name = null,
        string? subject = null,
        string? statement = null,
        string? documentation = null,
        string[]? domains = null,
        string[]? domainNames = null,
        string[]? tags = null,
        bool removed = false,
        string? singularName = null) => new(
        new OntologyObjectSummary(id, kind, name ?? id, 1, domains ?? [], tags ?? [], Then, "ada", removed ? Then : null),
        singularName,
        subject,
        statement,
        documentation,
        domainNames ?? domains ?? []);

    /// <summary>
    /// Customers who place sales orders, a rule about that, and three populations that speak of
    /// customers only in passing: in the name of a domain, and in their documentation.
    /// </summary>
    private static readonly OntologySearchEntry[] Sales =
    [
        Entry(
            "customer",
            name: "Customers",
            singularName: "Customer",
            documentation: "A party that has placed an order.",
            domains: ["sales"],
            domainNames: ["Sales and Customer Management"],
            tags: ["core"]),
        Entry(
            "sales-order",
            name: "Sales Orders",
            singularName: "Sales Order",
            documentation: "What was ordered, by whom, and when.",
            domains: ["sales"],
            domainNames: ["Sales and Customer Management"],
            tags: ["document"]),
        Entry("customer--places--sales-order", OntologyObjectKind.Relation, name: "places"),
        Entry(
            "sales-order-requires-customer",
            OntologyObjectKind.Rule,
            name: "A sales order requires a customer",
            subject: "customer--places--sales-order",
            statement: "Every sales order must be associated with a customer."),
        Entry(
            "invoice",
            name: "Invoices or bills",
            singularName: "Invoice or bill",
            documentation: "A request for payment.\n\nIt is sent to the customer after delivery.",
            domains: ["accounting"],
            domainNames: ["Accounting"],
            tags: ["document"]),
        Entry(
            "supplier",
            name: "Suppliers",
            singularName: "Supplier",
            documentation: "Who sells to us.",
            domains: ["procurement"],
            domainNames: ["Procurement"]),

        // What a population says beside its name went with it when it was removed.
        Entry("lead", name: "Leads", documentation: "Someone who may buy.", removed: true),
    ];

    private static (string Id, OntologyMatch? Match)[] Found(OntologySearchQuery query) =>
        OntologySearch.Find(Sales, query).Select(result => (result.Object.Id, result.Match)).ToArray();

    private static string[] Ids(OntologySearchQuery query) => OntologySearch.Find(Sales, query).Select(result => result.Object.Id).ToArray();

    // Without words

    [Fact]
    public void WithoutWordsEveryObjectThatIsThereIsListedInOrderOfTheIds()
    {
        var found = OntologySearch.Find(Sales, new OntologySearchQuery());

        Assert.Equal(
            ["customer", "customer--places--sales-order", "invoice", "sales-order", "sales-order-requires-customer", "supplier"],
            found.Select(result => result.Object.Id));
        Assert.All(found, result => Assert.Null(result.Match));
        Assert.All(found, result => Assert.Null(result.Excerpt));
        Assert.Equal(Ids(new OntologySearchQuery()), Ids(new OntologySearchQuery { Text = "  \t " }));
    }

    [Fact]
    public void ARuleThatIsFoundSaysWhatItIsAboutAndWhatMustHold()
    {
        var rule = OntologySearch.Find(Sales, new OntologySearchQuery { Kind = OntologyObjectKind.Rule }).Single();

        Assert.Equal("customer--places--sales-order", rule.Subject);
        Assert.Equal("Every sales order must be associated with a customer.", rule.Statement);
        Assert.Equal("A sales order requires a customer", rule.Object.Name);
    }

    // Where a word is found, and the order that comes of it

    [Fact]
    public void WhatIsFoundComesInTheOrderOfHowPlainlyItSaysTheWord()
    {
        Assert.Equal(
            [
                // It is the ID.
                ("customer", OntologyMatch.ExactId),

                // It is in the ID.
                ("customer--places--sales-order", OntologyMatch.Id),
                ("sales-order-requires-customer", OntologyMatch.Id),

                // It is in what the knowledge domain is called.
                ("sales-order", OntologyMatch.Domain),

                // It is only in the documentation.
                ("invoice", OntologyMatch.Documentation),
            ],
            Found(new OntologySearchQuery { Text = "customer" }));
    }

    [Fact]
    public void AWordIsFoundWhateverItsCapitalsAndInTheMiddleOfAnother()
    {
        Assert.Equal(Found(new OntologySearchQuery { Text = "customer" }), Found(new OntologySearchQuery { Text = "CUSTOMER" }));
        Assert.Equal(Found(new OntologySearchQuery { Text = "customer" }), Found(new OntologySearchQuery { Text = "  Customer  " }));
        Assert.Equal(
            ["customer", "customer--places--sales-order", "sales-order-requires-customer", "sales-order", "invoice"],
            Ids(new OntologySearchQuery { Text = "ustom" }));
    }

    [Fact]
    public void TheIdThatWasAskedForComesFirstWhateverItsCapitals()
    {
        Assert.Equal(
            [
                ("sales-order", OntologyMatch.ExactId),
                ("customer--places--sales-order", OntologyMatch.Id),
                ("sales-order-requires-customer", OntologyMatch.Id),
            ],
            Found(new OntologySearchQuery { Text = "Sales-Order" }));
    }

    [Fact]
    public void AWordIsFoundInTheNameTheStatementATagAndADomain()
    {
        Assert.Equal([("supplier", OntologyMatch.Id)], Found(new OntologySearchQuery { Text = "supp" }));
        Assert.Equal([("customer--places--sales-order", OntologyMatch.Id)], Found(new OntologySearchQuery { Text = "places" }));
        Assert.Equal([("sales-order-requires-customer", OntologyMatch.Statement)], Found(new OntologySearchQuery { Text = "associated" }));
        Assert.Equal([("customer", OntologyMatch.Tag)], Found(new OntologySearchQuery { Text = "core" }));
        Assert.Equal([("supplier", OntologyMatch.Domain)], Found(new OntologySearchQuery { Text = "procurement" }));
        Assert.Equal([("invoice", OntologyMatch.Domain)], Found(new OntologySearchQuery { Text = "accounting" }));
        Assert.Equal([("invoice", OntologyMatch.Documentation)], Found(new OntologySearchQuery { Text = "delivery" }));
        Assert.Equal([("invoice", OntologyMatch.Name)], Found(new OntologySearchQuery { Text = "bill" }));
    }

    // A population is called in the plural, so what one of its members is called is looked through as well.
    [Fact]
    public void AWordIsFoundInTheSingularNameOfAPopulationAfterTheNamesAndBeforeTheStatements()
    {
        OntologySearchEntry[] people =
        [
            Entry("people", name: "People", singularName: "Person"),
            Entry("staff", name: "Staff and persons hired", singularName: "Staff member"),
            Entry("person-in-charge", name: "People in charge", singularName: "Lead"),
            Entry(
                "people-are-known-by-name",
                OntologyObjectKind.Rule,
                name: "People are known by name",
                subject: "people",
                statement: "Every person has a name."),
        ];

        var found = OntologySearch.Find(people, new OntologySearchQuery { Text = "PERSON" });

        Assert.Equal(
            [
                ("person-in-charge", OntologyMatch.Id),
                ("staff", OntologyMatch.Name),
                ("people", OntologyMatch.SingularName),
                ("people-are-known-by-name", OntologyMatch.Statement),
            ],
            found.Select(result => (result.Object.Id, result.Match!.Value)));

        // What was found is told with it, and nothing is shown around a name.
        Assert.Equal("Person", found[2].SingularName);
        Assert.Null(found[2].Excerpt);
        Assert.Null(found[3].SingularName);

        // Placed by the word it says least plainly: one is in its ID, and the other only in its singular name.
        Assert.Equal(
            [("people", OntologyMatch.SingularName)],
            OntologySearch.Find(people, new OntologySearchQuery { Text = "people person", Kind = OntologyObjectKind.Population })
                .Where(result => result.Object.Id == "people")
                .Select(result => (result.Object.Id, result.Match!.Value)));

        // Without words it is listed with what one of its members is called.
        Assert.Equal(
            ["Person", "Lead", "Staff member"],
            OntologySearch.Find(people, new OntologySearchQuery { Kind = OntologyObjectKind.Population }).Select(result => result.SingularName));
    }

    [Fact]
    public void EveryWordHasToBeFoundAndTheObjectIsPlacedByTheOneItSaysLeastPlainly()
    {
        Assert.Equal(
            [
                // Both words are in the ID.
                ("customer--places--sales-order", OntologyMatch.Id),
                ("sales-order-requires-customer", OntologyMatch.Id),

                // "order" is in its ID, and "customer" only in what its domain is called.
                ("sales-order", OntologyMatch.Domain),

                // "customer" is its ID, and "order" only in its documentation.
                ("customer", OntologyMatch.Documentation),
            ],
            Found(new OntologySearchQuery { Text = "customer order" }));

        // The invoice speaks of the customer and of no order.
        Assert.DoesNotContain("invoice", Ids(new OntologySearchQuery { Text = "customer order" }));
        Assert.Empty(Found(new OntologySearchQuery { Text = "customer warehouse" }));
        Assert.Equal(Found(new OntologySearchQuery { Text = "customer order" }), Found(new OntologySearchQuery { Text = "order   customer ORDER" }));
    }

    // What narrows a search

    [Fact]
    public void ASearchIsNarrowedToAKindADomainAndATag()
    {
        Assert.Equal(["customer", "invoice", "sales-order", "supplier"], Ids(new OntologySearchQuery { Kind = OntologyObjectKind.Population }));
        Assert.Equal(["customer--places--sales-order"], Ids(new OntologySearchQuery { Kind = OntologyObjectKind.Relation }));
        Assert.Equal(["customer", "sales-order"], Ids(new OntologySearchQuery { Domain = "sales" }));
        Assert.Equal(["invoice", "sales-order"], Ids(new OntologySearchQuery { Tag = "document" }));
        Assert.Equal(["sales-order"], Ids(new OntologySearchQuery { Tag = "document", Domain = "sales" }));
        Assert.Empty(Ids(new OntologySearchQuery { Domain = "Sales and Customer Management" }));
        Assert.Empty(Ids(new OntologySearchQuery { Domain = "sale" }));
        Assert.Empty(Ids(new OntologySearchQuery { Tag = "doc" }));
    }

    [Fact]
    public void WordsAreLookedForWithinWhatTheSearchIsNarrowedTo()
    {
        Assert.Equal(
            [("sales-order-requires-customer", OntologyMatch.Id)],
            Found(new OntologySearchQuery { Text = "customer", Kind = OntologyObjectKind.Rule }));
        Assert.Equal(
            [("customer", OntologyMatch.ExactId), ("sales-order", OntologyMatch.Domain)],
            Found(new OntologySearchQuery { Text = "customer", Domain = "sales" }));
        Assert.Equal(
            [("invoice", OntologyMatch.Documentation)], Found(new OntologySearchQuery { Text = "customer", Domain = "accounting" }));
    }

    [Fact]
    public void WhatWasRemovedIsFoundOnlyWhenItIsAskedFor()
    {
        Assert.Empty(Found(new OntologySearchQuery { Text = "lead" }));
        Assert.Equal([("lead", OntologyMatch.ExactId)], Found(new OntologySearchQuery { Text = "lead", IncludeRemoved = true }));
        Assert.Equal([("lead", OntologyMatch.Documentation)], Found(new OntologySearchQuery { Text = "may buy", IncludeRemoved = true }));
        Assert.Contains("lead", Ids(new OntologySearchQuery { IncludeRemoved = true }));
        Assert.True(OntologySearch.Find(Sales, new OntologySearchQuery { Text = "lead", IncludeRemoved = true })[0].Object.IsRemoved);
    }

    // What is shown of the text

    [Fact]
    public void WordsFoundInAStatementOrInDocumentationAreShownWithTheTextAroundThem()
    {
        var inStatement = OntologySearch.Find(Sales, new OntologySearchQuery { Text = "associated" }).Single();
        var inDocumentation = OntologySearch.Find(Sales, new OntologySearchQuery { Text = "delivery" }).Single();
        var inTheId = OntologySearch.Find(Sales, new OntologySearchQuery { Text = "supplier" }).Single();

        Assert.Equal("Every sales order must be associated with a customer.", inStatement.Excerpt);

        // On one line, whatever lines the documentation has.
        Assert.Equal("A request for payment. It is sent to the customer after delivery.", inDocumentation.Excerpt);
        Assert.Null(inTheId.Excerpt);
    }

    [Fact]
    public void ALongTextIsShownAroundTheWordWithAMarkWhereItGoesOn()
    {
        var before = string.Concat(Enumerable.Repeat("one two three ", 10));
        var after = string.Concat(Enumerable.Repeat(" four five six", 10));
        var entry = Entry("term", documentation: before + "NEEDLE" + after);

        var result = OntologySearch.Find([entry], new OntologySearchQuery { Text = "needle" }).Single();

        Assert.Equal(OntologyMatch.Documentation, result.Match);
        Assert.StartsWith("…", result.Excerpt);
        Assert.EndsWith("…", result.Excerpt);
        Assert.Contains("three NEEDLE four", result.Excerpt);
        Assert.Equal(60, OntologySearch.ExcerptContext);
        Assert.InRange(result.Excerpt!.Length, 100, (2 * OntologySearch.ExcerptContext) + "NEEDLE".Length + 2);
    }

    [Fact]
    public void ATextThatStartsOrEndsNearTheWordHasNoMarkThere()
    {
        var atTheStart = Entry("term", documentation: "Needle first, and then " + new string('x', 200));
        var atTheEnd = Entry("term", documentation: new string('x', 200) + " and at last the needle");

        Assert.StartsWith("Needle first", OntologySearch.Find([atTheStart], new OntologySearchQuery { Text = "needle" }).Single().Excerpt);
        Assert.EndsWith("the needle", OntologySearch.Find([atTheEnd], new OntologySearchQuery { Text = "needle" }).Single().Excerpt);
    }

    // A character that takes two places in the text is shown whole or not at all.
    [Fact]
    public void AnExcerptDoesNotCutACharacterInHalf()
    {
        // Sixty places before the word and sixty after it both fall in the middle of a face.
        var faces = string.Concat(Enumerable.Repeat("😀", 40));
        var entry = Entry("term", documentation: faces + "xneedley" + faces);

        var excerpt = OntologySearch.Find([entry], new OntologySearchQuery { Text = "needle" }).Single().Excerpt!;

        Assert.True(IsWellFormed(excerpt), excerpt);
        Assert.Contains("😀xneedley😀", excerpt);
        Assert.StartsWith("…😀", excerpt);
        Assert.EndsWith("😀…", excerpt);
    }

    private static bool IsWellFormed(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            if (char.IsHighSurrogate(text[index]))
            {
                if (index + 1 >= text.Length || !char.IsLowSurrogate(text[index + 1]))
                {
                    return false;
                }

                index++;
            }
            else if (char.IsLowSurrogate(text[index]))
            {
                return false;
            }
        }

        return true;
    }

    // What can be asked

    [Fact]
    public void TheWordsOfASearchAreWhatBlanksSetApartEachOnce()
    {
        Assert.Equal(["sales", "order"], new OntologySearchQuery { Text = "  sales\torder \n SALES " }.Words);
        Assert.Empty(new OntologySearchQuery().Words);
        Assert.Empty(new OntologySearchQuery { Text = "   " }.Words);
    }

    [Fact]
    public void ASearchThatAsksTooMuchOrForAKindThereIsNotIsRefused()
    {
        new OntologySearchQuery { Text = new string('a', 500) }.Check();

        Assert.Equal(
            "The text to search for has 501 characters. The most allowed is 500.",
            Assert.Throws<ArgumentException>(() => OntologySearch.Find(Sales, new OntologySearchQuery { Text = new string('a', 501) })).Message);
        Assert.Equal(
            "'7' is not a kind of object of the ontology.",
            Assert.Throws<ArgumentException>(() => OntologySearch.Find(Sales, new OntologySearchQuery { Kind = (OntologyObjectKind)7 })).Message);
    }
}
