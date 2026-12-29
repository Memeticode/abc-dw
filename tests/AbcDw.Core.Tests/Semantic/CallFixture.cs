using AbcDw.Semantic;

namespace AbcDw.Core.Tests.Semantic;

/// <summary>
/// A small model of calls made to people: a call has a status and a duration and leads to the
/// person who was called, and all calls are cut by the country and the state of that person
/// and are counted. The hot leads are the calls whose status is hot, which is a condition
/// that is written where they are meant.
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

    /// <summary>
    /// What says that a call is a hot lead: its status is hot. The hot leads are no population
    /// of their own. They are asked for with this, as the filter of a node, of a measure, or
    /// of a field that leads to them.
    /// </summary>
    public static FunctionExpression IsHot => Apply("equals", Field("status"), Value(ValueKind.Text, "hot"));

    /// <summary><see cref="IsHot"/> as the line of text a query that is typed says it by, for a query written as JSON between quotes.</summary>
    public const string IsHotText = """equals(status, \"hot\")""";

    /// <summary>The people and the calls, with what is given to say of all calls.</summary>
    public static SemanticModel CallModel(UniversalPopulation? ofAllCalls) => new() { Entities = [Person, Call(ofAllCalls)] };

    /// <summary>The model whole: the people, and the calls with what is said of all calls.</summary>
    public static SemanticModel CallModel() => CallModel(OfAllCalls);
}
