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
