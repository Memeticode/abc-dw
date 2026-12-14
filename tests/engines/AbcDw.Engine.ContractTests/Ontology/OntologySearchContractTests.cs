using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Finding the objects of the ontology that are registered: by words in what was written of
/// them, and by their kind, a knowledge domain, and a tag, with the same answer on every engine.
/// </summary>
public abstract class OntologySearchContractTests(SqlEngineFixture engine) : OntologyContractTests(engine)
{
    private async Task<(string Id, OntologyMatch? Match)[]> FoundAsync(OntologySearchQuery query) =>
        (await Ontology.SearchAsync(query)).Select(result => (result.Object.Id, result.Match)).ToArray();

    private async Task<string[]> IdsAsync(OntologySearchQuery query) =>
        (await Ontology.SearchAsync(query)).Select(result => result.Object.Id).ToArray();

    /// <summary>
    /// Customers who place sales orders, a rule about that, and populations that speak of
    /// customers only in what their domain is called or in their documentation.
    /// </summary>
    private async Task RegisterSalesAsync()
    {
        await Ontology.AddDomainAsync(Domain("sales", "Sales and Customer Management"));
        await Ontology.AddDomainAsync(Domain("accounting", "Accounting"));
        await RegisterAsync(
            Population(
                "customer",
                name: "Customers",
                documentation: "A party that has placed an order.",
                domains: ["sales"],
                tags: ["core"],
                singularName: "Customer"),
            Population(
                "sales-order",
                name: "Sales Orders",
                documentation: "What was ordered, by whom, and when.",
                domains: ["sales"],
                tags: ["document"],
                singularName: "Sales Order"),
            Relation("customer", "places", "sales-order"),
            Rule(
                "sales-order-requires-customer",
                "customer--places--sales-order",
                statement: "Every sales order must be associated with a customer.",
                name: "A sales order requires a customer"),
            Population(
                "invoice",
                name: "Invoices or bills",
                documentation: "A request for payment.\n\nIt is sent to the customer after delivery.",
                domains: ["accounting"],
                tags: ["document"],
                singularName: "Invoice or bill"),
            Population("supplier", name: "Suppliers", documentation: "Who sells to us.", singularName: "Supplier"));
    }

    [Fact]
    public async Task ASearchFindsWhatSaysItsWordsThePlainestFirst()
    {
        await RegisterSalesAsync();

        Assert.Equal(
            [
                ("customer", OntologyMatch.ExactId),
                ("customer--places--sales-order", OntologyMatch.Id),
                ("sales-order-requires-customer", OntologyMatch.Id),
                ("sales-order", OntologyMatch.Domain),
                ("invoice", OntologyMatch.Documentation),
            ],
            await FoundAsync(new OntologySearchQuery { Text = "CUSTOMER" }));
        Assert.Equal([("invoice", OntologyMatch.Name)], await FoundAsync(new OntologySearchQuery { Text = "bill" }));
        Assert.Equal(
            [("sales-order-requires-customer", OntologyMatch.Statement)], await FoundAsync(new OntologySearchQuery { Text = "associated" }));
        Assert.Equal([("customer", OntologyMatch.Tag)], await FoundAsync(new OntologySearchQuery { Text = "core" }));
        Assert.Equal([("invoice", OntologyMatch.Domain)], await FoundAsync(new OntologySearchQuery { Text = "accounting" }));
        Assert.Equal([("supplier", OntologyMatch.Documentation)], await FoundAsync(new OntologySearchQuery { Text = "sells" }));
        Assert.Empty(await FoundAsync(new OntologySearchQuery { Text = "warehouse" }));
    }

    [Fact]
    public async Task EveryWordHasToBeSaidSomewhere()
    {
        await RegisterSalesAsync();

        Assert.Equal(
            [
                ("customer--places--sales-order", OntologyMatch.Id),
                ("sales-order-requires-customer", OntologyMatch.Id),
                ("sales-order", OntologyMatch.Domain),
                ("customer", OntologyMatch.Documentation),
            ],
            await FoundAsync(new OntologySearchQuery { Text = "customer order" }));
        Assert.Empty(await FoundAsync(new OntologySearchQuery { Text = "customer warehouse" }));
    }

    [Fact]
    public async Task WithoutWordsItListsWhatIsThereWithWhatARuleIsAboutAndSays()
    {
        await RegisterSalesAsync();

        var all = await Ontology.SearchAsync(new OntologySearchQuery());
        var rule = all.Single(result => result.Object.Kind is OntologyObjectKind.Rule);
        var customer = all.Single(result => result.Object.Id == "customer");

        Assert.Equal(
            ["customer", "customer--places--sales-order", "invoice", "sales-order", "sales-order-requires-customer", "supplier"],
            all.Select(result => result.Object.Id));
        Assert.All(all, result => Assert.Null(result.Match));
        Assert.Equal("customer--places--sales-order", rule.Subject);
        Assert.Equal("Every sales order must be associated with a customer.", rule.Statement);
        Assert.Null(customer.Subject);
        Assert.Null(customer.Statement);
        Assert.Null(rule.SingularName);
        Assert.Equal("Customers", customer.Object.Name);
        Assert.Equal("Customer", customer.SingularName);
        Assert.Equal(["sales"], customer.Object.Domains);
        Assert.Equal(["core"], customer.Object.Tags);
        Assert.Equal(1, customer.Object.Revision);
    }

    [Fact]
    public async Task ASearchIsNarrowedToAKindADomainAndATag()
    {
        await RegisterSalesAsync();

        Assert.Equal(
            ["customer", "invoice", "sales-order", "supplier"], await IdsAsync(new OntologySearchQuery { Kind = OntologyObjectKind.Population }));
        Assert.Equal(["sales-order-requires-customer"], await IdsAsync(new OntologySearchQuery { Kind = OntologyObjectKind.Rule }));
        Assert.Equal(["customer", "sales-order"], await IdsAsync(new OntologySearchQuery { Domain = "sales" }));
        Assert.Equal(["invoice", "sales-order"], await IdsAsync(new OntologySearchQuery { Tag = "document" }));
        Assert.Equal(["invoice"], await IdsAsync(new OntologySearchQuery { Tag = "document", Domain = "accounting" }));
        Assert.Equal(
            [("customer", OntologyMatch.ExactId), ("sales-order", OntologyMatch.Domain)],
            await FoundAsync(new OntologySearchQuery { Text = "customer", Domain = "sales" }));
        Assert.Equal(
            [("sales-order-requires-customer", OntologyMatch.Id)],
            await FoundAsync(new OntologySearchQuery { Text = "customer", Kind = OntologyObjectKind.Rule }));
        Assert.Empty(await IdsAsync(new OntologySearchQuery { Domain = "procurement" }));
    }

    [Fact]
    public async Task WhatIsFoundInAStatementOrInDocumentationIsShownWithTheTextAroundIt()
    {
        await RegisterSalesAsync();

        var inStatement = (await Ontology.SearchAsync(new OntologySearchQuery { Text = "associated" })).Single();
        var inDocumentation = (await Ontology.SearchAsync(new OntologySearchQuery { Text = "delivery" })).Single();

        Assert.Equal("Every sales order must be associated with a customer.", inStatement.Excerpt);
        Assert.Equal("A request for payment. It is sent to the customer after delivery.", inDocumentation.Excerpt);
    }

    [Fact]
    public async Task ASearchFindsWhatAnObjectSaysNowAndNotWhatItSaidBefore()
    {
        await RegisterSalesAsync();

        await Ontology.ChangeAsync(
            Population("supplier", name: "Vendors", documentation: "Who we buy from.", tags: ["partner"], singularName: "Vendor"));
        await Ontology.ChangeAsync(
            Rule(
                "sales-order-requires-customer",
                "customer--places--sales-order",
                statement: "A sales order names the customer who placed it.",
                name: "A sales order requires a customer"));
        await Ontology.ChangeDomainAsync(Domain("accounting", "Finance"));

        Assert.Equal([("supplier", OntologyMatch.Name)], await FoundAsync(new OntologySearchQuery { Text = "vendor" }));
        Assert.Equal([("supplier", OntologyMatch.Tag)], await FoundAsync(new OntologySearchQuery { Text = "partner" }));
        Assert.Empty(await FoundAsync(new OntologySearchQuery { Text = "sells" }));
        Assert.Empty(await FoundAsync(new OntologySearchQuery { Text = "associated" }));
        Assert.Equal(
            [("sales-order-requires-customer", OntologyMatch.Statement)], await FoundAsync(new OntologySearchQuery { Text = "names" }));
        Assert.Equal([("invoice", OntologyMatch.Domain)], await FoundAsync(new OntologySearchQuery { Text = "finance" }));
    }

    [Fact]
    public async Task WhatWasRemovedIsFoundOnlyWhenItIsAskedForAndByWhatItsRowStillHolds()
    {
        await RegisterSalesAsync();
        await Ontology.RemoveAsync("invoice");

        Assert.Empty(await FoundAsync(new OntologySearchQuery { Text = "invoice" }));
        Assert.DoesNotContain("invoice", await IdsAsync(new OntologySearchQuery()));

        var found = (await Ontology.SearchAsync(new OntologySearchQuery { Text = "invoice", IncludeRemoved = true })).Single();
        Assert.Equal(OntologyMatch.ExactId, found.Match);
        Assert.True(found.Object.IsRemoved);
        Assert.Equal(2, found.Object.Revision);
        Assert.Equal(
            [("invoice", OntologyMatch.Documentation)], await FoundAsync(new OntologySearchQuery { Text = "payment", IncludeRemoved = true }));

        // Its tag and what it was filed under went with it.
        Assert.Equal(["sales-order"], await IdsAsync(new OntologySearchQuery { Tag = "document", IncludeRemoved = true }));
        Assert.Empty(await IdsAsync(new OntologySearchQuery { Domain = "accounting", IncludeRemoved = true }));
        Assert.Contains("invoice", await IdsAsync(new OntologySearchQuery { IncludeRemoved = true }));
    }

    // A population is called in the plural, so it is found by what one of its members is called as well.
    [Fact]
    public async Task APopulationIsFoundByItsSingularNameAfterTheOnesFoundByTheirNames()
    {
        await RegisterAsync(
            Population("people", name: "People", singularName: "Person"),
            Population("staff", name: "Staff and persons hired", singularName: "Staff member"),
            Population("person-in-charge", name: "People in charge", singularName: "Lead"),
            Rule("people-are-known-by-name", "people", statement: "Every person has a name.", name: "People are known by name"));

        Assert.Equal(
            [
                ("person-in-charge", OntologyMatch.Id),
                ("staff", OntologyMatch.Name),
                ("people", OntologyMatch.SingularName),
                ("people-are-known-by-name", OntologyMatch.Statement),
            ],
            await FoundAsync(new OntologySearchQuery { Text = "PERSON" }));
        var listed = await Ontology.SearchAsync(new OntologySearchQuery());
        Assert.Equal("Person", listed.Single(found => found.Object.Id == "people").SingularName);
        Assert.Null(listed.Single(found => found.Object.Kind is OntologyObjectKind.Rule).SingularName);

        // By what it is called now, and not by what it was called before.
        await Ontology.ChangeAsync(Population("people", name: "People", singularName: "Human being"));
        Assert.DoesNotContain("people", await IdsAsync(new OntologySearchQuery { Text = "person" }));
        Assert.Equal([("people", OntologyMatch.SingularName)], await FoundAsync(new OntologySearchQuery { Text = "human" }));

        // The singular name goes with a population that is removed. Its ID and its name stay to find it by.
        await Ontology.RemoveAsync("people-are-known-by-name");
        await Ontology.RemoveAsync("people");
        Assert.Empty(await FoundAsync(new OntologySearchQuery { Text = "human", IncludeRemoved = true }));
        var removed = (await Ontology.SearchAsync(new OntologySearchQuery { Text = "people", IncludeRemoved = true }))
            .Single(found => found.Object.Id == "people");
        Assert.True(removed.Object.IsRemoved);
        Assert.Equal(OntologyMatch.ExactId, removed.Match);
        Assert.Null(removed.SingularName);

        // What it said when it went is still read with it.
        Assert.Equal(
            "Human being", Assert.IsType<OntologyPopulationDefinition>((await Ontology.GetAsync("people"))!.Definition).SingularName);
    }

    // The words are compared by the core, so an engine's own way with capitals, accents, and hyphens does not show.
    [Fact]
    public async Task TextIsComparedTheSameWayOnEveryEngine()
    {
        await RegisterAsync(
            Population("kunde", name: "Kundengröße", documentation: "Die GRÖSSE eines Kunden. Ærø, Århus."),
            Population("sales-order", name: "Sales Order"),
            Population("salesorder", name: "Without a hyphen"),
            Population("resume", name: "Résumé"));

        Assert.Equal([("kunde", OntologyMatch.Name)], await FoundAsync(new OntologySearchQuery { Text = "KUNDENGRÖ" }));
        Assert.Equal([("kunde", OntologyMatch.Documentation)], await FoundAsync(new OntologySearchQuery { Text = "århus" }));

        // A letter is the same letter in capitals, and no other: ß is not SS, and e is not é.
        Assert.Equal([("kunde", OntologyMatch.Documentation)], await FoundAsync(new OntologySearchQuery { Text = "grösse" }));
        Assert.Empty(await FoundAsync(new OntologySearchQuery { Text = "kundengrösse" }));
        Assert.Equal([("resume", OntologyMatch.ExactId)], await FoundAsync(new OntologySearchQuery { Text = "resume" }));
        Assert.Equal([("resume", OntologyMatch.Name)], await FoundAsync(new OntologySearchQuery { Text = "résumé" }));

        // A hyphen is a character like any other.
        Assert.Equal([("sales-order", OntologyMatch.ExactId)], await FoundAsync(new OntologySearchQuery { Text = "sales-order" }));
        Assert.Equal([("salesorder", OntologyMatch.ExactId)], await FoundAsync(new OntologySearchQuery { Text = "salesorder" }));
        Assert.Equal(
            [("sales-order", OntologyMatch.Id), ("salesorder", OntologyMatch.Id)], await FoundAsync(new OntologySearchQuery { Text = "sales" }));
    }

    [Fact]
    public async Task ASearchThatCannotBeMadeIsRefusedBeforeTheDatabaseIsAsked()
    {
        await Assert.ThrowsAsync<ArgumentException>(
            () => Ontology.SearchAsync(new OntologySearchQuery { Text = new string('a', OntologySearchQuery.MaxTextLength + 1) }));
        await Assert.ThrowsAsync<ArgumentException>(() => Ontology.SearchAsync(new OntologySearchQuery { Kind = (OntologyObjectKind)9 }));
        Assert.Empty(await Ontology.SearchAsync(new OntologySearchQuery { Text = "anything" }));

        var empty = await Engine.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => new OntologyController(empty).SearchAsync(new OntologySearchQuery()));
    }
}
