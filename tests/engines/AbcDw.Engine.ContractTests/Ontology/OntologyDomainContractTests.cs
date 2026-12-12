using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The knowledge domains of the ontology and the tags of its objects: adding, changing, and
/// removing a domain, filing objects under domains, and that neither a domain nor a tag says
/// anything of what the objects mean.
/// </summary>
public abstract class OntologyDomainContractTests(SqlEngineFixture engine) : OntologyContractTests(engine)
{
    // Knowledge domains

    [Fact]
    public async Task ADomainIsAddedReadChangedAndRemoved()
    {
        var before = DateTimeOffset.UtcNow;

        await Ontology.AddDomainAsync(Domain("sales", "  Sales and Customer Management ", " Who buys what. "), Ada);
        var added = await Ontology.GetDomainAsync("sales");
        await Ontology.ChangeDomainAsync(Domain("sales", "Sales"), Ben);
        var changed = await Ontology.GetDomainAsync("sales");
        await Ontology.RemoveDomainAsync("sales");

        Assert.Equal("sales", added!.Domain.Id);
        Assert.Equal("Sales and Customer Management", added.Domain.Name);
        Assert.Equal("Who buys what.", added.Domain.Description);
        Assert.Equal("ada", added.CreatedBy);
        Assert.Equal("ada", added.ChangedBy);
        Assert.Equal(added.CreatedAt, added.ChangedAt);
        Assert.InRange(added.CreatedAt, before.AddSeconds(-1), DateTimeOffset.UtcNow.AddSeconds(1));

        Assert.Equal("Sales", changed!.Domain.Name);
        Assert.Null(changed.Domain.Description);
        Assert.Equal("ada", changed.CreatedBy);
        Assert.Equal("ben", changed.ChangedBy);
        Assert.Equal(added.CreatedAt, changed.CreatedAt);
        Assert.True(changed.ChangedAt >= added.ChangedAt);

        Assert.Null(await Ontology.GetDomainAsync("sales"));
        Assert.Empty(await Ontology.ListDomainsAsync());
    }

    [Fact]
    public async Task TheDomainsAreListedInOrderOfTheirIds()
    {
        await Ontology.AddDomainAsync(Domain("sales", "Sales"));
        await Ontology.AddDomainAsync(Domain("accounting", "Accounting"));
        await Ontology.AddDomainAsync(Domain("human-resources", "Human Resources"));

        var domains = await Ontology.ListDomainsAsync();

        Assert.Equal(["accounting", "human-resources", "sales"], domains.Select(domain => domain.Domain.Id));
        Assert.Equal(["Accounting", "Human Resources", "Sales"], domains.Select(domain => domain.Domain.Name));
    }

    [Fact]
    public async Task ADomainHasAPlainIdAndANameAndIsThereOnce()
    {
        await Ontology.AddDomainAsync(Domain("sales"));

        Assert.Equal(
            "'Sales' cannot be the ID of a knowledge domain. It must be 1 to 72 characters: lower-case words of ASCII " +
            "letters and digits, joined by single hyphens and starting with a letter, such as 'sales-order'.",
            (await Assert.ThrowsAsync<ArgumentException>(() => Ontology.AddDomainAsync(Domain("Sales")))).Message);
        Assert.Equal(
            "Knowledge domain 'accounting' needs a name.",
            (await Assert.ThrowsAsync<ArgumentException>(() => Ontology.AddDomainAsync(Domain("accounting", " ")))).Message);
        Assert.Equal(
            "The name of knowledge domain 'accounting' has 201 characters. The most allowed is 200.",
            (await Assert.ThrowsAsync<ArgumentException>(
                () => Ontology.AddDomainAsync(Domain("accounting", new string('n', 201))))).Message);
        Assert.Equal(
            "The description of knowledge domain 'accounting' has 2001 characters. The most allowed is 2000.",
            (await Assert.ThrowsAsync<ArgumentException>(
                () => Ontology.AddDomainAsync(Domain("accounting", "Accounting", new string('d', 2001))))).Message);
        await Assert.ThrowsAsync<ArgumentException>(() => Ontology.GetDomainAsync("customer--places--order"));
        await Assert.ThrowsAsync<ArgumentException>(() => Ontology.RemoveDomainAsync("No Domain"));

        Assert.Equal("Knowledge domain 'sales' already exists.", await RefusalAsync(() => Ontology.AddDomainAsync(Domain("sales", "Again"))));
        Assert.Equal(
            "There is no knowledge domain 'accounting'.",
            await RefusalAsync(() => Ontology.ChangeDomainAsync(Domain("accounting", "Accounting"))));
        Assert.Equal(
            "There is no knowledge domain 'accounting'.", await RefusalAsync(() => Ontology.RemoveDomainAsync("accounting")));
        Assert.Equal(["sales"], (await Ontology.ListDomainsAsync()).Select(domain => domain.Domain.Name));
    }

    [Fact]
    public async Task SavingADomainAsItAlreadyIsChangesNothing()
    {
        await Ontology.AddDomainAsync(Domain("sales", "Sales", "Who buys what."), Ada);
        var before = await Ontology.GetDomainAsync("sales");

        var plan = await Ontology.PlanChangeDomainAsync(Domain("sales", " Sales", "Who buys what. "));
        await Ontology.ChangeDomainAsync(Domain("sales", "Sales", "Who buys what."), Ben);

        var after = await Ontology.GetDomainAsync("sales");
        Assert.Empty(plan.Commands);
        Assert.Equal("ada", after!.ChangedBy);
        Assert.Equal(before!.ChangedAt, after.ChangedAt);
        Assert.Equal(1, await Ontology.GetChangeNumberAsync());
    }

    // A domain is told from the other domains, and an object from the other objects.
    [Fact]
    public async Task ADomainAndAnObjectCanHaveTheSameId()
    {
        await Ontology.AddDomainAsync(Domain("sales"));

        await RegisterAsync(Population("sales", domains: ["sales"]));

        Assert.Equal(["sales"], (await Ontology.GetAsync("sales"))!.Definition.Domains);
        Assert.NotNull(await Ontology.GetDomainAsync("sales"));
    }

    // Filing objects under domains

    [Fact]
    public async Task AnObjectOfAnyKindIsFiledUnderDomainsThatAreThere()
    {
        await Ontology.AddDomainAsync(Domain("sales"));
        await Ontology.AddDomainAsync(Domain("accounting"));

        Assert.Equal(
            "Population 'customer' cannot be filed under 'procurement': there is no such knowledge domain.",
            await RefusalAsync(() => Ontology.RegisterAsync(Population("customer", domains: ["sales", "procurement"]))));
        Assert.Null(await Ontology.GetAsync("customer"));

        await RegisterAsync(
            Population("customer", domains: ["sales", "accounting"]),
            Population("order", domains: ["sales"]),
            Relation("customer", "places", "order", domains: ["sales"]),
            Rule("order-has-customer", "customer--places--order", domains: ["accounting"]));

        Assert.Equal(["accounting", "sales"], (await Ontology.GetAsync("customer"))!.Definition.Domains);
        Assert.Equal(["sales"], (await Ontology.GetAsync("customer--places--order"))!.Definition.Domains);
        Assert.Equal(["accounting"], (await Ontology.GetAsync("order-has-customer"))!.Definition.Domains);
        Assert.Equal(
            "Rule 'order-has-customer' cannot be filed under 'procurement': there is no such knowledge domain.",
            await RefusalAsync(() => Ontology.ChangeAsync(Rule("order-has-customer", "customer--places--order", domains: ["procurement"]))));
        Assert.Equal(
            [
                ["customer", "accounting"],
                ["customer", "sales"],
                ["customer--places--order", "sales"],
                ["order", "sales"],
                ["order-has-customer", "accounting"],
            ],
            (await RowsAsync(Table("object_domain"), "object_id", "domain_id"))
                .OrderBy(row => (string)row[0]!, StringComparer.Ordinal)
                .ThenBy(row => (string)row[1]!, StringComparer.Ordinal)
                .ToArray());
    }

    [Fact]
    public async Task ADomainCannotBeRemovedWhileAnObjectIsFiledUnderIt()
    {
        await Ontology.AddDomainAsync(Domain("sales"));
        await RegisterAsync(Population("customer", domains: ["sales"]), Population("order"), Population("prospect", domains: ["sales"]));

        await RegisterAsync(Relation("customer", "places", "order", domains: ["sales"]));
        var three = await RefusalAsync(() => Ontology.RemoveDomainAsync("sales"));
        await Ontology.ChangeAsync(Relation("customer", "places", "order"));
        await Ontology.RemoveAsync("prospect");
        var one = await RefusalAsync(() => Ontology.RemoveDomainAsync("sales"));
        await Ontology.ChangeAsync(Population("customer"));
        await Ontology.RemoveDomainAsync("sales");

        Assert.Equal(
            "Knowledge domain 'sales' cannot be removed because 3 objects are filed under it: 'customer', " +
            "'customer--places--order', 'prospect'. Take them out of the domain first.",
            three);

        // An object that was removed is filed under nothing.
        Assert.Equal(
            "Knowledge domain 'sales' cannot be removed because 1 object is filed under it: 'customer'. Take it out of the " +
            "domain first.",
            one);
        Assert.Empty(await Ontology.ListDomainsAsync());
        Assert.Empty((await Ontology.GetAsync("customer"))!.Definition.Domains);
    }

    [Fact]
    public async Task ADomainThatIsCalledSomethingElseKeepsWhatIsFiledUnderIt()
    {
        await Ontology.AddDomainAsync(Domain("sales", "Sales"));
        await RegisterAsync(Population("customer", domains: ["sales"]));

        await Ontology.ChangeDomainAsync(Domain("sales", "Sales and Customer Management", "Who buys what."));

        // What the domain is called is the domain's, so the object is as it was registered.
        var state = await Ontology.GetAsync("customer");
        Assert.Equal(["sales"], state!.Definition.Domains);
        Assert.Equal(1, state.Revision);
        Assert.Equal("Sales and Customer Management", (await Ontology.GetDomainAsync("sales"))!.Domain.Name);
    }

    // Tags

    [Fact]
    public async Task ATagIsAWordOfItsOwnThatSeveralObjectsCanHave()
    {
        await RegisterAsync(
            Population("customer", tags: ["core", "b2b"]),
            Population("order", tags: ["core"]),
            Relation("customer", "places", "order", tags: ["core", "2026"]));

        await Ontology.ChangeAsync(Population("order", tags: ["document"]));

        Assert.Equal(
            [["customer", "b2b"], ["customer", "core"], ["customer--places--order", "2026"], ["customer--places--order", "core"], ["order", "document"]],
            (await RowsAsync(Table("object_tag"), "object_id", "tag"))
                .OrderBy(row => (string)row[0]!, StringComparer.Ordinal)
                .ThenBy(row => (string)row[1]!, StringComparer.Ordinal)
                .ToArray());
        Assert.Equal(
            [["b2b", "core"], ["2026", "core"], ["document"]], (await Ontology.ListAsync()).Select(listed => listed.Tags.ToArray()));
    }

    // Neither says anything of what the objects mean

    [Fact]
    public async Task DomainsAndTagsSayNothingOfWhatTheDefinitionsSayOfEachOther()
    {
        await Ontology.AddDomainAsync(Domain("sales"));
        await Ontology.AddDomainAsync(Domain("accounting"));
        await RegisterAsync(Sales);
        var before = await Ontology.GetGraphAsync();
        var refusal = await RefusalAsync(() => Ontology.RemoveAsync("customer"));

        // Every object is filed under something and tagged.
        foreach (var definition in Sales)
        {
            await Ontology.ChangeAsync(definition switch
            {
                OntologyPopulationDefinition population => Population(
                    population.Id, population.SubsetOf.ToArray(), population.Membership, domains: ["sales"], tags: ["reviewed", "core"]),
                OntologyRelationDefinition relation => Relation(
                    relation.Source, relation.Predicate, relation.Target, domains: ["sales", "accounting"], tags: ["reviewed"]),
                OntologyRuleDefinition rule => Rule(
                    rule.Id, rule.Subject, rule.References.ToArray(), rule.Statement, domains: ["accounting"], tags: ["draft"]),
                _ => definition,
            });
        }

        var after = await Ontology.GetGraphAsync();
        Assert.Equal(before.ObjectIds, after.ObjectIds);
        Assert.Equal(before.Edges, after.Edges);
        Assert.Equal(before.GetAncestors("employee-customer"), after.GetAncestors("employee-customer"));
        Assert.Equal(before.GetDescendants("party"), after.GetDescendants("party"));
        Assert.Equal(before.GetImpact("party"), after.GetImpact("party"));
        Assert.Equal(before.GetDependents("customer"), after.GetDependents("customer"));
        Assert.All(after.ObjectIds, id => Assert.Equal(before.GetNotes(id), after.GetNotes(id)));

        // What stood in the way of a removal still does, for the same reasons, and nothing else does.
        Assert.Equal(refusal, await RefusalAsync(() => Ontology.RemoveAsync("customer")));
        await Ontology.RemoveAsync("large-order-needs-approval");
        await Ontology.RemoveAsync("organization");

        // The changes themselves are on record, each as a revision.
        Assert.All(await Ontology.ListAsync(), listed => Assert.Equal(2, listed.Revision));
    }
}
