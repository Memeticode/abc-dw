using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Catalog.Ontology;

/// <summary>
/// The rules the definitions of the ontology follow, as far as they can be told without a
/// database: those of every kind of object, and those of a population, a relation, and a rule.
/// </summary>
public sealed class OntologyDefinitionTests
{
    private static OntologyPopulationDefinition Customer(
        string id = "customer",
        string name = "Customers",
        string? documentation = null,
        string[]? subsetOf = null,
        OntologyMembershipKind membership = OntologyMembershipKind.Constrained,
        string[]? domains = null,
        string[]? tags = null,
        string singularName = "Customer") => new()
    {
        Id = id,
        Name = name,
        SingularName = singularName,
        Documentation = documentation,
        SubsetOf = subsetOf ?? ["party"],
        Membership = membership,
        Domains = domains ?? [],
        Tags = tags ?? [],
    };

    private static OntologyRelationDefinition Places(string id = "customer--places--sales-order", string name = "places") =>
        new() { Id = id, Name = name };

    private static OntologyRuleDefinition RequiresCustomer(
        string id = "sales-order-requires-customer",
        string subject = "customer--places--sales-order",
        string statement = "Every sales order must be associated with a customer.",
        string[]? references = null) => new()
    {
        Id = id,
        Name = "A sales order requires a customer",
        Subject = subject,
        Statement = statement,
        References = references ?? ["customer", "sales-order"],
    };

    private static string Refusal(OntologyObjectDefinition definition) =>
        Assert.Throws<ArgumentException>(definition.Check).Message;

    // Every kind of object

    [Fact]
    public void ADefinitionOfEachKindThatFollowsTheRulesPasses()
    {
        var population = Customer(documentation: "# Customers\n\nParties that have placed an order.", domains: ["sales"], tags: ["core"]);
        var relation = Places();
        var rule = RequiresCustomer();

        population.Check();
        relation.Check();
        rule.Check();

        Assert.Equal(OntologyObjectKind.Population, population.Kind);
        Assert.Equal(OntologyObjectKind.Relation, relation.Kind);
        Assert.Equal(OntologyObjectKind.Rule, rule.Kind);
        Assert.Equal("population 'customer'", population.Label);
        Assert.Equal("relation 'customer--places--sales-order'", relation.Label);
        Assert.Equal("rule 'sales-order-requires-customer'", rule.Label);
        Assert.Equal("rule 'r'", OntologyObjectDefinition.LabelOf(OntologyObjectKind.Rule, "r"));
    }

    [Fact]
    public void AnObjectNeedsNoDocumentationDomainsOrTags()
    {
        var population = new OntologyPopulationDefinition { Id = "party", Name = "Parties", SingularName = "Party" };

        population.Check();

        Assert.Null(population.Documentation);
        Assert.Empty(population.Domains);
        Assert.Empty(population.Tags);
        Assert.Empty(population.SubsetOf);
        Assert.Equal(OntologyMembershipKind.Constrained, population.Membership);
    }

    [Theory]
    [InlineData("Customer")]
    [InlineData("sales_order")]
    [InlineData("")]
    [InlineData("customer--places--sales-order")]
    public void APopulationHasAPlainIdAndNothingIsPutRight(string id)
    {
        Assert.Equal(
            $"'{id}' cannot be the ID of a population. It must be 1 to 72 characters: lower-case words of ASCII letters " +
            "and digits, joined by single hyphens and starting with a letter, such as 'sales-order'.",
            Refusal(Customer(id: id)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AnObjectNeedsAName(string name)
    {
        Assert.Equal("Population 'customer' needs a name.", Refusal(Customer(name: name)));
        Assert.Equal("Relation 'customer--places--sales-order' needs a name.", Refusal(Places(name: name)));
    }

    // A population says what it is called as a whole and what one of its members is called. Neither is
    // worked out from the other, and nothing holds them to be different words.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void APopulationNeedsASingularNameBesideItsName(string singularName)
    {
        Assert.Equal(
            "Population 'customer' needs a singular name, which says what one of its members is called.",
            Refusal(Customer(singularName: singularName)));
        Assert.Equal("Population 'customer' needs a name.", Refusal(Customer(name: "", singularName: "Customer")));
    }

    [Fact]
    public void TheTwoNamesOfAPopulationAreItsOwnToSay()
    {
        var people = Customer(id: "person", name: "People", singularName: "Person");
        var aircraft = Customer(id: "aircraft", name: "Aircraft", singularName: "Aircraft");

        people.Check();
        aircraft.Check();

        Assert.Equal("People", people.Name);
        Assert.Equal("Person", people.SingularName);
        Assert.Equal(aircraft.Name, aircraft.SingularName);
    }

    [Fact]
    public void ASingularNameHasTheMostThatANameHas()
    {
        Customer(singularName: new string('n', 200)).Check();

        Assert.Equal(
            "The singular name of population 'customer' has 201 characters. The most allowed is 200.",
            Refusal(Customer(singularName: new string('n', 201))));

        // The blanks around a name are not counted, since they are not registered.
        Customer(singularName: "  " + new string('n', 200) + "  ").Check();
    }

    [Fact]
    public void ANameAndTheDocumentationHaveAMostTheyCanBe()
    {
        Customer(name: new string('n', 200), documentation: new string('d', 100_000)).Check();

        Assert.Equal(
            "The name of population 'customer' has 201 characters. The most allowed is 200.",
            Refusal(Customer(name: new string('n', 201))));
        Assert.Equal(
            "The documentation of population 'customer' has 100001 characters. The most allowed is 100000.",
            Refusal(Customer(documentation: new string('d', 100_001))));
    }

    [Fact]
    public void AKnowledgeDomainIsNamedByAPlainIdOnce()
    {
        Assert.Equal(
            "Population 'customer' cannot be filed under 'Sales'. The ID of a knowledge domain is 1 to 72 characters: " +
            "lower-case words of ASCII letters and digits, joined by single hyphens and starting with a letter, such as " +
            "'sales-order'.",
            Refusal(Customer(domains: ["Sales"])));
        Assert.Equal(
            "Population 'customer' lists 'sales' more than once among the knowledge domains it is filed under.",
            Refusal(Customer(domains: ["sales", "accounting", "sales"])));
        Assert.Equal(
            "Population 'customer' lists 51 knowledge domains it is filed under. The most allowed is 50.",
            Refusal(Customer(domains: Enumerable.Range(0, 51).Select(number => $"domain-{number}").ToArray())));
    }

    [Theory]
    [InlineData("master-data")]
    [InlineData("2026")]
    [InlineData("q1-2026")]
    [InlineData("core")]
    public void ATagIsLowerCaseWordsJoinedBySingleHyphensAndMayStartWithADigit(string tag)
    {
        Customer(tags: [tag]).Check();
        Assert.True(OntologyObjectDefinition.IsTag(tag));
    }

    [Theory]
    [InlineData("Master Data")]
    [InlineData("master_data")]
    [InlineData("")]
    [InlineData("master--data")]
    [InlineData("-core")]
    public void AnythingElseIsNoTag(string tag)
    {
        Assert.Equal(
            $"Population 'customer' cannot have the tag '{tag}'. A tag is 1 to 50 characters: lower-case words of ASCII " +
            "letters and digits, joined by single hyphens, such as 'master-data'.",
            Refusal(Customer(tags: [tag])));
        Assert.False(OntologyObjectDefinition.IsTag(tag));
    }

    [Fact]
    public void ATagIsGivenOnceAndThereAreNoMoreThanFifty()
    {
        Assert.False(OntologyObjectDefinition.IsTag(new string('t', 51)));
        Assert.Equal(
            "Population 'customer' lists 'core' more than once among the tags it has.",
            Refusal(Customer(tags: ["core", "core"])));
        Assert.Equal(
            "Population 'customer' lists 51 tags it has. The most allowed is 50.",
            Refusal(Customer(tags: Enumerable.Range(0, 51).Select(number => $"tag-{number}").ToArray())));
    }

    // What arrives from outside can lack anything. It is refused like anything else that breaks a rule.
    [Fact]
    public void ADefinitionThatLacksWhatItHasToHaveIsRefusedAndIsNoFault()
    {
        var relation = new OntologyRelationDefinition { Id = null!, Name = "places" };
        var rule = new OntologyRuleDefinition { Id = "a-rule", Name = "A rule", Subject = null!, Statement = "It must hold." };

        Assert.StartsWith("'' cannot be the ID of a relation.", Refusal(relation));
        Assert.Equal("", relation.Source);
        Assert.Equal("", relation.Target);
        Assert.Equal(
            "Rule 'a-rule' cannot be about '', which is not written as the ID of a population or a relation.", Refusal(rule));
        Assert.Equal(OntologyRuleKind.Membership, rule.RuleKind);
        Assert.Equal(
            "Population 'customer' needs a name.",
            Refusal(new OntologyPopulationDefinition { Id = "customer", Name = null!, SingularName = "n" }));
        Assert.Equal(
            "Population 'customer' needs a singular name, which says what one of its members is called.",
            Refusal(new OntologyPopulationDefinition { Id = "customer", Name = "n", SingularName = null! }));
        Assert.StartsWith(
            "'' cannot be the ID of a population.", Refusal(new OntologyPopulationDefinition { Id = null!, Name = "n", SingularName = "n" }));
        Assert.IsAssignableFrom<ArgumentException>(
            Record.Exception(
                () => new OntologyPopulationDefinition { Id = "customer", Name = "n", SingularName = "n", SubsetOf = null! }.Check()));
        Assert.IsAssignableFrom<ArgumentException>(
            Record.Exception(
                () => new OntologyPopulationDefinition { Id = "customer", Name = "n", SingularName = "n", Tags = null! }.Check()));
        Assert.Equal(
            "Population 'customer' lists something that is missing among the knowledge domains it is filed under.",
            Refusal(new OntologyPopulationDefinition { Id = "customer", Name = "n", SingularName = "n", Domains = [null!] }));
        Assert.Equal(
            "Rule 'a-rule' lists something that is missing among the objects it refers to.",
            Refusal(new OntologyRuleDefinition
            {
                Id = "a-rule", Name = "A rule", Subject = "customer", Statement = "It must hold.", References = ["order", null!],
            }));
        Assert.Equal(
            "Rule 'a-rule' needs a statement that says what must hold.",
            Refusal(new OntologyRuleDefinition { Id = "a-rule", Name = "A rule", Subject = "customer", Statement = null! }));
    }

    // A population

    [Fact]
    public void APopulationCanBeASubsetOfSeveralOthersInTheOrderTheyAreWritten()
    {
        var population = Customer(id: "employee-customer", subsetOf: ["employee", "customer"], membership: OntologyMembershipKind.Exact);

        population.Check();

        Assert.Equal(["employee", "customer"], population.SubsetOf);
        Assert.Equal(OntologyMembershipKind.Exact, population.Membership);
    }

    [Fact]
    public void APopulationIsNoSubsetOfItselfAndNamesEachParentOnce()
    {
        Assert.Equal("Population 'customer' cannot be a subset of itself.", Refusal(Customer(subsetOf: ["party", "customer"])));
        Assert.Equal(
            "Population 'customer' lists 'party' more than once among the populations it is a subset of.",
            Refusal(Customer(subsetOf: ["party", "person", "party"])));
        Assert.Equal(
            "Population 'customer' cannot be a subset of 'Party', which is not written as the ID of a population.",
            Refusal(Customer(subsetOf: ["Party"])));
        Assert.Equal(
            "Population 'customer' cannot be a subset of 'customer--places--sales-order', which is not written as the ID " +
            "of a population.",
            Refusal(Customer(subsetOf: ["customer--places--sales-order"])));
        Assert.Equal(
            "Population 'customer' lists 51 populations it is a subset of. The most allowed is 50.",
            Refusal(Customer(subsetOf: Enumerable.Range(0, 51).Select(number => $"parent-{number}").ToArray())));
    }

    [Fact]
    public void TheMembershipOfAPopulationIsOneOfTheTwoKinds()
    {
        Assert.Equal(
            "Population 'customer' has a kind of membership that does not exist.",
            Refusal(Customer(membership: (OntologyMembershipKind)7)));
        Assert.Equal(OntologyMembershipKind.Constrained, default(OntologyMembershipKind));
    }

    // A relation

    [Fact]
    public void TheIdOfARelationSaysWhatItRunsBetween()
    {
        var relation = Places();
        var toItself = Places(id: "employee--manages--employee", name: "manages");

        relation.Check();
        toItself.Check();

        Assert.Equal("customer", relation.Source);
        Assert.Equal("places", relation.Predicate);
        Assert.Equal("sales-order", relation.Target);
        Assert.Equal("employee", toItself.Source);
        Assert.Equal("employee", toItself.Target);
    }

    [Theory]
    [InlineData("places")]
    [InlineData("customer--places")]
    [InlineData("Customer--places--sales-order")]
    [InlineData("customer--places--sales-order--twice")]
    public void ARelationHasAnIdOfThreePartsAndNothingIsPutRight(string id)
    {
        var relation = Places(id: id);

        Assert.Equal(
            $"'{id}' cannot be the ID of a relation. It must be the ID of its source, what it says of the source, and the " +
            "ID of its target, joined by '--', such as 'customer--places--sales-order'. Each of the three is 1 to 72 " +
            "characters: lower-case words of ASCII letters and digits, joined by single hyphens and starting with a " +
            "letter, such as 'sales-order'.",
            Refusal(relation));
        Assert.Equal("", relation.Source);
        Assert.Equal("", relation.Predicate);
        Assert.Equal("", relation.Target);
    }

    // A rule

    [Fact]
    public void WhatARuleIsAboutTellsWhichKindOfRuleItIs()
    {
        var ofRelation = RequiresCustomer();
        var ofPopulation = RequiresCustomer(id: "customer-has-placed-order", subject: "customer", references: ["sales-order"]);

        ofRelation.Check();
        ofPopulation.Check();

        Assert.Equal(OntologyRuleKind.RelationConstraint, ofRelation.RuleKind);
        Assert.Equal(OntologyRuleKind.Membership, ofPopulation.RuleKind);
    }

    [Fact]
    public void ARuleIsAboutAPopulationOrARelationAndNotAboutItself()
    {
        Assert.Equal(
            "Rule 'sales-order-requires-customer' cannot be about 'Sales Order', which is not written as the ID of a " +
            "population or a relation.",
            Refusal(RequiresCustomer(subject: "Sales Order")));
        Assert.Equal(
            "Rule 'sales-order-requires-customer' cannot be about itself. A rule is about a population or a relation.",
            Refusal(RequiresCustomer(subject: "sales-order-requires-customer")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void ARuleNeedsAStatement(string statement)
    {
        Assert.Equal(
            "Rule 'sales-order-requires-customer' needs a statement that says what must hold.",
            Refusal(RequiresCustomer(statement: statement)));
    }

    [Fact]
    public void AStatementHasAtMostTwoThousandCharacters()
    {
        RequiresCustomer(statement: new string('s', 2000)).Check();

        Assert.Equal(
            "The statement of rule 'sales-order-requires-customer' has 2001 characters. The most allowed is 2000.",
            Refusal(RequiresCustomer(statement: new string('s', 2001))));
    }

    [Fact]
    public void ARuleRefersToOtherObjectsOfAnyKindEachOnce()
    {
        RequiresCustomer(references: ["customer", "customer--places--sales-order-line", "another-rule"]).Check();
        RequiresCustomer(references: []).Check();

        Assert.Equal(
            "Rule 'sales-order-requires-customer' cannot refer to itself.",
            Refusal(RequiresCustomer(references: ["customer", "sales-order-requires-customer"])));
        Assert.Equal(
            "Rule 'sales-order-requires-customer' is about 'customer--places--sales-order', so it does not also refer to " +
            "it. Take it out of what the rule refers to.",
            Refusal(RequiresCustomer(references: ["customer--places--sales-order"])));
        Assert.Equal(
            "Rule 'sales-order-requires-customer' lists 'customer' more than once among the objects it refers to.",
            Refusal(RequiresCustomer(references: ["customer", "sales-order", "customer"])));
        Assert.Equal(
            "Rule 'sales-order-requires-customer' cannot refer to 'Sales Order', which is not written as the ID of an " +
            "object of the ontology.",
            Refusal(RequiresCustomer(references: ["Sales Order"])));
        Assert.Equal(
            "Rule 'sales-order-requires-customer' lists 101 objects it refers to. The most allowed is 100.",
            Refusal(RequiresCustomer(references: Enumerable.Range(0, 101).Select(number => $"object-{number}").ToArray())));
    }

    [Fact]
    public void ARuleHasAPlainId()
    {
        Assert.Equal(
            "'customer--requires--order' cannot be the ID of a rule. It must be 1 to 72 characters: lower-case words of " +
            "ASCII letters and digits, joined by single hyphens and starting with a letter, such as 'sales-order'.",
            Refusal(RequiresCustomer(id: "customer--requires--order")));
    }
}
