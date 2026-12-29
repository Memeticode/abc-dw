using System.Text.Json.Nodes;
using AbcDw.Core.Tests.Semantic.Query;
using AbcDw.Semantic;

namespace AbcDw.Server.Tests;

/// <summary>
/// The customers and their orders the core's tests keep as files: the model the query is
/// asked of, the query, and the customers and the orders as rows of a database, with the rows
/// the query is to give over them. The tests that read them through the API are written over
/// it, so that the core, each engine, and the API are held to the same rows.
/// </summary>
internal static class CustomerOrders
{
    /// <summary>The query as the core's tests keep it: each customer with what it has of all its orders and of its open ones.</summary>
    public static JsonObject Query(Action<JsonObject>? change = null)
    {
        var query = JsonNode.Parse(QueryFixtures.Read("customer-orders.query.json"))!.AsObject();
        change?.Invoke(query["root"]!.AsObject());
        return query;
    }

    /// <summary>The customers, the orders, and the rows the query is to give over them, as the core's tests keep them.</summary>
    public static JsonNode Kept() => JsonNode.Parse(QueryFixtures.Read("customer-orders.rows.json"))!;

    /// <summary>
    /// A report in version 1 of the format with one table: the query the core's tests keep, a
    /// row for each customer. It says nothing a report could not say before.
    /// </summary>
    public static JsonObject Report() => new()
    {
        ["schemaVersion"] = 1,
        ["id"] = "customer-orders",
        ["title"] = "Customers and their orders",
        ["queries"] = new JsonArray(new JsonObject { ["id"] = "customers", ["query"] = Query() }),
        ["root"] = new JsonObject
        {
            ["id"] = "customers",
            ["kind"] = "table",
            ["title"] = "Customers",
            ["query"] = "customers",
            ["levels"] = new JsonArray(new JsonObject
            {
                ["node"] = "customers",
                ["columns"] = new JsonArray(
                    new JsonObject { ["output"] = "name", ["label"] = "Customer" },
                    new JsonObject { ["output"] = "orders", ["label"] = "Orders", ["format"] = "integer" },
                    new JsonObject { ["output"] = "spend", ["label"] = "Spend" },
                    new JsonObject { ["output"] = "open-orders", ["label"] = "Open orders", ["format"] = "integer" },
                    new JsonObject { ["output"] = "open-amount", ["label"] = "Open amount" }),
            }),
        },
    };

    /// <summary>
    /// Defines the customers, the orders, and the populations of both in the semantic layer of
    /// a database. A customer leads to its orders and an order back to its customer, so the
    /// customer is defined first without what it has of its orders, which comes last.
    /// </summary>
    public static async Task DefineAsync(TestApi own)
    {
        var model = QueryFixtures.Spending;
        var customer = model.FindEntity("customer")!;
        var semantic = new SemanticController(own.Sql);
        async Task SavePopulationsOfAsync(string entity)
        {
            foreach (var population in model.Populations.Where(population => population.ComprisedOf == entity))
            {
                await semantic.SaveAsync(population);
            }
        }

        await semantic.SaveAsync(new Entity
        {
            Id = customer.Id,
            AttributeFields = [.. customer.AttributeFields.Where(field => field.Expression is null)],
            KeyFields = customer.KeyFields,
        });
        await semantic.SaveAsync(model.FindEntity("order")!);
        await SavePopulationsOfAsync("order");
        await semantic.SaveAsync(customer);
        await SavePopulationsOfAsync("customer");
    }

    /// <summary>
    /// Puts the customers and the orders of the fixture in two tables the consumer may read,
    /// whose columns are named nothing like the fields, and maps the two entities to them. An
    /// order names its customer, and need not name one.
    /// </summary>
    public static async Task SeedAsync(ApiFixture api, TestApi own, string database)
    {
        var kept = Kept();
        static string Written(JsonNode? value) => value is null ? "NULL" : value.ToJsonString().Replace('"', '\'');
        await api.ExecuteAsync(
            $"""
            CREATE TABLE reference.account (account_no int NOT NULL PRIMARY KEY, title varchar(40));
            CREATE TABLE reference.sale (sale_key int NOT NULL PRIMARY KEY, state varchar(10), net decimal(20, 2), booked date, account_ref int);
            GRANT SELECT ON reference.account, reference.sale TO abcdw_consumer;
            INSERT INTO reference.account VALUES {string.Join(", ", kept["customers"]!.AsArray().Select(customer => $"({Written(customer!["id"])}, {Written(customer["name"])})"))};
            INSERT INTO reference.sale VALUES {string.Join(", ", kept["orders"]!.AsArray().Select(order => $"({Written(order!["id"])}, {Written(order["status"])}, {Written(order["amount"])}, NULL, {Written(order["customer"])})"))};
            """,
            database);

        static EntityMapping Mapped(string entity, string table, params (string Field, string Column)[] fields) => new()
        {
            Entity = entity,
            Core = new() { Dataset = new("reference", table), Fields = fields.Select(field => new FieldColumn(field.Field, new(field.Column))).ToArray() },
        };

        var semantic = new SemanticController(own.Sql);
        await semantic.SaveAsync(Mapped("customer", "account", ("id", "account_no"), ("name", "title")));
        await semantic.SaveAsync(Mapped(
            "order", "sale", ("id", "sale_key"), ("status", "state"), ("amount", "net"), ("placed-on", "booked"), ("customer", "account_ref")));
    }
}
