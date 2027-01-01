using System.Globalization;
using System.Text.RegularExpressions;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Reporting;
using AbcDw.Semantic;

namespace AbcDw.Core.Tests.Reporting;

/// <summary>
/// A report of version 3 of the format over the customers, orders, lines, and products of the
/// cases a selection is routed along a path in (<see cref="PathFilterFixture"/>): what it
/// asks and shows, ways to give it parameters, and the report each case of the file is said
/// as. The tests of the core, of the engines, and of the API ask the same report.
/// </summary>
/// <remarks>
/// It asks four queries. <c>sales</c> and <c>comparison</c> are the customers with their
/// orders, open orders, and large orders, each with its lines: the same question twice, so
/// that one parameter can narrow each by a way of its own. <c>totals</c> is what all
/// customers come to. <c>orders</c> is the orders by themselves, whose rows a parameter can
/// narrow by a field of their own.
/// </remarks>
internal static class SalesReport
{
    /// <summary>The orders by themselves, each with what its lines come to.</summary>
    public const string Orders =
        """
        {
          "root": {
            "id": "orders", "kind": "members", "source": { "population": "orders" },
            "fields": [{ "id": "id", "path": "id" }, { "id": "revenue", "path": "revenue" }]
          }
        }
        """;

    private static SemanticQuery Asked(string json)
    {
        var query = SemanticQueryDocument.ReadQuery(json, out var errors);
        return errors.Count == 0 && query is not null
            ? query
            : throw new InvalidOperationException($"A query of the sales report is not read: {string.Join(" ", errors.Select(error => error.Message))}");
    }

    private static TableColumn Column(string output) => new() { Output = output, Label = output };

    /// <summary>One query a parameter narrows, by a path, with whether it asks for a match where that is said.</summary>
    public static ParameterBinding By(string query, string path, bool? requireMatch = null) => new() { Query = query, Path = path, RequireMatch = requireMatch };

    /// <summary>A selection of products.</summary>
    public static SelectionParameter Products(params ParameterBinding[] bindings) => Products("product", bindings);

    /// <summary>A selection of products under an ID of its own.</summary>
    public static SelectionParameter Products(string id, params ParameterBinding[] bindings) =>
        new() { Id = id, Label = "Product", Population = "products", Bindings = bindings };

    /// <summary>A period of days orders were placed on.</summary>
    public static DateRangeParameter Period(params ParameterBinding[] bindings) => new() { Id = "period", Label = "Order date", Bindings = bindings };

    /// <summary>The report with the parameters given.</summary>
    public static ReportDefinition With(params ReportParameter[] parameters) => new()
    {
        SchemaVersion = 3,
        Id = "customer-sales",
        Title = "Customer sales",
        Parameters = parameters,
        Queries =
        [
            new() { Id = "sales", Query = Asked(PathFilterFixture.Sales) },
            new() { Id = "comparison", Query = Asked(PathFilterFixture.Sales) },
            new() { Id = "totals", Query = Asked(PathFilterFixture.Totals) },
            new() { Id = "orders", Query = Asked(Orders) },
        ],
        Root = new FlowElement
        {
            Id = "body",
            Children =
            [
                new MetricElement { Id = "revenue", Title = "Revenue", Query = "totals", Node = "all", Output = "total-revenue" },
                new TableElement
                {
                    Id = "sales",
                    Title = "Sales",
                    Query = "sales",
                    Levels =
                    [
                        new()
                        {
                            Node = "customers",
                            Columns =
                            [
                                Column("id"), Column("order-count"), Column("revenue"), Column("header-revenue"), Column("open-count"),
                                Column("open-revenue"), Column("large-count"), Column("large-revenue"), Column("inline-open-revenue"),
                            ],
                        },
                        new() { Node = "orders", Columns = [Column("id"), Column("line-count"), Column("revenue")] },
                        new() { Node = "lines", Columns = [Column("id"), Column("amount")] },
                    ],
                },
                new TableElement
                {
                    Id = "open",
                    Title = "Open orders",
                    Query = "comparison",
                    Levels =
                    [
                        new() { Node = "customers", Columns = [Column("id"), Column("open-count"), Column("open-revenue")] },
                        new() { Node = "open-orders", Columns = [Column("id"), Column("line-count"), Column("revenue")] },
                        new() { Node = "open-lines", Columns = [Column("id"), Column("amount")] },
                    ],
                },
            ],
        },
    };

    /// <summary>
    /// The report as it is kept in <c>Fixtures/customer-sales.v3.report.json</c>: one product
    /// control that narrows the whole hierarchy of <c>sales</c> and only the open orders of
    /// <c>comparison</c>, and a period that narrows the orders of <c>sales</c>.
    /// </summary>
    public static ReportDefinition SideBySide { get; } = With(
        Products(By("sales", "orders.lines.product", true), By("comparison", "open-orders.lines.product", false)),
        Period(By("sales", "orders.placed-on", true)));

    /// <summary>
    /// The report a case of the file is said as, and what its reader sets: each path filter
    /// of the case as a parameter bound to <c>sales</c> and to <c>totals</c> by the same
    /// path, in the order the case applies them. Null for a case that applies something no
    /// parameter says: a condition that is neither some products nor a period.
    /// </summary>
    public static (ReportDefinition Report, ReportValues Values)? OfCase(string caseId)
    {
        var parameters = new List<ReportParameter>();
        var ranges = new Dictionary<string, DateRange>(StringComparer.Ordinal);
        var selections = new Dictionary<string, IReadOnlyList<object>>(StringComparer.Ordinal);
        foreach (var filter in PathFilterFixture.ContextOf(caseId).PathFilters)
        {
            var said = ExpressionText.Write(filter.Condition);
            var through = string.Join('.', filter.Through);
            ParameterBinding[] Bound(string by) => [By("sales", $"{through}.{by}", filter.RequireMatch), By("totals", $"{through}.{by}", filter.RequireMatch)];

            var products = Regex.Matches(said, "equals\\(product\\.code, \"([^\"]+)\"\\)");
            var days = Regex.Match(
                said, @"^and\(greater-than-or-equals\(placed-on, (\d{4}-\d\d-\d\d)\), less-than-or-equals\(placed-on, (\d{4}-\d\d-\d\d)\)\)$");
            if (products.Count > 0 && Regex.IsMatch(said, products.Count == 1 ? @"^equals\([^()]*\)$" : @"^or\((equals\([^()]*\)(, )?)+\)$"))
            {
                var id = parameters.Any(each => each.Id == "product") ? "other-product" : "product";
                parameters.Add(Products(id, Bound("product")));
                selections[id] = [.. products.Select(each => (object)each.Groups[1].Value)];
            }
            else if (days.Success)
            {
                parameters.Add(Period(Bound("placed-on")));
                ranges["period"] = new(
                    DateOnly.ParseExact(days.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    DateOnly.ParseExact(days.Groups[2].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture));
            }
            else
            {
                return null;
            }
        }

        return (With([.. parameters]), new() { Ranges = ranges, Selections = selections });
    }

    /// <summary>What a reader set, as a request writes it: each period with its two days, each selection as its keys.</summary>
    public static string AsRequest(ReportValues values) => "{" + string.Join(
        ",",
        values.Ranges.Select(each => $"\"{each.Key}\":{{\"from\":\"{each.Value.From:yyyy-MM-dd}\",\"through\":\"{each.Value.Through:yyyy-MM-dd}\"}}")
            .Concat(values.Selections.Select(each =>
                $"\"{each.Key}\":[{string.Join(",", each.Value.Select(key => key is string text ? $"\"{text}\"" : Convert.ToString(key, CultureInfo.InvariantCulture)))}]"))) + "}";
}
