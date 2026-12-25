using AbcDw.Semantic;
using Xunit;
using static AbcDw.Core.Tests.Semantic.CallFixture;

namespace AbcDw.Core.Tests.Semantic.Model;

/// <summary>
/// A population put together by the model: every entity has its universal population, and a
/// named population has the fields of the universal population of its entity beside its own.
/// </summary>
public sealed class ResolvedPopulationTests
{
    private static readonly PopulationRef AllCalls = PopulationRef.Universal("call");

    private static readonly PopulationRef TheHotLeads = PopulationRef.Named("hot-leads");

    private static string Refusal(SemanticModel model) => Assert.Throws<ArgumentException>(model.Check).Message;

    // Which populations there are

    [Fact]
    public void AnEntityDefinedBeforeThereWasSuchAThingHasItsUniversalPopulationBesideTheNamedOnes()
    {
        // An entity that says nothing of all its things, a population that was named for all
        // of them, and another with no condition.
        var model = CallModel(
            ofAllCalls: null,
            new Population { Id = "all-calls", ComprisedOf = "call", AttributeFields = [new() { Id = "count", Kind = ValueKind.Integer }] },
            new Population { Id = "calls", ComprisedOf = "call" });

        model.Check();

        Assert.Equal(
            [PopulationRef.Universal("person"), AllCalls, PopulationRef.Named("all-calls"), PopulationRef.Named("calls")],
            model.PopulationRefs);

        var universal = model.ResolvePopulation(AllCalls);
        Assert.Equal(AllCalls, universal.Reference);
        Assert.Equal("call", universal.Entity.Id);
        Assert.Equal("Call", universal.Label);
        Assert.Null(universal.Condition);
        Assert.Empty(universal.SegmentFields);
        Assert.Empty(universal.AttributeFields);
        Assert.Empty(universal.RelationFields);

        // The two named populations hold the same members as the universal one, and are populations of their own.
        var allCalls = model.ResolvePopulation(PopulationRef.Named("all-calls"));
        var calls = model.ResolvePopulation(PopulationRef.Named("calls"));
        Assert.Null(allCalls.Condition);
        Assert.Null(calls.Condition);
        Assert.Equal(3, new[] { universal.Reference, allCalls.Reference, calls.Reference }.Distinct().Count());
        Assert.Equal("count", Assert.Single(allCalls.AttributeFields).Field.Id);
        Assert.Empty(calls.AttributeFields);

        // The named ones are found as before, and the universal one is not among them.
        Assert.Equal(["all-calls", "calls"], model.Populations.Select(population => population.Id));
        Assert.NotNull(model.FindPopulation("all-calls"));
        Assert.Null(model.FindPopulation("call"));
    }

    [Fact]
    public void AnEntityHasItsUniversalPopulationWithNoPopulationDefined()
    {
        var model = CallModel(OfAllCalls);

        model.Check();

        var universal = model.ResolvePopulation(AllCalls);
        Assert.Equal("All Calls", universal.Label);
        Assert.Equal(["country", "state"], universal.SegmentFields.Select(each => each.Field.Id));
        Assert.Equal(["total-calls", "average-duration"], universal.AttributeFields.Select(each => each.Field.Id));
        Assert.All(universal.SegmentFields, each => Assert.Equal((AllCalls, false, true), (each.DeclaredBy, each.IsInherited, each.IsWorkedOut)));
        Assert.All(universal.AttributeFields, each => Assert.Equal((AllCalls, false, true), (each.DeclaredBy, each.IsInherited, each.IsWorkedOut)));
        Assert.Equal([PopulationRef.Universal("person"), AllCalls], model.PopulationRefs);
    }

    [Fact]
    public void AReferenceThatNamesNothingOfTheModelIsRefused()
    {
        var model = CallModel();
        string NotResolved(PopulationRef reference) => Assert.Throws<ArgumentException>(() => model.ResolvePopulation(reference)).Message;

        Assert.Equal(
            "A reference names the universal population of entity 'lead', which the model does not have.",
            NotResolved(PopulationRef.Universal("lead")));
        Assert.Equal("A reference names population 'cold-leads', which the model does not have.", NotResolved(PopulationRef.Named("cold-leads")));

        // The ID of a population names no universal population, and the ID of an entity no named population.
        Assert.Equal(
            "A reference names the universal population of entity 'hot-leads', which the model does not have.",
            NotResolved(PopulationRef.Universal("hot-leads")));
        Assert.Equal("A reference names population 'call', which the model does not have.", NotResolved(PopulationRef.Named("call")));

        Assert.StartsWith("A reference to a population names nothing.", NotResolved(new PopulationRef()));
        Assert.StartsWith(
            "A reference to a population names both", NotResolved(new PopulationRef { UniversalOf = "call", Population = "hot-leads" }));
    }

    // What a named population inherits

    [Fact]
    public void ANamedPopulationHasTheFieldsOfTheUniversalPopulationOfItsEntityEachOnce()
    {
        var model = CallModel();

        model.Check();

        var hotLeads = model.ResolvePopulation(TheHotLeads);
        Assert.Equal(TheHotLeads, hotLeads.Reference);
        Assert.Equal("call", hotLeads.Entity.Id);
        Assert.Equal("Hot Leads", hotLeads.Label);
        Assert.Equal("equals", Assert.IsType<FunctionExpression>(hotLeads.Condition).Function);

        Assert.Equal(["country", "state"], hotLeads.SegmentFields.Select(each => each.Field.Id));
        Assert.Equal(["total-calls", "average-duration"], hotLeads.AttributeFields.Select(each => each.Field.Id));
        Assert.All(hotLeads.SegmentFields, each => Assert.Equal((AllCalls, true), (each.DeclaredBy, each.IsInherited)));
        Assert.All(hotLeads.AttributeFields, each => Assert.Equal((AllCalls, true), (each.DeclaredBy, each.IsInherited)));

        // The field a population inherits is the one its entity declares, not a copy of it.
        Assert.Same(OfAllCalls.AttributeFields[0], hotLeads.FindAttribute("total-calls")!.Field);
        Assert.Same(OfAllCalls.SegmentFields[1], hotLeads.FindSegment("state")!.Field);
        Assert.Null(hotLeads.FindAttribute("state"));
        Assert.Null(hotLeads.FindSegment("total-calls"));
        Assert.Null(hotLeads.FindRelation("total-calls"));
    }

    [Fact]
    public void WhatANamedPopulationAddsIsItsOwnAndComesAfterWhatItInherits()
    {
        var withOwn = HotLeads(
            segmentFields: [new() { Id = "channel", Kind = ValueKind.Text }],
            attributeFields:
            [
                new() { Id = "longest", Kind = ValueKind.Number, Expression = Apply("maximum", Field("duration")) },
                new() { Id = "target", Kind = ValueKind.Integer },
            ],
            relationFields: [new() { Id = "best-lead", Target = "person" }]);
        var sibling = new Population { Id = "cold-leads", ComprisedOf = "call" };
        var model = CallModel(OfAllCalls, withOwn, sibling);

        model.Check();

        var hotLeads = model.ResolvePopulation(TheHotLeads);
        Assert.Equal(["country", "state", "channel"], hotLeads.SegmentFields.Select(each => each.Field.Id));
        Assert.Equal(["total-calls", "average-duration", "longest", "target"], hotLeads.AttributeFields.Select(each => each.Field.Id));
        Assert.Equal(["best-lead"], hotLeads.RelationFields.Select(each => each.Field.Id));
        Assert.Equal((TheHotLeads, false, false), Own(hotLeads.FindSegment("channel")!));
        Assert.Equal((TheHotLeads, false, true), Own(hotLeads.FindAttribute("longest")!));

        // A field with no expression is described all the same, and is said not to be worked out.
        Assert.Equal((TheHotLeads, false, false), Own(hotLeads.FindAttribute("target")!));
        Assert.Equal((TheHotLeads, false, false), Own(hotLeads.FindRelation("best-lead")!));

        // What the hot leads add is no field of all calls, nor of another population of calls.
        var universal = model.ResolvePopulation(AllCalls);
        var coldLeads = model.ResolvePopulation(PopulationRef.Named("cold-leads"));
        Assert.Equal(["country", "state"], universal.SegmentFields.Select(each => each.Field.Id));
        Assert.Equal(["total-calls", "average-duration"], universal.AttributeFields.Select(each => each.Field.Id));
        Assert.Equal(["country", "state"], coldLeads.SegmentFields.Select(each => each.Field.Id));
        Assert.Equal(["total-calls", "average-duration"], coldLeads.AttributeFields.Select(each => each.Field.Id));
        Assert.Empty(universal.RelationFields);
        Assert.Empty(coldLeads.RelationFields);

        static (PopulationRef, bool, bool) Own<TField>(ResolvedField<TField> field) where TField : class =>
            (field.DeclaredBy, field.IsInherited, field.IsWorkedOut);
    }

    [Fact]
    public void AChangeToWhatAnEntitySaysOfAllItsThingsShowsInEveryPopulationOfItTheNextTimeItIsPutTogether()
    {
        var before = CallModel().ResolvePopulation(TheHotLeads);
        var longer = new UniversalPopulation
        {
            SegmentFields = OfAllCalls.SegmentFields,
            AttributeFields = [.. OfAllCalls.AttributeFields, new() { Id = "longest", Kind = ValueKind.Number, Expression = Apply("maximum", Field("duration")) }],
        };

        var after = CallModel(longer, HotLeads()).ResolvePopulation(TheHotLeads);

        Assert.Equal(["total-calls", "average-duration"], before.AttributeFields.Select(each => each.Field.Id));
        Assert.Equal(["total-calls", "average-duration", "longest"], after.AttributeFields.Select(each => each.Field.Id));
        Assert.True(after.FindAttribute("longest")!.IsInherited);
    }

    // The IDs of the fields of one population

    [Fact]
    public void ANamedPopulationCannotDeclareAFieldWithTheIdOfOneItInherits()
    {
        const string cannot =
            " of population 'hot-leads' has the ID of a field that the universal population of entity 'call' gives every " +
            "population of that entity. A population adds fields and cannot replace one it inherits: give one of the two another ID.";

        // The same kind of field, and another kind: all the fields of a population share their IDs.
        Assert.Equal(
            "Field 'total-calls'" + cannot,
            Refusal(CallModel(OfAllCalls, HotLeads(attributeFields: [new() { Id = "total-calls", Kind = ValueKind.Integer }]))));
        Assert.Equal(
            "Field 'state'" + cannot,
            Refusal(CallModel(OfAllCalls, HotLeads(attributeFields: [new() { Id = "state", Kind = ValueKind.Text }]))));
        Assert.Equal(
            "Field 'total-calls'" + cannot,
            Refusal(CallModel(OfAllCalls, HotLeads(segmentFields: [new() { Id = "total-calls", Kind = ValueKind.Integer }]))));
        Assert.Equal(
            "Field 'country'" + cannot,
            Refusal(CallModel(OfAllCalls, HotLeads(relationFields: [new() { Id = "country", Target = "person" }]))));

        // Without what the entity says of all calls, the same population holds.
        CallModel(ofAllCalls: null, HotLeads(attributeFields: [new() { Id = "total-calls", Kind = ValueKind.Integer }])).Check();
    }

    [Fact]
    public void TheRefusalNamesThePopulationThatStandsInTheWayOfAFieldAnEntityComesToSay()
    {
        // The other order of the same two edits: the population had the field first, and the entity comes to say it.
        var first = new Population { Id = "all-calls", ComprisedOf = "call" };
        var second = new Population
        {
            Id = "long-calls", ComprisedOf = "call", AttributeFields = [new() { Id = "average-duration", Kind = ValueKind.Number }],
        };

        Assert.StartsWith(
            "Field 'average-duration' of population 'long-calls' has the ID of a field that the universal population of entity 'call' gives",
            Refusal(CallModel(OfAllCalls, first, second)));
    }

    // What is said of a universal population is checked like what is said of any population

    [Fact]
    public void WhatAnEntitySaysOfAllItsThingsIsCheckedWithNoPopulationDefined()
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

        // A field with no expression is one to be read from a mapping, and passes.
        CallModel(Says(new() { Id = "channel", Kind = ValueKind.Text }, new() { Id = "target", Kind = ValueKind.Integer })).Check();
    }

    // Expressions that read what a population inherits

    /// <summary>The people, each with the hot leads among the calls to them, and the calls saying something of all calls.</summary>
    private static SemanticModel WithHotCallsOfAPerson(UniversalPopulation ofAllCalls, params Population[] more)
    {
        var person = new Entity
        {
            Id = "person",
            AttributeFields = Person.AttributeFields,
            PopulationFields = [new() { Id = "hot-calls", Target = "hot-leads", Relation = "person" }],
            KeyFields = ["id"],
        };
        return new() { Entities = [person, Call(ofAllCalls)], Populations = [HotLeads(), .. more] };
    }

    [Fact]
    public void AnExpressionReadsWhatAPopulationInheritsAsItReadsWhatThePopulationDeclares()
    {
        var oftenHot = new Population
        {
            Id = "often-hot",
            ComprisedOf = "person",
            Condition = Apply("greater-than", Field("hot-calls", "total-calls"), Value(ValueKind.Integer, "2")),
        };
        var model = WithHotCallsOfAPerson(OfAllCalls, oftenHot);

        model.Check();

        // The number of hot calls to a person is one value for that person.
        var read = model.ResultOf(model.FindEntity("person")!, Field("hot-calls", "total-calls"));
        Assert.Equal((ExpressionLevel.Member, ValueKind.Integer), (read.Level, read.Kind));
        Assert.Equal(
            "The path 'hot-calls.state' cannot be followed: field 'state' of population 'hot-leads' is a segment, which " +
            "each member has, and not something the population says of all its members.",
            Assert.Throws<ArgumentException>(() => model.ResultOf(model.FindEntity("person")!, Field("hot-calls", "state"))).Message);
        Assert.Equal(
            "The path 'hot-calls.longest' cannot be followed: population 'hot-leads' has no field 'longest'.",
            Assert.Throws<ArgumentException>(() => model.ResultOf(model.FindEntity("person")!, Field("hot-calls", "longest"))).Message);
    }

    [Fact]
    public void NothingIsWorkedOutFromItselfThroughWhatAPopulationInherits()
    {
        // What is said of all calls adds up, for each call, the same thing said of the hot calls to its person.
        var circular = new UniversalPopulation
        {
            AttributeFields =
            [
                new() { Id = "weight", Kind = ValueKind.Integer, Expression = Apply("sum", Field("person", "hot-calls", "weight")) },
            ],
        };

        Assert.Equal(
            "Nothing can be worked out from itself: field 'weight' of the universal population of entity 'call', which " +
            "reads field 'weight' of population 'hot-leads', which reads field 'weight' of the universal population of " +
            "entity 'call'.",
            Refusal(WithHotCallsOfAPerson(circular)));
    }

    [Fact]
    public void APopulationIsNotMadeUpOfTheThingsAnInheritedFieldCounts()
    {
        // The hot leads are the calls to people with more than two hot leads: their number decides who is one.
        var person = new Entity
        {
            Id = "person",
            AttributeFields = Person.AttributeFields,
            PopulationFields = [new() { Id = "hot-calls", Target = "hot-leads", Relation = "person" }],
            KeyFields = ["id"],
        };
        var hotLeads = new Population
        {
            Id = "hot-leads",
            ComprisedOf = "call",
            Condition = Apply("greater-than", Field("person", "hot-calls", "total-calls"), Value(ValueKind.Integer, "2")),
        };

        Assert.Equal(
            "Nothing can be worked out from itself: the condition of population 'hot-leads', which reads field " +
            "'total-calls' of population 'hot-leads', which reads the condition of population 'hot-leads'.",
            Refusal(new SemanticModel { Entities = [person, Call(OfAllCalls)], Populations = [hotLeads] }));
    }
}
