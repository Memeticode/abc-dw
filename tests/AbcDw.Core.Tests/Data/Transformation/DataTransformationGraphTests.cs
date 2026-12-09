using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Transformation;

/// <summary>
/// What a graph of transformations tells: what each is built on, what is built on something,
/// the order to refresh in, and which transformations read each other in a circle.
/// </summary>
public sealed class DataTransformationGraphTests
{
    private static DataTransformationDependency Dataset(string source, string dataset) =>
        new(DataTransformationDependencyKind.SourceDataset, SourceDataset.RelationOf(source, dataset));

    private static DataTransformationDependency Reference(string id) =>
        new(DataTransformationDependencyKind.Reference, ReferenceData.TableOf(id));

    private static DataTransformationDependency HistoryOf(string reference) =>
        new(DataTransformationDependencyKind.Reference, ReferenceData.AuditTableOf(reference));

    private static DataTransformationDependency TableOf(string transformation) => new(
        DataTransformationDependencyKind.Transformation, DataTransformationInternalDefinition.OutputTableOf(transformation));

    private static DataTransformationGraph Graph(params (string Id, DataTransformationDependency[] Reads)[] transformations) =>
        new(transformations.ToDictionary(
            transformation => transformation.Id,
            transformation => (IReadOnlyList<DataTransformationDependency>)transformation.Reads));

    /// <summary>
    /// Customers and orders of an ERP system: sales orders are built on the customers, the
    /// orders, and a reference of currencies, and two more transformations on the sales
    /// orders. Stock levels are built on another system and have nothing to do with the rest.
    /// </summary>
    private static readonly (string Id, DataTransformationDependency[] Reads)[] Sales =
    [
        ("sales_orders", [TableOf("customers"), Dataset("erp", "orders"), Reference("currencies")]),
        ("stock_levels", [Dataset("wms", "stock")]),
        ("daily_sales", [TableOf("sales_orders")]),
        ("customers", [Dataset("erp", "customers")]),
        ("customer_activity", [TableOf("sales_orders")]),
    ];

    // What a transformation reads

    [Fact]
    public void ATransformationIsBuiltOnWhatItsOwnInputReadsInNameOrder()
    {
        var graph = Graph(Sales);

        Assert.Equal(
            [Reference("currencies"), Dataset("erp", "orders"), TableOf("customers")], graph.GetUpstream("sales_orders"));
        Assert.Equal([Dataset("erp", "customers")], graph.GetUpstream("customers"));
        Assert.Equal(
            ["customer_activity", "customers", "daily_sales", "sales_orders", "stock_levels"], graph.TransformationIds);
        Assert.True(graph.Contains("daily_sales"));
    }

    [Fact]
    public void EverythingUpstreamIsListedOnceWithTheNearestFirst()
    {
        var graph = Graph(Sales);

        Assert.Equal(
            [
                TableOf("sales_orders"),
                Reference("currencies"),
                Dataset("erp", "orders"),
                TableOf("customers"),
                Dataset("erp", "customers"),
            ],
            graph.GetUpstream("daily_sales", transitive: true));
        Assert.Equal([Dataset("wms", "stock")], graph.GetUpstream("stock_levels", transitive: true));
    }

    // What reads something

    [Fact]
    public void WhatReadsARelationIsToldForADatasetAReferenceAndATransformation()
    {
        var graph = Graph(Sales);

        Assert.Equal(["customers"], graph.GetDownstream(SourceDataset.RelationOf("erp", "customers")));
        Assert.Equal(["sales_orders"], graph.GetDownstream(ReferenceData.TableOf("currencies")));
        Assert.Equal(["customer_activity", "daily_sales"], graph.GetDownstream("sales_orders"));
        Assert.Equal(
            graph.GetDownstream("sales_orders"),
            graph.GetDownstream(DataTransformationInternalDefinition.OutputTableOf("sales_orders")));
        Assert.Empty(graph.GetDownstream("daily_sales"));
        Assert.Empty(graph.GetDownstream(SourceDataset.RelationOf("erp", "invoices")));
    }

    [Fact]
    public void EverythingAChangeReachesIsListedOnceWithTheNearestFirst()
    {
        var graph = Graph(Sales);

        Assert.Equal(
            ["customers", "sales_orders", "customer_activity", "daily_sales"],
            graph.GetDownstream(SourceDataset.RelationOf("erp", "customers"), transitive: true));
        Assert.Equal(
            ["sales_orders", "customer_activity", "daily_sales"],
            graph.GetDownstream(ReferenceData.TableOf("currencies"), transitive: true));
        Assert.Equal(["sales_orders", "customer_activity", "daily_sales"], graph.GetDownstream("customers", transitive: true));
        Assert.Empty(graph.GetDownstream("stock_levels", transitive: true));
    }

    [Fact]
    public void TheHistoryOfAReferenceIsARelationOfItsOwn()
    {
        var graph = Graph(("prices", [Reference("rates")]), ("rate_changes", [HistoryOf("rates")]));

        Assert.Equal(["prices"], graph.GetDownstream(ReferenceData.TableOf("rates")));
        Assert.Equal(["rate_changes"], graph.GetDownstream(ReferenceData.AuditTableOf("rates")));
    }

    // The order

    [Fact]
    public void TheOrderPutsEachAfterWhatItReadsAndTheEarlierIdFirstWhereThereIsAChoice()
    {
        var order = Graph(Sales).GetOrder();

        Assert.Equal(["customers", "sales_orders", "customer_activity", "daily_sales", "stock_levels"], order);
        Assert.Equal(order, Graph(Enumerable.Reverse(Sales).ToArray()).GetOrder());
        Assert.Empty(Graph(Sales).GetCycle());
    }

    [Fact]
    public void SomeOfTheTransformationsArePutInOrderByWhatTheyReadOfEachOther()
    {
        var graph = Graph(Sales);

        Assert.Equal(["sales_orders", "daily_sales"], graph.GetOrder(["daily_sales", "sales_orders", "daily_sales"]));
        Assert.Equal(["customers", "stock_levels"], graph.GetOrder(["stock_levels", "customers"]));

        // The daily sales read the customers only through the sales orders, which were not
        // given, so nothing but their IDs puts the two in order.
        Assert.Equal(["customers", "daily_sales"], graph.GetOrder(["daily_sales", "customers"]));
        Assert.Empty(graph.GetOrder([]));
        Assert.Equal(
            "Transformation 'invoices' is not registered.",
            Assert.Throws<InvalidOperationException>(() => graph.GetOrder(["customers", "invoices"])).Message);
    }

    [Fact]
    public void ACircleAmongOthersDoesNotKeepTheRestFromBeingPutInOrder()
    {
        var graph = Graph(
            ("beta", [TableOf("alpha")]),
            ("alpha", [TableOf("beta")]),
            ("orders", [Dataset("erp", "orders")]),
            ("totals", [TableOf("orders")]),
            ("audit", [TableOf("alpha"), TableOf("totals")]));

        // The audit reads one of the circle. While that one is not among those given, only the totals hold it up.
        Assert.Equal(["orders", "totals"], graph.GetOrder(["totals", "orders"]));
        Assert.Equal(["orders", "totals", "audit"], graph.GetOrder(["audit", "orders", "totals"]));

        Assert.Throws<InvalidOperationException>(() => graph.GetOrder());
        Assert.Equal(
            "The transformations cannot be put in order, because transformation 'alpha' reads 'beta', which reads 'alpha'.",
            Assert.Throws<InvalidOperationException>(() => graph.GetOrder(["audit", "alpha", "beta"])).Message);
    }

    [Fact]
    public void ATransformationReachedByTwoRoutesIsPlacedAndListedOnce()
    {
        var graph = Graph(
            ("totals", [TableOf("north"), TableOf("south")]),
            ("south", [TableOf("orders")]),
            ("north", [TableOf("orders")]),
            ("orders", [Dataset("erp", "orders")]));

        Assert.Equal(["orders", "north", "south", "totals"], graph.GetOrder());
        Assert.Equal(["north", "south", "totals"], graph.GetDownstream("orders", transitive: true));
        Assert.Equal(
            [TableOf("north"), TableOf("south"), TableOf("orders"), Dataset("erp", "orders")],
            graph.GetUpstream("totals", transitive: true));
    }

    [Fact]
    public void WhatIsReachedBothDirectlyAndThroughAnotherIsListedOnceWhereItIsNearest()
    {
        var graph = Graph(
            ("orders", [Dataset("erp", "orders")]),
            ("open_orders", [TableOf("orders")]),
            ("backlog", [TableOf("open_orders"), TableOf("orders")]));

        Assert.Equal(
            [TableOf("open_orders"), TableOf("orders"), Dataset("erp", "orders")],
            graph.GetUpstream("backlog", transitive: true));
        Assert.Equal(["backlog", "open_orders"], graph.GetDownstream("orders", transitive: true));
        Assert.Equal(["orders", "open_orders", "backlog"], graph.GetOrder());
    }

    [Fact]
    public void ATableThatNoTransformationOfTheGraphPublishesIsReadAndHoldsNothingUp()
    {
        var graph = Graph(("report", [TableOf("gone")]));

        Assert.Equal([TableOf("gone")], graph.GetUpstream("report", transitive: true));
        Assert.Equal(["report"], graph.GetDownstream(DataTransformationInternalDefinition.OutputTableOf("gone")));
        Assert.Equal(["report"], graph.GetOrder());
        Assert.Empty(graph.GetCycle());
    }

    [Fact]
    public void AGraphOfNoTransformationsHasNothingToTell()
    {
        var graph = Graph();

        Assert.Empty(graph.TransformationIds);
        Assert.Empty(graph.GetOrder());
        Assert.Empty(graph.GetCycle());
        Assert.Empty(graph.GetDownstream(SourceDataset.RelationOf("erp", "orders"), transitive: true));
    }

    // Transformations that read each other in a circle

    [Fact]
    public void TransformationsThatReadEachOtherInACircleAreNamedAndCannotBePutInOrder()
    {
        // Three read each other in a circle. A fourth reads one of them, and a fifth nothing.
        var graph = Graph(
            ("beta", [TableOf("gamma")]),
            ("gamma", [TableOf("alpha"), Dataset("erp", "orders")]),
            ("alpha", [TableOf("beta")]),
            ("delta", [TableOf("alpha")]),
            ("epsilon", [Dataset("erp", "orders")]));

        Assert.Equal(["alpha", "beta", "gamma"], graph.GetCycle());
        var refusal = Assert.Throws<InvalidOperationException>(() => graph.GetOrder());
        Assert.Equal(
            "The transformations cannot be put in order, because transformation 'alpha' reads 'beta', " +
            "which reads 'gamma', which reads 'alpha'.",
            refusal.Message);

        // What is upstream and downstream can still be told, each thing once.
        Assert.Equal(
            [TableOf("alpha"), TableOf("beta"), TableOf("gamma"), Dataset("erp", "orders")],
            graph.GetUpstream("delta", transitive: true));
        Assert.Equal(["delta", "gamma", "beta", "alpha"], graph.GetDownstream("alpha", transitive: true));
    }

    [Fact]
    public void ATransformationThatReadsItsOwnTableIsACircleOfOne()
    {
        var graph = Graph(("totals", [TableOf("totals"), Dataset("erp", "orders")]), ("orders", [Dataset("erp", "orders")]));

        Assert.Equal(["totals"], graph.GetCycle());
        Assert.Equal(["totals"], graph.GetCycle("totals"));
        Assert.Empty(graph.GetCycle("orders"));
        Assert.Equal(
            "The transformations cannot be put in order, because transformation 'totals' reads its own table.",
            Assert.Throws<InvalidOperationException>(() => graph.GetOrder()).Message);
    }

    [Fact]
    public void ACircleIsNamedFromItsEarliestIdWhateverLeadsToIt()
    {
        // The audit is not in the circle: it reads one that is, and its ID comes before theirs.
        var graph = Graph(("audit", [TableOf("zeta")]), ("zeta", [TableOf("beta")]), ("beta", [TableOf("zeta")]));

        Assert.Equal(["beta", "zeta"], graph.GetCycle());
    }

    [Fact]
    public void OfTwoCirclesTheSameOneIsNamedEveryTime()
    {
        (string Id, DataTransformationDependency[] Reads)[] circles =
        [
            ("yin", [TableOf("yang")]),
            ("yang", [TableOf("yin")]),
            ("north", [TableOf("south")]),
            ("south", [TableOf("north")]),
        ];

        Assert.Equal(["north", "south"], Graph(circles).GetCycle());
        Assert.Equal(["north", "south"], Graph(Enumerable.Reverse(circles).ToArray()).GetCycle());
    }

    // A transformation that is yet to be registered or changed

    [Fact]
    public void TheGraphAsItWouldBeHasTheNewTransformationAndTheGraphItCameFromDoesNot()
    {
        var graph = Graph(Sales);

        var with = graph.With("monthly_sales", [TableOf("daily_sales"), Reference("currencies")]);

        Assert.True(with.Contains("monthly_sales"));
        Assert.Equal(
            ["customers", "sales_orders", "customer_activity", "daily_sales", "monthly_sales", "stock_levels"],
            with.GetOrder());
        Assert.Equal(
            ["monthly_sales", "sales_orders", "customer_activity", "daily_sales"],
            with.GetDownstream(ReferenceData.TableOf("currencies"), transitive: true));
        Assert.Empty(with.GetCycle("monthly_sales"));

        Assert.False(graph.Contains("monthly_sales"));
        Assert.Equal(["sales_orders"], graph.GetDownstream(ReferenceData.TableOf("currencies")));
        Assert.Empty(graph.GetDownstream("daily_sales"));
    }

    [Fact]
    public void ATransformationThatIsToReadSomethingElseNoLongerReadsWhatItDid()
    {
        var changed = Graph(Sales).With("sales_orders", [Dataset("erp", "orders")]);

        Assert.Equal([Dataset("erp", "orders")], changed.GetUpstream("sales_orders"));
        Assert.Empty(changed.GetDownstream("customers"));
        Assert.Empty(changed.GetDownstream(ReferenceData.TableOf("currencies")));
        Assert.Equal(["customer_activity", "daily_sales"], changed.GetDownstream("sales_orders"));
    }

    [Fact]
    public void ATransformationThatWouldReadItsOwnTableThroughOthersIsToldBeforeItIsChanged()
    {
        var graph = Graph(Sales);

        // The customers are to be worked out from the daily sales, which are built on them.
        var changed = graph.With("customers", [TableOf("daily_sales"), Dataset("erp", "customers")]);

        Assert.Equal(["customers", "daily_sales", "sales_orders"], changed.GetCycle("customers"));
        Assert.Equal(["sales_orders", "customers", "daily_sales"], changed.GetCycle("sales_orders"));
        Assert.Equal(["customers", "daily_sales", "sales_orders"], changed.GetCycle());

        // One that reads a transformation of the circle is not part of it, and one that has
        // nothing to do with it is not either.
        Assert.Empty(changed.GetCycle("customer_activity"));
        Assert.Empty(changed.GetCycle("stock_levels"));
        Assert.Empty(graph.GetCycle("customers"));
    }

    [Fact]
    public void OfTheCirclesATransformationIsPartOfTheShortestIsTold()
    {
        // The hub and the near one read each other. The hub also reads the far one, which
        // reads it back through the one in the middle.
        var graph = Graph(
            ("hub", [TableOf("far"), TableOf("near")]),
            ("near", [TableOf("hub")]),
            ("far", [TableOf("middle")]),
            ("middle", [TableOf("hub")]));

        Assert.Equal(["hub", "near"], graph.GetCycle("hub"));
        Assert.Equal(["far", "middle", "hub"], graph.GetCycle("far"));
    }

    // What is not in the graph

    [Fact]
    public void ATransformationTheGraphDoesNotHaveCannotBeAskedAbout()
    {
        var graph = Graph(Sales);

        var upstream = Assert.Throws<InvalidOperationException>(() => graph.GetUpstream("invoices"));
        var downstream = Assert.Throws<InvalidOperationException>(() => graph.GetDownstream("invoices", transitive: true));

        Assert.Equal("Transformation 'invoices' is not registered.", upstream.Message);
        Assert.Equal(upstream.Message, downstream.Message);
        Assert.Equal(upstream.Message, Assert.Throws<InvalidOperationException>(() => graph.GetCycle("invoices")).Message);
        Assert.False(graph.Contains("invoices"));
    }
}
