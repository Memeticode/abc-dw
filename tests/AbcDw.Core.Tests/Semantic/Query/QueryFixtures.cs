using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Query;

/// <summary>
/// The queries and descriptions kept as files in the Fixtures folder beside this one, and the
/// models they are asked of. Nothing here reaches a database.
/// </summary>
internal static class QueryFixtures
{
    /// <summary>The text of a fixture, with line ends as the documents write them and none at its end.</summary>
    public static string Read(string name) =>
        File.ReadAllText(Path.Combine(Folder, name)).Replace("\r\n", "\n").TrimEnd('\n');

    public static string Folder => Path.Combine(RepositoryRoot(), "tests", "AbcDw.Core.Tests", "Semantic", "Query", "Fixtures");

    /// <summary>Reads a query that is expected to be one.</summary>
    public static SemanticQuery Parse(string json)
    {
        var read = SemanticQueryDocument.ReadQuery(json, out var errors);
        Assert.Empty(errors);
        return Assert.IsType<SemanticQuery>(read);
    }

    /// <summary>The people and the calls, with what is said of all calls, and the hot leads.</summary>
    public static SemanticModel Calls { get; } = CallFixture.CallModel();

    /// <summary>
    /// Customers and their orders: an order leads to its customer, a customer to the orders
    /// that are its own, and all orders are cut by status, counted, and added up.
    /// </summary>
    public static SemanticModel Shop { get; } = new()
    {
        Entities =
        [
            new()
            {
                Id = "customer",
                AttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "name", Kind = ValueKind.Text }],
                PopulationFields = [new() { Id = "orders", Target = "orders", Relation = "customer" }],
                KeyFields = ["id"],
            },
            new()
            {
                Id = "order",
                AttributeFields =
                [
                    new() { Id = "id", Kind = ValueKind.Integer },
                    new() { Id = "status", Kind = ValueKind.Text },
                    new() { Id = "amount", Kind = ValueKind.Number },
                ],
                RelationFields = [new() { Id = "customer", Target = "customer" }],
                KeyFields = ["id"],
                UniversalPopulation = new()
                {
                    SegmentFields = [new() { Id = "status", Kind = ValueKind.Text, Expression = CallFixture.Field("status") }],
                    AttributeFields =
                    [
                        new() { Id = "order-count", Kind = ValueKind.Integer, Expression = CallFixture.Apply("count") },
                        new() { Id = "total-amount", Kind = ValueKind.Number, Expression = CallFixture.Apply("sum", CallFixture.Field("amount")) },
                    ],
                },
            },
        ],
        Populations =
        [
            new() { Id = "orders", ComprisedOf = "order" },
            new()
            {
                Id = "open-orders",
                ComprisedOf = "order",
                Condition = CallFixture.Apply("equals", CallFixture.Field("status"), CallFixture.Value(ValueKind.Text, "open")),
            },
        ],
    };

    /// <summary>
    /// Customers and their orders, and what each customer has of its own orders: how many
    /// there are and what they come to, read through the field that leads to all its orders,
    /// to its open ones, and to those of March 2026, or through a field of the customer that
    /// is worked out as such a way. Customers are told apart by the quarter their spend falls
    /// in, and the buyers are the customers that spent more than ten.
    /// </summary>
    /// <param name="ofCustomer">More fields of a customer, beside its ID, its name, its spend, and its purchases.</param>
    /// <param name="ofOrder">More fields of an order, beside its ID, its status, its amount, and the day it was placed on.</param>
    /// <param name="ofAllOrders">More that is said of all orders, beside their count, total, average, and first and last day.</param>
    public static SemanticModel SpendingModel(
        IReadOnlyList<EntityAttributeField>? ofCustomer = null,
        IReadOnlyList<EntityAttributeField>? ofOrder = null,
        IReadOnlyList<PopulationAttributeField>? ofAllOrders = null) => new()
    {
        Entities =
        [
            new()
            {
                Id = "customer",
                AttributeFields =
                [
                    new() { Id = "id", Kind = ValueKind.Integer },
                    new() { Id = "name", Kind = ValueKind.Text },
                    new() { Id = "spend", Kind = ValueKind.Number, Expression = CallFixture.Field("orders", "total-amount") },
                    new() { Id = "purchases", Kind = ValueKind.Integer, Expression = CallFixture.Field("orders", "order-count") },
                    .. ofCustomer ?? [],
                ],
                PopulationFields =
                [
                    new() { Id = "orders", Target = "orders", Relation = "customer" },
                    new() { Id = "open-orders", Target = "open-orders", Relation = "customer" },
                    new() { Id = "march-orders", Target = "march-orders", Relation = "customer" },
                ],
                KeyFields = ["id"],
                UniversalPopulation = new()
                {
                    Name = "Customers",
                    SegmentFields = [new() { Id = "spend-band", Kind = ValueKind.Integer, Expression = CallFixture.Apply("quartile", CallFixture.Field("spend")) }],
                    AttributeFields = [new() { Id = "customer-count", Kind = ValueKind.Integer, Expression = CallFixture.Apply("count") }],
                },
            },
            new()
            {
                Id = "order",
                AttributeFields =
                [
                    new() { Id = "id", Kind = ValueKind.Integer },
                    new() { Id = "status", Kind = ValueKind.Text },
                    new() { Id = "amount", Kind = ValueKind.Number },
                    new() { Id = "placed-on", Kind = ValueKind.Date },
                    .. ofOrder ?? [],
                ],
                RelationFields = [new() { Id = "customer", Target = "customer" }],
                KeyFields = ["id"],
                UniversalPopulation = new()
                {
                    Name = "Orders",
                    SegmentFields = [new() { Id = "status", Kind = ValueKind.Text, Expression = CallFixture.Field("status") }],
                    AttributeFields =
                    [
                        new() { Id = "order-count", Kind = ValueKind.Integer, Expression = CallFixture.Apply("count") },
                        new() { Id = "total-amount", Kind = ValueKind.Number, Expression = CallFixture.Apply("sum", CallFixture.Field("amount")) },
                        new() { Id = "average-amount", Kind = ValueKind.Number, Expression = CallFixture.Apply("average", CallFixture.Field("amount")) },
                        new() { Id = "first-order", Kind = ValueKind.Date, Expression = CallFixture.Apply("minimum", CallFixture.Field("placed-on")) },
                        new() { Id = "last-order", Kind = ValueKind.Date, Expression = CallFixture.Apply("maximum", CallFixture.Field("placed-on")) },
                        .. ofAllOrders ?? [],
                    ],
                },
            },
        ],
        Populations =
        [
            new() { Id = "orders", ComprisedOf = "order" },
            new()
            {
                Id = "open-orders",
                ComprisedOf = "order",
                Condition = CallFixture.Apply("equals", CallFixture.Field("status"), CallFixture.Value(ValueKind.Text, "open")),
            },
            new()
            {
                Id = "march-orders",
                ComprisedOf = "order",
                Condition = CallFixture.Apply(
                    "and",
                    CallFixture.Apply("greater-than-or-equals", CallFixture.Field("placed-on"), CallFixture.Value(ValueKind.Date, "2026-03-01")),
                    CallFixture.Apply("less-than", CallFixture.Field("placed-on"), CallFixture.Value(ValueKind.Date, "2026-04-01"))),
            },
            new()
            {
                Id = "buyers",
                ComprisedOf = "customer",
                Condition = CallFixture.Apply("greater-than", CallFixture.Field("spend"), CallFixture.Value(ValueKind.Integer, "10")),
            },
        ],
    };

    /// <summary><see cref="SpendingModel"/> with nothing added.</summary>
    public static SemanticModel Spending { get; } = SpendingModel();

    /// <summary>The folder that holds the solution, found from the folder the tests run in.</summary>
    public static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "AbcDw.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException(
            "These tests read fixture files of the solution, and no folder above the one they run in holds AbcDw.slnx.");
    }
}
