using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Semantic;

namespace AbcDw.Server.Tests;

/// <summary>
/// The customers, orders, lines, and products of the cases a selection is routed along a path
/// in, as the core's tests keep them (<see cref="PathFilterFixture"/>): defined in the
/// semantic layer of a database, put in four tables the consumer may read, and the rows each
/// case is to give, written as a page of the API writes them.
/// </summary>
internal static class SalesData
{
    /// <summary>The outputs of a row of customers, in the order the file gives each row's values in.</summary>
    public static IReadOnlyList<string> CustomerColumns { get; } =
        JsonNode.Parse(PathFilterFixture.Sales)!["root"]!["fields"]!.AsArray().Select(field => field!["id"]!.GetValue<string>()).ToArray();

    /// <summary>
    /// Defines the four populations in the semantic layer of a database. Each is there before
    /// what names it: the customers and the orders first as they are by themselves, the lines
    /// that are of orders next, and then both with what they have of what they lead to.
    /// </summary>
    /// <param name="named">Whether a product and a customer are each stood for by their name where one is shown.</param>
    public static async Task DefineAsync(TestApi own, bool named = false)
    {
        var products = named ? PathFilterFixture.Products with { RepresentationField = "name" } : PathFilterFixture.Products;
        var customers = named ? PathFilterFixture.Customers with { RepresentationField = "name" } : PathFilterFixture.Customers;
        var semantic = new SemanticController(own.Sql);
        await semantic.SaveAsync(products);
        await semantic.SaveAsync(customers with
        {
            EntityAttributeFields = [.. customers.EntityAttributeFields.Where(field => field.Expression is null)],
            EntityPopulationFields = [],
            PopulationAttributeFields = [],
        });
        await semantic.SaveAsync(PathFilterFixture.Orders with
        {
            EntityAttributeFields = [.. PathFilterFixture.Orders.EntityAttributeFields.Where(field => field.Expression is null || field.Id == "is-open")],
            EntityPopulationFields = [],
            PopulationAttributeFields = [],
        });
        await semantic.SaveAsync(PathFilterFixture.Lines);
        await semantic.SaveAsync(PathFilterFixture.Orders);
        await semantic.SaveAsync(customers);
    }

    /// <summary>
    /// Puts the rows of the file in four tables the consumer may read, whose columns are named
    /// nothing like the fields, and maps the populations to them.
    /// </summary>
    public static async Task SeedAsync(ApiFixture api, TestApi own, string database)
    {
        static string Said(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Null => "NULL",
            JsonValueKind.Number => value.GetRawText(),
            _ => $"'{value.GetString()!.Replace("'", "''", StringComparison.Ordinal)}'",
        };

        static string Rows(string of, params string[] fields) => string.Join(
            ", ", PathFilterFixture.Data(of).Select(row => $"({string.Join(", ", fields.Select(field => Said(row.GetProperty(field))))})"));

        await api.ExecuteAsync(
            $"""
            CREATE TABLE reference.product (code varchar(10) NOT NULL PRIMARY KEY, title varchar(40));
            CREATE TABLE reference.customer (customer_no int NOT NULL PRIMARY KEY, title varchar(40));
            CREATE TABLE reference.sale (sale_no int NOT NULL PRIMARY KEY, customer_ref int, placed date, state varchar(10), header_net decimal(12, 2));
            CREATE TABLE reference.sale_item (item_no int NOT NULL PRIMARY KEY, sale_ref int, product_ref varchar(10), net decimal(12, 2));
            GRANT SELECT ON reference.product, reference.customer, reference.sale, reference.sale_item TO abcdw_consumer;
            INSERT INTO reference.product VALUES {Rows("products", "code", "name")};
            INSERT INTO reference.customer VALUES {Rows("customers", "id", "name")};
            INSERT INTO reference.sale VALUES {Rows("orders", "id", "customer", "placed-on", "status", "header-amount")};
            INSERT INTO reference.sale_item VALUES {Rows("lines", "id", "order", "product", "amount")};
            """,
            database);

        static PopulationMapping Mapped(string population, string table, params (string Field, string Column)[] fields) => new()
        {
            Population = population,
            Core = new() { Dataset = new("reference", table), Fields = fields.Select(field => new FieldColumn(field.Field, new(field.Column))).ToArray() },
        };

        var semantic = new SemanticController(own.Sql);
        await semantic.SaveAsync(Mapped("products", "product", ("code", "code"), ("name", "title")));
        await semantic.SaveAsync(Mapped("customers", "customer", ("id", "customer_no"), ("name", "title")));
        await semantic.SaveAsync(Mapped(
            "orders", "sale", ("id", "sale_no"), ("customer", "customer_ref"), ("placed-on", "placed"), ("status", "state"), ("header-amount", "header_net")));
        await semantic.SaveAsync(Mapped("lines", "sale_item", ("id", "item_no"), ("order", "sale_ref"), ("product", "product_ref"), ("amount", "net")));
    }

    /// <summary>
    /// Gives the lines the amounts a case gives them in place of those of the file, and every
    /// other line the amount the file gives it.
    /// </summary>
    public static Task SetAmountsAsync(ApiFixture api, string database, string caseId)
    {
        var replaced = PathFilterFixture.ReplacedAmounts(caseId);
        return api.ExecuteAsync(
            string.Join(
                "\n",
                PathFilterFixture.Data("lines").Select(line =>
                {
                    var id = line.GetProperty("id").GetInt64();
                    var amount = replaced.TryGetValue(id, out var other)
                        ? other
                        : line.GetProperty("amount").ValueKind is JsonValueKind.Null ? null : line.GetProperty("amount").GetDecimal();
                    return $"UPDATE reference.sale_item SET net = {(amount is { } known ? known.ToString(CultureInfo.InvariantCulture) : "NULL")} WHERE item_no = {id};";
                })),
            database);
    }

    /// <summary>A value as the file writes one: a whole number without a fraction, and nothing as null.</summary>
    private static string Shown(decimal? value) => value is { } known ? known.ToString("0.##########", CultureInfo.InvariantCulture) : "null";

    /// <summary>A number a page of the API gives, which writes a whole number and a decimal as text, as the file writes one.</summary>
    private static string Shown(JsonNode? value) => Shown(value is null ? null : decimal.Parse(value.ToString(), CultureInfo.InvariantCulture));

    private static string Shown(JsonElement value) => Shown(value.ValueKind is JsonValueKind.Null ? null : value.GetDecimal());

    /// <summary>The rows of a page, each as its values in the order of some outputs.</summary>
    public static string[] Rows(JsonNode page, IReadOnlyList<string> outputs) =>
        page["rows"]!.AsArray().Select(row => string.Join(", ", outputs.Select(output => Shown(row!["values"]![output])))).ToArray();

    /// <summary>The one row of a page of totals, each value under its output.</summary>
    public static string Totals(JsonNode page)
    {
        var row = page["rows"]!.AsArray().Single()!["values"]!.AsObject();
        return string.Join(", ", row.Select(each => $"{each.Key}: {Shown(each.Value)}"));
    }

    /// <summary>The rows of customers the file expects of a case, each as <see cref="Rows"/> writes one.</summary>
    public static string[] ExpectedCustomers(string caseId) => PathFilterFixture.Expected(caseId).GetProperty("customerRows").EnumerateArray()
        .Select(row => string.Join(", ", row.EnumerateArray().Select(Shown)))
        .ToArray();

    /// <summary>What the file expects all customers of a case to come to, as <see cref="Totals"/> writes it.</summary>
    public static string ExpectedTotals(string caseId) => string.Join(
        ", ", PathFilterFixture.Expected(caseId).GetProperty("totals").EnumerateObject().Select(each => $"{each.Name}: {Shown(each.Value)}"));

    /// <summary>The orders, or the lines, a branch of a case opens into, by what it is opened under, as the file gives them.</summary>
    public static IReadOnlyDictionary<long, long[]> ExpectedUnder(string caseId, string branch) =>
        PathFilterFixture.Expected(caseId).GetProperty("expansions").GetProperty(branch).EnumerateObject().ToDictionary(
            each => long.Parse(each.Name, CultureInfo.InvariantCulture),
            each => each.Value.EnumerateArray().Select(line => line.GetInt64()).ToArray());
}
