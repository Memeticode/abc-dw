using System.Text.Json;
using AbcDw.Semantic;

namespace AbcDw.Core.Tests.Semantic;

/// <summary>
/// The customers, orders, lines, and products of the cases a selection is routed along a path
/// in: what each case selects, by which fields, and under which restrictions. The definitions
/// are made here as any are. Every expression and every path is read from the file of the
/// cases, so that the tests of the core, of the engines, and of the API are asked the same.
/// </summary>
/// <remarks>
/// <para>
/// A customer has orders, an order has lines, and a line is of one product. An order is open
/// by its status and comes to what its lines come to. A customer has its open orders and its
/// large orders, those of more than one line, as fields of its own, which expressions work
/// out from its orders, and what each of the three comes to. The open orders are also said
/// once more, as an expression that is written where it is used and reads the orders.
/// </para>
/// <para>
/// The file is <c>tests/AbcDw.Core.Tests/Semantic/Paths/Fixtures/filter-cases.json</c>. Its
/// expressions and paths are test notation, and no format anything else reads.
/// </para>
/// </remarks>
internal static class PathFilterFixture
{
    /// <summary>The file of the cases, read once.</summary>
    private static readonly JsonElement Cases = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder(), "filter-cases.json"))).RootElement.Clone();

    /// <summary>The expressions of the file that a definition here was made from, each as its population and its field.</summary>
    private static readonly HashSet<string> Read = new(StringComparer.Ordinal);

    private static string Folder()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "AbcDw.slnx")))
            {
                return Path.Combine(folder.FullName, "tests", "AbcDw.Core.Tests", "Semantic", "Paths", "Fixtures");
            }
        }

        throw new InvalidOperationException("These tests read the file of the cases, and no folder above the one they run in holds AbcDw.slnx.");
    }

    /// <summary>The expression the file gives for a field of an entity, or of a population, named by the ID the file has it under.</summary>
    private static Expression Said(string of, string field)
    {
        Read.Add($"{of}.{field}");
        return ExpressionText.Read(Cases.GetProperty("fieldExpressions").GetProperty(of).GetProperty(field).GetString()!);
    }

    private static EntityAttributeField Worked(string entity, string id, ValueKind kind) => new() { Id = id, Kind = kind, Expression = Said(entity, id) };

    private static PopulationAttributeField OfAll(string population, string id, ValueKind kind) => new() { Id = id, Kind = kind, Expression = Said(population, id) };

    /// <summary>The products, told apart by a code that is a text.</summary>
    public static readonly Population Products = new()
    {
        SingularId = "product",
        PluralId = "products",
        PluralName = "Products",
        EntityAttributeFields = [new() { Id = "code", Kind = ValueKind.Text }, new() { Id = "name", Kind = ValueKind.Text }],
        KeyFields = ["code"],
    };

    /// <summary>The lines, each of one order and of one product.</summary>
    public static readonly Population Lines = new()
    {
        SingularId = "line",
        PluralId = "lines",
        PluralName = "Lines",
        EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "amount", Kind = ValueKind.Number }],
        EntityRelationFields = [new() { Id = "order", Target = "order" }, new() { Id = "product", Target = "product" }],
        KeyFields = ["id"],
    };

    /// <summary>The orders, each with its lines, what those come to, and an amount its header keeps whatever its lines say.</summary>
    public static readonly Population Orders = new()
    {
        SingularId = "order",
        PluralId = "orders",
        PluralName = "Orders",
        EntityAttributeFields =
        [
            new() { Id = "id", Kind = ValueKind.Integer },
            new() { Id = "placed-on", Kind = ValueKind.Date },
            new() { Id = "status", Kind = ValueKind.Text },
            new() { Id = "header-amount", Kind = ValueKind.Number },
            Worked("order", "is-open", ValueKind.Boolean),
            Worked("order", "line-count", ValueKind.Integer),
            Worked("order", "revenue", ValueKind.Number),
        ],
        EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
        EntityPopulationFields = [new() { Id = "lines", Target = "lines", Relation = "order" }],
        KeyFields = ["id"],
        PopulationSubsetFields = [new() { Id = "open-orders", Target = "orders", Expression = Said("orders", "open-orders") }],
        PopulationAttributeFields = [OfAll("orders", "total-revenue", ValueKind.Number)],
    };

    /// <summary>The customers, each with its orders, its open orders, its large orders, and what each of them comes to.</summary>
    public static readonly Population Customers = new()
    {
        SingularId = "customer",
        PluralId = "customers",
        PluralName = "Customers",
        EntityAttributeFields =
        [
            new() { Id = "id", Kind = ValueKind.Integer },
            new() { Id = "name", Kind = ValueKind.Text },
            Worked("customer", "order-count", ValueKind.Integer),
            Worked("customer", "revenue", ValueKind.Number),
            Worked("customer", "header-revenue", ValueKind.Number),
            Worked("customer", "open-count", ValueKind.Integer),
            Worked("customer", "open-revenue", ValueKind.Number),
            Worked("customer", "large-count", ValueKind.Integer),
            Worked("customer", "large-revenue", ValueKind.Number),
            Worked("customer", "inline-open-revenue", ValueKind.Number),
        ],
        EntityPopulationFields =
        [
            new() { Id = "orders", Target = "orders", Relation = "customer" },
            new() { Id = "open-orders", Target = "orders", Expression = Said("customer", "open-orders") },
            new() { Id = "large-orders", Target = "orders", Expression = Said("customer", "large-orders") },
        ],
        KeyFields = ["id"],

        // The customers are told apart by their ID where a query groups them: a row for each, as a segment.
        PopulationSegmentFields = [new() { Id = "id", Kind = ValueKind.Integer, Expression = ExpressionText.Read("id") }],
        PopulationAttributeFields =
        [
            OfAll("customers", "customer-count", ValueKind.Integer),
            OfAll("customers", "total-revenue", ValueKind.Number),
            OfAll("customers", "total-header-revenue", ValueKind.Number),
            OfAll("customers", "total-open-revenue", ValueKind.Number),
            OfAll("customers", "total-large-revenue", ValueKind.Number),
        ],
    };

    /// <summary>The model the cases are asked of.</summary>
    public static readonly SemanticModel Model = new() { Populations = [Products, Customers, Orders, Lines] };

    /// <summary>A branch of the query of the cases: the orders a customer leads to through one field, and the lines of each.</summary>
    private static string Branch(string through, string orders, string lines) =>
        $$"""
        {
          "scope": "related", "through": "{{through}}",
          "node": {
            "id": "{{orders}}", "kind": "members", "source": { "population": "orders" },
            "fields": [{ "id": "id", "path": "id" }, { "id": "line-count", "path": "line-count" }, { "id": "revenue", "path": "revenue" }],
            "children": [{
              "scope": "related", "through": "lines",
              "node": {
                "id": "{{lines}}", "kind": "members", "source": { "population": "lines" },
                "fields": [{ "id": "id", "path": "id" }, { "id": "product", "path": "product" }, { "id": "amount", "path": "amount" }]
              }
            }]
          }
        }
        """;

    /// <summary>
    /// The query the cases are asked with: a row for each customer with the columns the file
    /// names, which opens into its orders, its open orders, and its large orders, each of
    /// which opens into its lines. The nodes are <c>customers</c>, then <c>orders</c> and
    /// <c>lines</c>, <c>open-orders</c> and <c>open-lines</c>, <c>large-orders</c> and
    /// <c>large-lines</c>.
    /// </summary>
    public static readonly string Sales =
        $$"""
        {
          "root": {
            "id": "customers", "kind": "members", "source": { "population": "customers" },
            "fields": [{{string.Join(", ", Cases.GetProperty("customerColumns").EnumerateArray().Select(column => $$"""{ "id": "{{column.GetString()}}", "path": "{{column.GetString()}}" }"""))}}],
            "children": [
              {{Branch("orders", "orders", "lines")}},
              {{Branch("open-orders", "open-orders", "open-lines")}},
              {{Branch("large-orders", "large-orders", "large-lines")}}
            ]
          }
        }
        """;

    /// <summary>All customers together, with nothing of their orders shown: how many there are.</summary>
    public const string Count =
        """
        {
          "root": {
            "id": "all", "kind": "aggregate", "source": { "population": "customers" },
            "attributes": [{ "id": "customers", "attribute": "customer-count" }]
          }
        }
        """;

    /// <summary>What all customers come to together: the totals the file gives for each case, in the order it names them.</summary>
    public const string Totals =
        """
        {
          "root": {
            "id": "all", "kind": "aggregate", "source": { "population": "customers" },
            "attributes": [
              { "id": "customer-count", "attribute": "customer-count" }, { "id": "total-revenue", "attribute": "total-revenue" },
              { "id": "total-header-revenue", "attribute": "total-header-revenue" }, { "id": "total-open-revenue", "attribute": "total-open-revenue" },
              { "id": "total-large-revenue", "attribute": "total-large-revenue" }
            ]
          }
        }
        """;

    /// <summary>
    /// The customers told apart by their ID, each with what it comes to and the share that is
    /// of what all of them come to: a measure over the row itself divided by the same measure
    /// over all rows.
    /// </summary>
    public const string Shares =
        """
        {
          "root": {
            "id": "customers", "kind": "aggregate", "source": { "population": "customers" },
            "segments": [{ "id": "customer", "segment": "id" }],
            "attributes": [{ "id": "revenue", "attribute": "total-revenue" }],
            "calculations": [
              { "id": "of-all", "measure": { "attribute": "total-revenue", "scope": "total" } },
              { "id": "share", "divide": [{ "attribute": "total-revenue" }, { "attribute": "total-revenue", "scope": "total" }] }
            ]
          }
        }
        """;

    /// <summary>Every expression the file gives, as its population and its field, with whether a definition here was made from it.</summary>
    public static IReadOnlyList<(string Name, bool IsDefined)> Expressions => Cases.GetProperty("fieldExpressions")
        .EnumerateObject()
        .SelectMany(of => of.Value.EnumerateObject().Select(said => $"{of.Name}.{said.Name}"))
        .Select(name => (name, Read.Contains(name)))
        .ToArray();

    /// <summary>The IDs of the path filters the file gives, in the order it has them.</summary>
    public static IReadOnlyList<string> PathFilterIds => Cases.GetProperty("pathFilters").EnumerateObject().Select(filter => filter.Name).ToArray();

    /// <summary>A path filter of the file, by its ID: the fields it is followed by, its condition, and whether it asks for a match.</summary>
    public static QueryPathFilter PathFilter(string id)
    {
        var filter = Cases.GetProperty("pathFilters").GetProperty(id);
        return new(
            id,
            filter.GetProperty("through").EnumerateArray().Select(step => step.GetString()!).ToArray(),
            ExpressionText.Read(filter.GetProperty("condition").GetString()!),
            filter.GetProperty("requireMatch").GetBoolean());
    }

    /// <summary>The IDs of the cases, in the order the file has them.</summary>
    public static IReadOnlyList<string> CaseIds => Cases.GetProperty("cases").EnumerateArray().Select(each => each.GetProperty("id").GetString()!).ToArray();

    /// <summary>
    /// What a case is asked under: the path filters it applies, in the order it names them,
    /// and the restrictions it states, which the application requires whatever is selected.
    /// </summary>
    public static QueryContext ContextOf(string caseId)
    {
        var found = CaseOf(caseId);
        return new()
        {
            Restrictions = found.TryGetProperty("restrictions", out var restrictions)
                ? restrictions.EnumerateArray()
                    .Select(each => new QueryCondition(
                        each.GetProperty("id").GetString()!,
                        each.GetProperty("entity").GetString()!,
                        ExpressionText.Read(each.GetProperty("condition").GetString()!)))
                    .ToArray()
                : [],
            PathFilters = found.GetProperty("apply").EnumerateArray().Select(applied => PathFilter(applied.GetString()!)).ToArray(),
        };
    }

    private static JsonElement CaseOf(string caseId) =>
        Cases.GetProperty("cases").EnumerateArray().Single(each => each.GetProperty("id").GetString() == caseId);

    /// <summary>The rows the file gives for one of its four relations, <c>products</c>, <c>customers</c>, <c>orders</c>, or <c>lines</c>, each as the file writes it.</summary>
    public static IReadOnlyList<JsonElement> Data(string of) => [.. Cases.GetProperty("data").GetProperty(of).EnumerateArray()];

    /// <summary>The amounts a case gives lines in place of those of the data, by the ID of the line: nothing for an amount that is not known.</summary>
    public static IReadOnlyDictionary<long, decimal?> ReplacedAmounts(string caseId) =>
        CaseOf(caseId).TryGetProperty("replaceLineAmounts", out var amounts)
            ? amounts.EnumerateObject().ToDictionary(
                each => long.Parse(each.Name, System.Globalization.CultureInfo.InvariantCulture),
                each => each.Value.ValueKind is JsonValueKind.Null ? (decimal?)null : each.Value.GetDecimal())
            : [];

    /// <summary>
    /// What the file expects of a case: under <c>customerRows</c> the rows of the customers,
    /// each in the order of <see cref="Sales"/>'s columns, under <c>expansions</c> for each
    /// branch the orders a customer opens into with the lines of each, and under
    /// <c>totals</c> what all customers come to.
    /// </summary>
    public static JsonElement Expected(string caseId) => CaseOf(caseId).GetProperty("expected");
}
