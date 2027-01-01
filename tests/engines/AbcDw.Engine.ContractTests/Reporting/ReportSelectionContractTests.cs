using System.Globalization;
using AbcDw.Core.Tests.Reporting;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Reporting;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// A report of version 3 read from a database: what a reader chose of a selection and of a
/// period narrows each query along the path its binding says, the cases a selection is routed
/// along a path in give the rows their file says when they are said as reports, keys are
/// compared character for character on every engine, and what can be chosen is read from the
/// data.
/// </summary>
/// <remarks>
/// <para>
/// Each page is asked the way every reading of a report asks it: the report makes the context
/// of the query from the values and from what the application gave, and the semantic layer
/// reads the query under it.
/// </para>
/// <para>
/// The populations are those of the cases (<see cref="PathFilterFixture"/>), and the report is
/// <see cref="SalesReport"/>. Here a product and a customer are each stood for by their name,
/// so that what can be chosen comes with a label.
/// </para>
/// </remarks>
public abstract class ReportSelectionContractTests(SqlEngineFixture engine) : SalesContractBase(engine)
{
    protected override string Database => nameof(ReportSelectionContractTests);

    protected override Population Products => PathFilterFixture.Products with { RepresentationField = "name" };

    protected override Population Customers => PathFilterFixture.Customers with { RepresentationField = "name" };

    /// <summary>A selection of customers, whose key is a number, that narrows the orders by the customer each is of.</summary>
    private static SelectionParameter ByCustomer => new()
    {
        Id = "customer", Label = "Customer", Population = "customers", Bindings = [SalesReport.By("orders", "customer")],
    };

    private static ReportValues Chosen(params string[] products) => new()
    {
        Selections = new Dictionary<string, IReadOnlyList<object>> { ["product"] = [.. products] },
    };

    /// <summary>Reads one page of a query of a report, under what the reader set and what the application gave.</summary>
    private async Task<QueryPage> ReadAsync(
        ReportDefinition report, string query, string node, ReportValues? values, QueryContext? trusted = null, QueryRowKey[]? under = null, string? version = null)
    {
        var asked = report.ContextOf(query, values, trusted, (await Semantic.GetAsync()).Model);
        Assert.True(asked.IsUsable, string.Join(" ", asked.ValueErrors.Concat(asked.BindingErrors).Select(error => error.Message)));
        return await Semantic.ExecuteAsync(
            report.Queries.Single(each => each.Id == query).Query, asked.Context, new() { Node = node, Ancestors = under ?? [], Version = version });
    }

    private async Task<long[]> IdsAsync(ReportDefinition report, string query, string node, ReportValues? values)
    {
        var page = await ReadAsync(report, query, node, values);
        Assert.True(page.IsRead, page.Failure?.Message);
        return page.Rows.Select(Id).ToArray();
    }

    /// <summary>Sets the IDs of the rows of a page against those expected, in order.</summary>
    private async Task AssertIdsAsync(long[] expected, ReportDefinition report, string query, string node, ReportValues? values) =>
        Assert.Equal(expected, await IdsAsync(report, query, node, values));

    /// <summary>What can be chosen of a selection, read from the data: each key with what stands for it, in the order they come in.</summary>
    private async Task<string[]> OptionsAsync(ReportDefinition report, string parameter, string? search = null)
    {
        var options = Assert.IsType<ReportOptions>(report.OptionsOf(parameter, search, (await Semantic.GetAsync()).Model));
        Assert.Empty(options.Errors);
        if (options.Query is not { } query)
        {
            Assert.True(options.MatchesNothing);
            return [];
        }

        var page = await Semantic.ExecuteAsync(query, null, new() { Node = ReportOptions.Node });
        Assert.True(page.IsRead, page.Failure?.Message);
        return page.Rows.Select(row => $"{Shown(row.Values[ReportOptions.Key])}: {row.Values[ReportOptions.Label]}").ToArray();
    }

    public static TheoryData<string> CaseIds() => [.. PathFilterFixture.CaseIds];

    // The cases

    [Theory]
    [MemberData(nameof(CaseIds))]
    public async Task ACaseOfTheFileSaidAsAReportGivesTheCustomersAndTheTotalsTheFileSays(string caseId)
    {
        if (SalesReport.OfCase(caseId) is not { } said)
        {
            // One case narrows the lines by their amount, which is neither some products nor a period.
            Assert.Equal("same-line", caseId);
            return;
        }

        var (report, values) = said;
        var expected = PathFilterFixture.Expected(caseId);
        await SeedAsync(caseId);

        // What the application requires comes beside the values, and never with them or with the report.
        var required = PathFilterFixture.ContextOf(caseId).Restrictions;
        QueryContext? trusted = required.Count > 0 ? new() { Restrictions = required } : null;

        var customers = await ReadAsync(report, "sales", "customers", values, trusted);
        Assert.True(customers.IsRead, customers.Failure?.Message);
        Assert.Equal(
            expected.GetProperty("customerRows").EnumerateArray().Select(row => string.Join(", ", row.EnumerateArray().Select(Shown))).ToArray(),
            Rows(customers));

        var totals = await ReadAsync(report, "totals", "all", values, trusted);
        Assert.True(totals.IsRead, totals.Failure?.Message);
        Assert.Equal(
            string.Join(", ", expected.GetProperty("totals").EnumerateObject().Select(each => $"{each.Name}: {Shown(each.Value)}")),
            string.Join(", ", Assert.Single(totals.Rows).Values.Select(each => $"{each.Key}: {Shown(each.Value)}")));
    }

    // One control, two queries

    [Fact]
    public async Task OneProductNarrowsTheWholeHierarchyOfOneQueryAndOnlyTheOpenOrdersOfAnotherAndRowsOpenUnderIt()
    {
        await SeedAsync();
        var report = SalesReport.SideBySide;
        var widget = Chosen("W");

        // Bound along the orders with a match asked for: who bought the product, with what they have of such orders.
        var sales = await ReadAsync(report, "sales", "customers", widget);
        Assert.True(sales.IsRead, sales.Failure?.Message);
        Assert.Equal([1L, 2L], sales.Rows.Select(Id));
        Assert.Equal([[1L, 100m], [1L, 150m]], Shown(sales, "order-count", "revenue"));

        // Bound along the open orders with none asked for: every customer, with the orders as they are and the open ones narrowed.
        var comparison = await ReadAsync(report, "comparison", "customers", widget);
        Assert.True(comparison.IsRead, comparison.Failure?.Message);
        Assert.Equal([[1L, 2L, 1L, 100m], [2L, 1L, 0L, null], [3L, 1L, 0L, null], [4L, 0L, 0L, null]], Shown(comparison, "id", "order-count", "open-count", "open-revenue"));

        // A row opens under the mark of its page and the same values: Alice's orders with such a line, and the lines that are of the product.
        var alice = RowAt(sales, 0);
        var orders = await ReadAsync(report, "sales", "orders", widget, under: [alice], version: sales.Version);
        Assert.True(orders.IsRead, orders.Failure?.Message);
        Assert.Equal([101L], orders.Rows.Select(Id));
        var lines = await ReadAsync(report, "sales", "lines", widget, under: [alice, RowAt(orders, 0)], version: sales.Version);
        Assert.Equal([1L], lines.Rows.Select(Id));

        // Under another selection, or none, the rows above are others: the page is not read.
        foreach (var other in new[] { Chosen("G"), Chosen("W", "G"), null })
        {
            var stale = await ReadAsync(report, "sales", "orders", other, under: [alice], version: sales.Version);
            Assert.Equal(QueryPageFailureCode.StaleRequest, stale.Failure?.Code);
        }

        // The same keys in another order, or a key twice, are the same selection, and so the same mark.
        Assert.Equal(sales.Version, (await ReadAsync(report, "sales", "customers", Chosen("W", "W"))).Version);
        Assert.Equal(
            (await ReadAsync(report, "sales", "customers", Chosen("G", "W"))).Version,
            (await ReadAsync(report, "sales", "customers", Chosen("W", "G", "W"))).Version);

        // With the period beside it: the orders of December with such a line are Bob's alone.
        var december = new ReportValues
        {
            Selections = widget.Selections,
            Ranges = new Dictionary<string, DateRange> { ["period"] = new(new(2026, 12, 1), new(2026, 12, 31)) },
        };
        await AssertIdsAsync([2L], report, "sales", "customers", december);
    }

    // Keys

    [Fact]
    public async Task AKeyIsComparedCharacterForCharacterAndOneThatNoProductHasNarrowsToNothing()
    {
        await SeedAsync();
        var report = SalesReport.SideBySide;
        await AssertIdsAsync([1L, 2L], report, "sales", "customers", Chosen("W"));

        // Other capitals, a space after it, a space before it, and a code there is not: each is a key that no product
        // has, whatever the database itself takes for equal. None is a fault, and each narrows to nothing.
        foreach (var key in new[] { "w", "W ", " W", "Widget", "ZZZ", "" })
        {
            Assert.Empty(await IdsAsync(report, "sales", "customers", Chosen(key)));

            // Where no match is asked for, every customer stays, with no open order left.
            var comparison = await ReadAsync(report, "comparison", "customers", Chosen(key));
            Assert.True(comparison.IsRead, comparison.Failure?.Message);
            Assert.Equal([[1L, 0L], [2L, 0L], [3L, 0L], [4L, 0L]], Shown(comparison, "id", "open-count"));
        }

        // Such a key beside one a product has adds nothing to it.
        await AssertIdsAsync([1L, 2L], report, "sales", "customers", Chosen("w", "W", "W "));
        await AssertIdsAsync([1L, 2L, 3L], report, "sales", "customers", Chosen("G", "w", "W"));
    }

    [Fact]
    public async Task ASelectionOfEntitiesToldApartByANumberAndAPeriodNarrowTheRowsOfAQueryThemselves()
    {
        await SeedAsync();
        var report = SalesReport.With(ByCustomer, SalesReport.Period(SalesReport.By("orders", "placed-on")));
        ReportValues Of(long[] customers, DateRange? period = null) => new()
        {
            Selections = customers.Length == 0
                ? new Dictionary<string, IReadOnlyList<object>>()
                : new Dictionary<string, IReadOnlyList<object>> { ["customer"] = [.. customers.Cast<object>()] },
            Ranges = period is { } set ? new Dictionary<string, DateRange> { ["period"] = set } : new Dictionary<string, DateRange>(),
        };

        await AssertIdsAsync([101L, 102L, 103L, 104L], report, "orders", "orders", null);
        await AssertIdsAsync([101L, 102L, 104L], report, "orders", "orders", Of([3, 1]));
        await AssertIdsAsync([103L], report, "orders", "orders", Of([2]));
        Assert.Empty(await IdsAsync(report, "orders", "orders", Of([4, 77])));

        // Both at once: the orders of those customers that were placed in December.
        var december = new DateRange(new(2026, 12, 1), new(2026, 12, 31));
        await AssertIdsAsync([102L, 104L], report, "orders", "orders", Of([1, 3], december));
        await AssertIdsAsync([102L, 103L, 104L], report, "orders", "orders", Of([], december));
    }

    // What can be chosen

    [Fact]
    public async Task WhatCanBeChosenIsReadFromTheDataEachKeyWithWhatStandsForItInTheOrderOfThat()
    {
        await SeedAsync();
        var report = SalesReport.With(
            SalesReport.Products(SalesReport.By("sales", "orders.lines.product")),
            ByCustomer);

        Assert.Equal(["G: Gadget", "X: Gizmo", "W: Widget"], await OptionsAsync(report, "product"));
        Assert.Equal(["1: Alice", "2: Bob", "3: Charlie", "4: Dana"], await OptionsAsync(report, "customer"));

        // What was typed finds an entity by its label or its key, whatever its capitals, on every engine.
        Assert.Equal(["G: Gadget"], await OptionsAsync(report, "product", "GADG"));
        Assert.Equal(["G: Gadget"], await OptionsAsync(report, "product", "gadg"));
        Assert.Equal(["X: Gizmo"], await OptionsAsync(report, "product", "x"));
        Assert.Equal(["G: Gadget", "W: Widget"], await OptionsAsync(report, "product", "D"));
        Assert.Empty(await OptionsAsync(report, "product", "zzz"));
        Assert.Equal(["3: Charlie"], await OptionsAsync(report, "customer", "CHARL"));
        Assert.Equal(["2: Bob"], await OptionsAsync(report, "customer", "2"));
        Assert.Empty(await OptionsAsync(report, "customer", "77"));

        // A key as it is listed is a key as a selection takes it: chosen, it narrows to what that entity has.
        var options = report.OptionsOf("customer", "bob", (await Semantic.GetAsync()).Model)!;
        var listed = await Semantic.ExecuteAsync(options.Query!, null, new() { Node = ReportOptions.Node });
        var bob = Assert.Single(listed.Rows).Values[ReportOptions.Key];
        Assert.Equal(2L, Convert.ToInt64(bob, CultureInfo.InvariantCulture));
        var chosen = new ReportValues { Selections = new Dictionary<string, IReadOnlyList<object>> { ["customer"] = [Convert.ToInt64(bob, CultureInfo.InvariantCulture)] } };
        await AssertIdsAsync([103L], report, "orders", "orders", chosen);
    }
}
