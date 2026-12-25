using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Mapping;

/// <summary>The rules a mapping of a population to a cubed dataset follows, as far as can be told without a database.</summary>
public sealed class PopulationAggregateDatasetMappingTests
{
    private static readonly SemanticModel Model = CubeFixture.Model();

    private static string Refusal(PopulationAggregateDatasetMapping mapping) =>
        Assert.Throws<ArgumentException>(() => mapping.Check(Model)).Message;

    private const string Label = "The mapping of population 'sales-orders' ";

    [Fact]
    public void AMappingThatFollowsTheRulesPasses()
    {
        Model.Check();

        CubeFixture.Mapping().Check(Model);
        CubeFixture.Mapping(segments: []).Check(Model);
    }

    [Fact]
    public void AMappingIsOfAPopulationOfTheModelAndNamesADataset()
    {
        Assert.Equal(
            "A mapping names population 'open-orders', which the model does not have.",
            Refusal(CubeFixture.Mapping(population: "open-orders")));
        Assert.Equal(
            Label + "names a dataset, 'warehouse.sales orders', whose name cannot be one.",
            Refusal(CubeFixture.Mapping(dataset: new SqlObjectName("warehouse", "sales orders"))));
        Assert.StartsWith(
            Label + "names dataset 'semantic_registry.object', which is in a schema AbcDw keeps for itself.",
            Refusal(CubeFixture.Mapping(dataset: new SqlObjectName("semantic_registry", "object"))));
        Assert.Equal(
            Label + "reads no attribute field, so the dataset has nothing to say.", Refusal(CubeFixture.Mapping(attributes: [])));
    }

    [Fact]
    public void AFieldIsAFieldOfThePopulationMappedOnceToAColumnOfItsOwn()
    {
        Assert.Equal(
            Label + "names segment 'country', which the population does not have.",
            Refusal(CubeFixture.Mapping(segments: [new("country", new("country"))])));
        Assert.Equal(
            Label + "names attribute 'margin', which the population does not have.",
            Refusal(CubeFixture.Mapping(attributes: [new("margin", new("margin"))])));
        Assert.Equal(
            Label + "names field 'status' more than once.",
            Refusal(CubeFixture.Mapping(segments: [new("status", new("status")), new("status", new("state"))])));
        Assert.Equal(
            Label + "reads more than one field from column 'Status'.",
            Refusal(CubeFixture.Mapping(attributes: [new("count", new("Status"))])));
        Assert.Equal(
            Label + "reads field 'count' from a column, 'order count', whose name cannot be one.",
            Refusal(CubeFixture.Mapping(attributes: [new("count", new("order count"))])));
    }

    [Fact]
    public void HowASegmentIsMarkedForAllMembersReadsAsAValueOfTheSegment()
    {
        CubeFixture.Mapping(segments: [new("ordered-on", new("ordered_on"), All: "1900-01-01")]).Check(Model);
        CubeFixture.Mapping(segments: [new("customer", new("customer_id"), All: "0")]).Check(Model);

        Assert.Equal(
            Label + "says segment 'ordered-on' is marked 'ALL' for all members, which does not read as a value of kind " +
            "Date. Write a date such as 2026-03-01.",
            Refusal(CubeFixture.Mapping(segments: [new("ordered-on", new("ordered_on"), All: "ALL")])));
        Assert.Equal(
            Label + "says segment 'customer' is marked 'ALL' for all members, which does not read as a value of kind " +
            "Integer. Write an integer such as 42.",
            Refusal(CubeFixture.Mapping(segments: [new("customer", new("customer_id"), All: "ALL")])));
    }

    [Fact]
    public void ASegmentThatLeadsToAnEntityIsReadByTheOneValueThatTellsItsThingsApart()
    {
        Assert.Equal(
            "Segment 'largest-order' of population 'sales-orders' leads to entity 'sales-order', which is not told apart " +
            "by one value alone. Such a segment cannot be read from a dataset yet.",
            Refusal(CubeFixture.Mapping(segments: [new("largest-order", new("order_number"))])));
    }

    [Fact]
    public void AnAttributeReadFromADatasetIsOneValueWithNoOtherSource()
    {
        Assert.Equal(
            Label + "names field 'largest-amounts', which holds a list or a map. Only fields that hold one value can be " +
            "read from a dataset yet.",
            Refusal(CubeFixture.Mapping(attributes: [new("largest-amounts", new("largest_amounts"))])));
        Assert.Equal(
            Label + "names field 'top-customer', which leads to a thing. Only fields that hold a value can be read from " +
            "a dataset yet.",
            Refusal(CubeFixture.Mapping(attributes: [new("top-customer", new("top_customer_id"))])));
        Assert.Equal(
            Label + "names field 'average-amount', which is worked out by its expression. A field has one source: take " +
            "the expression away, or leave the field out of the mapping.",
            Refusal(CubeFixture.Mapping(attributes: [new("average-amount", new("average_amount"))])));
    }

    // What a population has from the universal population of its entity

    /// <summary>
    /// All calls are cut by country and state and have a target that is read from a dataset,
    /// beside what is worked out for them. The hot leads add a channel and a number booked.
    /// </summary>
    private static readonly SemanticModel Calls = CallFixture.CallModel(
        new UniversalPopulation
        {
            SegmentFields = CallFixture.OfAllCalls.SegmentFields,
            AttributeFields = [.. CallFixture.OfAllCalls.AttributeFields, new() { Id = "target", Kind = ValueKind.Integer }],
        },
        CallFixture.HotLeads(
            segmentFields: [new() { Id = "channel", Kind = ValueKind.Text }],
            attributeFields: [new() { Id = "booked", Kind = ValueKind.Integer }]));

    private static PopulationAggregateDatasetMapping OfHotLeads(
        IReadOnlyList<SegmentColumn>? segments = null, IReadOnlyList<AttributeColumn>? attributes = null) => new()
    {
        Population = "hot-leads",
        Dataset = new("warehouse", "hot_leads_cube"),
        Segments = segments ?? [new("state", new("state")), new("channel", new("channel"))],
        Attributes = attributes ?? [new("target", new("target_calls")), new("booked", new("booked_calls"))],
    };

    [Fact]
    public void AMappingNamesWhatThePopulationInheritsAsItNamesWhatThePopulationDeclares()
    {
        Calls.Check();

        OfHotLeads().Check(Calls);

        // A dataset is cut by the segments its mapping names. One the population inherits and
        // the mapping leaves out asks no column of the dataset.
        OfHotLeads(segments: [new("channel", new("channel"))]).Check(Calls);
        OfHotLeads(segments: []).Check(Calls);

        // What is asked through such a mapping is asked as before.
        var rows = new PopulationAttributeValuesQuery
        {
            Population = "hot-leads", Attributes = ["target"], Segments = new Dictionary<string, string> { ["state"] = "MA" },
        }.ToRowsQuery(Calls, OfHotLeads());
        Assert.Equal([new SqlColumnName("target_calls")], rows.Columns);
        Assert.Equal(
            [new SqlFilter(new("state"), SqlFilterOperator.Equal, "MA"), new SqlFilter(new("channel"), SqlFilterOperator.IsNull)],
            rows.Filters);
        var states = new PopulationSegmentValuesQuery { Population = "hot-leads", Segment = "state" }.ToRowsQuery(Calls, OfHotLeads());
        Assert.Equal([new SqlColumnName("state")], states.Columns);
    }

    [Fact]
    public void AnInheritedFieldThatIsWorkedOutHasNoOtherSourceEither()
    {
        var refusal = Assert.Throws<ArgumentException>(() =>
            OfHotLeads(attributes: [new("total-calls", new("total_calls"))]).Check(Calls));

        Assert.Equal(
            "The mapping of population 'hot-leads' names field 'total-calls', which is worked out by its expression. A " +
            "field has one source: the population has this one from the universal population of entity 'call', so leave " +
            "it out of the mapping.",
            refusal.Message);
    }

    [Fact]
    public void WhatAMappingNamesCannotBeTakenFromWhatTheEntitySaysOfAllItsThings()
    {
        var mapping = OfHotLeads(segments: [new("state", new("state"))], attributes: [new("target", new("target_calls"))]);
        new SemanticLayer { Model = Calls, PopulationMappings = [mapping] }.Check();

        // The entity no longer says the target, and then no longer says the state.
        var hotLeads = Calls.FindPopulation("hot-leads")!;
        var withoutTarget = new SemanticLayer
        {
            Model = CallFixture.CallModel(CallFixture.OfAllCalls, hotLeads), PopulationMappings = [mapping],
        };
        var withoutState = new SemanticLayer
        {
            Model = CallFixture.CallModel(
                new UniversalPopulation { AttributeFields = [new() { Id = "target", Kind = ValueKind.Integer }] }, hotLeads),
            PopulationMappings = [mapping],
        };

        Assert.Equal(
            "The mapping of population 'hot-leads' names attribute 'target', which the population does not have.",
            Assert.Throws<ArgumentException>(withoutTarget.Check).Message);
        Assert.Equal(
            "The mapping of population 'hot-leads' names segment 'state', which the population does not have.",
            Assert.Throws<ArgumentException>(withoutState.Check).Message);
    }
}
