using AbcDw.Semantic;
using Xunit;
using static AbcDw.Core.Tests.Semantic.CallFixture;

namespace AbcDw.Core.Tests.Semantic.Model;

/// <summary>
/// The population of an entity as the model puts it together: every entity has one, with
/// what the entity says of all its things, and an expression reads what it says through a
/// field that leads to many of them.
/// </summary>
public sealed class ResolvedPopulationTests
{
    private static readonly PopulationRef AllCalls = PopulationRef.Universal("call");

    private static string Refusal(SemanticModel model) => Assert.Throws<ArgumentException>(model.Check).Message;

    // The population every entity has

    [Fact]
    public void AnEntityThatSaysNothingOfAllItsThingsHasItsPopulationWithNoFields()
    {
        var model = CallModel(ofAllCalls: null);

        model.Check();

        var universal = model.ResolvePopulation(AllCalls);
        Assert.Equal(AllCalls, universal.Reference);
        Assert.Equal("call", universal.Entity.Id);
        Assert.Equal("Call", universal.Label);
        Assert.Empty(universal.SegmentFields);
        Assert.Empty(universal.AttributeFields);
        Assert.Null(universal.FindSegment("country"));
        Assert.Null(universal.FindAttribute("total-calls"));
    }

    [Fact]
    public void ThePopulationOfAnEntityHasWhatTheEntitySaysOfAllItsThings()
    {
        var model = CallModel(OfAllCalls);

        model.Check();

        var universal = model.ResolvePopulation(AllCalls);
        Assert.Equal("All Calls", universal.Label);
        Assert.Equal(["country", "state"], universal.SegmentFields.Select(each => each.Field.Id));
        Assert.Equal(["total-calls", "average-duration"], universal.AttributeFields.Select(each => each.Field.Id));
        Assert.All(universal.SegmentFields, each => Assert.Equal((AllCalls, true), (each.DeclaredBy, each.IsWorkedOut)));
        Assert.All(universal.AttributeFields, each => Assert.Equal((AllCalls, true), (each.DeclaredBy, each.IsWorkedOut)));
        Assert.Same(OfAllCalls.SegmentFields[1], universal.FindSegment("state")?.Field);
        Assert.Same(OfAllCalls.AttributeFields[0], universal.FindAttribute("total-calls")?.Field);

        // A segment is no attribute, and an attribute no segment.
        Assert.Null(universal.FindAttribute("state"));
        Assert.Null(universal.FindSegment("total-calls"));
    }

    [Fact]
    public void AFieldWithNoExpressionIsDescribedAndNotWorkedOut()
    {
        var said = new UniversalPopulation
        {
            SegmentFields = [new() { Id = "channel", Kind = ValueKind.Text }],
            AttributeFields = [new() { Id = "target", Kind = ValueKind.Integer }],
        };
        var model = CallModel(said);

        model.Check();

        var universal = model.ResolvePopulation(AllCalls);
        Assert.False(Assert.Single(universal.SegmentFields).IsWorkedOut);
        Assert.False(Assert.Single(universal.AttributeFields).IsWorkedOut);
    }

    [Fact]
    public void AReferenceThatNamesNothingOfTheModelIsRefused()
    {
        var model = CallModel();
        string NotResolved(PopulationRef reference) => Assert.Throws<ArgumentException>(() => model.ResolvePopulation(reference)).Message;

        Assert.Equal(
            "A reference names the universal population of entity 'lead', which the model does not have.",
            NotResolved(PopulationRef.Universal("lead")));
        Assert.StartsWith("A reference to a population names nothing.", NotResolved(new PopulationRef()));
    }

    // What an entity says of all its things is checked against the model

    [Fact]
    public void WhatAnEntitySaysOfAllItsThingsIsChecked()
    {
        static UniversalPopulation Says(PopulationSegmentField? segment = null, PopulationAttributeField? attribute = null) => new()
        {
            SegmentFields = segment is null ? [] : [segment],
            AttributeFields = attribute is null ? [] : [attribute],
        };

        const string field = "of the universal population of entity 'call' ";

        // An expression that gives another kind of value than the field says.
        Assert.Equal(
            "Field 'total-calls' " + field + "is Text for all the members together, and its expression gives Integer for " +
            "all the members together.",
            Refusal(CallModel(Says(attribute: new() { Id = "total-calls", Kind = ValueKind.Text, Expression = Apply("count") }))));
        Assert.Equal(
            "Field 'duration' " + field + "is Number for all the members together, and its expression gives Number for each member.",
            Refusal(CallModel(Says(attribute: new() { Id = "duration", Kind = ValueKind.Number, Expression = Field("duration") }))));
        Assert.Equal(
            "Field 'state' " + field + "is Text for each member, and its expression gives entity 'person' for each member.",
            Refusal(CallModel(Says(segment: new() { Id = "state", Kind = ValueKind.Text, Expression = Field("person") }))));

        // An expression that cannot be read.
        Assert.Equal(
            "The expression of field 'state' " + field + "cannot be read. The path 'person.region' cannot be followed: " +
            "entity 'person' has no field 'region'.",
            Refusal(CallModel(Says(segment: new() { Id = "state", Kind = ValueKind.Text, Expression = Field("person", "region") }))));

        // A segment that leads to an entity the model does not have.
        Assert.Equal(
            "Field 'agent' " + field + "leads to entity 'agent', which the model does not have.",
            Refusal(CallModel(Says(segment: new() { Id = "agent", Target = "agent" }))));

        // A field with no expression says what is meant, and passes.
        CallModel(Says(new() { Id = "channel", Kind = ValueKind.Text }, new() { Id = "target", Kind = ValueKind.Integer })).Check();
    }

    // Expressions that read what is said of the things a field leads to

    /// <summary>
    /// The people, each with every call to them and with the hot ones among those, and the
    /// calls saying something of all calls.
    /// </summary>
    private static SemanticModel WithCallsOfAPerson(UniversalPopulation ofAllCalls)
    {
        var person = new Entity
        {
            Id = "person",
            AttributeFields = Person.AttributeFields,
            PopulationFields =
            [
                new() { Id = "calls", Target = "call", Relation = "person" },
                new() { Id = "hot-calls", Target = "call", Relation = "person", Filter = IsHot },
            ],
            KeyFields = ["id"],
        };
        return new() { Entities = [person, Call(ofAllCalls)] };
    }

    [Fact]
    public void AnExpressionReadsWhatIsSaidOfAllCallsOverTheOnesAFieldLeadsTo()
    {
        var model = WithCallsOfAPerson(OfAllCalls);
        var person = model.FindEntity("person")!;

        model.Check();

        // The number of calls to a person, and of the hot ones among them, is each one value for that person.
        foreach (var field in new[] { "calls", "hot-calls" })
        {
            var read = model.ResultOf(person, Field(field, "total-calls"));
            Assert.Equal((ExpressionLevel.Member, ValueKind.Integer), (read.Level, read.Kind));
        }

        Assert.Equal(
            "The path 'hot-calls' ends at field 'hot-calls' of entity 'person', which leads to a population. Go on to something " +
            "the universal population of entity 'call' says of all its members.",
            Assert.Throws<ArgumentException>(() => model.ResultOf(person, Field("hot-calls"))).Message);
        Assert.Equal(
            "The path 'hot-calls.state' cannot be followed: field 'state' of the universal population of entity 'call' is a " +
            "segment, which each member has, and not something the population says of all its members.",
            Assert.Throws<ArgumentException>(() => model.ResultOf(person, Field("hot-calls", "state"))).Message);
        Assert.Equal(
            "The path 'hot-calls.longest' cannot be followed: the universal population of entity 'call' has no field 'longest'.",
            Assert.Throws<ArgumentException>(() => model.ResultOf(person, Field("hot-calls", "longest"))).Message);
        Assert.Equal(
            "The path 'hot-calls.total-calls.id' goes on after field 'total-calls' of the universal population of entity 'call'. " +
            "What a population says of all its members is where a path ends.",
            Assert.Throws<ArgumentException>(() => model.ResultOf(person, Field("hot-calls", "total-calls", "id"))).Message);
    }
}
