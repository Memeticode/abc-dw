using System.Globalization;
using System.Text.Json;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// A selection routed along a path, answered from a database: each case of the file gives
/// its customers, the orders and lines each branch opens into, and what all customers come
/// to, and the statements an engine is asked are the ones kept.
/// </summary>
/// <remarks>
/// <para>
/// Four customers, four orders, six lines, three products. Alice has an open order with a
/// widget and a gadget and a paid one with a gadget, Bob a paid order with a widget and a
/// gizmo, Charlie an open order with a gadget, and Dana no order. So a selection of the
/// widget leaves one line of each of two orders, takes two customers away where a match is
/// asked for, and makes no order large.
/// </para>
/// <para>
/// The tests have a database of their own, and so a layer of their own. Every test finds the
/// same definitions there, and tables of its own to read them from, as
/// <see cref="SalesContractBase"/> makes them.
/// </para>
/// </remarks>
public abstract class PathFilterContractTests(SqlEngineFixture engine) : SalesContractBase(engine)
{
    protected override string Database => nameof(PathFilterContractTests);

    public static TheoryData<string> CaseIds() => [.. PathFilterFixture.CaseIds];

    // The cases

    [Theory]
    [MemberData(nameof(CaseIds))]
    public async Task ACaseGivesTheCustomersTheBranchesAndTheTotalsTheFileSays(string caseId)
    {
        var expected = PathFilterFixture.Expected(caseId);
        await SeedAsync(caseId);
        var context = PathFilterFixture.ContextOf(caseId);

        // The customers that are left, each with what it has of its orders, its open orders, and its large orders.
        var customers = await PageAsync(PathFilterFixture.Sales, context);
        Assert.True(customers.IsRead, customers.Failure?.Message);
        Assert.Equal(
            expected.GetProperty("customerRows").EnumerateArray().Select(row => string.Join(", ", row.EnumerateArray().Select(Shown))).ToArray(),
            Rows(customers));

        // Each branch: the orders a customer opens into, and the lines of each order, asked for one line at a time.
        // A row opens under the mark of the page it was taken from.
        foreach (var (branch, orders, lines) in new[] { ("orders", "orders", "lines"), ("open-orders", "open-orders", "open-lines"), ("large-orders", "large-orders", "large-lines") })
        {
            var opened = new SortedDictionary<long, List<long>>();
            for (var at = 0; at < customers.Rows.Count; at++)
            {
                var customer = RowAt(customers, at);
                var ofCustomer = await OpenAsync(PathFilterFixture.Sales, orders, [customer], context, customers.Version);
                Assert.True(ofCustomer.IsRead, ofCustomer.Failure?.Message);
                for (var order = 0; order < ofCustomer.Rows.Count; order++)
                {
                    var ofOrder = new List<long>();
                    for (long offset = 0; ; offset++)
                    {
                        var page = await OpenAsync(
                            PathFilterFixture.Sales, lines, [customer, RowAt(ofCustomer, order)], context, customers.Version, limit: 1, offset: offset);
                        Assert.True(page.IsRead, page.Failure?.Message);
                        Assert.True(page.Rows.Count <= 1);
                        ofOrder.AddRange(page.Rows.Select(Id));
                        if (!page.HasMore)
                        {
                            break;
                        }
                    }

                    opened[Id(ofCustomer.Rows[order])] = ofOrder;
                }
            }

            Assert.Equal(
                string.Join("; ", expected.GetProperty("expansions").GetProperty(branch).EnumerateObject()
                    .OrderBy(each => long.Parse(each.Name, CultureInfo.InvariantCulture))
                    .Select(each => $"{each.Name}: {string.Join(",", each.Value.EnumerateArray().Select(line => line.GetInt64()))}")),
                string.Join("; ", opened.Select(each => $"{each.Key}: {string.Join(",", each.Value)}")));
        }

        // What all customers come to together, in one row also where no customer is left.
        var totals = await PageAsync(PathFilterFixture.Totals, context);
        Assert.True(totals.IsRead, totals.Failure?.Message);
        Assert.Equal(
            string.Join(", ", expected.GetProperty("totals").EnumerateObject().Select(each => $"{each.Name}: {Shown(each.Value)}")),
            string.Join(", ", Assert.Single(totals.Rows).Values.Select(each => $"{each.Key}: {Shown(each.Value)}")));
    }

    [Fact]
    public async Task UnderASelectionEachCustomersShareIsOfWhatTheCustomersWithAMatchComeTo()
    {
        await SeedAsync();

        // Alice's widget comes to 100 and Bob's to 150. What each is a share of is what the two come to, and neither
        // what every customer comes to nor what their other lines come to.
        var shares = await PageAsync(PathFilterFixture.Shares, PathFilterFixture.ContextOf("base-required"));

        Assert.True(shares.IsRead, shares.Failure?.Message);
        Assert.Equal(["customer", "revenue", "of-all", "share"], shares.Rows[0].Values.Keys);
        Assert.Equal(["1, 100, 250, 0.4", "2, 150, 250, 0.6"], Rows(shares));

        // With nothing chosen, every customer has a row, and one with no order comes to nothing of the whole.
        var all = await PageAsync(PathFilterFixture.Shares, null);
        Assert.Equal(["1, 600, 1400, 0.4285714286", "2, 400, 1400, 0.2857142857", "3, 400, 1400, 0.2857142857", "4, null, 1400, null"], Rows(all));
    }

    // What an engine is asked

    [Fact]
    public async Task TheStatementsOfASelectionAreTheOnesKeptAndHoldNothingThatWasChosen()
    {
        var shop = await SeedAsync();
        var alice = Row("customers", "id", 1L);
        var statements = new[]
        {
            // Two paths that meet at an order: one read of the orders, of the period and with a line of the product.
            ("paths-same-order", await StatementAsync(shop.Names, PathFilterFixture.Sales, PathFilterFixture.ContextOf("same-order"), null)),

            // A filter on the open orders: the orders as they are, and beside them those the filter leaves.
            ("paths-local-open", await StatementAsync(shop.Names, PathFilterFixture.Sales, PathFilterFixture.ContextOf("local-open"), null)),

            // A count that shows no orders, of the customers that have one left: joined, and nothing counted for it.
            ("paths-count", await StatementAsync(shop.Names, PathFilterFixture.Count, PathFilterFixture.ContextOf("base-required"), null)),

            // A row opened through the open orders, and one of those opened into its lines.
            ("paths-open-orders", await StatementAsync(shop.Names, PathFilterFixture.Sales, PathFilterFixture.ContextOf("local-open"), "open-orders", alice)),
            (
                "paths-open-lines",
                await StatementAsync(shop.Names, PathFilterFixture.Sales, PathFilterFixture.ContextOf("local-open"), "open-lines", alice, Row("open-orders", "id", 101L))),
        };

        // What was chosen is sent as a value and is no part of what is written: neither the product, nor a day, nor
        // the order a row was opened under. Every statement is set against the one kept, so that all that differ are told.
        Assert.Multiple([.. statements.Select<(string Name, string Statement), Action>(each => () =>
        {
            Assert.DoesNotContain("'W'", each.Statement);
            Assert.DoesNotContain("2026", each.Statement);
            Assert.DoesNotContain("101", each.Statement);
            AssertStatement(each.Name, each.Statement);
        })]);
    }

    // The mark of a page

    [Fact]
    public async Task AnotherSelectionAnotherWayOrAnotherAnswerToWhetherAMatchIsNeededMakesTheRowsAboveStale()
    {
        await SeedAsync();
        var widget = PathFilterFixture.PathFilter("widget");
        QueryContext Chosen(params QueryPathFilter[] filters) => new() { PathFilters = filters };
        async Task<string> MarkAsync(QueryContext? context)
        {
            var page = await PageAsync(PathFilterFixture.Sales, context);
            Assert.True(page.IsRead, page.Failure?.Message);
            return page.Version!;
        }

        // The same selection twice is the same mark, however often it is asked.
        var mark = await MarkAsync(Chosen(widget));
        Assert.Equal(mark, await MarkAsync(Chosen(PathFilterFixture.PathFilter("widget"))));

        // Another product, another way to the lines, no match asked for, another ID, and nothing chosen are each another.
        var gadget = widget with { Condition = ExpressionText.Read("equals(product.code, \"G\")") };
        var others = new[]
        {
            await MarkAsync(Chosen(gadget)),
            await MarkAsync(Chosen(widget with { Through = ["open-orders", "lines"] })),
            await MarkAsync(Chosen(widget with { RequireMatch = false })),
            await MarkAsync(Chosen(widget with { Id = "another" })),
            await MarkAsync(Chosen(widget, PathFilterFixture.PathFilter("december"))),
            await MarkAsync(null),
        };
        Assert.DoesNotContain(mark, others);
        Assert.Equal(others.Length, others.Distinct().Count());

        // A row that was read under one selection is not opened under another: the orders it would open into are others.
        var customers = await PageAsync(PathFilterFixture.Sales, Chosen(widget));
        var alice = RowAt(customers, 0);
        var stale = await OpenAsync(PathFilterFixture.Sales, "orders", [alice], Chosen(gadget), customers.Version);
        Assert.Equal(QueryPageFailureCode.StaleRequest, stale.Failure?.Code);
        Assert.Empty(stale.Rows);
        var cleared = await OpenAsync(PathFilterFixture.Sales, "orders", [alice], null, customers.Version);
        Assert.Equal(QueryPageFailureCode.StaleRequest, cleared.Failure?.Code);

        // Under the selection it was read under, it opens.
        var opened = await OpenAsync(PathFilterFixture.Sales, "orders", [alice], Chosen(widget), customers.Version);
        Assert.True(opened.IsRead, opened.Failure?.Message);
        Assert.Equal([101L], opened.Rows.Select(Id));
    }
}
