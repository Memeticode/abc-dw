using AbcDw.Semantic;

namespace AbcDw.Core.Tests.Semantic;

/// <summary>
/// A small model of calls made to people: a call has a status and a duration and leads to the
/// person who was called, all calls are cut by the country and the state of that person and
/// are counted, and the hot leads are the calls whose status is hot.
/// </summary>
internal static class CallFixture
{
    public static FieldExpression Field(params string[] path) => new() { Path = path };

    public static ValueExpression Value(ValueKind kind, string text) => new() { Kind = kind, Text = text };

    public static FunctionExpression Apply(string function, params Expression[] arguments) =>
        new() { Function = function, Arguments = arguments };

    /// <summary>The person who is called, with every call to them and the hot ones among those.</summary>
    public static readonly Entity Person = new()
    {
        Id = "person",
        Name = "Person",
        AttributeFields =
        [
            new() { Id = "id", Kind = ValueKind.Integer },
            new() { Id = "name", Kind = ValueKind.Text },
            new() { Id = "country", Kind = ValueKind.Text },
            new() { Id = "state", Kind = ValueKind.Text },
        ],
        KeyFields = ["id"],
    };

    /// <summary>What is said of all calls, and so of every population of calls.</summary>
    public static readonly UniversalPopulation OfAllCalls = new()
    {
        Name = "All Calls",
        SegmentFields =
        [
            new() { Id = "country", Kind = ValueKind.Text, Expression = Field("person", "country") },
            new() { Id = "state", Kind = ValueKind.Text, Expression = Field("person", "state") },
        ],
        AttributeFields =
        [
            new() { Id = "total-calls", Kind = ValueKind.Integer, Expression = Apply("count") },
            new() { Id = "average-duration", Kind = ValueKind.Number, Expression = Apply("average", Field("duration")) },
        ],
    };

    /// <summary>The call, saying of all calls what is given: nothing, as an entity defined before there was such a thing, unless something is.</summary>
    public static Entity Call(UniversalPopulation? ofAll = null) => new()
    {
        Id = "call",
        Name = "Call",
        AttributeFields =
        [
            new() { Id = "id", Kind = ValueKind.Integer },
            new() { Id = "status", Kind = ValueKind.Text },
            new() { Id = "duration", Kind = ValueKind.Number },
            new() { Id = "placed-on", Kind = ValueKind.Date },
            new() { Id = "topics", Kind = ValueKind.Text, Forms = [ValueForm.List] },
        ],
        RelationFields = [new() { Id = "person", Target = "person" }],
        KeyFields = ["id"],
        UniversalPopulation = ofAll,
    };

    /// <summary>The calls whose status is hot, with whatever fields of their own are given.</summary>
    public static Population HotLeads(
        IReadOnlyList<PopulationSegmentField>? segmentFields = null,
        IReadOnlyList<PopulationAttributeField>? attributeFields = null,
        IReadOnlyList<PopulationRelationField>? relationFields = null) => new()
    {
        Id = "hot-leads",
        Name = "Hot Leads",
        ComprisedOf = "call",
        Condition = Apply("equals", Field("status"), Value(ValueKind.Text, "hot")),
        SegmentFields = segmentFields ?? [],
        AttributeFields = attributeFields ?? [],
        RelationFields = relationFields ?? [],
    };

    /// <summary>The people and the calls, with what is given to say of all calls, and the populations given.</summary>
    public static SemanticModel CallModel(UniversalPopulation? ofAllCalls, params Population[] populations) => new()
    {
        Entities = [Person, Call(ofAllCalls)],
        Populations = populations,
    };

    /// <summary>The model whole: the people, the calls with what is said of all calls, and the hot leads.</summary>
    public static SemanticModel CallModel() => CallModel(OfAllCalls, HotLeads());
}
