using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Catalog.Ontology;

/// <summary>
/// A definition as a document: the same text for the same definition every time, and text
/// that reads back into that definition.
/// </summary>
public sealed class OntologyDocumentTests
{
    private static readonly OntologyPopulationDefinition Customer = new()
    {
        Id = "customer",
        Name = "Customers",
        SingularName = "Customer",
        Documentation = "# Customers\n\nParties that have placed an order.",
        SubsetOf = ["party"],
        Membership = OntologyMembershipKind.Exact,
        Domains = ["sales", "accounting"],
        Tags = ["core"],
    };

    private static readonly OntologyRelationDefinition Places = new()
    {
        Id = "customer--places--sales-order",
        Name = "places",
        Domains = ["sales"],
    };

    private static readonly OntologyRuleDefinition RequiresCustomer = new()
    {
        Id = "sales-order-requires-customer",
        Name = "A sales order requires a customer",
        Subject = "customer--places--sales-order",
        Statement = "Every sales order must be associated with a customer.",
        References = ["sales-order", "customer"],
        Documentation = "Orders without a customer cannot be invoiced.",
    };

    [Fact]
    public void APopulationIsWrittenWithItsPropertiesInOneOrderEachOnALineOfItsOwn()
    {
        Assert.Equal(
            """
            {
              "kind": "population",
              "id": "customer",
              "name": "Customers",
              "singularName": "Customer",
              "subsetOf": [
                "party"
              ],
              "membership": "exact",
              "domains": [
                "accounting",
                "sales"
              ],
              "tags": [
                "core"
              ],
              "documentation": "# Customers\n\nParties that have placed an order."
            }
            """.ReplaceLineEndings("\n"),
            OntologyDocument.Write(Customer));
    }

    // Where a relation runs from and to is in its ID, so it is not written a second time.
    [Fact]
    public void ARelationIsWrittenWithoutWhatItsIdSays()
    {
        Assert.Equal(
            """
            {
              "kind": "relation",
              "id": "customer--places--sales-order",
              "name": "places",
              "domains": [
                "sales"
              ],
              "tags": [],
              "documentation": null
            }
            """.ReplaceLineEndings("\n"),
            OntologyDocument.Write(Places));
    }

    // Which kind of rule it is follows from its subject, so it is not written either.
    [Fact]
    public void ARuleIsWrittenWithItsSubjectItsStatementAndWhatItRefersToAsListed()
    {
        Assert.Equal(
            """
            {
              "kind": "rule",
              "id": "sales-order-requires-customer",
              "name": "A sales order requires a customer",
              "subject": "customer--places--sales-order",
              "statement": "Every sales order must be associated with a customer.",
              "references": [
                "sales-order",
                "customer"
              ],
              "domains": [],
              "tags": [],
              "documentation": "Orders without a customer cannot be invoiced."
            }
            """.ReplaceLineEndings("\n"),
            OntologyDocument.Write(RequiresCustomer));
    }

    [Fact]
    public void TheLinesOfADocumentEndTheSameWayOnEveryMachine()
    {
        var document = OntologyDocument.Write(Customer);

        Assert.DoesNotContain('\r', document);
        Assert.StartsWith("{\n", document);
        Assert.EndsWith("\n}", document);
    }

    [Fact]
    public void WhatADocumentHoldsReadsBackIntoTheSameDefinition()
    {
        var population = Assert.IsType<OntologyPopulationDefinition>(OntologyDocument.Read(OntologyDocument.Write(Customer)));
        var relation = Assert.IsType<OntologyRelationDefinition>(OntologyDocument.Read(OntologyDocument.Write(Places)));
        var rule = Assert.IsType<OntologyRuleDefinition>(OntologyDocument.Read(OntologyDocument.Write(RequiresCustomer)));

        Assert.Equal("customer", population.Id);
        Assert.Equal("Customers", population.Name);
        Assert.Equal("Customer", population.SingularName);
        Assert.Equal("# Customers\n\nParties that have placed an order.", population.Documentation);
        Assert.Equal(["party"], population.SubsetOf);
        Assert.Equal(OntologyMembershipKind.Exact, population.Membership);
        Assert.Equal(["accounting", "sales"], population.Domains);
        Assert.Equal(["core"], population.Tags);

        Assert.Equal("customer--places--sales-order", relation.Id);
        Assert.Equal("customer", relation.Source);
        Assert.Equal("sales-order", relation.Target);
        Assert.Null(relation.Documentation);
        Assert.Equal(["sales"], relation.Domains);

        Assert.Equal("customer--places--sales-order", rule.Subject);
        Assert.Equal(OntologyRuleKind.RelationConstraint, rule.RuleKind);
        Assert.Equal("Every sales order must be associated with a customer.", rule.Statement);
        Assert.Equal(["sales-order", "customer"], rule.References);

        foreach (var definition in new OntologyObjectDefinition[] { Customer, Places, RequiresCustomer })
        {
            var document = OntologyDocument.Write(definition);
            Assert.Equal(document, OntologyDocument.Write(OntologyDocument.Read(document)));
        }
    }

    // A document is of the definition as it is registered, so what says the same is the same text.
    [Fact]
    public void TwoDefinitionsThatSayTheSameAreTheSameText()
    {
        var sameInOtherWords = new OntologyPopulationDefinition
        {
            Id = "customer",
            Name = "  Customers ",
            SingularName = "\tCustomer  ",
            Documentation = "\r\n# Customers\r\n\r\nParties that have placed an order.\r\n\r\n",
            SubsetOf = ["party"],
            Membership = OntologyMembershipKind.Exact,
            Domains = ["accounting", "sales"],
            Tags = ["core"],
        };
        var blank = new OntologyRelationDefinition { Id = Places.Id, Name = "places", Documentation = "   \n", Domains = ["sales"] };

        Assert.Equal(OntologyDocument.Write(Customer), OntologyDocument.Write(sameInOtherWords));
        Assert.Equal(OntologyDocument.Write(Places), OntologyDocument.Write(blank));
    }

    // The order of what a population is a subset of, and of what a rule refers to, is as it was written.
    [Fact]
    public void TheOrderOfParentsAndOfReferencesIsKept()
    {
        var parents = new OntologyPopulationDefinition
        {
            Id = "employee-customer", Name = "n", SingularName = "n", SubsetOf = ["employee", "customer"],
        };
        var turned = new OntologyPopulationDefinition
        {
            Id = "employee-customer", Name = "n", SingularName = "n", SubsetOf = ["customer", "employee"],
        };

        Assert.NotEqual(OntologyDocument.Write(parents), OntologyDocument.Write(turned));
        Assert.Equal(
            ["employee", "customer"],
            Assert.IsType<OntologyPopulationDefinition>(OntologyDocument.Read(OntologyDocument.Write(parents))).SubsetOf);
    }

    [Fact]
    public void TextIsWrittenAsItReads()
    {
        var definition = new OntologyPopulationDefinition
        {
            Id = "cafe",
            Name = "Cafés \"A\" <b> & 'x'",
            SingularName = "Café \"A\" <b> & 'x'",
            Documentation = "Größe > 3 && Länge < 5\tin 日本",
        };

        var document = OntologyDocument.Write(definition);
        var read = Assert.IsType<OntologyPopulationDefinition>(OntologyDocument.Read(document));

        Assert.Contains("\"name\": \"Cafés \\\"A\\\" <b> & 'x'\"", document);
        Assert.Contains("\"singularName\": \"Café \\\"A\\\" <b> & 'x'\"", document);
        Assert.Contains("Größe > 3 && Länge < 5\\tin 日本", document);
        Assert.Equal(definition.Name, read.Name);
        Assert.Equal(definition.SingularName, read.SingularName);
        Assert.Equal(definition.Documentation, read.Documentation);
    }

    [Fact]
    public void ADocumentThatLeavesOutWhatAnObjectNeedNotHaveIsRead()
    {
        var population = Assert.IsType<OntologyPopulationDefinition>(
            OntologyDocument.Read("""{ "kind": "population", "id": "party", "name": "Parties", "singularName": "Party" }"""));

        Assert.Equal("Parties", population.Name);
        Assert.Equal("Party", population.SingularName);
        Assert.Empty(population.SubsetOf);
        Assert.Equal(OntologyMembershipKind.Constrained, population.Membership);
        Assert.Empty(population.Domains);
        Assert.Empty(population.Tags);
        Assert.Null(population.Documentation);
    }

    [Theory]
    [InlineData("not json", "The text is not the document of a definition: ")]
    [InlineData("[]", "The document of a definition is one JSON object.")]
    [InlineData("""{ "id": "party", "name": "Party" }""", "The document of a definition says its kind as text, and this one does not.")]
    [InlineData("""{ "kind": "population", "name": "Party" }""", "The document of a definition says its id as text, and this one does not.")]
    [InlineData("""{ "kind": "population", "id": "party", "name": 7 }""", "The document of a definition says its name as text, and this one does not.")]
    [InlineData("""{ "kind": "entity", "id": "party", "name": "Party" }""", "'entity' is not a kind of object of the ontology.")]
    [InlineData(
        """{ "kind": "population", "id": "party", "name": "Parties" }""",
        "The document of a definition says its singularName as text, and this one does not.")]
    [InlineData(
        """{ "kind": "population", "id": "party", "name": "Parties", "singularName": "Party", "membership": "loose" }""",
        "'loose' is not something the membership of a definition can be.")]
    [InlineData(
        """{ "kind": "population", "id": "party", "name": "Parties", "singularName": "Party", "tags": "core" }""",
        "The document of a definition says its tags as a list of texts, and this one does not.")]
    [InlineData(
        """{ "kind": "rule", "id": "r", "name": "R", "statement": "S" }""",
        "The document of a definition says its subject as text, and this one does not.")]
    public void TextThatIsNoDocumentIsRefusedWithWhatIsWrong(string text, string message)
    {
        var refusal = Assert.Throws<FormatException>(() => OntologyDocument.Read(text));

        Assert.StartsWith(message, refusal.Message);
    }
}
