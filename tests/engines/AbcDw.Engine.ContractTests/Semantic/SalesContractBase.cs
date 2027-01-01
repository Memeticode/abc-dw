using System.Globalization;
using System.Text.Json;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Semantic;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// What the contract tests over the customers, orders, lines, and products of the cases a
/// selection is routed along a path in share (<see cref="PathFilterFixture"/>): the four
/// populations defined in a database of the class's own, the tables of one test filled with
/// the rows of the file, and how a row of a page is set against a row of the file.
/// </summary>
/// <remarks>
/// The tests of a class have a database of their own, and so a layer of their own. Every test
/// finds the same definitions there, and tables of its own to read them from.
/// </remarks>
public abstract class SalesContractBase(SqlEngineFixture engine) : SemanticQueryContractBase(engine)
{
    /// <summary>The products as the class defines them: those of the fixture, unless it says otherwise.</summary>
    protected virtual Population Products => PathFilterFixture.Products;

    /// <summary>The customers as the class defines them: those of the fixture, unless it says otherwise.</summary>
    protected virtual Population Customers => PathFilterFixture.Customers;

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        if ((await Semantic.GetAsync()).Model.FindBySingular("line") is not null)
        {
            return;
        }

        // Each population is there before what names it: the customers and the orders first as they are by
        // themselves, the lines that are of orders next, and then both with what they have of what they lead to.
        await Semantic.SaveAsync(Products);
        await Semantic.SaveAsync(Customers with
        {
            EntityAttributeFields = [.. Customers.EntityAttributeFields.Where(field => field.Expression is null)],
            EntityPopulationFields = [],
            PopulationAttributeFields = [],
        });
        await Semantic.SaveAsync(PathFilterFixture.Orders with
        {
            EntityAttributeFields = [.. PathFilterFixture.Orders.EntityAttributeFields.Where(field => field.Expression is null || field.Id == "is-open")],
            EntityPopulationFields = [],
            PopulationAttributeFields = [],
        });
        await Semantic.SaveAsync(PathFilterFixture.Lines);
        await Semantic.SaveAsync(PathFilterFixture.Orders);
        await Semantic.SaveAsync(Customers);
    }

    /// <summary>The tables of one test, with the plain names a kept statement has for them.</summary>
    protected sealed record Shop(SqlObjectName Products, SqlObjectName Customers, SqlObjectName Orders, SqlObjectName Lines)
    {
        public (string Given, string Plain)[] Names =>
            [(Products.Name, "product"), (Customers.Name, "customer"), (Orders.Name, "sale"), (Lines.Name, "sale_item")];
    }

    protected static object? Value(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.Number => value.TryGetInt64(out var whole) ? (object)whole : value.GetDecimal(),
        _ => value.GetString(),
    };

    protected static decimal? Amount(JsonElement value) => value.ValueKind is JsonValueKind.Null ? null : value.GetDecimal();

    /// <summary>Makes the tables of a test, fills them with the data of the file as a case has it, lets the consumer read them, and maps the populations to them.</summary>
    /// <param name="caseId">The case whose amounts are given in place of those of the data, where it gives any.</param>
    protected async Task<Shop> SeedAsync(string caseId = "baseline")
    {
        var shop = new Shop(
            new("reference", Unique("product")), new("reference", Unique("customer")), new("reference", Unique("sale")), new("reference", Unique("sale_item")));
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{shop.Products.Name} (code varchar(10) NOT NULL PRIMARY KEY, title varchar(40))");
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{shop.Customers.Name} (customer_no int NOT NULL PRIMARY KEY, title varchar(40))");
        await Engine.RunSqlAsync(
            Controller,
            $"CREATE TABLE reference.{shop.Orders.Name} (sale_no int NOT NULL PRIMARY KEY, customer_ref int, placed date, state varchar(10), header_net decimal(12, 2))");
        await Engine.RunSqlAsync(
            Controller,
            $"CREATE TABLE reference.{shop.Lines.Name} (item_no int NOT NULL PRIMARY KEY, sale_ref int, product_ref varchar(10), net decimal(12, 2))");
        foreach (var table in new[] { shop.Products, shop.Customers, shop.Orders, shop.Lines })
        {
            await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON reference.{table.Name} TO abcdw_consumer");
        }

        await InsertAsync(
            shop.Products, ["code", "title"],
            PathFilterFixture.Data("products").Select(each => new[] { Value(each.GetProperty("code")), Value(each.GetProperty("name")) }).ToArray());
        await InsertAsync(
            shop.Customers, ["customer_no", "title"],
            PathFilterFixture.Data("customers").Select(each => new[] { Value(each.GetProperty("id")), Value(each.GetProperty("name")) }).ToArray());
        await InsertAsync(
            shop.Orders, ["sale_no", "customer_ref", "placed", "state", "header_net"],
            PathFilterFixture.Data("orders")
                .Select(each => new object?[]
                {
                    Value(each.GetProperty("id")), Value(each.GetProperty("customer")),
                    DateOnly.ParseExact(each.GetProperty("placed-on").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Value(each.GetProperty("status")), Amount(each.GetProperty("header-amount")),
                })
                .ToArray());

        var replaced = PathFilterFixture.ReplacedAmounts(caseId);
        await InsertAsync(
            shop.Lines, ["item_no", "sale_ref", "product_ref", "net"],
            PathFilterFixture.Data("lines")
                .Select(each =>
                {
                    var id = each.GetProperty("id").GetInt64();
                    return new object?[]
                    {
                        id, Value(each.GetProperty("order")), Value(each.GetProperty("product")),
                        replaced.TryGetValue(id, out var other) ? other : Amount(each.GetProperty("amount")),
                    };
                })
                .ToArray());

        await Semantic.SaveAsync(Mapped("products", shop.Products, ("code", "code"), ("name", "title")));
        await Semantic.SaveAsync(Mapped("customers", shop.Customers, ("id", "customer_no"), ("name", "title")));
        await Semantic.SaveAsync(Mapped(
            "orders", shop.Orders, ("id", "sale_no"), ("customer", "customer_ref"), ("placed-on", "placed"), ("status", "state"), ("header-amount", "header_net")));
        await Semantic.SaveAsync(Mapped("lines", shop.Lines, ("id", "item_no"), ("order", "sale_ref"), ("product", "product_ref"), ("amount", "net")));
        return shop;
    }

    /// <summary>A value as the file writes one: a whole number without a fraction, and nothing as null.</summary>
    protected static string Shown(object? value) => value switch
    {
        null => "null",
        decimal number => number.ToString("0.##########", CultureInfo.InvariantCulture),
        IFormattable other => other.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()!,
    };

    protected static string Shown(JsonElement value) => value.ValueKind is JsonValueKind.Null ? "null" : Shown(value.GetDecimal());

    /// <summary>The rows of a page, each as its values in order.</summary>
    protected static string[] Rows(QueryPage page) => page.Rows.Select(row => string.Join(", ", row.Values.Values.Select(Shown))).ToArray();

    protected static long Id(QueryPageRow row) => Convert.ToInt64(row.Values["id"], CultureInfo.InvariantCulture);
}
