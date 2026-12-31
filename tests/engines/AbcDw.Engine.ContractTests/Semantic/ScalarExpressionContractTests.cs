using AbcDw.Core.Tests.Semantic;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Numbers and conditions that are worked out from what an entity has, answered from a
/// database: customers, their sales orders, and the lines of each order, whose amounts no
/// column holds. What a line comes to is its quantity times its price, what is taken off is a
/// part of that, and what is left is the one less the other, each a field of the line that an
/// expression works out. Whether a line is discounted is a field too, and says which lines an
/// order's discounted lines are. An order has what its lines come to, and a customer what its
/// orders come to. Each is asked as a field, in a filter, as what tells rows apart, as what is
/// added up, and in a rank, and comes out the same on every engine, digit for digit. So is what
/// all the members of a population say by more than one thing they come to: what the lines
/// keep is what they come to less what is taken off, each added up first.
/// </summary>
/// <remarks>
/// <para>
/// The tables are named nothing like the populations, and their columns nothing like the
/// fields. A quantity is a whole number, a price has two decimal places and a rate five, a
/// weight is a floating-point number, and whether a line was returned is true, false, or not
/// known. A line need not name an order or a product, an order need not name a customer, and
/// several lines lack a number.
/// </para>
/// <para>
/// The tests have a database of their own, and so a layer of their own. Every test finds the
/// same definitions there, and tables of its own to read them from.
/// </para>
/// </remarks>
public abstract class ScalarExpressionContractTests(SqlEngineFixture engine) : SemanticQueryContractBase(engine)
{
    protected override string Database => nameof(ScalarExpressionContractTests);

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        await DefineAsync();
    }

    private static FieldExpression Field(params string[] path) => CallFixture.Field(path);

    private static ValueExpression Whole(string text) => CallFixture.Value(ValueKind.Integer, text);

    private static FunctionExpression Apply(string function, params Expression[] arguments) => CallFixture.Apply(function, arguments);

    private static EntityAttributeField Worked(string id, ValueKind kind, Expression expression) => new() { Id = id, Kind = kind, Expression = expression };

    private static PopulationAttributeField Said(string id, ValueKind kind, Expression expression) => new() { Id = id, Kind = kind, Expression = expression };

    // The definitions

    private static readonly Population Product = new()
    {
        SingularId = "product",
        PluralId = "products",
        EntityAttributeFields =
        [
            new() { Id = "id", Kind = ValueKind.Integer },
            new() { Id = "name", Kind = ValueKind.Text },
            new() { Id = "list-price", Kind = ValueKind.Number },
        ],
        KeyFields = ["id"],
    };

    /// <summary>The customer by itself, as it is defined before its orders are.</summary>
    private static readonly Population CustomerAlone = new()
    {
        SingularId = "customer",
        PluralId = "customers",
        EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "name", Kind = ValueKind.Text }],
        KeyFields = ["id"],
        PluralName = "Customers",
    };

    /// <summary>The order by itself, as it is defined before its lines are: it names its customer.</summary>
    private static readonly Population OrderAlone = new()
    {
        SingularId = "order",
        PluralId = "orders",
        EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "status", Kind = ValueKind.Text }],
        EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["id"],
        PluralName = "Orders",
    };

    /// <summary>
    /// The line, with what an expression works out for each: what it comes to, what is taken
    /// off it, what is left, whether it is discounted, whether anything was taken off, whether
    /// it is large and was not returned, what it would come to at the list price of its
    /// product, what a piece of it comes to, and twice its quantity. Each is said once and
    /// read by the others: what is left reads what the line comes to and what is taken off.
    /// All lines are told apart by some of these, and add others up. They also say what more
    /// than one of those sums comes to: what is kept, which part was taken off, what a line
    /// comes to on average, whether most was taken off, and how far the largest line is from
    /// the smallest. Each of those is an expression of sums, or of what else the lines say.
    /// </summary>
    private static readonly Population LineAlone = new()
    {
        SingularId = "line",
        PluralId = "lines",
        EntityAttributeFields =
        [
            new() { Id = "id", Kind = ValueKind.Integer },
            new() { Id = "quantity", Kind = ValueKind.Integer },
            new() { Id = "unit-price", Kind = ValueKind.Number },
            new() { Id = "discount-rate", Kind = ValueKind.Number },
            new() { Id = "weight", Kind = ValueKind.Number },
            new() { Id = "is-returned", Kind = ValueKind.Boolean },

            // What is left is said first, though it reads the two after it: nothing depends on the order fields are declared in.
            Worked("net-amount", ValueKind.Number, Apply("subtract", Field("gross-amount"), Field("discount-amount"))),
            Worked("discount-amount", ValueKind.Number, Apply("multiply", Field("gross-amount"), Field("discount-rate"))),
            Worked("gross-amount", ValueKind.Number, Apply("multiply", Field("quantity"), Field("unit-price"))),
            Worked("is-discounted", ValueKind.Boolean, Apply("greater-than", Field("discount-rate"), Whole("0"))),
            Worked("has-discount", ValueKind.Boolean, Apply("greater-than", Field("discount-amount"), Whole("0"))),
            Worked("is-large", ValueKind.Boolean, Apply("and", Apply("greater-than", Field("gross-amount"), Whole("100")), Apply("not", Field("is-returned")))),
            Worked("list-amount", ValueKind.Number, Apply("multiply", Field("quantity"), Field("product", "list-price"))),
            Worked("per-piece", ValueKind.Number, Apply("divide", Field("gross-amount"), Field("quantity"))),
            Worked("pieces", ValueKind.Integer, Apply("add", Field("quantity"), Field("quantity"))),
        ],
        EntityRelationFields = [new() { Id = "order", Target = "order" }, new() { Id = "product", Target = "product" }],
        KeyFields = ["id"],
        PluralName = "Lines",
        PopulationSegmentFields =
        [
            new() { Id = "is-discounted", Kind = ValueKind.Boolean, Expression = Field("is-discounted") },
            new() { Id = "is-large", Kind = ValueKind.Boolean, Expression = Field("is-large") },
            new()
            {
                Id = "is-of-a-g",
                Kind = ValueKind.Boolean,
                Expression = Apply("starts-with", Field("product", "name"), CallFixture.Value(ValueKind.Text, "g")),
            },
            new() { Id = "gross", Kind = ValueKind.Number, Expression = Field("gross-amount") },
            new() { Id = "pieces", Kind = ValueKind.Integer, Expression = Field("pieces") },
            new() { Id = "gross-half", Kind = ValueKind.Integer, Expression = Apply("ntile", Field("gross-amount"), Whole("2")) },
        ],
        PopulationAttributeFields =
        [
            new() { Id = "line-count", Kind = ValueKind.Integer, Expression = CallFixture.Members("count") },
            new() { Id = "total-gross", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", Field("gross-amount")) },
            new() { Id = "total-discount", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", Field("discount-amount")) },
            new() { Id = "total-net", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", Field("net-amount")) },
            new() { Id = "average-gross", Kind = ValueKind.Number, Expression = CallFixture.Members("average", Field("gross-amount")) },
            new() { Id = "largest-gross", Kind = ValueKind.Number, Expression = CallFixture.Members("maximum", Field("gross-amount")) },
            new() { Id = "total-pieces", Kind = ValueKind.Integer, Expression = CallFixture.Members("sum", Field("pieces")) },
            new() { Id = "total-at-list", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", Field("list-amount")) },
            new() { Id = "average-per-piece", Kind = ValueKind.Number, Expression = CallFixture.Members("average", Field("per-piece")) },

            // What is said by what else is said comes first, though it reads what follows: nothing depends on the order here either.
            Said("with-tax", ValueKind.Number, Apply("multiply", Field("kept"), CallFixture.Value(ValueKind.Number, "1.2"))),
            Said("is-mostly-discounted", ValueKind.Boolean, Apply("greater-than", Field("discount-share"), CallFixture.Value(ValueKind.Number, "0.15"))),
            Said("kept", ValueKind.Number, Apply("subtract", CallFixture.Members("sum", Field("gross-amount")), CallFixture.Members("sum", Field("discount-amount")))),
            Said("discount-share", ValueKind.Number, Apply("divide", Field("total-discount"), Field("total-gross"))),
            Said("average-line", ValueKind.Number, Apply("divide", Field("total-gross"), Field("line-count"))),
            Said("pieces-and-lines", ValueKind.Integer, Apply("add", Field("total-pieces"), Field("line-count"))),
            Said("spread", ValueKind.Number, Apply("subtract", CallFixture.Members("maximum", Field("gross-amount")), CallFixture.Members("minimum", Field("gross-amount")))),
        ],
    };

    /// <summary>
    /// What a customer asked for help with: a second thing a customer has many of, beside its
    /// orders. A ticket names its customer and the hours spent on it, and all tickets say how
    /// many there are and how many hours they took.
    /// </summary>
    private static readonly Population Ticket = new()
    {
        SingularId = "ticket",
        PluralId = "tickets",
        EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "hours", Kind = ValueKind.Number }],
        EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
        KeyFields = ["id"],
        PluralName = "Tickets",
        PopulationAttributeFields =
        [
            Said("ticket-count", ValueKind.Integer, CallFixture.Members("count")),
            Said("total-hours", ValueKind.Number, CallFixture.Members("sum", Field("hours"))),
        ],
    };

    /// <summary>
    /// The order with its lines: it leads to all of them, to the discounted ones, which the
    /// line's own field says, and to the large ones, and has of them what they come to and how
    /// many there are. What was taken off an order is what its lines come to less what is left
    /// of them, and an order is cut where that is more than nothing. An order also has what
    /// its lines keep and which part was taken off its discounted lines, each of which the
    /// lines say by more than one sum. All orders add up what each order has of its lines,
    /// and say what an order is left with on average, what was taken off in all, and which
    /// part of what the orders come to is kept.
    /// </summary>
    private static readonly Population OrderWithLines = new()
    {
        SingularId = "order",
        PluralId = "orders",
        EntityAttributeFields =
        [
            .. OrderAlone.EntityAttributeFields,
            Worked("gross", ValueKind.Number, Field("lines", "total-gross")),
            Worked("net", ValueKind.Number, Field("lines", "total-net")),
            Worked("discounted-count", ValueKind.Integer, Field("discounted-lines", "line-count")),
            Worked("large-gross", ValueKind.Number, Field("large-lines", "total-gross")),
            Worked("discount", ValueKind.Number, Apply("subtract", Field("gross"), Field("net"))),
            Worked("is-cut", ValueKind.Boolean, Apply("greater-than", Field("discount"), Whole("0"))),
            Worked("kept", ValueKind.Number, Field("lines", "kept")),
            Worked("discounted-share", ValueKind.Number, Field("discounted-lines", "discount-share")),
        ],
        EntityRelationFields = OrderAlone.EntityRelationFields,
        EntityPopulationFields =
        [
            new() { Id = "lines", Target = "lines", Relation = "order" },
            new() { Id = "discounted-lines", Target = "lines", Expression = CallFixture.Where("lines", Field("is-discounted")) },
            new() { Id = "large-lines", Target = "lines", Expression = CallFixture.Where("lines", Apply("greater-than", Field("gross-amount"), Whole("100"))) },
        ],
        KeyFields = ["id"],
        PluralName = "Orders",
        PopulationAttributeFields =
        [
            new() { Id = "order-count", Kind = ValueKind.Integer, Expression = CallFixture.Members("count") },
            new() { Id = "total-gross", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", Field("gross")) },
            new() { Id = "total-net", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", Field("net")) },
            Said("average-net", ValueKind.Number, Apply("divide", Field("total-net"), Field("order-count"))),
            Said("taken-off", ValueKind.Number, Apply("subtract", Field("total-gross"), Field("total-net"))),
            Said("total-kept", ValueKind.Number, CallFixture.Members("sum", Field("kept"))),
            Said("kept-share", ValueKind.Number, Apply("divide", Field("total-kept"), Field("total-gross"))),
        ],
    };

    /// <summary>
    /// The customer with its orders: all of them, and the cut ones, which the order's own
    /// field says. It has what its orders come to, what is left of that, how many there are,
    /// what was taken off, and what an order of it comes to on average. It also has what its
    /// orders say by more than one sum, and its tickets: what is left of its orders for each
    /// hour spent on its tickets sets two things it has many of beside each other. All
    /// customers add up what each has of its orders, and of its tickets.
    /// </summary>
    private static readonly Population Customer = new()
    {
        SingularId = "customer",
        PluralId = "customers",
        EntityAttributeFields =
        [
            .. CustomerAlone.EntityAttributeFields,
            Worked("gross", ValueKind.Number, Field("orders", "total-gross")),
            Worked("net", ValueKind.Number, Field("orders", "total-net")),
            Worked("order-count", ValueKind.Integer, Field("orders", "order-count")),
            Worked("cut-count", ValueKind.Integer, Field("cut-orders", "order-count")),
            Worked("cut-net", ValueKind.Number, Field("cut-orders", "total-net")),
            Worked("discount", ValueKind.Number, Apply("subtract", Field("gross"), Field("net"))),
            Worked("average-order", ValueKind.Number, Apply("divide", Field("net"), Field("order-count"))),
            Worked("taken-off", ValueKind.Number, Field("orders", "taken-off")),
            Worked("mean-net", ValueKind.Number, Field("orders", "average-net")),
            Worked("kept-share", ValueKind.Number, Field("orders", "kept-share")),
            Worked("net-an-hour", ValueKind.Number, Apply("divide", Field("net"), Field("tickets", "total-hours"))),
            Worked("orders-and-tickets", ValueKind.Integer, Apply("add", Field("order-count"), Field("tickets", "ticket-count"))),
            Worked("is-cut-much", ValueKind.Boolean, Apply("greater-than", Field("taken-off"), Whole("10"))),
        ],
        EntityPopulationFields =
        [
            new() { Id = "orders", Target = "orders", Relation = "customer" },
            new() { Id = "cut-orders", Target = "orders", Expression = CallFixture.Where("orders", Field("is-cut")) },
            new() { Id = "tickets", Target = "tickets", Relation = "customer" },
        ],
        KeyFields = ["id"],
        PluralName = "Customers",
        PopulationSegmentFields = [new() { Id = "is-cut-much", Kind = ValueKind.Boolean, Expression = Field("is-cut-much") }],
        PopulationAttributeFields =
        [
            new() { Id = "customer-count", Kind = ValueKind.Integer, Expression = CallFixture.Members("count") },
            new() { Id = "total-net", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", Field("net")) },
            new() { Id = "total-discount", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", Field("discount")) },
            Said("overall-net-an-hour", ValueKind.Number, Apply("divide", Field("total-net"), CallFixture.Members("sum", Field("tickets", "total-hours")))),
            Said("orders-a-customer", ValueKind.Number, Apply("divide", CallFixture.Members("sum", Field("order-count")), Field("customer-count"))),
        ],
    };

    /// <summary>The order as it is meant: with its lines, and with what it reads of its customer, how many orders that customer has and its own part of what they come to.</summary>
    private static readonly Population Order = OrderWithLines with
    {
        EntityAttributeFields =
        [
            .. OrderWithLines.EntityAttributeFields,
            Worked("siblings", ValueKind.Integer, Field("customer", "order-count")),
            Worked("share-of-customer", ValueKind.Number, Apply("divide", Field("net"), Field("customer", "net"))),
        ],
    };

    /// <summary>The line as it is meant: with what it reads of its order, what is left of the order and its own part of that.</summary>
    private static readonly Population Line = LineAlone with
    {
        EntityAttributeFields =
        [
            .. LineAlone.EntityAttributeFields,
            Worked("order-net", ValueKind.Number, Field("order", "net")),
            Worked("share-of-order", ValueKind.Number, Apply("divide", Field("net-amount"), Field("order", "net"))),
        ],
    };

    /// <summary>
    /// Puts the definitions back as they are meant. Each level reads the one below and the one
    /// above: a line what is left of its order, and an order what its lines come to. So the
    /// first time each is defined without what it reads of the others, and then in an order
    /// in which everything a definition names is there already.
    /// </summary>
    private async Task DefineAsync()
    {
        if ((await Semantic.GetAsync()).Model.FindBySingular("line") is null)
        {
            await Semantic.SaveAsync(CustomerAlone);
            await Semantic.SaveAsync(OrderAlone);
            await Semantic.SaveAsync(Product);
            await Semantic.SaveAsync(LineAlone);
        }

        await Semantic.SaveAsync(Product);
        await Semantic.SaveAsync(Ticket);
        await Semantic.SaveAsync(OrderWithLines);
        await Semantic.SaveAsync(Customer);
        await Semantic.SaveAsync(Order);
        await Semantic.SaveAsync(Line);
    }

    // The data

    /// <summary>The tables of one test, with the plain names a kept statement has for them.</summary>
    private sealed record Shop(SqlObjectName Customers, SqlObjectName Products, SqlObjectName Orders, SqlObjectName Lines, SqlObjectName Tickets)
    {
        public (string Given, string Plain)[] Names =>
            [(Customers.Name, "account"), (Products.Name, "goods"), (Orders.Name, "deal"), (Lines.Name, "part"), (Tickets.Name, "call")];
    }

    /// <summary>
    /// Makes the tables of a test, fills them, lets the consumer read them, and maps the
    /// populations to them.
    /// </summary>
    /// <remarks>
    /// Three customers, of which one has no order. Four orders, of which one names no customer
    /// and has no line. Eight lines: one has no order, one no product, one a product with no
    /// list price, one no quantity, one a quantity of zero, one no rate, and two do not say
    /// whether they were returned. Six tickets: three of the first customer, none of the
    /// second, two of the third, of which one says no hours, and one of nobody.
    /// </remarks>
    private async Task<Shop> SeedAsync()
    {
        var shop = new Shop(
            new("reference", Unique("account")), new("reference", Unique("goods")), new("reference", Unique("deal")), new("reference", Unique("part")),
            new("reference", Unique("call")));
        var back = Controller.Dialect.ColumnSql(new SqlColumn { Name = new("back"), DataKind = SqlDataKind.Boolean }, isKey: false, isIndexed: false);
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{shop.Customers.Name} (account_no int NOT NULL PRIMARY KEY, title varchar(40))");
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{shop.Products.Name} (goods_no int NOT NULL PRIMARY KEY, title varchar(40), list decimal(12, 4))");
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{shop.Orders.Name} (deal_no int NOT NULL PRIMARY KEY, state varchar(10), account_ref int)");
        await Engine.RunSqlAsync(
            Controller,
            $"CREATE TABLE reference.{shop.Lines.Name} (part_no int NOT NULL PRIMARY KEY, deal_ref int, goods_ref int, units int, " +
            $"each decimal(12, 2), cut decimal(6, 5), mass float, {back})");
        await Engine.RunSqlAsync(Controller, $"CREATE TABLE reference.{shop.Tickets.Name} (call_no int NOT NULL PRIMARY KEY, account_ref int, spent decimal(6, 2))");
        foreach (var table in new[] { shop.Customers, shop.Products, shop.Orders, shop.Lines, shop.Tickets })
        {
            await Engine.RunSqlAsync(Controller, $"GRANT SELECT ON reference.{table.Name} TO abcdw_consumer");
        }

        await InsertAsync(shop.Customers, ["account_no", "title"], [1, "Ada"], [2, "Grace"], [3, "Edsger"]);
        await InsertAsync(shop.Products, ["goods_no", "title", "list"], [1, "Widget", 2.5m], [2, "Gadget", 10m], [3, "Gizmo", null]);
        await InsertAsync(shop.Orders, ["deal_no", "state", "account_ref"], [1, "open", 1], [2, "shipped", 1], [3, "open", 2], [4, "open", null]);
        await InsertAsync(
            shop.Lines,
            ["part_no", "deal_ref", "goods_ref", "units", "each", "cut", "mass", "back"],
            [1, 1, 1, 3, 19.99m, 0.1m, 1.5, false],         // comes to 59.97, less 5.997
            [2, 1, 2, 1, 250.00m, 0m, 0.25, false],         // 250, with nothing off
            [3, 2, 1, 10, 12.50m, 0.33333m, 2.0, true],     // 125, less 41.66625, returned
            [4, 2, null, 2, 0.05m, 0.12345m, null, null],   // 0.10, less 0.012345: no product, no weight, not known whether returned
            [5, 3, 3, 0, 99.99m, null, 4.5, false],         // none of them, at no rate
            [6, null, 2, 7, 33.33m, 0.5m, 0.1, false],      // 233.31, less half: of no order
            [7, 3, 2, null, 5.00m, 0.2m, 1.0, true],        // no quantity
            [8, 3, 1, 50, 4.00m, 0m, 1.0, null]);           // 200, not known whether returned
        await InsertAsync(
            shop.Tickets, ["call_no", "account_ref", "spent"], [1, 1, 2.5m], [2, 1, 1.5m], [3, 1, 4m], [4, 3, 1m], [5, null, 9m], [6, 3, null]);

        await Semantic.SaveAsync(Mapped("customers", shop.Customers, ("id", "account_no"), ("name", "title")));
        await Semantic.SaveAsync(Mapped("products", shop.Products, ("id", "goods_no"), ("name", "title"), ("list-price", "list")));
        await Semantic.SaveAsync(Mapped("orders", shop.Orders, ("id", "deal_no"), ("status", "state"), ("customer", "account_ref")));
        await Semantic.SaveAsync(Mapped(
            "lines", shop.Lines,
            ("id", "part_no"), ("order", "deal_ref"), ("product", "goods_ref"), ("quantity", "units"), ("unit-price", "each"),
            ("discount-rate", "cut"), ("weight", "mass"), ("is-returned", "back")));
        await Semantic.SaveAsync(Mapped("tickets", shop.Tickets, ("id", "call_no"), ("hours", "spent"), ("customer", "account_ref")));
        return shop;
    }

    /// <summary>A query of the members of a population, each a row, with the fields given by their paths, each under its path with a hyphen for a dot.</summary>
    private static string Members(string population, string[] fields, string rest = "") =>
        $$"""
        {
          "root": {
            "id": "{{population}}", "kind": "members", "source": { "population": "{{population}}" },
            "fields": [{{string.Join(", ", fields.Select(field => $$"""{ "id": "{{field.Replace('.', '-')}}", "path": "{{field}}" }"""))}}]{{rest}}
          }
        }
        """;

    private static string Filter(string condition) => $""", "filter": {System.Text.Json.JsonSerializer.Serialize(condition)}""";

    /// <summary>The lines a condition lets in, by their numbers.</summary>
    private async Task<object?[]> LinesWhereAsync(string condition)
    {
        var page = await PageAsync(Members("lines", ["id"], Filter(condition)));
        Assert.True(page.IsRead, page.Failure?.Message);
        return Of(page, "id");
    }

    /// <summary>All lines told apart by one segment, each row with how many lines it has and what they come to, opening into its lines.</summary>
    private static string LinesBy(string segment, string rest = "") =>
        $$"""
        {
          "root": {
            "id": "rows", "kind": "aggregate", "source": { "population": "lines" },
            "segments": [{ "id": "value", "segment": "{{segment}}" }],
            "attributes": [{ "id": "lines", "attribute": "line-count" }, { "id": "gross", "attribute": "total-gross" }],
            "children": [{ "scope": "parentMembers", "node": {
              "id": "lines", "kind": "members", "source": { "population": "lines" }, "fields": [{ "id": "id", "path": "id" }] } }]{{rest}}
          }
        }
        """;

    /// <summary>What all lines say of themselves, in one row.</summary>
    private const string AllLines =
        """
        {
          "root": {
            "id": "all", "kind": "aggregate", "source": { "population": "lines" },
            "attributes": [
              { "id": "lines", "attribute": "line-count" }, { "id": "gross", "attribute": "total-gross" },
              { "id": "discount", "attribute": "total-discount" }, { "id": "net", "attribute": "total-net" },
              { "id": "average", "attribute": "average-gross" }, { "id": "largest", "attribute": "largest-gross" },
              { "id": "pieces", "attribute": "total-pieces" }, { "id": "at-list", "attribute": "total-at-list" },
              { "id": "per-piece", "attribute": "average-per-piece" }
            ]
          }
        }
        """;

    /// <summary>The orders, each with what its lines come to, what is left of that, and what its discounted and its large lines are.</summary>
    private const string OrdersWithTheirLines =
        """
        {
          "root": {
            "id": "orders", "kind": "members", "source": { "population": "orders" },
            "fields": [
              { "id": "id", "path": "id" }, { "id": "gross", "path": "gross" }, { "id": "net", "path": "net" },
              { "id": "discounted", "path": "discounted-count" }, { "id": "large", "path": "large-gross" }
            ]
          }
        }
        """;

    private static string? Written(object? number) => number switch
    {
        null => null,
        decimal exact => exact.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => Convert.ToString(number, System.Globalization.CultureInfo.InvariantCulture),
    };

    // Numbers that are worked out

    [Fact]
    public async Task ANumberWorkedOutFromTheFieldsOfAMemberIsAskedInAFilterAndAddedUpOverTheMembers()
    {
        var shop = await SeedAsync();

        // What a line comes to is asked as it stands, and so is what is left of it, which is one calculation in another.
        Assert.Equal(new object?[] { 2L, 3L, 6L, 8L }, await LinesWhereAsync("greater-than(multiply(quantity, unit-price), 100)"));
        Assert.Equal(
            new object?[] { 2L, 6L, 8L },
            await LinesWhereAsync("greater-than(subtract(multiply(quantity, unit-price), multiply(quantity, unit-price, discount-rate)), 100)"));

        // One side of a comparison can be of another entity the member leads to: the lines sold above their list price.
        Assert.Equal(new object?[] { 1L, 2L, 3L, 6L, 8L }, await LinesWhereAsync("greater-than(unit-price, product.list-price)"));
        Assert.Equal(new object?[] { 1L, 2L, 3L, 6L }, await LinesWhereAsync("greater-than(subtract(unit-price, product.list-price), add(product.list-price, 5))"));

        // What all lines say of themselves is what is worked out for each line, made one of. A line with nothing in
        // one of its numbers has nothing to add, and is not taken for a line of zero.
        var all = await PageAsync(AllLines);
        Assert.True(all.IsRead, all.Failure?.Message);
        Assert.Equal(
            ["8", "868.3800000000", "164.3305950000", "704.0494050000", "124.0542857143", "250.0000000000", "146", "237.5000000000", "53.3116666667"],
            Assert.Single(all.Rows).Values.Values.Select(Written));
        Assert.Equal(
            [ValueKind.Integer, ValueKind.Number, ValueKind.Number, ValueKind.Number, ValueKind.Number, ValueKind.Number, ValueKind.Integer, ValueKind.Number, ValueKind.Number],
            all.Columns.Select(column => column.Kind));

        // Narrowed by a calculation, they are those of the members it lets in.
        var large = await PageAsync(AllLines.Replace("\"attributes\"", "\"filter\": \"greater-than(multiply(quantity, unit-price), 100)\", \"attributes\""));
        Assert.True(large.IsRead, large.Failure?.Message);
        Assert.Equal<object?[]>([[4L, 808.31m, 158.32125m, 649.98875m]], Shown(large, "lines", "gross", "discount", "net"));

        // What all lines add up is said through fields of the line that are worked out, one from another. The
        // statement is the one the same expressions written out in each place give: a field is no more than its expression.
        AssertStatement("lines-worked-out", await StatementAsync(shop.Names, AllLines, null, null));
    }

    [Fact]
    public async Task ANumberWithNothingInItIsNothingAndADivisionByZeroIsNothing()
    {
        await SeedAsync();

        // A line with no quantity comes to nothing, which is no amount: it is neither over a hundred nor under it.
        Assert.Equal(new object?[] { 1L, 4L, 5L }, await LinesWhereAsync("less-than(multiply(quantity, unit-price), 100)"));
        Assert.Equal(new object?[] { 7L }, await LinesWhereAsync("is-empty(multiply(quantity, unit-price))"));

        // So does one that leads to no product, or to a product with no list price.
        Assert.Equal(new object?[] { 4L, 5L, 7L }, await LinesWhereAsync("is-empty(multiply(quantity, product.list-price))"));

        // Dividing by zero gives nothing and stops no page: the price of a piece of a line of none.
        Assert.Equal(new object?[] { 5L, 7L }, await LinesWhereAsync("is-empty(divide(multiply(quantity, unit-price), quantity))"));
        Assert.Equal(new object?[] { 1L, 2L, 3L, 6L }, await LinesWhereAsync("greater-than(divide(multiply(quantity, unit-price), quantity), 5)"));

        // What has nothing is left out of what is added up, and of what an average is taken over.
        var all = Assert.Single((await PageAsync(AllLines)).Rows).Values;
        Assert.Equal(("164.3305950000", "53.3116666667"), (Written(all["discount"]), Written(all["per-piece"])));
    }

    [Fact]
    public async Task WholeNumbersStayWholeAndADivisionOrADecimalMakesADecimal()
    {
        await SeedAsync();

        // Whole numbers added or multiplied are whole, and are compared as such.
        Assert.Equal(new object?[] { 1L }, await LinesWhereAsync("equals(multiply(quantity, 2), 6)"));
        Assert.Equal(new object?[] { 3L, 6L, 8L }, await LinesWhereAsync("greater-than(subtract(add(quantity, quantity), 1), 5)"));

        // With a number that has a fraction, what comes of it has one.
        Assert.Equal(new object?[] { 1L }, await LinesWhereAsync("equals(multiply(quantity, 1.5), 4.5)"));

        // A division of whole numbers is no whole number: a third is a third, to ten places, and three quarters are more than 0.7.
        Assert.Equal(new object?[] { 2L }, await LinesWhereAsync("equals(divide(quantity, 3), 0.3333333333)"));
        Assert.Equal(new object?[] { 1L, 3L, 6L, 8L }, await LinesWhereAsync("greater-than(divide(quantity, 4), 0.7)"));

        // A whole number is set beside a number with a fraction, and beside a floating-point number.
        Assert.Equal(new object?[] { 1L, 2L, 3L, 5L, 6L }, await LinesWhereAsync("less-than(quantity, unit-price)"));
        Assert.Equal(new object?[] { 1L, 3L, 8L }, await LinesWhereAsync("greater-than(multiply(weight, quantity), 4)"));

        // Told apart by twice their quantity, the rows are whole numbers, the line with no quantity in a row of its own.
        var pieces = await PageAsync(LinesBy("pieces"));
        Assert.True(pieces.IsRead, pieces.Failure?.Message);
        Assert.Equal(new object?[] { 0L, 2L, 4L, 6L, 14L, 20L, 100L, null }, Of(pieces, "value"));
        Assert.Equal(ValueKind.Integer, pieces.Columns[0].Kind);
        Assert.Equal("146", Written(Assert.Single((await PageAsync(AllLines)).Rows).Values["pieces"]));
    }

    // Conditions

    [Fact]
    public async Task AConditionTellsTheMembersApartByWhetherItHoldsAndARowOpensIntoThoseItIsSoFor()
    {
        var shop = await SeedAsync();

        // Whether a line is discounted: the lines it is not so for, those it is so for, and the line with no rate,
        // for which it cannot be told, in a row of its own, which comes last.
        var discounted = await PageAsync(LinesBy("is-discounted"));
        Assert.True(discounted.IsRead, discounted.Failure?.Message);
        Assert.Equal<object?[]>([[false, 2L, 450m], [true, 5L, 418.38m], [null, 1L, 0m]], Shown(discounted, "value", "lines", "gross"));
        Assert.Equal(ValueKind.Boolean, discounted.Columns[0].Kind);
        Assert.Equal(new object?[] { false, true, null }, discounted.Rows.Select(row => row.Identity["is-discounted"]));

        // A row is opened by what tells it apart, true, false, or nothing, and holds the lines it is so for.
        Assert.Equal(new object?[] { 2L, 8L }, Of(await OpenAsync(LinesBy("is-discounted"), "lines", [RowAt(discounted, 0)]), "id"));
        Assert.Equal(new object?[] { 1L, 3L, 4L, 6L, 7L }, Of(await OpenAsync(LinesBy("is-discounted"), "lines", [RowAt(discounted, 1)]), "id"));
        Assert.Equal(new object?[] { 5L }, Of(await OpenAsync(LinesBy("is-discounted"), "lines", [RowAt(discounted, 2)]), "id"));

        // A condition made of others is nothing only where neither side settles it. A line that was returned is not
        // large whatever it comes to, and one that comes to little is not large whether or not it was returned.
        var large = await PageAsync(LinesBy("is-large"));
        Assert.True(large.IsRead, large.Failure?.Message);
        Assert.Equal<object?[]>([[false, 5L, 185.07m], [true, 2L, 483.31m], [null, 1L, 200m]], Shown(large, "value", "lines", "gross"));
        Assert.Equal(new object?[] { 8L }, Of(await OpenAsync(LinesBy("is-large"), "lines", [RowAt(large, 2)]), "id"));

        // A search of a text is a condition too, here of the name of the product a line leads to, whatever its
        // capitals: the lines of a Gadget or a Gizmo, those of a Widget, and the line of no product.
        var ofAG = await PageAsync(LinesBy("is-of-a-g"));
        Assert.True(ofAG.IsRead, ofAG.Failure?.Message);
        Assert.Equal<object?[]>([[false, 3L], [true, 4L], [null, 1L]], Shown(ofAG, "value", "lines"));
        Assert.Equal(new object?[] { 2L, 5L, 6L, 7L }, Of(await OpenAsync(LinesBy("is-of-a-g"), "lines", [RowAt(ofAG, 1)]), "id"));
        Assert.Equal(new object?[] { 4L }, Of(await OpenAsync(LinesBy("is-of-a-g"), "lines", [RowAt(ofAG, 2)]), "id"));

        // The rows are ordered by it as by anything a row shows, those it cannot be told for last either way.
        var trueFirst = await PageAsync(LinesBy("is-discounted", rest: """, "sorts": [{ "output": "value", "direction": "descending" }]"""));
        Assert.Equal(new object?[] { true, false, null }, Of(trueFirst, "value"));

        AssertStatement("lines-by-discounted", await StatementAsync(shop.Names, LinesBy("is-discounted"), null, null));
        AssertStatement(
            "lines-under-discounted", await StatementAsync(shop.Names, LinesBy("is-discounted"), null, "lines", RowAt(discounted, 1)));
    }

    [Fact]
    public async Task AFilterLetsInTheMembersItsConditionHoldsForAndNoneItCannotBeToldFor()
    {
        await SeedAsync();

        // A field that is true or false is a condition as it stands. The two lines that do not say are in neither.
        Assert.Equal(new object?[] { 3L, 7L }, await LinesWhereAsync("is-returned"));
        Assert.Equal(new object?[] { 1L, 2L, 5L, 6L }, await LinesWhereAsync("not(is-returned)"));
        Assert.Equal(new object?[] { 1L, 2L, 5L, 6L }, await LinesWhereAsync("equals(is-returned, false)"));
        Assert.Equal(new object?[] { 4L, 8L }, await LinesWhereAsync("is-empty(is-returned)"));

        // Either of two: one that holds settles it, whatever cannot be told of the other.
        Assert.Equal(new object?[] { 3L, 6L, 7L }, await LinesWhereAsync("or(is-returned, greater-than(discount-rate, 0.4))"));

        // Both of two, one of them a calculation, and a condition set beside another as a value.
        Assert.Equal(new object?[] { 2L, 6L }, await LinesWhereAsync("and(not(is-returned), greater-than(multiply(quantity, unit-price), 100))"));
        Assert.Equal(new object?[] { 1L, 3L, 5L }, await LinesWhereAsync("equals(is-returned, greater-than(multiply(quantity, unit-price), 100))"));

        // The same condition narrows what a row counts: of all lines, those that were not returned, and their part.
        var counted = await PageAsync(
            """
            {
              "root": {
                "id": "all", "kind": "aggregate", "source": { "population": "lines" },
                "attributes": [{ "id": "lines", "attribute": "line-count" }],
                "calculations": [
                  { "id": "kept", "measure": { "attribute": "line-count", "filter": "not(is-returned)" } },
                  { "id": "kept-gross", "measure": { "attribute": "total-gross", "filter": "and(not(is-returned), greater-than(multiply(quantity, unit-price), 100))" } },
                  { "id": "discounted-net", "measure": { "attribute": "total-net", "filter": "is-discounted" } },
                  { "id": "kept-part", "divide": [{ "attribute": "line-count", "filter": "not(is-returned)" }, { "attribute": "line-count" }] }
                ]
              }
            }
            """);
        Assert.True(counted.IsRead, counted.Failure?.Message);
        Assert.Equal<object?[]>([[8L, 4L, 483.31m, 254.049405m, 0.5m]], Shown(counted, "lines", "kept", "kept-gross", "discounted-net", "kept-part"));
    }

    // What a row has of the members it leads to

    [Fact]
    public async Task WhatARowHasOfItsMembersIsWorkedOutForEachMemberAndItsFilterCanBeACalculation()
    {
        var shop = await SeedAsync();

        // What the lines of an order come to, what is left of that, how many of them are discounted, and what the
        // large ones come to. An order with no line has nothing but a count of none, and the line of no order is nobody's.
        var orders = await PageAsync(OrdersWithTheirLines);
        Assert.True(orders.IsRead, orders.Failure?.Message);
        Assert.Equal<object?[]>(
            [
                [1L, 309.97m, 303.973m, 1L, 250m],
                [2L, 125.10m, 83.421405m, 2L, 125m],
                [3L, 200m, 200m, 1L, 200m],
                [4L, null, null, 0L, null],
            ],
            Shown(orders, "id", "gross", "net", "discounted", "large"));
        Assert.Equal(["309.9700000000", "303.9730000000"], new[] { Written(orders.Rows[0].Values["gross"]), Written(orders.Rows[0].Values["net"]) });

        // It is a value of the order: asked in a condition, also in a calculation of two such values, and ordered by.
        var cut = await PageAsync(OrdersWithTheirLines.Replace(
            "\"fields\"", "\"filter\": \"greater-than(subtract(gross, net), 5)\", \"sorts\": [{ \"output\": \"net\", \"direction\": \"descending\" }], \"fields\""));
        Assert.True(cut.IsRead, cut.Failure?.Message);
        Assert.Equal(new object?[] { 1L, 2L }, Of(cut, "id"));

        // Added up again over the orders, it is what the lines that have an order come to.
        var all = await PageAsync(
            """
            {
              "root": {
                "id": "all", "kind": "aggregate", "source": { "population": "orders" },
                "attributes": [{ "id": "orders", "attribute": "order-count" }, { "id": "gross", "attribute": "total-gross" }, { "id": "net", "attribute": "total-net" }]
              }
            }
            """);
        Assert.True(all.IsRead, all.Failure?.Message);
        Assert.Equal<object?[]>([[4L, 635.07m, 587.394405m]], Shown(all, "orders", "gross", "net"));

        // Which lines the discounted ones are is said by a field of the line, and the statement asks what that field says.
        AssertStatement("orders-with-their-lines", await StatementAsync(shop.Names, OrdersWithTheirLines, null, null));
    }

    // Ranks, and the order of rows

    [Fact]
    public async Task TheMembersAreRankedAndToldApartByWhatIsWorkedOutForEach()
    {
        await SeedAsync();

        // By the half what a line comes to falls in: seven lines come to something, four in the lower half and three
        // in the upper, and the line that comes to nothing has no rank.
        var halves = await PageAsync(LinesBy("gross-half"));
        Assert.True(halves.IsRead, halves.Failure?.Message);
        Assert.Equal<object?[]>([[1L, 4L, 185.07m], [2L, 3L, 683.31m], [null, 1L, null]], Shown(halves, "value", "lines", "gross"));
        Assert.Equal(new object?[] { 1L, 3L, 4L, 5L }, Of(await OpenAsync(LinesBy("gross-half"), "lines", [RowAt(halves, 0)]), "id"));
        Assert.Equal(new object?[] { 2L, 6L, 8L }, Of(await OpenAsync(LinesBy("gross-half"), "lines", [RowAt(halves, 1)]), "id"));

        // By what a line comes to itself, the largest first, the line that comes to nothing last. Each row is told by
        // its amount, to the digit, and opens into its line.
        var byGross = await PageAsync(LinesBy("gross", rest: """, "sorts": [{ "output": "value", "direction": "descending" }]"""));
        Assert.True(byGross.IsRead, byGross.Failure?.Message);
        Assert.Equal(
            ["250.0000000000", "233.3100000000", "200.0000000000", "125.0000000000", "59.9700000000", "0.1000000000", "0.0000000000", null],
            Of(byGross, "value").Select(Written));
        Assert.Equal(ValueKind.Number, byGross.Columns[0].Kind);
        Assert.Equal(new object?[] { 6L }, Of(await OpenAsync(LinesBy("gross"), "lines", [RowAt(byGross, 1)]), "id"));
        Assert.Equal(new object?[] { 7L }, Of(await OpenAsync(LinesBy("gross"), "lines", [RowAt(byGross, 7)]), "id"));
    }

    // Fields an expression works out

    /// <summary>The lines, each with what is worked out for it, the largest of what is left first.</summary>
    private static readonly string LineAmounts = Members(
        "lines",
        ["id", "gross-amount", "discount-amount", "net-amount", "is-discounted", "has-discount", "is-large", "list-amount", "per-piece", "pieces"],
        """, "sorts": [{ "output": "net-amount", "direction": "descending" }]""");

    [Fact]
    public async Task AFieldAnExpressionWorksOutIsShownOrderedByAndNarrowedByAsAFieldReadFromAColumnIs()
    {
        var shop = await SeedAsync();

        // Each line with what it comes to, what is taken off, what is left, and what is said of it by a condition:
        // true, false, or nothing where it cannot be told. Nothing of this is in a column. The lines are in the order
        // of what is left, the largest first, and those with nothing left to tell come last.
        var lines = await PageAsync(LineAmounts);
        Assert.True(lines.IsRead, lines.Failure?.Message);
        Assert.Equal<object?[]>(
            [
                [2L, 250m, 0m, 250m, false, false, true, 10m, 250m, 2L],
                [8L, 200m, 0m, 200m, false, false, null, 125m, 4m, 100L],
                [6L, 233.31m, 116.655m, 116.655m, true, true, true, 70m, 33.33m, 14L],
                [3L, 125m, 41.66625m, 83.33375m, true, true, false, 25m, 12.5m, 20L],
                [1L, 59.97m, 5.997m, 53.973m, true, true, false, 7.5m, 19.99m, 6L],
                [4L, 0.10m, 0.012345m, 0.087655m, true, true, false, null, 0.05m, 4L],
                [5L, 0m, null, null, null, null, false, null, null, 0L],
                [7L, null, null, null, true, null, false, null, null, null],
            ],
            lines.Rows.Select(row => row.Values.Values.ToArray()));
        Assert.Equal(
            [
                ValueKind.Integer, ValueKind.Number, ValueKind.Number, ValueKind.Number, ValueKind.Boolean, ValueKind.Boolean, ValueKind.Boolean,
                ValueKind.Number, ValueKind.Number, ValueKind.Integer,
            ],
            lines.Columns.Select(column => column.Kind));

        // A decimal that is worked out has ten places on either engine, and a whole number none.
        Assert.Equal(
            ["233.3100000000", "116.6550000000", "116.6550000000", "70.0000000000", "33.3300000000", "14"],
            new[] { "gross-amount", "discount-amount", "net-amount", "list-amount", "per-piece", "pieces" }.Select(field => Written(lines.Rows[2].Values[field])));

        // A field that says a condition is a condition wherever one is asked, alone or with others. One made of
        // other such fields reads them in turn: nothing depends on the order they are declared in, or on being shown.
        Assert.Equal(new object?[] { 1L, 3L, 4L, 6L, 7L }, await LinesWhereAsync("is-discounted"));
        Assert.Equal(new object?[] { 1L, 3L, 4L, 6L }, await LinesWhereAsync("has-discount"));
        Assert.Equal(new object?[] { 1L, 3L, 4L, 5L, 7L }, await LinesWhereAsync("not(is-large)"));
        Assert.Equal(new object?[] { 2L, 6L, 8L }, await LinesWhereAsync("greater-than(net-amount, 100)"));
        Assert.Equal(new object?[] { 1L, 3L, 4L }, await LinesWhereAsync("and(is-discounted, less-than(net-amount, 100))"));
        Assert.Equal(new object?[] { 2L, 8L }, await LinesWhereAsync("equals(net-amount, gross-amount)"));

        AssertStatement("line-amounts", await StatementAsync(shop.Names, LineAmounts, null, null));
    }

    /// <summary>The orders, each with what it has of its lines and of its customer.</summary>
    private static readonly string OrdersBesideTheirCustomer = Members("orders", ["id", "discount", "is-cut", "siblings", "share-of-customer"]);

    [Fact]
    public async Task WhatIsWorkedOutIsReadThroughAFieldThatLeadsToAnEntityAndFromWhatThatEntityHasOfItsMembers()
    {
        var shop = await SeedAsync();

        // A line reads what is left of its order, which the order has of all its lines, and its own part of that. The
        // line of no order has nothing of an order, and a line with nothing left has no part.
        var lines = await PageAsync(Members("lines", ["id", "order-net", "share-of-order", "order.is-cut", "order.discount"]));
        Assert.True(lines.IsRead, lines.Failure?.Message);
        Assert.Equal<object?[]>(
            [
                [1L, 303.973m, 0.1775585332m, true, 5.997m],
                [2L, 303.973m, 0.8224414668m, true, 5.997m],
                [3L, 83.421405m, 0.9989492505m, true, 41.678595m],
                [4L, 83.421405m, 0.0010507495m, true, 41.678595m],
                [5L, 200m, null, false, 0m],
                [6L, null, null, null, null],
                [7L, 200m, null, false, 0m],
                [8L, 200m, 1m, false, 0m],
            ],
            lines.Rows.Select(row => row.Values.Values.ToArray()));

        // An order reads what its customer has of its orders: how many there are, and its own part of what is left of
        // them. An order of nobody has nothing there, also for the count, and so has an order of a customer that is
        // not among the customers: there is nobody to have had no order.
        await InsertAsync(shop.Orders, ["deal_no", "state", "account_ref"], [5, "open", 99]);
        var orders = await PageAsync(OrdersBesideTheirCustomer);
        Assert.True(orders.IsRead, orders.Failure?.Message);
        Assert.Equal<object?[]>(
            [
                [1L, 5.997m, true, 2L, 0.7846602741m],
                [2L, 41.678595m, true, 2L, 0.2153397259m],
                [3L, 0m, false, 1L, 1m],
                [4L, null, null, null, null],
                [5L, null, null, null, null],
            ],
            orders.Rows.Select(row => row.Values.Values.ToArray()));

        // What an order has of its customer narrows and orders the orders as any field does.
        var shared = await PageAsync(Members(
            "orders", ["id"], Filter("and(greater-than(siblings, 1), is-cut)") + """, "sorts": [{ "output": "id", "direction": "descending" }]"""));
        Assert.True(shared.IsRead, shared.Failure?.Message);
        Assert.Equal(new object?[] { 2L, 1L }, Of(shared, "id"));

        AssertStatement("orders-beside-their-customer", await StatementAsync(shop.Names, OrdersBesideTheirCustomer, null, null));
    }

    /// <summary>The customers, each with what its orders come to, level upon level.</summary>
    private static readonly string CustomersWithTheirOrders = Members(
        "customers", ["name", "gross", "net", "discount", "order-count", "cut-count", "cut-net", "average-order"]);

    [Fact]
    public async Task AConditionThatIsWorkedOutSaysWhichMembersAFieldLeadsToAndEachLevelIsMadeOneOfAtItsOwnGrain()
    {
        var shop = await SeedAsync();

        // A customer has what its orders come to, which each order has of its lines, which is worked out for each
        // line. Its cut orders are those something was taken off, which the order says by a field of its own that
        // reads its lines. A customer with no order has none of them, and nothing for what they come to.
        var customers = await PageAsync(CustomersWithTheirOrders);
        Assert.True(customers.IsRead, customers.Failure?.Message);
        Assert.Equal<object?[]>(
            [
                ["Ada", 435.07m, 387.394405m, 47.675595m, 2L, 2L, 387.394405m, 193.6972025m],
                ["Grace", 200m, 200m, 0m, 1L, 0L, null, 200m],
                ["Edsger", null, null, null, 0L, 0L, null, null],
            ],
            customers.Rows.Select(row => row.Values.Values.ToArray()));

        // No line is counted once for each order beside it, and no order once for each line: the lines of an order
        // are one row for the order before the orders of a customer are one row for the customer.
        var all = await PageAsync(
            """
            {
              "root": {
                "id": "all", "kind": "aggregate", "source": { "population": "customers" },
                "attributes": [
                  { "id": "customers", "attribute": "customer-count" }, { "id": "net", "attribute": "total-net" },
                  { "id": "discount", "attribute": "total-discount" }
                ]
              }
            }
            """);
        Assert.True(all.IsRead, all.Failure?.Message);
        Assert.Equal<object?[]>([[3L, 587.394405m, 47.675595m]], Shown(all, "customers", "net", "discount"));

        // What is worked out for a customer narrows the customers.
        var cut = await PageAsync(Members("customers", ["name"], Filter("greater-than(discount, 0)")));
        Assert.True(cut.IsRead, cut.Failure?.Message);
        Assert.Equal(new object?[] { "Ada" }, Of(cut, "name"));

        AssertStatement("customers-with-their-orders", await StatementAsync(shop.Names, CustomersWithTheirOrders, null, null));
    }

    // What a population says by more than one thing its members come to

    /// <summary>What all lines say of themselves by more than one thing they come to, in one row, beside how many there are and what they come to.</summary>
    private const string LineTotals =
        """
        {
          "root": {
            "id": "all", "kind": "aggregate", "source": { "population": "lines" },
            "attributes": [
              { "id": "lines", "attribute": "line-count" }, { "id": "gross", "attribute": "total-gross" },
              { "id": "kept", "attribute": "kept" }, { "id": "share", "attribute": "discount-share" },
              { "id": "a-line", "attribute": "average-line" }, { "id": "mostly", "attribute": "is-mostly-discounted" },
              { "id": "pieces-and-lines", "attribute": "pieces-and-lines" }, { "id": "with-tax", "attribute": "with-tax" },
              { "id": "spread", "attribute": "spread" }
            ]
          }
        }
        """;

    /// <summary>
    /// The same told apart by whether a line is discounted, the rows with the largest part taken
    /// off first. Each row also has which part was taken off its lines that were not returned,
    /// which part was taken off all lines, and its own part of what all lines keep.
    /// </summary>
    private const string LineTotalsByDiscounted =
        """
        {
          "root": {
            "id": "rows", "kind": "aggregate", "source": { "population": "lines" },
            "segments": [{ "id": "discounted", "segment": "is-discounted" }],
            "attributes": [
              { "id": "kept", "attribute": "kept" }, { "id": "share", "attribute": "discount-share" },
              { "id": "a-line", "attribute": "average-line" }, { "id": "mostly", "attribute": "is-mostly-discounted" },
              { "id": "pieces-and-lines", "attribute": "pieces-and-lines" }, { "id": "spread", "attribute": "spread" }
            ],
            "calculations": [
              { "id": "share-not-returned", "measure": { "attribute": "discount-share", "filter": "not(is-returned)" } },
              { "id": "share-of-all", "measure": { "attribute": "discount-share", "scope": "total" } },
              { "id": "part-of-all", "divide": [{ "attribute": "kept" }, { "attribute": "kept", "scope": "total" }] }
            ],
            "sorts": [{ "output": "share", "direction": "descending" }]
          }
        }
        """;

    [Fact]
    public async Task WhatAllMembersSayByMoreThanOneThingTheyComeToIsCalculatedFromEachOverTheSameMembers()
    {
        var shop = await SeedAsync();

        // What all lines keep is what they come to less what is taken off, each added up first. Which part was taken
        // off divides one of those sums by the other, each said by an attribute of its own. What a line comes to on
        // average is the sum over how many lines there are, also those that come to nothing, which an average leaves
        // out. A condition of such a number is true or false, whole numbers stay whole, and a stated number is
        // calculated with like any other.
        var all = await PageAsync(LineTotals);
        Assert.True(all.IsRead, all.Failure?.Message);
        Assert.Equal(
            ["8", "868.3800000000", "704.0494050000", "0.1892381158", "108.5475000000", "True", "154", "844.8592860000", "250.0000000000"],
            Assert.Single(all.Rows).Values.Values.Select(Written));
        Assert.Equal(
            [
                ValueKind.Integer, ValueKind.Number, ValueKind.Number, ValueKind.Number, ValueKind.Number, ValueKind.Boolean, ValueKind.Integer,
                ValueKind.Number, ValueKind.Number,
            ],
            all.Columns.Select(column => column.Kind));

        // For each row of a node it is of that row's lines: every sum in it over the same lines. The rows are in the
        // order of what is worked out, the largest first, and the row it cannot be told for comes last. That row holds
        // the one line with no rate: nothing is known to be taken off it, so nothing is known to be kept, though it
        // comes to something, is one line, and has a largest and a smallest amount.
        var rows = await PageAsync(LineTotalsByDiscounted);
        Assert.True(rows.IsRead, rows.Failure?.Message);
        Assert.Equal<object?[]>(
            [
                [true, 254.049405m, 0.3927783235m, 83.676m, true, 49L, 233.21m, 0.418207856m, 0.1892381158m, 0.3608403092m],
                [false, 450m, 0m, 225m, false, 104L, 50m, 0m, 0.1892381158m, 0.6391596908m],
                [null, null, null, 0m, null, 1L, 0m, null, 0.1892381158m, null],
            ],
            rows.Rows.Select(row => row.Values.Values.ToArray()));
        Assert.Equal(
            ["254.0494050000", "0.3927783235", "83.6760000000", "49", "233.2100000000", "0.4182078560"],
            new[] { "kept", "share", "a-line", "pieces-and-lines", "spread", "share-not-returned" }.Select(id => Written(rows.Rows[0].Values[id])));

        // Narrowed by a filter of the node, it is of the lines that are left: those that were not returned.
        var kept = await PageAsync(LineTotals.Replace("\"attributes\"", "\"filter\": \"not(is-returned)\", \"attributes\""));
        Assert.True(kept.IsRead, kept.Failure?.Message);
        Assert.Equal<object?[]>(
            [[4L, 543.28m, 420.628m, 0.225762038m, 135.82m, true, 26L, 504.7536m, 250m]], kept.Rows.Select(row => row.Values.Values.ToArray()));

        AssertStatement("line-totals", await StatementAsync(shop.Names, LineTotals, null, null));
        AssertStatement("line-totals-by-discounted", await StatementAsync(shop.Names, LineTotalsByDiscounted, null, null));
    }

    /// <summary>The customers, each with what its orders say by more than one sum, and with what its orders and its tickets come to set beside each other.</summary>
    private static readonly string CustomersBesideOrdersAndTickets = Members(
        "customers", ["name", "taken-off", "mean-net", "kept-share", "net-an-hour", "orders-and-tickets"]);

    [Fact]
    public async Task WhatAPopulationSaysThatWayIsWorkedOutForEachRowOverItsOwnMembersAndTwoPopulationsAreSetBesideEachOtherWithoutCountingAnyTwice()
    {
        var shop = await SeedAsync();

        // An order has what its lines keep, and which part was taken off its discounted lines: each an expression of
        // sums over the lines the field leads to. An order whose discounted line comes to nothing has no such part.
        var orders = await PageAsync(Members("orders", ["id", "kept", "discounted-share"]));
        Assert.True(orders.IsRead, orders.Failure?.Message);
        Assert.Equal<object?[]>(
            [[1L, 303.973m, 0.1m], [2L, 83.421405m, 0.3331622302m], [3L, 200m, null], [4L, null, null]],
            orders.Rows.Select(row => row.Values.Values.ToArray()));

        // A customer has what was taken off its orders, what an order of it is left with on average, and which part
        // of what they come to is kept, which the orders say of what each order has of its lines. What is left for
        // each hour spent on its tickets sets its orders beside its tickets, and so does how many of both there are:
        // each is taken together for the customer by itself, so that no order is counted once for each ticket. A
        // customer with no order or no ticket has none of them, and nothing for what they come to.
        var customers = await PageAsync(CustomersBesideOrdersAndTickets);
        Assert.True(customers.IsRead, customers.Failure?.Message);
        Assert.Equal<object?[]>(
            [
                ["Ada", 47.675595m, 193.6972025m, 0.8904185648m, 48.424300625m, 5L],
                ["Grace", 0m, 200m, 1m, null, 1L],
                ["Edsger", null, null, null, null, 2L],
            ],
            customers.Rows.Select(row => row.Values.Values.ToArray()));
        Assert.Equal(
            ["47.6755950000", "193.6972025000", "0.8904185648", "48.4243006250", "5"],
            customers.Rows[0].Values.Values.Skip(1).Select(Written));

        // It narrows and orders the customers as any field does, the customer it cannot be told for last.
        var left = await PageAsync(Members("customers", ["name"], Filter("greater-than(orders.average-net, 195)")));
        Assert.True(left.IsRead, left.Failure?.Message);
        Assert.Equal(new object?[] { "Grace" }, Of(left, "name"));
        var ordered = await PageAsync(Members("customers", ["name", "mean-net"], """, "sorts": [{ "output": "mean-net", "direction": "descending" }]"""));
        Assert.True(ordered.IsRead, ordered.Failure?.Message);
        Assert.Equal(new object?[] { "Grace", "Ada", "Edsger" }, Of(ordered, "name"));

        // All customers say what is left of their orders for each hour spent on their tickets: one sum over the
        // other, each added up over what a customer has of its own. Told apart by whether much was taken off a
        // customer, each row says it of its own customers.
        const string allCustomers =
            """
            {
              "root": {
                "id": "all", "kind": "aggregate", "source": { "population": "customers" },$segments
                "attributes": [
                  { "id": "customers", "attribute": "customer-count" }, { "id": "net-an-hour", "attribute": "overall-net-an-hour" },
                  { "id": "orders-each", "attribute": "orders-a-customer" }
                ]
              }
            }
            """;
        var all = await PageAsync(allCustomers.Replace("$segments", ""));
        Assert.True(all.IsRead, all.Failure?.Message);
        Assert.Equal<object?[]>([[3L, 65.266045m, 1m]], all.Rows.Select(row => row.Values.Values.ToArray()));
        var byCut = await PageAsync(allCustomers.Replace("$segments", """ "segments": [{ "id": "cut-much", "segment": "is-cut-much" }],"""));
        Assert.True(byCut.IsRead, byCut.Failure?.Message);
        Assert.Equal<object?[]>(
            [[false, 1L, null, 1m], [true, 1L, 48.424300625m, 2m], [null, 1L, null, 0m]], byCut.Rows.Select(row => row.Values.Values.ToArray()));

        AssertStatement("customers-beside-orders-and-tickets", await StatementAsync(shop.Names, CustomersBesideOrdersAndTickets, null, null));
    }

    [Fact]
    public async Task APopulationWithNoMemberCountsNoneAndHasNothingForWhateverElseIsSaidOfIt()
    {
        await SeedAsync();

        // No line is of a thousand pieces. All of none is still one row: how many there are is none, which is a number,
        // and what they come to is nothing, which is no number. So is whatever is calculated from that, also from
        // the count: nothing kept, no part, no average, and a condition that cannot be told.
        var none = await PageAsync(LineTotals.Replace("\"attributes\"", "\"filter\": \"greater-than(quantity, 1000)\", \"attributes\""));
        Assert.True(none.IsRead, none.Failure?.Message);
        Assert.Equal<object?[]>([[0L, null, null, null, null, null, null, null, null]], none.Rows.Select(row => row.Values.Values.ToArray()));

        // Told apart by anything, none have no row at all.
        var noRows = await PageAsync(LineTotalsByDiscounted.Replace("\"segments\"", "\"filter\": \"greater-than(quantity, 1000)\", \"segments\""));
        Assert.True(noRows.IsRead, noRows.Failure?.Message);
        Assert.Empty(noRows.Rows);

        // A measure whose own filter lets no line in is the same beside the others of its row.
        var beside = await PageAsync(
            """
            {
              "root": {
                "id": "all", "kind": "aggregate", "source": { "population": "lines" },
                "attributes": [{ "id": "lines", "attribute": "line-count" }],
                "calculations": [
                  { "id": "none", "measure": { "attribute": "line-count", "filter": "greater-than(quantity, 1000)" } },
                  { "id": "none-kept", "measure": { "attribute": "kept", "filter": "greater-than(quantity, 1000)" } },
                  { "id": "none-mostly", "measure": { "attribute": "is-mostly-discounted", "filter": "greater-than(quantity, 1000)" } },
                  { "id": "none-and-pieces", "measure": { "attribute": "pieces-and-lines", "filter": "greater-than(quantity, 1000)" } }
                ]
              }
            }
            """);
        Assert.True(beside.IsRead, beside.Failure?.Message);
        Assert.Equal<object?[]>([[8L, 0L, null, null, null]], beside.Rows.Select(row => row.Values.Values.ToArray()));

        // A customer with no order has none, and nothing for what an order of it is left with: there is none to be left with anything.
        var customers = await PageAsync(Members("customers", ["name", "order-count", "mean-net", "taken-off"], Filter("equals(order-count, 0)")));
        Assert.True(customers.IsRead, customers.Failure?.Message);
        Assert.Equal<object?[]>([["Edsger", 0L, null, null]], customers.Rows.Select(row => row.Values.Values.ToArray()));
    }
}
