using AbcDw.Semantic;
using Xunit;
using static AbcDw.Core.Tests.Semantic.CallFixture;

namespace AbcDw.Core.Tests.Semantic.Expressions;

/// <summary>
/// A field of an entity that an expression works out for each one of it: what the model lets
/// it be, what it refuses, and that nothing is worked out from itself.
/// </summary>
public sealed class EntityFormulaTests
{
    private static EntityAttributeField Worked(string id, ValueKind kind, Expression expression) =>
        new() { Id = id, Kind = kind, Expression = expression };

    /// <summary>
    /// Customers and the lines they ordered, with the fields given that are worked out for a
    /// line and for a customer. The lines say what they come to together as the sum of the
    /// field <c>amount</c> of a line, when a line has one.
    /// </summary>
    private static SemanticModel Model(EntityAttributeField[] ofLine, params EntityAttributeField[] ofCustomer) => new()
    {
        Populations =
        [
            new()
            {
                SingularId = "customer",
                PluralId = "customers",
                EntityAttributeFields =
                [
                    new() { Id = "id", Kind = ValueKind.Integer },
                    new() { Id = "country", Kind = ValueKind.Text },
                    .. ofCustomer,
                ],
                EntityPopulationFields = [new() { Id = "lines", Target = "lines", Relation = "customer" }],
                KeyFields = ["id"],
            },
            new()
            {
                SingularId = "line",
                PluralId = "lines",
                EntityAttributeFields =
                [
                    new() { Id = "number", Kind = ValueKind.Integer },
                    new() { Id = "quantity", Kind = ValueKind.Integer },
                    new() { Id = "unit-price", Kind = ValueKind.Number },
                    .. ofLine,
                ],
                EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
                KeyFields = ["number"],
                PopulationAttributeFields = ofLine.Any(field => field.Id == "amount")
                    ? [new() { Id = "total", Kind = ValueKind.Number, Expression = Members("sum", Field("amount")) }]
                    : [],
            },
        ],
    };

    private static string Refusal(EntityAttributeField[] ofLine, params EntityAttributeField[] ofCustomer) =>
        Assert.ThrowsAny<ArgumentException>(() => Model(ofLine, ofCustomer).Check()).Message;

    private static readonly EntityAttributeField Amount = Worked("amount", ValueKind.Number, Apply("multiply", Field("quantity"), Field("unit-price")));

    [Fact]
    public void AFieldIsWorkedOutFromTheOtherFieldsOfTheOneAndFromWhatTheyLeadTo()
    {
        Model(
            [
                Amount,
                // An integer stays one while nothing is divided, and an integer is a number too.
                Worked("pairs", ValueKind.Integer, Apply("multiply", Field("quantity"), Value(ValueKind.Integer, "2"))),
                Worked("pairs-as-number", ValueKind.Number, Apply("add", Field("quantity"), Field("quantity"))),
                Worked("price-of-one", ValueKind.Number, Apply("divide", Field("amount"), Field("quantity"))),
                Worked("is-large", ValueKind.Boolean, Apply("greater-than", Field("amount"), Value(ValueKind.Integer, "1000"))),
                // A field of what a relation leads to, and a value that is the same for every one.
                Worked("country", ValueKind.Text, Field("customer", "country")),
                Worked("currency", ValueKind.Text, Value(ValueKind.Text, "EUR")),
            ],
            // What is said of all lines, over the lines that lead back, which reads a field that is worked out itself.
            Worked("spend", ValueKind.Number, Field("lines", "total")))
            .Check();
    }

    [Fact]
    public void AFormulaGivesWhatItsFieldIsForEachOne()
    {
        Assert.Equal(
            "Field 'amount' of entity 'line' is Integer for each one, and its expression gives Number for each member.",
            Refusal([Worked("amount", ValueKind.Integer, Apply("multiply", Field("quantity"), Field("unit-price")))]));
        Assert.Equal(
            "Field 'share' of entity 'line' is Integer for each one, and its expression gives Number for each member.",
            Refusal([Worked("share", ValueKind.Integer, Apply("divide", Field("quantity"), Field("quantity")))]));
        // Nothing of all the lines together is written in it: a field of one line has no members at hand.
        Assert.Equal(
            "The expression of field 'lines' of entity 'line' cannot be read. members() stands for the members a population says " +
            "something of, in the expression of an attribute or of a subset. This expression is about one entity of population " +
            "'lines'. (At character 1.)",
            Refusal([Worked("lines", ValueKind.Integer, Members("count"))]));
        Assert.Equal(
            "The expression of field 'amount' of entity 'line' cannot be read. The path 'price' cannot be followed: entity " +
            "'line' has no field 'price'.",
            Refusal([Worked("amount", ValueKind.Number, Field("price"))]));
        Assert.Equal(
            "The expression of field 'amount' of entity 'line' cannot be read. The function 'multiply' takes numbers, and was " +
            "given Text.",
            Refusal([Worked("amount", ValueKind.Number, Apply("multiply", Field("quantity"), Field("customer", "country")))]));
    }

    [Fact]
    public void AFieldOfOneEntityIsNoRankAmongTheMembersOfAPopulation()
    {
        Assert.Equal(
            "The expression of field 'tenth' of entity 'line' ranks each one among the members of a population, and a field of " +
            "one thing is the same whichever population the thing is asked in. Say it as a segment of a population instead.",
            Refusal([Worked("tenth", ValueKind.Integer, Apply("decile", Field("quantity")))]));
        Assert.Equal(
            "The expression of field 'is-large' of entity 'line' ranks each one among the members of a population, and a field " +
            "of one thing is the same whichever population the thing is asked in. Say it as a segment of a population instead.",
            Refusal([Worked("is-large", ValueKind.Boolean, Apply("equals", Apply("quartile", Field("quantity")), Value(ValueKind.Integer, "4")))]));
    }

    [Fact]
    public void NothingIsWorkedOutFromItself()
    {
        Assert.Equal(
            "Nothing can be worked out from itself: field 'more' of entity 'line', which reads field 'more' of entity 'line'.",
            Refusal([Worked("more", ValueKind.Integer, Apply("add", Field("more"), Value(ValueKind.Integer, "1")))]));
        Assert.Equal(
            "Nothing can be worked out from itself: field 'one' of entity 'line', which reads field 'other' of entity 'line', " +
            "which reads field 'one' of entity 'line'.",
            Refusal(
            [
                Worked("one", ValueKind.Integer, Apply("add", Field("other"), Value(ValueKind.Integer, "1"))),
                Worked("other", ValueKind.Integer, Apply("add", Field("one"), Value(ValueKind.Integer, "1"))),
            ]));

        // Round by way of another population and of what is said of all its entities: a customer's spend is the total of
        // its lines, the total is the sum of their amounts, and the amount of a line is its customer's spend.
        var round = Refusal(
            [Worked("amount", ValueKind.Number, Field("customer", "spend"))],
            Worked("spend", ValueKind.Number, Field("lines", "total")));
        Assert.StartsWith("Nothing can be worked out from itself: field 'spend' of entity 'customer', which reads ", round);
        Assert.Contains("field 'total' of population 'lines', which reads field 'amount' of entity 'line'", round);
        Assert.EndsWith("which reads field 'spend' of entity 'customer'.", round);

        // Round by three fields, each a calculation of the next.
        Assert.Equal(
            "Nothing can be worked out from itself: field 'net' of entity 'line', which reads field 'gross' of entity 'line', " +
            "which reads field 'share' of entity 'line', which reads field 'net' of entity 'line'.",
            Refusal(
            [
                Worked("net", ValueKind.Number, Apply("subtract", Field("gross"), Value(ValueKind.Integer, "1"))),
                Worked("gross", ValueKind.Number, Apply("multiply", Field("quantity"), Field("share"))),
                Worked("share", ValueKind.Number, Apply("divide", Field("net"), Value(ValueKind.Integer, "2"))),
            ]));

        // A condition is worked out like a number: one that reads itself through another is refused the same way.
        Assert.StartsWith(
            "Nothing can be worked out from itself: field 'is-large' of entity 'line', which reads field 'is-small' of entity 'line'",
            Refusal(
            [
                Worked("is-large", ValueKind.Boolean, Apply("not", Field("is-small"))),
                Worked("is-small", ValueKind.Boolean, Apply("not", Field("is-large"))),
            ]));
    }

    [Fact]
    public void AThingThatLeadsToAnotherOfItsOwnKindIsNoCircleUnlessAFieldIsWorkedOutFromItselfThatWay()
    {
        // An employee leads to its manager, who is an employee, and each has the employees that report to it.
        static SemanticModel Staff(params EntityAttributeField[] worked) => new()
        {
            Populations =
            [
                new()
                {
                    SingularId = "employee",
                    PluralId = "employees",
                    EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "grade", Kind = ValueKind.Integer }, .. worked],
                    EntityRelationFields = [new() { Id = "manager", Target = "employee" }],
                    EntityPopulationFields = [new() { Id = "reports", Target = "employees", Relation = "manager" }],
                    KeyFields = ["id"],
                    PopulationAttributeFields =
                    [
                        new() { Id = "headcount", Kind = ValueKind.Integer, Expression = Members("count") },
                        new() { Id = "top-grade", Kind = ValueKind.Integer, Expression = Members("maximum", Field("grade")) },
                    ],
                },
            ],
        };

        // What is worked out from what the manager has, and from what the reports come to, reads other fields: it holds.
        Staff(
            Worked("outranks-manager", ValueKind.Boolean, Apply("greater-than", Field("grade"), Field("manager", "grade"))),
            Worked("span", ValueKind.Integer, Field("reports", "headcount")),
            Worked("managers-span", ValueKind.Integer, Field("manager", "span")),
            Worked("is-outranked", ValueKind.Boolean, Apply("less-than", Field("grade"), Field("reports", "top-grade")))).Check();

        // A field worked out from the same field of the manager would never end, and neither would one worked out
        // from what the reports come to of that field.
        Assert.Equal(
            "Nothing can be worked out from itself: field 'depth' of entity 'employee', which reads field 'depth' of entity 'employee'.",
            Assert.Throws<ArgumentException>(() => Staff(Worked("depth", ValueKind.Integer, Apply("add", Field("manager", "depth"), Value(ValueKind.Integer, "1")))).Check()).Message);
    }

    [Fact]
    public void AFieldHasOneSourceSoOneThatIsWorkedOutIsNotReadFromADatasetToo()
    {
        var model = Model([Amount]);
        PopulationMapping Reading(params FieldColumn[] more) => new()
        {
            Population = "lines",
            Core = new() { Dataset = new("warehouse", "lines"), Fields = [new FieldColumn("number", new("line_number")), .. more] },
        };

        Reading(new FieldColumn("quantity", new("quantity"))).Check(model);
        Assert.Equal(
            "The mapping of population 'lines' names field 'amount', which an expression works out. A field has one source: it is " +
            "worked out, or it is read from a dataset.",
            Assert.Throws<ArgumentException>(() => Reading(new FieldColumn("amount", new("amount"))).Check(model)).Message);
    }
}
