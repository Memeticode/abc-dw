using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The record of what was done to the objects of the ontology, the count of its changes, and
/// what keeps a change whole: that two changes which meet are not both made, that a change
/// that fails leaves nothing, and that what is read is never half of a change.
/// </summary>
public abstract class OntologyRevisionContractTests(SqlEngineFixture engine) : OntologyContractTests(engine)
{
    private const string ChangedMeanwhile =
        "The ontology was changed by someone else while this change was being made. Nothing was changed. Look at it as " +
        "it is now and make the change again.";

    private static string[] Descriptions(SqlBatchPreview preview) => preview.Steps.Select(step => step.Description).ToArray();

    // Revisions

    [Fact]
    public async Task EverythingDoneToAnObjectIsAnEntryWithTheWholeDefinitionFromThenOn()
    {
        await RegisterAsync(Population("party"));
        await Ontology.RegisterAsync(Population("customer", ["party"], tags: ["core"]), Ada);
        await Ontology.ChangeAsync(
            Population("customer", ["party"], OntologyMembershipKind.Exact, name: "Customers", tags: ["core"], singularName: "Customer"),
            context: Ben);
        await Ontology.RemoveAsync("customer", context: new SqlContext { User = "cy", Comment = "Merged into party" });
        await Ontology.RegisterAsync(Population("customer", name: "Clients", singularName: "Client"), Ada);

        var revisions = await Ontology.ListRevisionsAsync("customer");

        // The latest first.
        Assert.Equal([4, 3, 2, 1], revisions.Select(revision => revision.Revision));
        Assert.Equal(
            [
                OntologyRevisionKind.RegisteredAgain, OntologyRevisionKind.Removed, OntologyRevisionKind.Changed,
                OntologyRevisionKind.Registered,
            ],
            revisions.Select(revision => revision.Kind));
        Assert.Equal(["ada", "cy", "ben", "ada"], revisions.Select(revision => revision.ChangedBy));
        Assert.Equal(
            ["Agreed with sales", "Merged into party", null, "Agreed with sales"], revisions.Select(revision => revision.Comment));
        Assert.Equal([5L, 4L, 3L, 2L], revisions.Select(revision => revision.ChangeNumber));
        Assert.All(revisions, revision => Assert.Equal("customer", revision.ObjectId));
        Assert.Equal(revisions.Select(revision => revision.ChangedAt).OrderDescending(), revisions.Select(revision => revision.ChangedAt));

        var definitions = revisions.Select(revision => Assert.IsType<OntologyPopulationDefinition>(revision.Definition)).ToArray();
        Assert.Equal(["Clients", "Customers", "Customers", "customer"], definitions.Select(definition => definition.Name));
        Assert.Equal(["Client", "Customer", "Customer", "customer"], definitions.Select(definition => definition.SingularName));
        Assert.Equal(
            [
                OntologyMembershipKind.Constrained, OntologyMembershipKind.Exact, OntologyMembershipKind.Exact,
                OntologyMembershipKind.Constrained,
            ],
            definitions.Select(definition => definition.Membership));
        Assert.Empty(definitions[0].SubsetOf);
        Assert.Empty(definitions[0].Tags);

        // The entry that says it was removed holds what it was when it went.
        Assert.Equal(OntologyDocument.Write(definitions[2]), OntologyDocument.Write(definitions[1]));
        Assert.Equal(["party"], definitions[1].SubsetOf);
        Assert.Equal(["core"], definitions[3].Tags);

        var state = await Ontology.GetAsync("customer");
        Assert.Equal(4, state!.Revision);
        Assert.Equal(revisions[0].ChangedAt, state.ChangedAt);
        Assert.Equal(revisions[3].ChangedAt, state.CreatedAt);
    }

    [Fact]
    public async Task AChangeToWhatAnObjectIsFiledUnderOrToItsTagsIsARevisionLikeAnyOther()
    {
        await Ontology.AddDomainAsync(Domain("sales"));
        await RegisterAsync(Population("customer"), Population("order"), Relation("customer", "places", "order"));

        await Ontology.ChangeAsync(Population("customer", tags: ["core"]));
        await Ontology.ChangeAsync(Relation("customer", "places", "order", domains: ["sales"]));

        var ofPopulation = await Ontology.ListRevisionsAsync("customer");
        var ofRelation = await Ontology.ListRevisionsAsync("customer--places--order");
        Assert.Equal([2, 1], ofPopulation.Select(revision => revision.Revision));
        Assert.Equal(["core"], ofPopulation[0].Definition.Tags);
        Assert.Empty(ofPopulation[1].Definition.Tags);
        Assert.Equal(["sales"], ofRelation[0].Definition.Domains);
        Assert.Equal(OntologyRevisionKind.Changed, ofRelation[0].Kind);
    }

    [Fact]
    public async Task SavingADefinitionAsItAlreadyIsRecordsNothing()
    {
        await Ontology.AddDomainAsync(Domain("sales"));
        await Ontology.AddDomainAsync(Domain("accounting"));
        await Ontology.RegisterAsync(
            Population(
                "customer",
                name: "Customers",
                documentation: "Who buys.",
                domains: ["sales", "accounting"],
                tags: ["core", "b2b"],
                singularName: "Customer"),
            Ada);
        var before = await Ontology.GetAsync("customer");
        var same = new OntologyPopulationDefinition
        {
            Id = "customer",
            Name = " Customers ",
            SingularName = "Customer  ",
            Documentation = "Who buys.\r\n",
            Domains = ["accounting", "sales"],
            Tags = ["b2b", "core"],
        };

        var plan = await Ontology.PlanChangeAsync(same);
        await Ontology.ChangeAsync(same, context: Ben);

        var after = await Ontology.GetAsync("customer");
        Assert.Empty(plan.Commands);
        Assert.Equal(1, after!.Revision);
        Assert.Equal("ada", after.ChangedBy);
        Assert.Equal(before!.ChangedAt, after.ChangedAt);
        Assert.Single(await Ontology.ListRevisionsAsync("customer"));
        Assert.Equal(3, await Ontology.GetChangeNumberAsync());
    }

    // A rule names what it is about, and that is the one place where it is said.
    [Fact]
    public async Task ARuleThatIsAddedIsARevisionOfTheRuleAndNotOfWhatItIsAbout()
    {
        await RegisterAsync(Population("customer"), Population("order"), Relation("customer", "places", "order"));

        await RegisterAsync(Rule("customer-has-ordered", "customer"), Rule("order-has-customer", "customer--places--order"));
        await Ontology.ChangeAsync(Rule("customer-has-ordered", "customer", statement: "A customer has placed an order."));

        Assert.Equal(1, (await Ontology.GetAsync("customer"))!.Revision);
        Assert.Equal(1, (await Ontology.GetAsync("customer--places--order"))!.Revision);
        Assert.Single(await Ontology.ListRevisionsAsync("customer"));
        var ofRule = await Ontology.ListRevisionsAsync("customer-has-ordered");
        Assert.Equal([2, 1], ofRule.Select(revision => revision.Revision));
        Assert.All(ofRule, revision => Assert.Equal("customer", Assert.IsType<OntologyRuleDefinition>(revision.Definition).Subject));
        Assert.Equal(["customer-has-ordered"], (await Ontology.GetGraphAsync()).GetRules("customer"));
    }

    // An ID is never given to another object, so what an old entry names can still be followed.
    [Fact]
    public async Task AnOldEntryThatNamesWhatWasRemovedSinceIsStillRead()
    {
        await RegisterAsync(Population("customer"), Population("prospect"), Rule("is-known", "customer", ["prospect"]));
        await Ontology.ChangeAsync(Rule("is-known", "customer"));
        await Ontology.RemoveAsync("prospect");

        var first = (await Ontology.ListRevisionsAsync("is-known"))[^1];
        var named = await Ontology.GetAsync("prospect");

        Assert.Equal(["prospect"], Assert.IsType<OntologyRuleDefinition>(first.Definition).References);
        Assert.True(named!.IsRemoved);
        Assert.Equal(OntologyObjectKind.Population, named.Definition.Kind);
        Assert.Equal(
            [OntologyRevisionKind.Removed, OntologyRevisionKind.Registered],
            (await Ontology.ListRevisionsAsync("prospect")).Select(revision => revision.Kind));
    }

    // The rules of an object are told by the rules, and so is what was done to them.
    [Fact]
    public async Task WhatWasDoneToTheRulesAboutAnObjectIsListedTheLatestFirst()
    {
        await RegisterAsync(Population("customer"), Population("order"), Relation("customer", "places", "order"));
        await Ontology.RegisterAsync(Rule("customer-has-ordered", "customer"), Ada);
        await RegisterAsync(Rule("order-has-customer", "customer--places--order"));
        await Ontology.RegisterAsync(Rule("customer-is-known", "customer", ["order"]), Ben);
        await Ontology.ChangeAsync(
            Rule("customer-has-ordered", "customer", statement: "A customer has placed an order."), context: Ben);
        await Ontology.RemoveAsync("customer-is-known", context: Ada);

        var ofCustomer = await Ontology.ListRuleRevisionsAsync("customer");
        var ofPlacing = await Ontology.ListRuleRevisionsAsync("customer--places--order");

        Assert.Equal(
            [("customer-is-known", 2), ("customer-has-ordered", 2), ("customer-is-known", 1), ("customer-has-ordered", 1)],
            ofCustomer.Select(entry => (entry.ObjectId, entry.Revision)));
        Assert.Equal(
            [
                OntologyRevisionKind.Removed, OntologyRevisionKind.Changed, OntologyRevisionKind.Registered,
                OntologyRevisionKind.Registered,
            ],
            ofCustomer.Select(entry => entry.Kind));
        Assert.Equal(["ada", "ben", "ben", "ada"], ofCustomer.Select(entry => entry.ChangedBy));
        Assert.Equal([8L, 7L, 6L, 4L], ofCustomer.Select(entry => entry.ChangeNumber));

        // The entry of a removal holds the rule as it was when it went, so it is still an entry of a rule about the object.
        var removed = Assert.IsType<OntologyRuleDefinition>(ofCustomer[0].Definition);
        Assert.Equal("customer", removed.Subject);
        Assert.Equal(["order"], removed.References);
        Assert.Equal("A customer has placed an order.", Assert.IsType<OntologyRuleDefinition>(ofCustomer[1].Definition).Statement);

        Assert.Equal([("order-has-customer", 1)], ofPlacing.Select(entry => (entry.ObjectId, entry.Revision)));

        // A rule that refers to an object is not about it, and the object's own entries are not among them.
        Assert.Empty(await Ontology.ListRuleRevisionsAsync("order"));
        Assert.Single(await Ontology.ListRevisionsAsync("customer"));
    }

    [Fact]
    public async Task OnlyTheRulesAboutTheObjectItselfAreAmongThem()
    {
        // IDs that start and end alike, and texts that read like what a document says of a subject.
        await RegisterAsync(
            Population("customer"),
            Population("customer-account"),
            Population("key-customer"),
            Rule("account-is-open", "customer-account", ["customer"]),
            Rule("key-customer-is-named", "key-customer", documentation: "\"subject\": \"customer\""),
            Rule("customer-is-named", "customer", statement: "It says \"subject\": \"customer-account\"."));

        Assert.Equal(["customer-is-named"], (await Ontology.ListRuleRevisionsAsync("customer")).Select(entry => entry.ObjectId));
        Assert.Equal(["account-is-open"], (await Ontology.ListRuleRevisionsAsync("customer-account")).Select(entry => entry.ObjectId));
        Assert.Equal(["key-customer-is-named"], (await Ontology.ListRuleRevisionsAsync("key-customer")).Select(entry => entry.ObjectId));
    }

    // Only the kind of object a removed ID was is kept for good, so a rule can come back about something else.
    [Fact]
    public async Task ARuleThatComesBackAboutSomethingElseLeavesItsEarlierEntriesWithWhatItWasAbout()
    {
        await RegisterAsync(Population("customer"), Population("supplier"), Rule("is-known", "customer"));
        await Ontology.RemoveAsync("is-known");
        await RegisterAsync(Rule("is-known", "supplier"));

        var ofCustomer = await Ontology.ListRuleRevisionsAsync("customer");
        var ofSupplier = await Ontology.ListRuleRevisionsAsync("supplier");

        Assert.Equal([2, 1], ofCustomer.Select(entry => entry.Revision));
        Assert.Equal([OntologyRevisionKind.Removed, OntologyRevisionKind.Registered], ofCustomer.Select(entry => entry.Kind));
        Assert.Equal([3], ofSupplier.Select(entry => entry.Revision));
        Assert.Equal(OntologyRevisionKind.RegisteredAgain, ofSupplier[0].Kind);
    }

    [Fact]
    public async Task AnObjectNoRuleWasEverAboutHasNoSuchEntries()
    {
        await RegisterAsync(Population("customer"));

        Assert.Empty(await Ontology.ListRuleRevisionsAsync("customer"));
        Assert.Empty(await Ontology.ListRuleRevisionsAsync("never-registered"));
        await Assert.ThrowsAsync<ArgumentException>(() => Ontology.ListRuleRevisionsAsync("Not An ID"));
    }

    // The count of the changes

    [Fact]
    public async Task EveryChangeIsCountedAndWhatChangesNothingIsNot()
    {
        Assert.Equal(0, await Ontology.GetChangeNumberAsync());
        Assert.Empty(await RowsAsync(Table("state"), "id"));

        await Ontology.AddDomainAsync(Domain("sales"));
        await RegisterAsync(Population("customer"));
        await Ontology.ChangeAsync(Population("customer", domains: ["sales"]));
        await Ontology.ChangeDomainAsync(Domain("sales", "Sales"));
        await Ontology.ChangeAsync(Population("customer"));
        await Ontology.RemoveDomainAsync("sales");
        await Ontology.RemoveAsync("customer");
        Assert.Equal(7, await Ontology.GetChangeNumberAsync());

        // What is refused, and what is saved as it is, changes nothing.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Ontology.RemoveAsync("customer"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Ontology.RegisterAsync(Population("key-account", ["customer"])));
        await Ontology.RegisterAsync(Population("supplier"));
        await Ontology.ChangeAsync(Population("supplier"));

        Assert.Equal(8, await Ontology.GetChangeNumberAsync());
        Assert.Equal([[1, 8L]], await RowsAsync(Table("state"), "id", "change_number"));
    }

    // Changes that meet

    // Each change is checked against the ontology as it is read, and neither check sees the other change.
    [Fact]
    public async Task OfTwoChangesCheckedAgainstTheSameStateOnlyOneIsMade()
    {
        await RegisterAsync(Population("customer"), Population("supplier"));
        var first = await Ontology.PlanChangeAsync(Population("customer", ["supplier"]));
        var second = await Ontology.PlanChangeAsync(Population("supplier", ["customer"]));

        await Controller.ExecuteAsync(first);
        var refusal = await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(second));

        // The second was stopped at its first step, so the two are not subsets of each other.
        Assert.Equal(0, refusal.Failure.CommandIndex);
        var graph = await Ontology.GetGraphAsync();
        Assert.Equal(["supplier"], graph.GetParents("customer"));
        Assert.Empty(graph.GetParents("supplier"));
        Assert.Equal(1, (await Ontology.GetAsync("supplier"))!.Revision);
        Assert.Equal(3, await Ontology.GetChangeNumberAsync());

        // Asked again, it is checked against what is there now.
        Assert.Equal(
            "Population 'supplier' cannot be a subset of what it lists, because populations would then be subsets of each " +
            "other in a circle: 'supplier' is a subset of 'customer', which is a subset of 'supplier'.",
            await RefusalAsync(() => Ontology.ChangeAsync(Population("supplier", ["customer"]))));
    }

    [Fact]
    public async Task OfTwoFirstChangesToAnOntologyOnlyOneIsMade()
    {
        var first = await Ontology.PlanRegisterAsync(Population("customer"));
        var second = await Ontology.PlanRegisterAsync(Population("supplier"));

        await Controller.ExecuteAsync(first);
        var refusal = await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(second));

        Assert.Equal(0, refusal.Failure.CommandIndex);
        Assert.Equal(["customer"], (await Ontology.ListAsync()).Select(listed => listed.Id));
        Assert.Equal(1, await Ontology.GetChangeNumberAsync());
    }

    [Fact]
    public async Task AChangeThatMeetsAnotherIsRefusedInTheWordsOfTheOntologyAndCanBeMadeAgain()
    {
        await RegisterAsync(Population("customer"));
        var met = false;
        var interrupted = new Interrupted(Controller);
        interrupted.BeforeExecute = async _ =>
        {
            if (!met)
            {
                met = true;
                await Ontology.RegisterAsync(Population("supplier"));
            }
        };
        var ontology = new OntologyController(interrupted);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ontology.ChangeAsync(Population("customer", name: "Customer"), context: Ada));

        Assert.Equal(ChangedMeanwhile, refusal.Message);
        Assert.IsType<SqlBatchException>(refusal.InnerException);
        Assert.Equal("customer", (await Ontology.GetAsync("customer"))!.Definition.Name);
        Assert.Equal(1, (await Ontology.GetAsync("customer"))!.Revision);
        Assert.NotNull(await Ontology.GetAsync("supplier"));

        await ontology.ChangeAsync(Population("customer", name: "Customer"), context: Ada);

        Assert.Equal("Customer", (await Ontology.GetAsync("customer"))!.Definition.Name);
        Assert.Equal(3, await Ontology.GetChangeNumberAsync());
    }

    [Fact]
    public async Task ARemovalAndADomainThatMeetAnotherChangeAreRefusedTheSameWay()
    {
        await Ontology.AddDomainAsync(Domain("sales"));
        await RegisterAsync(Population("customer"));
        var meetings = 0;
        var interrupted = new Interrupted(Controller);
        interrupted.BeforeExecute = async _ => await Ontology.RegisterAsync(Population($"late-{++meetings}"));
        var ontology = new OntologyController(interrupted);

        Assert.Equal(ChangedMeanwhile, await RefusalAsync(() => ontology.RemoveAsync("customer")));
        Assert.Equal(ChangedMeanwhile, await RefusalAsync(() => ontology.RegisterAsync(Population("supplier"))));
        Assert.Equal(ChangedMeanwhile, await RefusalAsync(() => ontology.AddDomainAsync(Domain("accounting"))));
        Assert.Equal(ChangedMeanwhile, await RefusalAsync(() => ontology.ChangeDomainAsync(Domain("sales", "Sales"))));
        Assert.Equal(ChangedMeanwhile, await RefusalAsync(() => ontology.RemoveDomainAsync("sales")));

        Assert.False((await Ontology.GetAsync("customer"))!.IsRemoved);
        Assert.Null(await Ontology.GetAsync("supplier"));
        Assert.Equal(["sales"], (await Ontology.ListDomainsAsync()).Select(domain => domain.Domain.Name));
        Assert.Equal(5, meetings);
    }

    // What is read

    // The graph takes several reads. A change between two of them would leave it with half of that change.
    [Fact]
    public async Task WhatIsReadWhileAChangeIsMadeIsReadAgainSoThatItHoldsTheChangeWhole()
    {
        await RegisterAsync(Population("party"), Population("customer", ["party"]));
        var changes = 0;
        var interrupted = new Interrupted(Controller);
        interrupted.BeforeQuery = async query =>
        {
            if (changes == 0 && query is GetRowsQuery rows && rows.Source == Table("population_parent"))
            {
                changes++;
                await Ontology.RegisterAsync(Population("supplier", ["party"]));
            }
        };

        var graph = await new OntologyController(interrupted).GetGraphAsync();

        Assert.Equal(1, changes);
        Assert.Equal(["customer", "party", "supplier"], graph.ObjectIds);
        Assert.Equal(["customer", "supplier"], graph.GetChildren("party"));
    }

    [Fact]
    public async Task AnObjectThatIsChangedWhileItIsReadIsReadAgain()
    {
        await RegisterAsync(Population("party"), Population("person"), Population("customer", ["party"], tags: ["core"]));
        var changes = 0;
        var interrupted = new Interrupted(Controller);
        interrupted.BeforeQuery = async query =>
        {
            if (changes == 0 && query is GetRowsQuery rows && rows.Source == Table("population_parent"))
            {
                changes++;
                await Ontology.ChangeAsync(
                    Population("customer", ["person"], name: "Customers", tags: ["b2b"], singularName: "Customer"));
            }
        };

        var state = await new OntologyController(interrupted).GetAsync("customer");

        // Not the old names and tags with the new parent.
        var customer = Assert.IsType<OntologyPopulationDefinition>(state!.Definition);
        Assert.Equal(1, changes);
        Assert.Equal(2, state.Revision);
        Assert.Equal("Customers", customer.Name);
        Assert.Equal("Customer", customer.SingularName);
        Assert.Equal(["person"], customer.SubsetOf);
        Assert.Equal(["b2b"], customer.Tags);
    }

    [Fact]
    public async Task AnOntologyThatKeepsBeingChangedIsNotReadHalf()
    {
        await RegisterAsync(Population("party"));
        var changes = 0;
        var interrupted = new Interrupted(Controller);
        interrupted.BeforeQuery = async query =>
        {
            if (query is GetRowsQuery rows && rows.Source == Table("population_parent"))
            {
                await Ontology.RegisterAsync(Population($"late-{++changes}", ["party"]));
            }
        };

        var refusal = await RefusalAsync(() => new OntologyController(interrupted).GetGraphAsync());

        Assert.Equal("The ontology kept being changed while it was read. Try again in a moment.", refusal);
        Assert.Equal(5, changes);
    }

    // A change is whole

    [Fact]
    public async Task AChangeThatFailsLeavesNothingOfItself()
    {
        await Ontology.AddDomainAsync(Domain("sales"));
        await RegisterAsync(Population("party"));
        var plan = await Ontology.PlanRegisterAsync(Population("customer", ["party"], domains: ["sales"], tags: ["core"]), Ada);
        var failing = new BatchCommand(
        [
            .. plan.Commands,
            new InsertRowsCommand(Table("nowhere"), [new SqlColumnName("id")], [["customer"]]),
        ]);

        var refusal = await Assert.ThrowsAsync<SqlBatchException>(() => Controller.ExecuteAsync(failing));

        Assert.Equal(plan.Commands.Count, refusal.Failure.CommandIndex);
        Assert.Null(await Ontology.GetAsync("customer"));
        Assert.Empty(await Ontology.ListRevisionsAsync("customer"));
        Assert.Equal([["party"]], await RowsAsync(Table("population"), "id"));
        Assert.Empty(await RowsAsync(Table("population_parent"), "population_id"));
        Assert.Empty(await RowsAsync(Table("object_domain"), "object_id"));
        Assert.Empty(await RowsAsync(Table("object_tag"), "object_id"));
        Assert.Equal(2, await Ontology.GetChangeNumberAsync());

        // The plan itself is whole: run as it was made, it registers the population.
        await Controller.ExecuteAsync(plan);
        Assert.Equal(["core"], (await Ontology.GetAsync("customer"))!.Definition.Tags);
    }

    [Fact]
    public async Task APlanShowsEveryStepAndChangesNothing()
    {
        const string counted =
            "Update change_number, changed_at, changed_by in the rows filtered on id, change_number of table ontology.state";
        await Ontology.AddDomainAsync(Domain("sales"));
        await RegisterAsync(Population("party"));

        var registering = await Controller.QueryAsync(new PreviewBatchQuery(
            (await Ontology.PlanRegisterAsync(Population("customer", ["party"], domains: ["sales"], tags: ["core", "b2b"]))).Commands));

        Assert.True(registering.WouldSucceed, registering.Failure?.Reason);
        Assert.Equal(
            [
                counted,
                "Insert 1 row into table ontology.object",
                "Insert 1 row into table ontology.population",
                "Insert 1 row into table ontology.population_parent",
                "Insert 1 row into table ontology.object_domain",
                "Insert 2 rows into table ontology.object_tag",
                "Insert 1 row into table ontology.object_revision",
            ],
            Descriptions(registering));
        Assert.Null(await Ontology.GetAsync("customer"));
        Assert.Equal(2, await Ontology.GetChangeNumberAsync());

        await RegisterAsync(Population("customer", ["party"], domains: ["sales"], tags: ["core", "b2b"]));
        var changing = await Controller.QueryAsync(new PreviewBatchQuery(
            (await Ontology.PlanChangeAsync(Population("customer", ["party"], domains: ["sales"], tags: ["core"]))).Commands));
        var removing = await Controller.QueryAsync(new PreviewBatchQuery((await Ontology.PlanRemoveAsync("customer")).Commands));

        // Only what differs is written: here the tags, and that it was changed.
        Assert.True(changing.WouldSucceed, changing.Failure?.Reason);
        Assert.Equal(
            [
                counted,
                "Update name, documentation, revision, changed_at, changed_by in the rows filtered on id, revision of table ontology.object",
                "Delete the rows filtered on object_id of table ontology.object_tag",
                "Insert 1 row into table ontology.object_tag",
                "Insert 1 row into table ontology.object_revision",
            ],
            Descriptions(changing));
        Assert.True(removing.WouldSucceed, removing.Failure?.Reason);
        Assert.Equal(
            [
                counted,
                "Delete the rows filtered on object_id of table ontology.object_tag",
                "Delete the rows filtered on object_id of table ontology.object_domain",
                "Delete the rows filtered on population_id of table ontology.population_parent",
                "Delete the rows filtered on id of table ontology.population",
                "Update revision, changed_at, changed_by, removed_at, removed_by in the rows filtered on id, revision of table ontology.object",
                "Insert 1 row into table ontology.object_revision",
            ],
            Descriptions(removing));
        Assert.Equal(1, (await Ontology.GetAsync("customer"))!.Revision);
        Assert.Equal(["b2b", "core"], (await Ontology.GetAsync("customer"))!.Definition.Tags);
    }

    // What a population says beside what it is called is one row, so what changes of it is one step.
    [Fact]
    public async Task AChangeToTheSingularNameAndTheMembershipOfAPopulationIsOneStep()
    {
        const string named =
            "Update name, documentation, revision, changed_at, changed_by in the rows filtered on id, revision of table ontology.object";
        await RegisterAsync(Population("person", name: "People", singularName: "Person"));

        var one = await Controller.QueryAsync(new PreviewBatchQuery(
            (await Ontology.PlanChangeAsync(Population("person", name: "People", singularName: "Human being"))).Commands));
        var both = await Controller.QueryAsync(new PreviewBatchQuery(
            (await Ontology.PlanChangeAsync(
                Population("person", membership: OntologyMembershipKind.Exact, name: "People", singularName: "Human being"))).Commands));

        Assert.True(one.WouldSucceed, one.Failure?.Reason);
        Assert.Equal(
            [named, "Update singular_name in the rows filtered on id of table ontology.population", "Insert 1 row into table ontology.object_revision"],
            Descriptions(one).Skip(1));
        Assert.True(both.WouldSucceed, both.Failure?.Reason);
        Assert.Equal(
            [
                named,
                "Update singular_name, membership in the rows filtered on id of table ontology.population",
                "Insert 1 row into table ontology.object_revision",
            ],
            Descriptions(both).Skip(1));
        Assert.Equal("Person", Assert.IsType<OntologyPopulationDefinition>((await Ontology.GetAsync("person"))!.Definition).SingularName);
        Assert.Equal(1, (await Ontology.GetAsync("person"))!.Revision);
    }

    // The first change ever made adds the row that counts them.
    [Fact]
    public async Task TheFirstChangeToAnOntologyStartsTheCount()
    {
        var plan = await Ontology.PlanAddDomainAsync(Domain("sales"));

        var preview = await Controller.QueryAsync(new PreviewBatchQuery(plan.Commands));
        await Controller.ExecuteAsync(plan);

        Assert.Equal(
            ["Insert 1 row into table ontology.state", "Insert 1 row into table ontology.domain"], Descriptions(preview));
        Assert.Equal(1, await Ontology.GetChangeNumberAsync());
    }
}
