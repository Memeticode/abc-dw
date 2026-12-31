using AbcDw.Semantic;

namespace AbcDw.Core.Tests.Semantic;

/// <summary>
/// Customers, their orders, and their tickets, with the open orders said once: a subset of
/// the orders, taken of whichever orders are at hand. Everything that is made of many
/// entities says which entities, by <c>members()</c> or by a field that leads to them.
/// </summary>
/// <remarks>
/// <para>
/// An order is open when its status is open, so one whose status is not known is not. The
/// orders say how many they are, what they come to, how many are open and what those come
/// to, and which part is open, once by the names of the two counts and once by two counts
/// that are each taken where they stand.
/// </para>
/// <para>
/// A customer has all of that of its own orders, by the field that leads to them, and has
/// the open ones as a field of its own, which an expression works out from the first. The
/// customers add up what each of them has.
/// </para>
/// </remarks>
internal static class OpenOrderFixture
{
    private static Expression Said(string text) => ExpressionText.Read(text);

    private static EntityAttributeField Worked(string id, ValueKind kind, string expression) =>
        new() { Id = id, Kind = kind, Expression = Said(expression) };

    private static PopulationAttributeField OfAll(string id, ValueKind kind, string expression) =>
        new() { Id = id, Kind = kind, Expression = Said(expression) };

    /// <summary>The customer by itself, as it is defined before its orders and its tickets are.</summary>
    public static readonly Population CustomerAlone = new()
    {
        SingularId = "customer",
        PluralId = "customers",
        PluralName = "Customers",
        EntityAttributeFields =
        [
            new() { Id = "id", Kind = ValueKind.Integer },
            new() { Id = "name", Kind = ValueKind.Text },
            new() { Id = "region", Kind = ValueKind.Text },
        ],
        KeyFields = ["id"],
        RepresentationField = "name",
    };

    /// <summary>The orders, with the open ones and the overdue open ones as subsets, and what is said of all of them.</summary>
    public static readonly Population Orders = new()
    {
        SingularId = "order",
        PluralId = "orders",
        PluralName = "Orders",
        EntityAttributeFields =
        [
            new() { Id = "id", Kind = ValueKind.Integer },
            new() { Id = "status", Kind = ValueKind.Text },
            new() { Id = "amount", Kind = ValueKind.Number },
            new() { Id = "is-overdue", Kind = ValueKind.Boolean },
            Worked("is-open", ValueKind.Boolean, "equals(status, \"open\")"),
        ],
        EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["id"],
        PopulationSegmentFields =
        [
            new() { Id = "customer", Target = "customer", Expression = Said("customer") },
            new() { Id = "status", Kind = ValueKind.Text, Expression = Said("status") },
        ],
        PopulationSubsetFields =
        [
            new() { Id = "open-orders", Target = "orders", Expression = Said("members().where(is-open)") },
            new() { Id = "overdue-open-orders", Target = "orders", Expression = Said("members().open-orders.where(is-overdue)") },
        ],
        PopulationAttributeFields =
        [
            OfAll("order-count", ValueKind.Integer, "members().count()"),
            OfAll("total-amount", ValueKind.Number, "members().sum(amount)"),
            OfAll("average-amount", ValueKind.Number, "members().average(amount)"),
            OfAll("open-count", ValueKind.Integer, "members().open-orders.count()"),
            OfAll("open-amount", ValueKind.Number, "members().open-orders.total-amount"),
            OfAll("open-rate", ValueKind.Number, "divide(open-count, order-count)"),
            OfAll("open-rate-at-once", ValueKind.Number, "divide(members().where(is-open).count(), members().count())"),
            OfAll("overdue-open-amount", ValueKind.Number, "members().overdue-open-orders.sum(amount)"),
        ],
    };

    /// <summary>The tickets of customers, which are counted.</summary>
    public static readonly Population Tickets = new()
    {
        SingularId = "ticket",
        PluralId = "tickets",
        PluralName = "Tickets",
        EntityAttributeFields =
        [
            new() { Id = "id", Kind = ValueKind.Integer },
            new() { Id = "is-urgent", Kind = ValueKind.Boolean },
        ],
        EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["id"],
        PopulationAttributeFields = [OfAll("ticket-count", ValueKind.Integer, "members().count()")],
    };

    /// <summary>
    /// The customers, each with its orders, its open orders as a field an expression works
    /// out, its tickets, and what it has of each, and with what all the customers have.
    /// </summary>
    public static readonly Population Customers = CustomerAlone with
    {
        EntityAttributeFields =
        [
            .. CustomerAlone.EntityAttributeFields,
            Worked("order-count", ValueKind.Integer, "orders.count()"),
            Worked("spend", ValueKind.Number, "orders.total-amount"),
            Worked("average-amount", ValueKind.Number, "orders.average-amount"),
            Worked("open-count", ValueKind.Integer, "orders.open-orders.count()"),
            Worked("open-spend", ValueKind.Number, "open-orders.total-amount"),
            Worked("open-spend-at-once", ValueKind.Number, "orders.where(is-open).sum(amount)"),
            Worked("open-rate", ValueKind.Number, "orders.open-rate"),
            Worked("open-rate-of-open", ValueKind.Number, "orders.open-orders.open-rate"),
            Worked("overdue-open-amount", ValueKind.Number, "open-orders.where(is-overdue).sum(amount)"),
            Worked("ticket-count", ValueKind.Integer, "tickets.count()"),
            Worked("urgent-tickets", ValueKind.Integer, "tickets.where(is-urgent).count()"),
        ],
        EntityPopulationFields =
        [
            new() { Id = "orders", Target = "orders", Relation = "customer" },
            new() { Id = "open-orders", Target = "orders", Expression = Said("orders.open-orders") },
            new() { Id = "overdue-open-orders", Target = "orders", Expression = Said("open-orders.where(is-overdue)") },
            new() { Id = "tickets", Target = "tickets", Relation = "customer" },
        ],
        PopulationSegmentFields = [new() { Id = "region", Kind = ValueKind.Text, Expression = Said("region") }],
        PopulationAttributeFields =
        [
            OfAll("customer-count", ValueKind.Integer, "members().count()"),
            OfAll("open-spend-total", ValueKind.Number, "members().sum(open-spend)"),
            OfAll("open-count-total", ValueKind.Integer, "members().sum(open-count)"),
            OfAll("with-open-orders", ValueKind.Integer, "members().where(greater-than(orders.open-orders.count(), 0)).count()"),
        ],
    };

    /// <summary>The model whole.</summary>
    public static SemanticModel Model { get; } = new() { Populations = [Customers, Orders, Tickets] };
}
