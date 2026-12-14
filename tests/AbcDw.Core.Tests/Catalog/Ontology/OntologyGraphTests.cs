using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Catalog.Ontology;

/// <summary>
/// What a graph of the ontology tells: what a population is a subset of and what is a subset
/// of it, which relations run from and to it, what a rule is about and refers to, what stands
/// in the way of removing an object, and what a change to one reaches.
/// </summary>
public sealed class OntologyGraphTests
{
    private static OntologyPopulationDefinition Population(
        string id, string[]? subsetOf = null, OntologyMembershipKind membership = OntologyMembershipKind.Constrained) =>
        new() { Id = id, Name = id, SingularName = id, SubsetOf = subsetOf ?? [], Membership = membership };

    private static OntologyRelationDefinition Relation(string source, string predicate, string target) =>
        new() { Id = OntologyId.OfRelation(source, predicate, target), Name = predicate };

    private static OntologyRuleDefinition Rule(string id, string subject, params string[] references) =>
        new() { Id = id, Name = id, Subject = subject, Statement = "It must hold.", References = references };

    private static OntologyEdge Subset(string population, string parent) =>
        new(OntologyEdgeKind.Subset, population, parent, population);

    private static OntologyEdge Runs(string relation) => new(
        OntologyEdgeKind.Relation, OntologyId.SplitRelation(relation)!.Value.Source, OntologyId.SplitRelation(relation)!.Value.Target, relation);

    private static OntologyEdge About(string rule, string subject) => new(OntologyEdgeKind.RuleSubject, rule, subject, rule);

    private static OntologyEdge RefersTo(string rule, string referred) => new(OntologyEdgeKind.RuleReference, rule, referred, rule);

    /// <summary>
    /// Parties and what they do. A customer is a party, an employee is a person, who is a
    /// party, and an employee who buys is both. Customers place sales orders, which contain
    /// products, and employees manage employees. Three rules: one about customers, one about
    /// placing an order, and one about sales orders that refers to the second.
    /// </summary>
    private static readonly OntologyObjectDefinition[] Sales =
    [
        Population("party"),
        Population("person", ["party"]),
        Population("organization", ["party"]),
        Population("customer", ["party"], OntologyMembershipKind.Exact),
        Population("employee", ["person"]),
        Population("employee-customer", ["employee", "customer"]),
        Population("sales-order"),
        Population("product"),
        Relation("customer", "places", "sales-order"),
        Relation("sales-order", "contains", "product"),
        Relation("employee", "manages", "employee"),
        Rule("customer-has-placed-order", "customer", "sales-order", "customer--places--sales-order"),
        Rule("sales-order-requires-customer", "customer--places--sales-order", "customer", "sales-order"),
        Rule("large-order-needs-approval", "sales-order", "employee", "sales-order-requires-customer"),
    ];

    private static OntologyGraph Graph(params OntologyObjectDefinition[] definitions) => new(definitions);

    // What it holds

    [Fact]
    public void TheObjectsAreListedInOrderOfTheirIdsAndByKind()
    {
        var graph = Graph(Sales);

        Assert.Equal(
            [
                "customer", "customer--places--sales-order", "customer-has-placed-order", "employee",
                "employee--manages--employee", "employee-customer", "large-order-needs-approval", "organization", "party",
                "person", "product", "sales-order", "sales-order--contains--product", "sales-order-requires-customer",
            ],
            graph.ObjectIds);
        Assert.Equal(
            ["customer", "employee", "employee-customer", "organization", "party", "person", "product", "sales-order"],
            graph.GetIds(OntologyObjectKind.Population));
        Assert.Equal(
            ["customer--places--sales-order", "employee--manages--employee", "sales-order--contains--product"],
            graph.GetIds(OntologyObjectKind.Relation));
        Assert.Equal(
            ["customer-has-placed-order", "large-order-needs-approval", "sales-order-requires-customer"],
            graph.GetIds(OntologyObjectKind.Rule));
        Assert.Equal(OntologyObjectKind.Population, graph.KindOf("customer"));
        Assert.Equal(OntologyObjectKind.Relation, graph.KindOf("customer--places--sales-order"));
        Assert.Equal(OntologyObjectKind.Rule, graph.KindOf("customer-has-placed-order"));
        Assert.True(graph.Contains("party"));
        Assert.False(graph.Contains("invoice"));
    }

    [Fact]
    public void EveryThingADefinitionSaysOfAnotherObjectIsAnEdgeOfItsKind()
    {
        var graph = Graph(Sales);

        Assert.Equal(
            [
                Subset("customer", "party"),
                Runs("customer--places--sales-order"),
                About("customer-has-placed-order", "customer"),
                RefersTo("customer-has-placed-order", "sales-order"),
                RefersTo("customer-has-placed-order", "customer--places--sales-order"),
                Subset("employee", "person"),
                Runs("employee--manages--employee"),
                Subset("employee-customer", "employee"),
                Subset("employee-customer", "customer"),
                About("large-order-needs-approval", "sales-order"),
                RefersTo("large-order-needs-approval", "employee"),
                RefersTo("large-order-needs-approval", "sales-order-requires-customer"),
                Subset("organization", "party"),
                Subset("person", "party"),
                Runs("sales-order--contains--product"),
                About("sales-order-requires-customer", "customer--places--sales-order"),
                RefersTo("sales-order-requires-customer", "customer"),
                RefersTo("sales-order-requires-customer", "sales-order"),
            ],
            graph.Edges);
        Assert.Equal(
            new OntologyEdge(OntologyEdgeKind.Relation, "customer", "sales-order", "customer--places--sales-order"),
            Runs("customer--places--sales-order"));
    }

    // Subsets

    [Fact]
    public void APopulationHasTheParentsItListsAndTheChildrenThatListIt()
    {
        var graph = Graph(Sales);

        Assert.Equal(["employee", "customer"], graph.GetParents("employee-customer"));
        Assert.Equal(["party"], graph.GetParents("customer"));
        Assert.Empty(graph.GetParents("party"));
        Assert.Equal(["customer", "organization", "person"], graph.GetChildren("party"));
        Assert.Equal(["employee-customer"], graph.GetChildren("customer"));
        Assert.Empty(graph.GetChildren("employee-customer"));
    }

    [Fact]
    public void EverythingAPopulationIsASubsetOfIsListedOnceWithTheNearestFirst()
    {
        var graph = Graph(Sales);

        // Through an employee it is a person, and through both a party, which is listed once.
        Assert.Equal(["customer", "employee", "party", "person"], graph.GetAncestors("employee-customer"));
        Assert.Equal(["person", "party"], graph.GetAncestors("employee"));
        Assert.Empty(graph.GetAncestors("party"));
    }

    [Fact]
    public void EverythingThatIsASubsetOfAPopulationIsListedOnceWithTheNearestFirst()
    {
        var graph = Graph(Sales);

        Assert.Equal(
            ["customer", "organization", "person", "employee", "employee-customer"], graph.GetDescendants("party"));
        Assert.Equal(["employee", "employee-customer"], graph.GetDescendants("person"));
        Assert.Empty(graph.GetDescendants("product"));
    }

    [Fact]
    public void TheRegisteredSubsetsRunInNoCircle()
    {
        var graph = Graph(Sales);

        Assert.All(graph.GetIds(OntologyObjectKind.Population), id => Assert.Empty(graph.GetSubsetCycle(id)));
    }

    [Fact]
    public void ADefinitionThatWouldCloseACircleOfSubsetsIsToldBeforeItIsRegistered()
    {
        var graph = Graph(Sales);

        var changed = graph.With(Population("party", ["employee-customer"]));

        // The shortest way back: through the customer, not through the employee and the person.
        Assert.Equal(["party", "employee-customer", "customer"], changed.GetSubsetCycle("party"));
        Assert.Equal(["customer", "party", "employee-customer"], changed.GetSubsetCycle("customer"));
        Assert.Equal(["person", "party", "employee-customer", "employee"], changed.GetSubsetCycle("person"));

        // An organization is a party, and a party is in the circle, but the organization is not.
        Assert.Empty(changed.GetSubsetCycle("organization"));

        // The graph it was asked of is as it was.
        Assert.Empty(graph.GetSubsetCycle("party"));
        Assert.Empty(graph.GetParents("party"));
    }

    [Fact]
    public void APopulationThatIsASubsetOfItselfIsACircleOfOne()
    {
        var graph = Graph(Population("party")).With(Population("party", ["party"]));

        Assert.Equal(["party"], graph.GetSubsetCycle("party"));
    }

    // Relations

    [Fact]
    public void ARelationRunsFromItsSourceToItsTarget()
    {
        var graph = Graph(Sales);

        Assert.Equal(["customer--places--sales-order"], graph.GetOutgoingRelations("customer"));
        Assert.Empty(graph.GetIncomingRelations("customer"));
        Assert.Equal(["customer--places--sales-order"], graph.GetIncomingRelations("sales-order"));
        Assert.Equal(["sales-order--contains--product"], graph.GetOutgoingRelations("sales-order"));
        Assert.Empty(graph.GetOutgoingRelations("product"));
    }

    [Fact]
    public void ARelationFromAPopulationToItselfRunsBothFromItAndToIt()
    {
        var graph = Graph(Sales);

        Assert.Equal(["employee--manages--employee"], graph.GetOutgoingRelations("employee"));
        Assert.Equal(["employee--manages--employee"], graph.GetIncomingRelations("employee"));
    }

    // Only subsets must not run in a circle.
    [Fact]
    public void RelationsMayRunInACircle()
    {
        var graph = Graph(
            Population("customer"),
            Population("supplier"),
            Relation("customer", "buys-from", "supplier"),
            Relation("supplier", "sells-to", "customer"),
            Relation("customer", "refers", "customer"));

        Assert.Equal(["customer--buys-from--supplier", "customer--refers--customer"], graph.GetOutgoingRelations("customer"));
        Assert.Equal(["customer--refers--customer", "supplier--sells-to--customer"], graph.GetIncomingRelations("customer"));
        Assert.Empty(graph.GetSubsetCycle("customer"));
        Assert.Empty(graph.GetSubsetCycle("supplier"));
        Assert.Empty(graph.GetAncestors("customer"));
    }

    // Rules

    [Fact]
    public void TheRulesOfAnObjectAreTheRulesThatAreAboutIt()
    {
        var graph = Graph(Sales);

        Assert.Equal(["customer-has-placed-order"], graph.GetRules("customer"));
        Assert.Equal(["sales-order-requires-customer"], graph.GetRules("customer--places--sales-order"));
        Assert.Equal(["large-order-needs-approval"], graph.GetRules("sales-order"));
        Assert.Empty(graph.GetRules("party"));
        Assert.Equal("customer", graph.GetSubject("customer-has-placed-order"));
        Assert.Equal("customer--places--sales-order", graph.GetSubject("sales-order-requires-customer"));
    }

    [Fact]
    public void ARuleRefersToWhatItListsAndIsFoundFromThere()
    {
        var graph = Graph(Sales);

        Assert.Equal(["employee", "sales-order-requires-customer"], graph.GetReferences("large-order-needs-approval"));
        Assert.Equal(["sales-order", "customer--places--sales-order"], graph.GetReferences("customer-has-placed-order"));

        // The rule about sales orders is about them and does not refer to them.
        Assert.Equal(["customer-has-placed-order", "sales-order-requires-customer"], graph.GetReferrers("sales-order"));
        Assert.Equal(["large-order-needs-approval"], graph.GetReferrers("sales-order-requires-customer"));
        Assert.Empty(graph.GetReferrers("party"));
    }

    [Fact]
    public void RulesMayReferToEachOtherInACircle()
    {
        var graph = Graph(Population("order"), Rule("first", "order", "second"), Rule("second", "order", "first"));

        Assert.Equal(["second"], graph.GetReferrers("first"));
        Assert.Equal(["first"], graph.GetReferrers("second"));
        Assert.Equal(["first", "second"], graph.GetRules("order"));
    }

    // What stands in the way of removing an object

    [Fact]
    public void WhatOtherDefinitionsSayOfAnObjectStandsInTheWayOfRemovingIt()
    {
        var graph = Graph(Sales);

        Assert.Equal(
            [
                Runs("customer--places--sales-order"),
                About("customer-has-placed-order", "customer"),
                Subset("employee-customer", "customer"),
                RefersTo("sales-order-requires-customer", "customer"),
            ],
            graph.GetDependents("customer"));
        Assert.Equal([Runs("sales-order--contains--product")], graph.GetDependents("product"));
        Assert.Equal(
            [
                RefersTo("customer-has-placed-order", "customer--places--sales-order"),
                About("sales-order-requires-customer", "customer--places--sales-order"),
            ],
            graph.GetDependents("customer--places--sales-order"));
        Assert.Equal(
            [RefersTo("large-order-needs-approval", "sales-order-requires-customer")],
            graph.GetDependents("sales-order-requires-customer"));
    }

    [Fact]
    public void WhatAnObjectSaysItselfDoesNotStandInItsWay()
    {
        var graph = Graph(Sales);

        // It is a subset of others and nothing names it.
        Assert.Empty(graph.GetDependents("employee-customer"));
        Assert.Empty(graph.GetDependents("organization"));
        Assert.Empty(graph.GetDependents("large-order-needs-approval"));
        Assert.Empty(graph.GetDependents("sales-order--contains--product"));
    }

    // A relation is an object of its own, so one from a population to itself is in that population's way, once.
    [Fact]
    public void ARelationFromAPopulationToItselfStandsInThePopulationsWayOnce()
    {
        var graph = Graph(Sales);

        Assert.Equal(
            [
                Runs("employee--manages--employee"),
                Subset("employee-customer", "employee"),
                RefersTo("large-order-needs-approval", "employee"),
            ],
            graph.GetDependents("employee"));
    }

    // What a change reaches

    [Fact]
    public void AChangeReachesEverythingWhoseMeaningRestsOnTheObjectNearestFirst()
    {
        var graph = Graph(Sales);

        Assert.Equal(
            [
                // Its subsets.
                "customer", "organization", "person",

                // What rests on those: a relation, a rule about one and one that refers to it, and their subsets.
                "customer--places--sales-order", "customer-has-placed-order", "employee", "employee-customer",
                "sales-order-requires-customer",

                // And on from there, as far as a rule that refers to a rule, and what that rule is about.
                "employee--manages--employee", "large-order-needs-approval",
                "sales-order",
                "sales-order--contains--product",
            ],
            graph.GetImpact("party"));
    }

    [Fact]
    public void ARelationRestsOnItsEndsAndTheEndsDoNotRestOnIt()
    {
        var graph = Graph(Sales);

        Assert.Equal(["sales-order--contains--product"], graph.GetImpact("product"));
        Assert.Empty(graph.GetImpact("sales-order--contains--product"));
        Assert.Empty(graph.GetImpact("organization"));
    }

    // A rule is part of what its subject is, so a change to the rule reaches the subject and what rests on that.
    [Fact]
    public void AChangeToARuleReachesWhatTheRuleIsAboutAndIsNotListedItself()
    {
        var graph = Graph(Sales);

        Assert.Equal(
            [
                "customer",
                "customer--places--sales-order", "employee-customer", "sales-order-requires-customer",
                "large-order-needs-approval",
                "sales-order",
                "sales-order--contains--product",
            ],
            graph.GetImpact("customer-has-placed-order"));
    }

    // What is near an object

    [Fact]
    public void WhatIsOneStepFromAnObjectIsWhatItSaysSomethingOfAndWhatSaysSomethingOfIt()
    {
        var graph = Graph(Sales);

        Assert.Equal(
            [
                "customer",

                // The relation that runs from it and what is at its other end, the rule about it, its subset, its
                // parent, and the rule that refers to it.
                "customer--places--sales-order", "customer-has-placed-order", "employee-customer", "party", "sales-order",
                "sales-order-requires-customer",
            ],
            graph.GetNeighbourhood("customer"));
        Assert.Equal(["customer"], graph.GetNeighbourhood("customer", steps: 0));
        Assert.Equal(["organization", "party"], graph.GetNeighbourhood("organization"));
        Assert.Equal(graph.GetNeighbourhood("customer"), graph.GetNeighbourhood("customer", steps: 1));
    }

    [Fact]
    public void WhatIsFurtherAwayComesAfterWhatIsNearerEachObjectOnce()
    {
        var graph = Graph(Sales);

        Assert.Equal(
            [
                "product",
                "sales-order", "sales-order--contains--product",
                "customer", "customer--places--sales-order", "customer-has-placed-order", "large-order-needs-approval",
                "sales-order-requires-customer",
            ],
            graph.GetNeighbourhood("product", steps: 2));

        // Far enough, and it is everything that hangs together with it.
        Assert.Equal(graph.ObjectIds, graph.GetNeighbourhood("product", steps: 20).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ARelationIsNearBothItsEndsAndARuleNearWhatItIsAboutAndRefersTo()
    {
        var graph = Graph(Sales);

        Assert.Equal(
            ["customer--places--sales-order", "customer", "customer-has-placed-order", "sales-order", "sales-order-requires-customer"],
            graph.GetNeighbourhood("customer--places--sales-order"));
        Assert.Equal(
            ["large-order-needs-approval", "employee", "sales-order", "sales-order-requires-customer"],
            graph.GetNeighbourhood("large-order-needs-approval"));
        Assert.Equal(["employee--manages--employee", "employee"], graph.GetNeighbourhood("employee--manages--employee"));
    }

    [Fact]
    public void WhatAPartOfTheGraphSaysIsEveryEdgeThatStartsEndsAndIsSaidWithinIt()
    {
        var graph = Graph(Sales);

        var edges = graph.GetEdgesAmong(graph.GetNeighbourhood("customer"));

        Assert.Equal(
            [
                Subset("customer", "party"),
                Runs("customer--places--sales-order"),
                About("customer-has-placed-order", "customer"),
                RefersTo("customer-has-placed-order", "sales-order"),
                RefersTo("customer-has-placed-order", "customer--places--sales-order"),

                // That it is also a subset of the employees is not said within this part.
                Subset("employee-customer", "customer"),
                About("sales-order-requires-customer", "customer--places--sales-order"),
                RefersTo("sales-order-requires-customer", "customer"),
                RefersTo("sales-order-requires-customer", "sales-order"),
            ],
            edges);

        // A relation is said by the relation: without it, its two ends say nothing of each other.
        Assert.Empty(graph.GetEdgesAmong(["customer", "sales-order"]));
        Assert.Equal([Runs("employee--manages--employee")], graph.GetEdgesAmong(["employee", "employee--manages--employee"]));
        Assert.Equal(graph.Edges, graph.GetEdgesAmong(graph.ObjectIds));
        Assert.Empty(graph.GetEdgesAmong(["invoice"]));
    }

    [Fact]
    public void WhatIsNearAnObjectTheGraphDoesNotHoldCannotBeTold()
    {
        var graph = Graph(Population("customer", ["party"]));

        Assert.Equal(
            "The ontology has no object 'party'.",
            Assert.Throws<InvalidOperationException>(() => graph.GetNeighbourhood("party")).Message);
        Assert.Throws<ArgumentOutOfRangeException>(() => graph.GetNeighbourhood("customer", steps: -1));

        // What a definition names and the graph does not hold is not near anything.
        Assert.Equal(["customer"], graph.GetNeighbourhood("customer", steps: 3));
    }

    // What is worth a second look

    [Fact]
    public void AnExactPopulationWithNothingToBeExactAboutIsNoted()
    {
        var graph = Graph(
            Population("party"),
            Population("vip", membership: OntologyMembershipKind.Exact),
            Population("client", ["party"], OntologyMembershipKind.Exact),
            Population("member", ["party"], OntologyMembershipKind.Exact),
            Rule("member-has-paid", "member"),
            Population("both", ["client", "member"], OntologyMembershipKind.Exact),
            Population("loose"),
            Population("looser", ["party"]));

        Assert.Equal(
            ["It is declared exact and has no parent and no rule, so nothing says which things are its members."],
            graph.GetNotes("vip"));
        Assert.Equal(
            ["It is declared exact with one parent and no rule, so it has exactly the members of 'party'."],
            graph.GetNotes("client"));

        // A rule, or a second parent, is something to be exact about.
        Assert.Empty(graph.GetNotes("member"));
        Assert.Empty(graph.GetNotes("both"));

        // A constrained population says nothing it has to make good.
        Assert.Empty(graph.GetNotes("loose"));
        Assert.Empty(graph.GetNotes("looser"));
        Assert.Empty(graph.GetNotes("member-has-paid"));
    }

    [Fact]
    public void AParentThatFollowsFromAnotherParentIsNoted()
    {
        var graph = Graph([.. Sales, Population("staff-buyer", ["employee-customer", "customer", "party"])]);

        Assert.Equal(
            [
                "It is a subset of 'customer' already, through 'employee-customer'.",
                "It is a subset of 'party' already, through 'employee-customer'.",
            ],
            graph.GetNotes("staff-buyer"));
        Assert.Empty(graph.GetNotes("employee-customer"));
    }

    // What is no part of it

    [Fact]
    public void NamesDocumentationDomainsAndTagsAreNoPartOfTheGraph()
    {
        var plain = Graph(Sales);
        var described = Graph(Sales
            .Select(definition => definition switch
            {
                OntologyPopulationDefinition population => (OntologyObjectDefinition)new OntologyPopulationDefinition
                {
                    Id = population.Id,
                    Name = $"The {population.Id}s",
                    SingularName = $"One {population.Id}",
                    Documentation = "What it means.",
                    Domains = ["sales", "accounting"],
                    Tags = ["core"],
                    SubsetOf = population.SubsetOf,
                    Membership = population.Membership,
                },
                OntologyRelationDefinition relation => new OntologyRelationDefinition
                {
                    Id = relation.Id,
                    Name = "another name",
                    Domains = ["sales"],
                    Tags = ["core", "reviewed"],
                },
                OntologyRuleDefinition rule => new OntologyRuleDefinition
                {
                    Id = rule.Id,
                    Name = "another name",
                    Subject = rule.Subject,
                    Statement = "Said in other words.",
                    References = rule.References,
                    Domains = ["hr"],
                    Tags = ["draft"],
                },
                _ => definition,
            })
            .ToArray());

        Assert.Equal(plain.Edges, described.Edges);
        Assert.Equal(plain.ObjectIds, described.ObjectIds);
        Assert.Equal(plain.GetAncestors("employee-customer"), described.GetAncestors("employee-customer"));
        Assert.Equal(plain.GetDependents("customer"), described.GetDependents("customer"));
        Assert.Equal(plain.GetImpact("party"), described.GetImpact("party"));
        Assert.Equal(plain.GetNotes("customer"), described.GetNotes("customer"));
    }

    // As it would be

    [Fact]
    public void AGraphWithOrWithoutAnObjectIsAnotherGraph()
    {
        var graph = Graph(Sales);

        var with = graph.With(Population("supplier", ["party"]));
        var changed = graph.With(Population("organization", ["party", "customer"]));
        var without = graph.Without("large-order-needs-approval");

        Assert.Equal(["customer", "organization", "person", "supplier"], with.GetChildren("party"));
        Assert.Equal(["party", "customer"], changed.GetParents("organization"));
        Assert.Equal(["employee-customer", "organization"], changed.GetChildren("customer"));
        Assert.False(without.Contains("large-order-needs-approval"));
        Assert.Empty(without.GetDependents("sales-order-requires-customer"));

        Assert.False(graph.Contains("supplier"));
        Assert.Equal(["party"], graph.GetParents("organization"));
        Assert.True(graph.Contains("large-order-needs-approval"));
    }

    // What it cannot answer

    [Fact]
    public void AnObjectTheGraphDoesNotHoldAndOneOfAnotherKindAreRefused()
    {
        var graph = Graph(Sales);

        Assert.Equal(
            "The ontology has no object 'invoice'.",
            Assert.Throws<InvalidOperationException>(() => graph.GetParents("invoice")).Message);
        Assert.Equal(
            "The ontology has no object 'invoice'.",
            Assert.Throws<InvalidOperationException>(() => graph.GetDependents("invoice")).Message);
        Assert.Equal(
            "The ontology has no object 'invoice'.", Assert.Throws<InvalidOperationException>(() => graph.KindOf("invoice")).Message);
        Assert.Equal(
            "'customer--places--sales-order' is a relation, not a population.",
            Assert.Throws<InvalidOperationException>(() => graph.GetAncestors("customer--places--sales-order")).Message);
        Assert.Equal(
            "'customer-has-placed-order' is a rule, not a population.",
            Assert.Throws<InvalidOperationException>(() => graph.GetOutgoingRelations("customer-has-placed-order")).Message);
        Assert.Equal(
            "'customer' is a population, not a rule.",
            Assert.Throws<InvalidOperationException>(() => graph.GetSubject("customer")).Message);
    }

    [Fact]
    public void TwoObjectsCannotHaveOneId()
    {
        Assert.Equal(
            "More than one object of the ontology has the ID 'customer'.",
            Assert.Throws<ArgumentException>(() => Graph(Population("customer"), Rule("customer", "party"))).Message);
    }

    // What is checked before a definition is registered is asked of the graph as it would be, which then names what is not there.
    [Fact]
    public void WhatADefinitionNamesAndTheGraphDoesNotHoldLeadsNowhere()
    {
        var graph = Graph(Population("customer", ["party"]), Rule("lone", "nothing", "nobody"));

        Assert.Equal(["party"], graph.GetParents("customer"));
        Assert.Equal(["party"], graph.GetAncestors("customer"));
        Assert.Empty(graph.GetSubsetCycle("customer"));
        Assert.False(graph.Contains("party"));
        Assert.Equal("nothing", graph.GetSubject("lone"));
        Assert.Equal(["nothing"], graph.GetImpact("lone"));
    }
}
