using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The objects of the ontology in the database: registering a population, a relation, and a
/// rule, reading them back, what a definition may name, changing them, and removing them.
/// </summary>
public abstract class OntologyObjectContractTests(SqlEngineFixture engine) : OntologyContractTests(engine)
{
    // Registering and reading

    [Fact]
    public async Task APopulationIsReadBackAsItIsRegistered()
    {
        await Ontology.AddDomainAsync(Domain("sales"));
        await Ontology.AddDomainAsync(Domain("accounting"));
        await RegisterAsync(Population("party"));
        var before = DateTimeOffset.UtcNow;

        await Ontology.RegisterAsync(
            new OntologyPopulationDefinition
            {
                Id = "customer",
                Name = "  Customers ",
                SingularName = " Customer\t",
                Documentation = "\r\n# Customers\r\n\r\nParties that have placed an order.\r\n\r\n",
                SubsetOf = ["party"],
                Membership = OntologyMembershipKind.Exact,
                Domains = ["sales", "accounting"],
                Tags = ["core", "b2b"],
            },
            Ada);

        var state = await Ontology.GetAsync("customer");
        var customer = Assert.IsType<OntologyPopulationDefinition>(state!.Definition);
        Assert.Equal("customer", customer.Id);
        Assert.Equal("Customers", customer.Name);
        Assert.Equal("Customer", customer.SingularName);
        Assert.Equal("# Customers\n\nParties that have placed an order.", customer.Documentation);
        Assert.Equal(["party"], customer.SubsetOf);
        Assert.Equal(OntologyMembershipKind.Exact, customer.Membership);
        Assert.Equal(["accounting", "sales"], customer.Domains);
        Assert.Equal(["b2b", "core"], customer.Tags);

        Assert.Equal(1, state.Revision);
        Assert.Equal("ada", state.CreatedBy);
        Assert.Equal("ada", state.ChangedBy);
        Assert.Equal(state.CreatedAt, state.ChangedAt);
        Assert.InRange(state.CreatedAt, before.AddSeconds(-1), DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.False(state.IsRemoved);
        Assert.Null(state.RemovedAt);
        Assert.Null(state.RemovedBy);

        Assert.Equal(
            [["customer", "Customer", "Exact"], ["party", "party", "Constrained"]],
            await InOrderAsync(Table("population"), "id", "singular_name", "membership"));
        Assert.Equal(
            [["customer", "party", 0]], await RowsAsync(Table("population_parent"), "population_id", "parent_id", "position"));
    }

    [Fact]
    public async Task ARelationRunsBetweenTheTwoPopulationsItsIdNames()
    {
        await RegisterAsync(Population("customer"), Population("sales-order"));

        await Ontology.RegisterAsync(Relation("customer", "places", "sales-order", name: "places", documentation: "Who ordered what."), Ada);

        var state = await Ontology.GetAsync("customer--places--sales-order");
        var relation = Assert.IsType<OntologyRelationDefinition>(state!.Definition);
        Assert.Equal("customer", relation.Source);
        Assert.Equal("places", relation.Predicate);
        Assert.Equal("sales-order", relation.Target);
        Assert.Equal("places", relation.Name);
        Assert.Equal("Who ordered what.", relation.Documentation);
        Assert.Equal(1, state.Revision);
        Assert.Equal(
            [["customer--places--sales-order", "customer", "sales-order"]],
            await RowsAsync(Table("relation"), "id", "source_id", "target_id"));
    }

    [Fact]
    public async Task ARuleIsAboutAPopulationOrARelationAndRefersToOthersInTheOrderWritten()
    {
        await RegisterAsync(Population("customer"), Population("sales-order"), Relation("customer", "places", "sales-order"));

        await Ontology.RegisterAsync(
            Rule(
                "sales-order-requires-customer",
                "customer--places--sales-order",
                ["sales-order", "customer"],
                statement: "  Every sales order must be associated with a customer. ",
                name: "A sales order requires a customer"),
            Ada);
        await Ontology.RegisterAsync(Rule("customer-has-placed-order", "customer", ["sales-order-requires-customer"]));

        var ofRelation = Assert.IsType<OntologyRuleDefinition>((await Ontology.GetAsync("sales-order-requires-customer"))!.Definition);
        var ofPopulation = Assert.IsType<OntologyRuleDefinition>((await Ontology.GetAsync("customer-has-placed-order"))!.Definition);
        Assert.Equal("customer--places--sales-order", ofRelation.Subject);
        Assert.Equal(OntologyRuleKind.RelationConstraint, ofRelation.RuleKind);
        Assert.Equal("Every sales order must be associated with a customer.", ofRelation.Statement);
        Assert.Equal(["sales-order", "customer"], ofRelation.References);
        Assert.Equal("A sales order requires a customer", ofRelation.Name);
        Assert.Equal("customer", ofPopulation.Subject);
        Assert.Equal(OntologyRuleKind.Membership, ofPopulation.RuleKind);

        // A rule may refer to a rule.
        Assert.Equal(["sales-order-requires-customer"], ofPopulation.References);
        Assert.Equal(
            [
                ["customer-has-placed-order", "sales-order-requires-customer", 0],
                ["sales-order-requires-customer", "sales-order", 0],
                ["sales-order-requires-customer", "customer", 1],
            ],
            (await RowsAsync(Table("rule_reference"), "rule_id", "referenced_id", "position"))
                .OrderBy(row => (string)row[0]!, StringComparer.Ordinal)
                .ThenBy(row => (int)row[2]!)
                .ToArray());
    }

    [Fact]
    public async Task TheObjectsAreListedInOrderOfTheirIdsWithWhatTheyAreFiledUnder()
    {
        await Ontology.AddDomainAsync(Domain("sales"));
        await RegisterAsync(
            Population("sales-order", tags: ["document"]),
            Population("customer", name: "Customers", domains: ["sales"], tags: ["core", "b2b"]),
            Relation("customer", "places", "sales-order", domains: ["sales"]),
            Rule("customer-has-placed-order", "customer"));

        var all = await Ontology.ListAsync();
        var populations = await Ontology.ListAsync(OntologyObjectKind.Population);
        var rules = await Ontology.ListAsync(OntologyObjectKind.Rule);

        Assert.Equal(
            ["customer", "customer--places--sales-order", "customer-has-placed-order", "sales-order"],
            all.Select(listed => listed.Id));
        Assert.Equal(
            [OntologyObjectKind.Population, OntologyObjectKind.Relation, OntologyObjectKind.Rule, OntologyObjectKind.Population],
            all.Select(listed => listed.Kind));
        Assert.Equal("Customers", all[0].Name);
        Assert.Equal(["sales"], all[0].Domains);
        Assert.Equal(["b2b", "core"], all[0].Tags);
        Assert.Equal(["sales"], all[1].Domains);
        Assert.Empty(all[1].Tags);
        Assert.Empty(all[2].Domains);
        Assert.Equal(["document"], all[3].Tags);
        Assert.All(all, listed => Assert.Equal(1, listed.Revision));
        Assert.All(all, listed => Assert.False(listed.IsRemoved));
        Assert.Equal(["customer", "sales-order"], populations.Select(listed => listed.Id));
        Assert.Equal(["customer-has-placed-order"], rules.Select(listed => listed.Id));
        Assert.Single(await Ontology.ListAsync(OntologyObjectKind.Relation));
    }

    [Fact]
    public async Task WhatWasNeverRegisteredIsNotThere()
    {
        await RegisterAsync(Population("customer"));

        Assert.Null(await Ontology.GetAsync("supplier"));
        Assert.Null(await Ontology.GetAsync("customer--places--sales-order"));
        Assert.Empty(await Ontology.ListRevisionsAsync("supplier"));
        Assert.Equal(
            "'Customer' is not written as the ID of an object of the ontology.",
            (await Assert.ThrowsAsync<ArgumentException>(() => Ontology.GetAsync("Customer"))).Message);
        Assert.Equal(
            "'no id' is not written as the ID of an object of the ontology.",
            (await Assert.ThrowsAsync<ArgumentException>(() => Ontology.RemoveAsync("no id"))).Message);
    }

    [Fact]
    public async Task ADefinitionThatBreaksARuleOfItsKindIsRefusedBeforeAnythingIsRecorded()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Ontology.RegisterAsync(Population("Sales_Order")));
        await Assert.ThrowsAsync<ArgumentException>(() => Ontology.RegisterAsync(Population("customer", ["customer"])));
        await Assert.ThrowsAsync<ArgumentException>(() => Ontology.RegisterAsync(Population("customer", tags: ["Not A Tag"])));
        await Assert.ThrowsAsync<ArgumentException>(() => Ontology.RegisterAsync(Rule("a-rule", "customer", statement: " ")));

        Assert.Empty(await Ontology.ListAsync(includeRemoved: true));
        Assert.Equal(0, await Ontology.GetChangeNumberAsync());
    }

    [Fact]
    public async Task AnIdNamesOneObjectWhateverItsKind()
    {
        await RegisterAsync(Population("customer"), Population("sales-order"), Relation("customer", "places", "sales-order"));

        Assert.Equal(
            "Population 'customer' is already registered.", await RefusalAsync(() => Ontology.RegisterAsync(Population("customer"))));
        Assert.Equal(
            "Relation 'customer--places--sales-order' is already registered.",
            await RefusalAsync(() => Ontology.RegisterAsync(Relation("customer", "places", "sales-order"))));
        Assert.Equal(
            "'customer' cannot be registered as a rule: population 'customer' has that ID, and no two objects of the " +
            "ontology have the same ID, whatever their kinds.",
            await RefusalAsync(() => Ontology.RegisterAsync(Rule("customer", "sales-order"))));
        Assert.Equal(1, (await Ontology.GetAsync("customer"))!.Revision);
    }

    // What a definition names

    [Fact]
    public async Task APopulationCanBeASubsetOfSeveralPopulations()
    {
        await RegisterAsync(
            Population("party"),
            Population("person", ["party"]),
            Population("customer", ["party"]),
            Population("employee", ["person"]),
            Population("employee-customer", ["employee", "customer"]));

        var definition = Assert.IsType<OntologyPopulationDefinition>((await Ontology.GetAsync("employee-customer"))!.Definition);
        var graph = await Ontology.GetGraphAsync();

        Assert.Equal(["employee", "customer"], definition.SubsetOf);
        Assert.Equal(["employee", "customer"], graph.GetParents("employee-customer"));
        Assert.Equal(["customer", "employee", "party", "person"], graph.GetAncestors("employee-customer"));
        Assert.Equal(["customer", "person", "employee", "employee-customer"], graph.GetDescendants("party"));
    }

    [Fact]
    public async Task AParentIsAPopulationThatIsThere()
    {
        await RegisterAsync(Population("party"), Rule("party-is-known", "party"));

        Assert.Equal(
            "Population 'customer' cannot be a subset of 'person': the ontology has no such population.",
            await RefusalAsync(() => Ontology.RegisterAsync(Population("customer", ["party", "person"]))));
        Assert.Equal(
            "Population 'customer' cannot be a subset of 'party-is-known', which is a rule and not a population.",
            await RefusalAsync(() => Ontology.RegisterAsync(Population("customer", ["party-is-known"]))));
        Assert.Null(await Ontology.GetAsync("customer"));
    }

    [Fact]
    public async Task ACircleOfSubsetsIsRefusedAndNamed()
    {
        await RegisterAsync(Population("party"), Population("customer", ["party"]), Population("key-account", ["customer"]));

        var refusal = await RefusalAsync(() => Ontology.ChangeAsync(Population("party", ["key-account"])));

        Assert.Equal(
            "Population 'party' cannot be a subset of what it lists, because populations would then be subsets of each " +
            "other in a circle: 'party' is a subset of 'key-account', which is a subset of 'customer', which is a subset " +
            "of 'party'.",
            refusal);
        Assert.Equal(1, (await Ontology.GetAsync("party"))!.Revision);
        Assert.Empty((await Ontology.GetGraphAsync()).GetParents("party"));

        // Two populations cannot be each other's subsets either.
        Assert.Equal(
            "Population 'party' cannot be a subset of what it lists, because populations would then be subsets of each " +
            "other in a circle: 'party' is a subset of 'customer', which is a subset of 'party'.",
            await RefusalAsync(() => Ontology.ChangeAsync(Population("party", ["customer"]))));
    }

    // Only subsets must not run in a circle.
    [Fact]
    public async Task RelationsMayRunInACircleAndFromAPopulationToItself()
    {
        await RegisterAsync(Population("customer"), Population("supplier"));

        await RegisterAsync(
            Relation("customer", "buys-from", "supplier"),
            Relation("supplier", "sells-to", "customer"),
            Relation("customer", "refers", "customer"));

        var graph = await Ontology.GetGraphAsync();
        Assert.Equal(["customer--buys-from--supplier", "customer--refers--customer"], graph.GetOutgoingRelations("customer"));
        Assert.Equal(["customer--refers--customer", "supplier--sells-to--customer"], graph.GetIncomingRelations("customer"));
        Assert.Equal(["supplier--sells-to--customer"], graph.GetOutgoingRelations("supplier"));
    }

    [Fact]
    public async Task ARelationRunsBetweenPopulationsThatAreThere()
    {
        await RegisterAsync(Population("customer"), Rule("customer-is-known", "customer"));

        Assert.Equal(
            "Relation 'party--places--customer' cannot run from 'party': the ontology has no such population.",
            await RefusalAsync(() => Ontology.RegisterAsync(Relation("party", "places", "customer"))));
        Assert.Equal(
            "Relation 'customer--places--sales-order' cannot run to 'sales-order': the ontology has no such population.",
            await RefusalAsync(() => Ontology.RegisterAsync(Relation("customer", "places", "sales-order"))));
        Assert.Equal(
            "Relation 'customer--knows--customer-is-known' cannot run to 'customer-is-known', which is a rule and not a " +
            "population.",
            await RefusalAsync(() => Ontology.RegisterAsync(Relation("customer", "knows", "customer-is-known"))));
        Assert.Empty(await Ontology.ListAsync(OntologyObjectKind.Relation));
    }

    [Fact]
    public async Task ARuleIsAboutAndRefersToWhatIsThere()
    {
        await RegisterAsync(Population("customer"), Rule("customer-is-known", "customer"));

        Assert.Equal(
            "Rule 'order-has-customer' cannot be about 'sales-order': the ontology has no such object.",
            await RefusalAsync(() => Ontology.RegisterAsync(Rule("order-has-customer", "sales-order"))));
        Assert.Equal(
            "Rule 'order-has-customer' cannot be about 'customer--places--sales-order': the ontology has no such object.",
            await RefusalAsync(() => Ontology.RegisterAsync(Rule("order-has-customer", "customer--places--sales-order"))));
        Assert.Equal(
            "Rule 'rule-about-rule' cannot be about 'customer-is-known', which is a rule. A rule is about a population or " +
            "a relation.",
            await RefusalAsync(() => Ontology.RegisterAsync(Rule("rule-about-rule", "customer-is-known"))));
        Assert.Equal(
            "Rule 'order-has-customer' cannot refer to 'sales-order': the ontology has no such object.",
            await RefusalAsync(() => Ontology.RegisterAsync(Rule("order-has-customer", "customer", ["customer-is-known", "sales-order"]))));
        Assert.Equal(["customer-is-known"], (await Ontology.ListAsync(OntologyObjectKind.Rule)).Select(rule => rule.Id));
    }

    [Fact]
    public async Task RulesMayReferToEachOther()
    {
        await RegisterAsync(Population("order"), Rule("first", "order"), Rule("second", "order", ["first"]));

        await Ontology.ChangeAsync(Rule("first", "order", ["second"]));

        var graph = await Ontology.GetGraphAsync();
        Assert.Equal(["second"], graph.GetReferences("first"));
        Assert.Equal(["first"], graph.GetReferences("second"));
        Assert.Equal(["first", "second"], graph.GetRules("order"));
    }

    [Fact]
    public async Task TheGraphIsWhatTheRegisteredDefinitionsSayOfEachOther()
    {
        await RegisterAsync(Sales);

        var graph = await Ontology.GetGraphAsync();
        var expected = new OntologyGraph(Sales);

        Assert.Equal(expected.ObjectIds, graph.ObjectIds);
        Assert.Equal(expected.Edges, graph.Edges);
        Assert.Equal(expected.GetIds(OntologyObjectKind.Rule), graph.GetIds(OntologyObjectKind.Rule));
        Assert.Equal(expected.GetImpact("party"), graph.GetImpact("party"));
        Assert.Equal(expected.GetDependents("customer"), graph.GetDependents("customer"));
        Assert.Equal(expected.GetNotes("customer"), graph.GetNotes("customer"));
        Assert.Empty(graph.GetNotes("customer"));
    }

    // An exact population that has nothing to be exact about is saved and noted, since its rules can only come after it.
    [Fact]
    public async Task AnExactPopulationIsRegisteredBeforeItsRulesAndTheGraphNotesWhatItLacksUntilThen()
    {
        await RegisterAsync(Population("vip", membership: OntologyMembershipKind.Exact));
        var before = (await Ontology.GetGraphAsync()).GetNotes("vip");

        await RegisterAsync(Rule("vip-spends-much", "vip"));
        var after = (await Ontology.GetGraphAsync()).GetNotes("vip");

        Assert.Equal(
            ["It is declared exact and has no parent and no rule, so nothing says which things are its members."], before);
        Assert.Empty(after);

        // The rule is its own object: the population is as it was registered.
        Assert.Equal(1, (await Ontology.GetAsync("vip"))!.Revision);
    }

    // Changing

    [Fact]
    public async Task AChangeToAPopulationIsReadBackAndIsItsNextRevision()
    {
        await Ontology.AddDomainAsync(Domain("sales"));
        await RegisterAsync(Population("party"), Population("person", ["party"]), Population("organization"));
        await Ontology.RegisterAsync(Population("customer", ["party"], tags: ["core"]), Ada);

        await Ontology.ChangeAsync(
            Population(
                "customer",
                ["organization", "person"],
                OntologyMembershipKind.Exact,
                name: "Customers",
                documentation: "Who buys.",
                domains: ["sales"],
                tags: ["b2b"],
                singularName: "Customer"),
            context: Ben);

        var state = await Ontology.GetAsync("customer");
        var customer = Assert.IsType<OntologyPopulationDefinition>(state!.Definition);
        Assert.Equal("Customers", customer.Name);
        Assert.Equal("Customer", customer.SingularName);
        Assert.Equal("Who buys.", customer.Documentation);
        Assert.Equal(["organization", "person"], customer.SubsetOf);
        Assert.Equal(OntologyMembershipKind.Exact, customer.Membership);
        Assert.Equal(["sales"], customer.Domains);
        Assert.Equal(["b2b"], customer.Tags);
        Assert.Equal(2, state.Revision);
        Assert.Equal("ada", state.CreatedBy);
        Assert.Equal("ben", state.ChangedBy);
        Assert.True(state.ChangedAt >= state.CreatedAt);

        var graph = await Ontology.GetGraphAsync();
        Assert.Equal(["organization", "person"], graph.GetParents("customer"));
        Assert.Equal(["organization", "person", "party"], graph.GetAncestors("customer"));
        Assert.Equal(["person"], graph.GetChildren("party"));
    }

    // A population says what it is called and what one of its members is called, each in its own place.
    [Fact]
    public async Task TheSingularNameOfAPopulationIsItsOwnToSayAndIsChangedLikeAnythingElse()
    {
        await Ontology.RegisterAsync(Population("person", name: "People", singularName: "Person"), Ada);
        await RegisterAsync(Population("aircraft", name: "Aircraft", singularName: "Aircraft"));

        Assert.Equal([["aircraft", "Aircraft"], ["person", "People"]], await InOrderAsync(Table("object"), "id", "name"));
        Assert.Equal([["aircraft", "Aircraft"], ["person", "Person"]], await InOrderAsync(Table("population"), "id", "singular_name"));

        // The singular name alone, and then the name alone.
        await Ontology.ChangeAsync(Population("person", name: "People", singularName: "Human being"), context: Ben);
        var changed = await Ontology.GetAsync("person");
        await Ontology.ChangeAsync(Population("person", name: "Persons", singularName: "Human being"));

        var person = Assert.IsType<OntologyPopulationDefinition>(changed!.Definition);
        Assert.Equal("People", person.Name);
        Assert.Equal("Human being", person.SingularName);
        Assert.Equal(2, changed.Revision);
        Assert.Equal("ben", changed.ChangedBy);
        Assert.Equal([["aircraft", "Aircraft"], ["person", "Persons"]], await InOrderAsync(Table("object"), "id", "name"));
        Assert.Equal(
            [["aircraft", "Aircraft"], ["person", "Human being"]], await InOrderAsync(Table("population"), "id", "singular_name"));

        var revisions = (await Ontology.ListRevisionsAsync("person"))
            .Select(revision => Assert.IsType<OntologyPopulationDefinition>(revision.Definition))
            .ToArray();
        Assert.Equal(["Persons", "People", "People"], revisions.Select(revision => revision.Name));
        Assert.Equal(["Human being", "Human being", "Person"], revisions.Select(revision => revision.SingularName));

        // The two can be the same word, and a population that does not say one is refused before anything is recorded.
        Assert.Equal("Aircraft", Assert.IsType<OntologyPopulationDefinition>((await Ontology.GetAsync("aircraft"))!.Definition).SingularName);
        Assert.Equal(
            "Population 'person' needs a singular name, which says what one of its members is called.",
            (await Assert.ThrowsAsync<ArgumentException>(() => Ontology.ChangeAsync(Population("person", singularName: " ")))).Message);
        Assert.Equal(
            "Population 'crew' needs a singular name, which says what one of its members is called.",
            (await Assert.ThrowsAsync<ArgumentException>(() => Ontology.RegisterAsync(Population("crew", singularName: "")))).Message);
        Assert.Equal(3, (await Ontology.GetAsync("person"))!.Revision);
        Assert.Null(await Ontology.GetAsync("crew"));
    }

    [Fact]
    public async Task AChangeToARuleKeepsWhatItIsAbout()
    {
        await RegisterAsync(
            Population("customer"),
            Population("supplier"),
            Rule("has-an-account", "customer", ["supplier"], statement: "A customer has an account."));

        await Ontology.ChangeAsync(Rule("has-an-account", "customer", [], statement: "A customer has an open account.", name: "Has an account"));

        var rule = Assert.IsType<OntologyRuleDefinition>((await Ontology.GetAsync("has-an-account"))!.Definition);
        Assert.Equal("A customer has an open account.", rule.Statement);
        Assert.Equal("Has an account", rule.Name);
        Assert.Empty(rule.References);
        Assert.Equal("customer", rule.Subject);
        Assert.Equal(
            "Rule 'has-an-account' is about 'customer', and what a rule is about cannot be changed. Remove the rule and " +
            "register another about 'supplier'.",
            await RefusalAsync(() => Ontology.ChangeAsync(Rule("has-an-account", "supplier"))));
        Assert.Equal(2, (await Ontology.GetAsync("has-an-account"))!.Revision);
    }

    // Where a relation runs from and to is its ID, so what can be changed of it is what it is called and filed under.
    [Fact]
    public async Task AChangeToARelationLeavesWhatItRunsBetween()
    {
        await RegisterAsync(Population("customer"), Population("sales-order"), Relation("customer", "places", "sales-order"));

        await Ontology.ChangeAsync(Relation("customer", "places", "sales-order", name: "Places", documentation: "Who ordered.", tags: ["core"]));

        var state = await Ontology.GetAsync("customer--places--sales-order");
        var relation = Assert.IsType<OntologyRelationDefinition>(state!.Definition);
        Assert.Equal("Places", relation.Name);
        Assert.Equal("Who ordered.", relation.Documentation);
        Assert.Equal(["core"], relation.Tags);
        Assert.Equal("customer", relation.Source);
        Assert.Equal(2, state.Revision);
        Assert.Equal(
            "The ontology has no object 'customer--places--invoice'.",
            await RefusalAsync(() => Ontology.ChangeAsync(Relation("customer", "places", "invoice"))));
    }

    [Fact]
    public async Task AnObjectKeepsItsKindAndOnlyWhatIsThereIsChanged()
    {
        await RegisterAsync(Population("customer"), Population("supplier"));

        Assert.Equal(
            "'supplier' is a population and cannot be changed into a rule. An ID names one object for good.",
            await RefusalAsync(() => Ontology.ChangeAsync(Rule("supplier", "customer"))));
        Assert.Equal(
            "The ontology has no object 'party'.", await RefusalAsync(() => Ontology.ChangeAsync(Population("party"))));
        Assert.Equal(
            "Population 'customer' cannot be a subset of 'party': the ontology has no such population.",
            await RefusalAsync(() => Ontology.ChangeAsync(Population("customer", ["party"]))));
        Assert.Equal(
            "Population 'customer' cannot be filed under 'sales': there is no such knowledge domain.",
            await RefusalAsync(() => Ontology.ChangeAsync(Population("customer", domains: ["sales"]))));
        Assert.Equal(1, (await Ontology.GetAsync("customer"))!.Revision);
    }

    [Fact]
    public async Task AChangeMadeFromAnOlderRevisionIsRefusedSoThatNothingIsUndoneUnseen()
    {
        await RegisterAsync(Population("customer"));
        await Ontology.ChangeAsync(Population("customer", name: "Customer"), fromRevision: 1, context: Ben);

        var refusal = await RefusalAsync(() => Ontology.ChangeAsync(Population("customer", name: "Client"), fromRevision: 1));
        var removal = await RefusalAsync(() => Ontology.RemoveAsync("customer", fromRevision: 1));

        Assert.Equal(
            "Population 'customer' was changed since revision 1: it is at revision 2 now, last changed by ben. Read it " +
            "again and make the change to what it says now.",
            refusal);
        Assert.Equal(refusal, removal);
        Assert.Equal("Customer", (await Ontology.GetAsync("customer"))!.Definition.Name);

        await Ontology.ChangeAsync(Population("customer", name: "Client"), fromRevision: 2);
        await Ontology.RemoveAsync("customer", fromRevision: 3);

        Assert.True((await Ontology.GetAsync("customer"))!.IsRemoved);
    }

    // Removing

    [Fact]
    public async Task WhatAnotherDefinitionNamesCannotBeRemoved()
    {
        await RegisterAsync(Sales);

        Assert.Equal(
            "Population 'customer' cannot be removed because relation 'customer--places--sales-order' runs from it, rule " +
            "'customer-has-placed-order' is about it, population 'employee-customer' is a subset of it, rule " +
            "'sales-order-requires-customer' refers to it. Those have to be removed or changed first.",
            await RefusalAsync(() => Ontology.RemoveAsync("customer")));
        Assert.Equal(
            "Population 'product' cannot be removed because relation 'sales-order--contains--product' runs to it. That " +
            "has to be removed or changed first.",
            await RefusalAsync(() => Ontology.RemoveAsync("product")));
        Assert.Equal(
            "Population 'employee' cannot be removed because relation 'employee--manages--employee' runs from it to " +
            "itself, population 'employee-customer' is a subset of it, rule 'large-order-needs-approval' refers to it. " +
            "Those have to be removed or changed first.",
            await RefusalAsync(() => Ontology.RemoveAsync("employee")));
        Assert.Equal(
            "Relation 'customer--places--sales-order' cannot be removed because rule 'customer-has-placed-order' refers " +
            "to it, rule 'sales-order-requires-customer' is about it. Those have to be removed or changed first.",
            await RefusalAsync(() => Ontology.RemoveAsync("customer--places--sales-order")));
        Assert.Equal(
            "Rule 'sales-order-requires-customer' cannot be removed because rule 'large-order-needs-approval' refers to " +
            "it. That has to be removed or changed first.",
            await RefusalAsync(() => Ontology.RemoveAsync("sales-order-requires-customer")));

        Assert.Equal(Sales.Length, (await Ontology.ListAsync()).Count);
        Assert.All(await Ontology.ListAsync(), listed => Assert.Equal(1, listed.Revision));
    }

    [Fact]
    public async Task AnObjectIsRemovedOnceNothingNamesItAndNothingGoesWithIt()
    {
        await RegisterAsync(Sales);

        // Each by itself, from the ones nothing names to the ones they named.
        foreach (var id in new[]
                 {
                     "large-order-needs-approval", "sales-order-requires-customer", "customer-has-placed-order",
                     "customer--places--sales-order", "employee-customer", "customer",
                 })
        {
            await Ontology.RemoveAsync(id);
        }

        var graph = await Ontology.GetGraphAsync();
        Assert.Equal(
            [
                "employee", "employee--manages--employee", "organization", "party", "person", "product", "sales-order",
                "sales-order--contains--product",
            ],
            graph.ObjectIds);
        Assert.Equal(["organization", "person"], graph.GetChildren("party"));
        Assert.Equal(graph.ObjectIds, (await Ontology.ListAsync()).Select(listed => listed.Id));
        Assert.Equal(Sales.Length, (await Ontology.ListAsync(includeRemoved: true)).Count);
    }

    [Fact]
    public async Task ARemovedObjectKeepsItsRecordAndWhatItSaidIsGoneFromTheTables()
    {
        await Ontology.AddDomainAsync(Domain("sales"));
        await RegisterAsync(Population("party"), Population("order"));
        await Ontology.RegisterAsync(
            Population(
                "customer",
                ["party"],
                OntologyMembershipKind.Exact,
                name: "Customers",
                domains: ["sales"],
                tags: ["core"],
                singularName: "Customer"),
            Ada);
        await RegisterAsync(Relation("customer", "places", "order", tags: ["core"]), Rule("has-ordered", "customer", ["order"], tags: ["core"]));

        await Ontology.RemoveAsync("has-ordered", context: Ben);
        await Ontology.RemoveAsync("customer--places--order", context: Ben);
        await Ontology.RemoveAsync("customer", context: Ben);

        var state = await Ontology.GetAsync("customer");
        var customer = Assert.IsType<OntologyPopulationDefinition>(state!.Definition);
        Assert.True(state.IsRemoved);
        Assert.Equal("ben", state.RemovedBy);
        Assert.Equal("ben", state.ChangedBy);
        Assert.Equal("ada", state.CreatedBy);
        Assert.Equal(state.RemovedAt, state.ChangedAt);
        Assert.Equal(2, state.Revision);

        // The definition it is read with is the one it had when it went.
        Assert.Equal("Customers", customer.Name);
        Assert.Equal("Customer", customer.SingularName);
        Assert.Equal(["party"], customer.SubsetOf);
        Assert.Equal(OntologyMembershipKind.Exact, customer.Membership);
        Assert.Equal(["sales"], customer.Domains);
        Assert.Equal(["core"], customer.Tags);
        var rule = Assert.IsType<OntologyRuleDefinition>((await Ontology.GetAsync("has-ordered"))!.Definition);
        Assert.Equal("customer", rule.Subject);
        Assert.Equal(["order"], rule.References);

        Assert.Equal(["order", "party"], (await Ontology.ListAsync()).Select(listed => listed.Id));
        var removed = (await Ontology.ListAsync(includeRemoved: true)).Single(listed => listed.Id == "customer");
        Assert.True(removed.IsRemoved);
        Assert.Empty(removed.Domains);
        Assert.Empty(removed.Tags);

        // Its row stays, and so does the domain. What it said of other things is gone.
        Assert.Equal(5, (await RowsAsync(Table("object"), "id")).Length);
        Assert.Equal([["order"], ["party"]], await RowsAsync(Table("population"), "id"));
        Assert.Empty(await RowsAsync(Table("population_parent"), "population_id"));
        Assert.Empty(await RowsAsync(Table("relation"), "id"));
        Assert.Empty(await RowsAsync(Table("rule"), "id"));
        Assert.Empty(await RowsAsync(Table("rule_reference"), "rule_id"));
        Assert.Empty(await RowsAsync(Table("object_domain"), "object_id"));
        Assert.Empty(await RowsAsync(Table("object_tag"), "object_id"));
        Assert.Equal([["sales"]], await RowsAsync(Table("domain"), "id"));

        // And the population it was a subset of can go now.
        await Ontology.RemoveAsync("party");
    }

    [Fact]
    public async Task WhatIsNotThereCannotBeRemovedOrChanged()
    {
        await RegisterAsync(Population("customer"));
        await Ontology.RemoveAsync("customer");

        Assert.Equal(
            "Population 'customer' was removed. Register it again to bring it back.",
            await RefusalAsync(() => Ontology.RemoveAsync("customer")));
        Assert.Equal(
            "Population 'customer' was removed. Register it again to bring it back.",
            await RefusalAsync(() => Ontology.ChangeAsync(Population("customer", name: "Client"))));
        Assert.Equal("The ontology has no object 'supplier'.", await RefusalAsync(() => Ontology.RemoveAsync("supplier")));
        Assert.Equal(
            "Population 'key-account' cannot be a subset of 'customer': the ontology has no such population.",
            await RefusalAsync(() => Ontology.RegisterAsync(Population("key-account", ["customer"]))));
    }

    [Fact]
    public async Task ARemovedObjectIsRegisteredAgainUnderItsIdAsTheKindItWas()
    {
        await RegisterAsync(Population("party"), Population("customer", ["party"], tags: ["core"]));
        await Ontology.RemoveAsync("customer");

        Assert.Equal(
            "'customer' cannot be registered as a rule: it was a population until it was removed, and an ID names one " +
            "object for good. Register it as a population, or under another ID.",
            await RefusalAsync(() => Ontology.RegisterAsync(Rule("customer", "party"))));

        await Ontology.RegisterAsync(Population("customer", name: "Clients", tags: ["b2b"], singularName: "Client"), Ben);

        var state = await Ontology.GetAsync("customer");
        var customer = Assert.IsType<OntologyPopulationDefinition>(state!.Definition);
        Assert.False(state.IsRemoved);
        Assert.Null(state.RemovedAt);
        Assert.Null(state.RemovedBy);
        Assert.Equal(3, state.Revision);
        Assert.Equal("ben", state.ChangedBy);
        Assert.Equal("Clients", customer.Name);
        Assert.Equal("Client", customer.SingularName);
        Assert.Empty(customer.SubsetOf);
        Assert.Equal(["b2b"], customer.Tags);
        Assert.Equal(
            [["customer", "Client"], ["party", "party"]], await InOrderAsync(Table("population"), "id", "singular_name"));
        Assert.Equal(["customer", "party"], (await Ontology.GetGraphAsync()).ObjectIds);
        Assert.Equal(
            "Population 'customer' is already registered.", await RefusalAsync(() => Ontology.RegisterAsync(Population("customer"))));
    }

    [Fact]
    public async Task ARelationAndARuleAreRegisteredAgainLikeAPopulation()
    {
        await RegisterAsync(
            Population("customer"),
            Population("order"),
            Relation("customer", "places", "order"),
            Rule("has-ordered", "customer", ["order"]));
        await Ontology.RemoveAsync("has-ordered");
        await Ontology.RemoveAsync("customer--places--order");

        await RegisterAsync(Relation("customer", "places", "order", name: "Places"), Rule("has-ordered", "customer--places--order"));

        var relation = await Ontology.GetAsync("customer--places--order");
        var rule = await Ontology.GetAsync("has-ordered");
        Assert.Equal(3, relation!.Revision);
        Assert.Equal("Places", relation.Definition.Name);
        Assert.False(relation.IsRemoved);

        // A registration says everything anew, also what a rule is about. Only the kind of object stays.
        var definition = Assert.IsType<OntologyRuleDefinition>(rule!.Definition);
        Assert.Equal("customer--places--order", definition.Subject);
        Assert.Equal(OntologyRuleKind.RelationConstraint, definition.RuleKind);
        Assert.Empty(definition.References);
        Assert.Equal(
            [OntologyRevisionKind.RegisteredAgain, OntologyRevisionKind.Removed, OntologyRevisionKind.Registered],
            (await Ontology.ListRevisionsAsync("has-ordered")).Select(revision => revision.Kind));
        var graph = await Ontology.GetGraphAsync();
        Assert.Equal(["has-ordered"], graph.GetRules("customer--places--order"));
        Assert.Empty(graph.GetRules("customer"));
        Assert.Equal([["has-ordered", "customer--places--order"]], await RowsAsync(Table("rule"), "id", "subject_id"));
        Assert.Empty(await RowsAsync(Table("rule_reference"), "rule_id"));
    }

    // What the tables hold

    [Fact]
    public async Task TextIsKeptAsItWasWritten()
    {
        var name = "Kunden „Größe“ <b> & 'x' \"y\"";
        var singularName = "Kunde „Größe“ <b> & 'x' \"y\" 日本 😀";
        var documentation = "# Клиент\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n日本語のテキスト 😀\n\n" + new string('z', 60_000);
        var statement = "A customer's \"limit\" is ≥ 0 — always.\nOn a second line.";
        await RegisterAsync(Population("customer", name: name, documentation: documentation, singularName: singularName));

        await RegisterAsync(Rule("limit-is-not-negative", "customer", statement: statement));

        Assert.Equal(name, (await Ontology.GetAsync("customer"))!.Definition.Name);
        Assert.Equal(
            singularName, Assert.IsType<OntologyPopulationDefinition>((await Ontology.GetAsync("customer"))!.Definition).SingularName);
        Assert.Equal(
            singularName,
            Assert.IsType<OntologyPopulationDefinition>((await Ontology.ListRevisionsAsync("customer"))[0].Definition).SingularName);
        Assert.Equal(documentation, (await Ontology.GetAsync("customer"))!.Definition.Documentation);
        Assert.Equal(statement, Assert.IsType<OntologyRuleDefinition>((await Ontology.GetAsync("limit-is-not-negative"))!.Definition).Statement);
        Assert.Equal(documentation, (await Ontology.ListRevisionsAsync("customer"))[0].Definition.Documentation);
    }

    // An engine that sorts text as if its hyphens were not there still tells such IDs, tags, and domains apart.
    [Fact]
    public async Task WhatDiffersOnlyInItsHyphensIsNotTheSame()
    {
        await Ontology.AddDomainAsync(Domain("human-resources"));
        await Ontology.AddDomainAsync(Domain("humanresources"));
        await RegisterAsync(
            Population("sales-order", domains: ["human-resources", "humanresources"], tags: ["master-data", "masterdata"]),
            Population("salesorder"),
            Population("sales-or-der"));
        await RegisterAsync(Relation("sales-order", "is", "salesorder"), Relation("salesorder", "is", "sales-order"));

        await Ontology.ChangeAsync(Population("salesorder", name: "Without"));

        Assert.Equal(
            ["sales-or-der", "sales-order", "sales-order--is--salesorder", "salesorder", "salesorder--is--sales-order"],
            (await Ontology.ListAsync()).Select(listed => listed.Id));
        var hyphened = await Ontology.GetAsync("sales-order");
        var plain = await Ontology.GetAsync("salesorder");
        Assert.Equal("sales-order", hyphened!.Definition.Name);
        Assert.Equal(1, hyphened.Revision);
        Assert.Equal(["human-resources", "humanresources"], hyphened.Definition.Domains);
        Assert.Equal(["master-data", "masterdata"], hyphened.Definition.Tags);
        Assert.Equal("Without", plain!.Definition.Name);
        Assert.Equal(2, plain.Revision);
        Assert.Empty(plain.Definition.Tags);
        var graph = await Ontology.GetGraphAsync();
        Assert.Equal(["sales-order--is--salesorder"], graph.GetOutgoingRelations("sales-order"));
        Assert.Equal(["salesorder--is--sales-order"], graph.GetOutgoingRelations("salesorder"));
    }

    [Fact]
    public async Task TheLongestNamesFit()
    {
        // Letters that take more than one byte each, so that the room is counted in characters.
        var name = new string('ñ', OntologyObjectDefinition.MaxNameLength);
        var singularName = new string('é', OntologyObjectDefinition.MaxNameLength);

        await RegisterAsync(Population("customer", name: name, singularName: singularName));

        var customer = Assert.IsType<OntologyPopulationDefinition>((await Ontology.GetAsync("customer"))!.Definition);
        Assert.Equal(name, customer.Name);
        Assert.Equal(singularName, customer.SingularName);
        await Assert.ThrowsAsync<ArgumentException>(
            () => Ontology.ChangeAsync(Population("customer", name: name, singularName: singularName + "é")));
    }

    // A relation's ID holds two IDs of populations, and what refers to it holds that again.
    [Fact]
    public async Task TheLongestIdsAndTagsFit()
    {
        var one = new string('a', OntologyId.MaxPlainLength);
        var other = new string('b', OntologyId.MaxPlainLength);
        var predicate = new string('p', OntologyId.MaxPlainLength);
        var rule = new string('r', OntologyId.MaxPlainLength);
        var tag = new string('t', OntologyObjectDefinition.MaxTagLength);
        var domain = new string('d', OntologyId.MaxPlainLength);
        var relation = OntologyId.OfRelation(one, predicate, other);
        await Ontology.AddDomainAsync(Domain(domain));

        await RegisterAsync(
            Population(one, domains: [domain], tags: [tag]),
            Population(other, [one]),
            Relation(one, predicate, other, domains: [domain], tags: [tag]),
            Rule(rule, relation, [one, other], domains: [domain], tags: [tag]),
            Rule("second", one, [relation, rule]));

        Assert.Equal(OntologyId.MaxLength, relation.Length);
        var graph = await Ontology.GetGraphAsync();
        Assert.Equal([relation], graph.GetOutgoingRelations(one));
        Assert.Equal([rule], graph.GetRules(relation));
        Assert.Equal([relation, rule], graph.GetReferences("second"));
        Assert.Equal([tag], (await Ontology.GetAsync(relation))!.Definition.Tags);
        Assert.Equal([domain], (await Ontology.GetAsync(rule))!.Definition.Domains);

        await Ontology.RemoveAsync("second");
        await Ontology.RemoveAsync(rule);
        await Ontology.RemoveAsync(relation);
        Assert.Equal([one, other], (await Ontology.GetGraphAsync()).ObjectIds);
    }

    /// <summary>The named columns of every row in a table, in order of the first of them, which is text.</summary>
    private async Task<object?[][]> InOrderAsync(SqlObjectName table, params string[] columns) =>
        (await RowsAsync(table, columns)).OrderBy(row => (string)row[0]!, StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task TheOntologyNeedsTheDatabaseToBeSetUpAndCreatesNothingOnTheWay()
    {
        var empty = await Engine.CreateEmptyDatabaseAsync();
        await using var disposal = empty as IAsyncDisposable;
        var ontology = new OntologyController(empty);

        var refusals = new[]
        {
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => ontology.ListAsync()),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => ontology.GetAsync("customer")),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => ontology.ListRevisionsAsync("customer")),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => ontology.GetGraphAsync()),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => ontology.GetChangeNumberAsync()),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => ontology.RegisterAsync(Population("customer"))),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => ontology.ChangeAsync(Population("customer"))),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => ontology.RemoveAsync("customer")),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => ontology.ListDomainsAsync()),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => ontology.GetDomainAsync("sales")),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => ontology.AddDomainAsync(Domain("sales"))),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => ontology.ChangeDomainAsync(Domain("sales"))),
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => ontology.RemoveDomainAsync("sales")),
        };

        Assert.All(refusals, refusal => Assert.Equal("table 'ontology.object'", refusal.Missing));
        Assert.False(await empty.QueryAsync(new SchemaExistsQuery("ontology")));
    }
}
