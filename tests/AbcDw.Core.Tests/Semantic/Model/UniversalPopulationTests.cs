using AbcDw.Semantic;
using Xunit;
using static AbcDw.Core.Tests.Semantic.CallFixture;

namespace AbcDw.Core.Tests.Semantic.Model;

/// <summary>What an entity says of its universal population, as far as the entity alone can tell.</summary>
public sealed class UniversalPopulationTests
{
    private static string Refusal(UniversalPopulation ofAll) => Assert.Throws<ArgumentException>(Call(ofAll).Check).Message;

    [Fact]
    public void AnEntityCanSayNothingOfItsUniversalPopulationOrSegmentsAndAttributesOfIt()
    {
        Call().Check();
        Call(new UniversalPopulation()).Check();
        Call(OfAllCalls).Check();

        Assert.Null(Call().UniversalPopulation);
        Assert.True(new UniversalPopulation().IsEmpty);
        Assert.False(OfAllCalls.IsEmpty);
        Assert.False(new UniversalPopulation { Name = "All Calls" }.IsEmpty);
        Assert.False(new UniversalPopulation { Description = "Every call that was made." }.IsEmpty);
    }

    [Fact]
    public void ItsFieldsFollowTheRulesOfTheFieldsOfAnyPopulation()
    {
        const string of = " of the universal population of entity 'call'";

        Assert.StartsWith(
            "'Total Calls' cannot be the ID of a field" + of + ".",
            Refusal(new() { AttributeFields = [new() { Id = "Total Calls", Kind = ValueKind.Integer }] }));
        Assert.Equal(
            "Field 'state'" + of + " must say what a member has for it: either a kind of value or an entity, and not both.",
            Refusal(new() { SegmentFields = [new() { Id = "state" }] }));
        Assert.Equal(
            "Field 'notes'" + of + " cannot hold JSON, which is never looked into, so nothing can be told apart by it.",
            Refusal(new() { SegmentFields = [new() { Id = "notes", Kind = ValueKind.JSON }] }));
        Assert.Equal(
            "Field 'status'" + of + " lists the value 'hot' more than once.",
            Refusal(new() { SegmentFields = [new() { Id = "status", Kind = ValueKind.Text, Values = ["hot", "cold", "hot"] }] }));
        Assert.Equal(
            "Field 'total-calls'" + of + " has a kind of value that does not exist.",
            Refusal(new() { AttributeFields = [new() { Id = "total-calls", Kind = (ValueKind)99 }] }));
        Assert.Equal(
            "The name of field 'total-calls'" + of + " says nothing. Leave it out instead.",
            Refusal(new() { AttributeFields = [new() { Id = "total-calls", Name = " ", Kind = ValueKind.Integer }] }));
    }

    [Fact]
    public void ItsFieldsShareTheirIdsWithEachOtherAndNotWithTheFieldsOfOneThing()
    {
        Assert.Equal(
            "The universal population of entity 'call' has more than one field with the ID 'state'.",
            Refusal(new()
            {
                SegmentFields = [new() { Id = "state", Kind = ValueKind.Text }],
                AttributeFields = [new() { Id = "state", Kind = ValueKind.Integer }],
            }));
        Assert.Equal(
            "The universal population of entity 'call' has more than one field with the ID 'total-calls'.",
            Refusal(new()
            {
                AttributeFields = [new() { Id = "total-calls", Kind = ValueKind.Integer }, new() { Id = "total-calls", Kind = ValueKind.Integer }],
            }));

        // A call has a status, and all calls can be told apart by it under the same ID.
        var byStatus = new UniversalPopulation
        {
            SegmentFields = [new() { Id = "status", Kind = ValueKind.Text, Expression = Field("status") }],
            AttributeFields = [new() { Id = "duration", Kind = ValueKind.Number, Expression = Apply("sum", Field("duration")) }],
        };
        CallModel(byStatus).Check();
    }

    [Fact]
    public void TheOrderOfItsFieldsRunsAcrossSegmentsAndAttributes()
    {
        UniversalPopulation InOrder(params string[] order) => new()
        {
            SegmentFields = [new() { Id = "status", Kind = ValueKind.Text }],
            AttributeFields = [new() { Id = "total-calls", Kind = ValueKind.Integer }],
            FieldOrder = order,
        };

        Call(InOrder("total-calls", "status")).Check();
        Call(InOrder("total-calls")).Check();
        Assert.Equal(
            "The field order of the universal population of entity 'call' lists 'duration', which is no field of it.",
            Refusal(InOrder("status", "duration")));
        Assert.Equal(
            "The field order of the universal population of entity 'call' lists field 'status' more than once.",
            Refusal(InOrder("status", "status")));
    }

    [Fact]
    public void ItsNameAndItsDescriptionFollowTheRulesOfEveryDefinition()
    {
        Assert.Equal(
            "The name of the universal population of entity 'call' says nothing. Leave it out instead.",
            Refusal(new() { Name = "" }));
        Assert.Equal(
            "The name of the universal population of entity 'call' holds a line break or another character that cannot be " +
            "shown. A name is on one line.",
            Refusal(new() { Name = "All\nCalls" }));
        Assert.StartsWith(
            "The description of the universal population of entity 'call' has 2001 characters.",
            Refusal(new() { Description = new string('x', 2001) }));
    }

    [Fact]
    public void AnEntityIsGivenSomethingElseToSayOfItsUniversalPopulationWithEverythingElseAsItWas()
    {
        var call = Call();

        var with = call.With(OfAllCalls);
        var without = with.With(null);

        Assert.Same(OfAllCalls, with.UniversalPopulation);
        Assert.Null(without.UniversalPopulation);
        Assert.Null(call.UniversalPopulation);
        Assert.Equal(SemanticDocument.Write(call), SemanticDocument.Write(without));
        Assert.Equal(("call", "Call"), (with.Id, with.Name));
        Assert.Same(call.AttributeFields, with.AttributeFields);
        Assert.Same(call.RelationFields, with.RelationFields);
        Assert.Same(call.PopulationFields, with.PopulationFields);
        Assert.Same(call.KeyFields, with.KeyFields);
        Assert.Same(call.FieldOrder, with.FieldOrder);
    }
}
