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

    /// <summary>What an operation makes of the members at hand, where a population says something of all of them: <c>members().count()</c>, <c>members().sum(amount)</c>.</summary>
    public static OperationExpression Members(string operation, params Expression[] arguments) =>
        new() { Operation = operation, Receiver = new MembersExpression(), Arguments = arguments };

    /// <summary>Those of the entities a field leads to that a condition holds for: <c>orders.where(is-open)</c>.</summary>
    public static OperationExpression Where(string many, Expression condition) =>
        new() { Operation = "where", Receiver = Field(many), Arguments = [condition] };

    /// <summary>The people who are called.</summary>
    public static readonly Population People = new()
    {
        SingularId = "person",
        PluralId = "people",
        SingularName = "Person",
        EntityAttributeFields =
        [
            new() { Id = "id", Kind = ValueKind.Integer },
            new() { Id = "name", Kind = ValueKind.Text },
            new() { Id = "country", Kind = ValueKind.Text },
            new() { Id = "state", Kind = ValueKind.Text },
        ],
        KeyFields = ["id"],
    };

    /// <summary>The calls, with nothing said of all of them: each call, its fields, and the person it leads to.</summary>
    public static readonly Population PlainCalls = new()
    {
        SingularId = "call",
        PluralId = "calls",
        SingularName = "Call",
        EntityAttributeFields =
        [
            new() { Id = "id", Kind = ValueKind.Integer },
            new() { Id = "status", Kind = ValueKind.Text },
            new() { Id = "duration", Kind = ValueKind.Number },
            new() { Id = "placed-on", Kind = ValueKind.Date },
            new() { Id = "topics", Kind = ValueKind.Text, Forms = [ValueForm.List] },
        ],
        EntityRelationFields = [new() { Id = "person", Target = "person" }],
        KeyFields = ["id"],
    };

    /// <summary>The calls, with what is said of all calls: the segments they are cut by, and how they are counted.</summary>
    public static readonly Population Calls = PlainCalls with
    {
        PluralName = "All Calls",
        PopulationSegmentFields =
        [
            new() { Id = "country", Kind = ValueKind.Text, Expression = Field("person", "country") },
            new() { Id = "state", Kind = ValueKind.Text, Expression = Field("person", "state") },
        ],
        PopulationAttributeFields =
        [
            new() { Id = "total-calls", Kind = ValueKind.Integer, Expression = Members("count") },
            new() { Id = "average-duration", Kind = ValueKind.Number, Expression = Members("average", Field("duration")) },
        ],
    };

    /// <summary>
    /// What says that a call is a hot lead: its status is hot. The hot leads are no population
    /// of their own. They are asked for with this, as the filter of a node or of a measure, or
    /// as the condition by which a field takes them of what another field leads to.
    /// </summary>
    public static FunctionExpression IsHot => Apply("equals", Field("status"), Value(ValueKind.Text, "hot"));

    /// <summary><see cref="IsHot"/> as the line of text a query that is typed says it by, for a query written as JSON between quotes.</summary>
    public const string IsHotText = """equals(status, \"hot\")""";

    /// <summary>The people and the calls, as the calls are given: <see cref="PlainCalls"/> with something else said of all of them.</summary>
    public static SemanticModel CallModel(Population calls) => new() { Populations = [People, calls] };

    /// <summary>The model whole: the people, and the calls with what is said of all calls.</summary>
    public static SemanticModel CallModel() => CallModel(Calls);
}
