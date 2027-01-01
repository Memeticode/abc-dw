using AbcDw.Core.Tests.Semantic.Query;
using AbcDw.Semantic;
using Xunit;
using static AbcDw.Core.Tests.Semantic.Binding.BindingFixture;

namespace AbcDw.Core.Tests.Semantic.Binding;

/// <summary>
/// A described query found in the data: where every value comes from and which rows go into
/// it. A catalog kept in memory stands for the database, which is never asked.
/// </summary>
public sealed class QueryBindingTests
{
    private static QueryPlan Bound(string json, SemanticLayer? layer = null, BindingCatalog? catalog = null, QueryContext? context = null)
    {
        var binding = QueryFixtures.Parse(json).Bind(layer ?? Layer(), catalog ?? Catalog(), context);
        Assert.Empty(binding.Description.Errors);
        Assert.Empty(binding.Diagnostics);
        Assert.True(binding.IsBound);
        return binding.Plan!;
    }

    private static PlannedNode Child(PlannedNode node, string id) => node.Children.Single(child => child.Node.Id == id).Node;

    private static PlannedOutput Output(PlannedNode node, string id) => node.Outputs.Single(output => output.Id == id);

    /// <summary>The one measure an output is.</summary>
    private static PlannedMeasure Measure(PlannedOutput output) => Assert.IsType<PlannedMeasure>(output.Value);

    private static PlannedMeasure Measure(PlannedNode node, string id) => Measure(Output(node, id));

    /// <summary>The measure that is divided and the one it is divided by, of an output that is a division of two measures.</summary>
    private static PlannedMeasure[] Divided(PlannedNode node, string id)
    {
        var division = Assert.IsType<PlannedFunction>(Output(node, id).Value);
        Assert.Equal(("divide", 2), (division.Function, division.Arguments.Count));
        return division.Arguments.Select(part => Assert.IsType<PlannedMeasure>(part)).ToArray();
    }

    /// <summary>The measures an expression about all the members is made of.</summary>
    private static IEnumerable<PlannedMeasure> Measures(PlannedExpression expression) => expression switch
    {
        PlannedMeasure measure => [measure],
        PlannedFunction function => function.Arguments.SelectMany(Measures),
        _ => [],
    };

    /// <summary>A column as the alias and the name it is read under.</summary>
    private static string Said(PlannedExpression? expression) => expression switch
    {
        PlannedColumn column => $"{column.Alias}.{column.Column.Name}",
        PlannedConstant constant => $":{constant.Parameter}",
        PlannedFunction function => $"{function.Function}({string.Join(", ", function.Arguments.Select(Said))})",
        PlannedRank rank => $"{rank.Function}({Said(rank.Value)}) in {rank.Groups} among {rank.Node}",
        PlannedRelatedValue related => $"{Said(related.Measure)} of {related.Input}",
        PlannedMeasure measure => $"{measure.Aggregate}({Said(measure.Argument)})",
        _ => "",
    };

    /// <summary>The rows above that members are within, each as its node and the parameters asked for.</summary>
    private static string[] Rows(PlannedMembership members) =>
        members.Rows.Select(row => $"{row.Node}: {string.Join(", ", row.Values.Select(value => $"{Said(value.Expression)} is :{value.Parameter}"))}").ToArray();

    private static string[] Predicates(PlannedMembership members) =>
        members.Predicates.Select(predicate => $"{predicate.Origin} {predicate.Reference}: {Said(predicate.Condition)}").ToArray();

    /// <summary>The conditions with their parameters unnumbered, where a test is not about which parameter holds a value.</summary>
    private static string[] Conditions(PlannedMembership members) =>
        Predicates(members).Select(said => System.Text.RegularExpressions.Regex.Replace(said, @":c\d+", ":c")).ToArray();

    // The fixtures

    [Theory]
    [InlineData("calls-by-country")]
    [InlineData("hot-leads")]
    public void AQueryIsBoundAsItsPlanSays(string name)
    {
        var plan = Bound(QueryFixtures.Read($"{name}.query.json"));

        IsAsKept(name, plan);
    }

    [Fact]
    public void TheCustomersWithWhatTheyHaveOfTheirOrdersAreBoundAsTheirPlanSays()
    {
        var plan = Spending(QueryFixtures.Read("customer-orders.query.json"));

        IsAsKept("customer-orders", plan);
    }

    [Fact]
    public void EveryValueIsFoundInTheColumnItsFieldIsMappedTo()
    {
        var countries = Bound(QueryFixtures.Read("calls-by-country.query.json")).Root;
        var states = Child(countries, "states");
        var calls = Child(states, "calls");

        // The calls are read from the relation their population is mapped to, whatever it is called.
        Assert.All(new[] { countries, states, calls }, node =>
        {
            Assert.Equal(("call", new SqlObjectName("warehouse", "fact_contact"), "t0"), (node.Source.Entity, node.Source.Relation, node.Source.Alias));
            Assert.Equal(new PlannedKeyColumn("id", new("contact_key"), ValueKind.Integer, SqlDataKind.Int64), Assert.Single(node.Source.Key));
        });

        // The country and the state of the person are read from one join, by the one way to it.
        var join = Assert.Single(states.Source.Joins);
        Assert.Equal(["person"], join.Path);
        Assert.Equal(("j1", "t0", "callee_ref", "person", new SqlObjectName("crm", "party"), "party_key"),
            (join.Alias, join.FromAlias, join.FromColumn.Name, join.Entity, join.Relation, join.KeyColumn.Name));
        Assert.Equal("j1.nation", Said(Output(countries, "label").Value));
        Assert.Equal("j1.region", Said(Output(states, "label").Value));
        Assert.Equal(["countries: j1.nation is :countries.country"], Rows(states.Members));

        // Every column a node reads is listed, shown or not: the status is read to tell the hot leads.
        Assert.Equal(["callee_ref", "contact_key", "outcome"], countries.Source.Columns.Select(column => column.Name));
        Assert.Equal(["nation", "party_key", "region"], join.Columns.Select(column => column.Name));

        // A member shows its fields, and the way to the name of its person goes through the same join.
        Assert.Equal(["t0.contact_key", "j1.full_name", "t0.outcome"], calls.Outputs.Select(output => Said(output.Value)));
        Assert.Equal(["full_name", "nation", "party_key", "region"], Assert.Single(calls.Source.Joins).Columns.Select(column => column.Name));
    }

    [Fact]
    public void ARowIsToldByItsKeyOrItsSegmentsWhetherShownOrNot()
    {
        var countries = Bound(QueryFixtures.Read("calls-by-country.query.json")).Root;
        var calls = Child(Child(countries, "states"), "calls");

        // A row of a country is told by the country, which may be nothing: such a row is a row of its own.
        var country = Assert.Single(countries.Identity);
        Assert.Equal(("country", "countries.country", "j1.nation", true, "label"),
            (country.Component, country.Parameter, Said(country.Expression), country.IsNullable, country.Output));

        // A call is told by its key. Reading it takes the country and the state it is under, each of which may be nothing.
        var key = Assert.Single(calls.Identity);
        Assert.Equal(("id", "calls.id", "t0.contact_key", false, "call-id"), (key.Component, key.Parameter, Said(key.Expression), key.IsNullable, key.Output));
        Assert.Equal(
            [
                new PlannedAncestor("countries", [new("country", "countries.country", ValueKind.Text, true)]),
                new PlannedAncestor("states", [new("state", "states.state", ValueKind.Text, true)]),
            ],
            calls.Ancestors.Select(above => above with { Identity = above.Identity }),
            (one, other) => one.Node == other.Node && one.Identity.SequenceEqual(other.Identity));
        Assert.Empty(countries.Ancestors);

        // A key that no field shows is read all the same, and orders the rows that are equal by all else.
        var hidden = Bound(
            """{ "root": { "id": "calls", "kind": "members", "source": { "population": "calls" }, "fields": [{ "id": "status", "path": "status" }], "sorts": [{ "output": "status", "direction": "descending" }] } }""").Root;
        Assert.Equal(("id", "t0.contact_key", null), (hidden.Identity[0].Component, Said(hidden.Identity[0].Expression), hidden.Identity[0].Output));
        Assert.Equal(
            [new PlannedSort("status", null, QuerySortDirection.Descending, false), new PlannedSort(null, "id", QuerySortDirection.Ascending, true)],
            hidden.Sorts);
        Assert.Contains("contact_key", hidden.Source.Columns.Select(column => column.Name));
    }

    [Fact]
    public void ASegmentThatRanksIsBoundWithTheMembersOfTheNodeThatAsksForIt()
    {
        var ranked = CallFixture.Calls with
        {
            PopulationSegmentFields =
            [
                .. CallFixture.Calls.PopulationSegmentFields,
                new() { Id = "tenth", Kind = ValueKind.Integer, Expression = CallFixture.Apply("decile", CallFixture.Field("duration")) },
                new() { Id = "fifth", Kind = ValueKind.Integer, Expression = CallFixture.Apply("ntile", CallFixture.Field("duration"), CallFixture.Value(ValueKind.Integer, "5")) },
                new() { Id = "placed-in", Kind = ValueKind.Integer, Expression = CallFixture.Apply("year", CallFixture.Field("placed-on")) },
            ],
        };
        var plan = Bound(
            """
            {
              "root": {
                "id": "tenths", "kind": "aggregate", "source": { "population": "calls" },
                "filter": "greater-than(duration, 20)",
                "segments": [{ "id": "tenth", "segment": "tenth" }, { "id": "year", "segment": "placed-in" }],
                "attributes": [{ "id": "calls", "attribute": "total-calls" }],
                "children": [{ "scope": "parentMembers", "node": {
                  "id": "fifths", "kind": "aggregate", "source": { "population": "calls" },
                  "filter": "equals(status, \"hot\")",
                  "segments": [{ "id": "fifth", "segment": "fifth" }],
                  "attributes": [{ "id": "calls", "attribute": "total-calls" }] } }]
              }
            }
            """,
            Layer(CallFixture.CallModel(ranked)));
        var tenths = plan.Root;
        var fifths = Child(tenths, "fifths");

        // A rank is among the members of the node that asks for it: everything that narrows them, and no row of its own.
        var tenth = Assert.IsType<PlannedRank>(tenths.Identity[0].Expression);
        Assert.Equal(
            ("decile", "t0.seconds", 10, "tenths", ValueKind.Integer),
            (tenth.Function, Said(tenth.Value), tenth.Groups, tenth.Node, tenth.Kind));
        Assert.Same(tenths.Members, tenth.Among);
        Assert.Equal(["NodeFilter tenths: greater-than(t0.seconds, :c)"], Conditions(tenth.Among));
        Assert.Same(tenth, Output(tenths, "tenth").Value);

        // A part of a date is a whole number worked out for each member, and takes no other member to tell.
        var year = Assert.IsType<PlannedFunction>(tenths.Identity[1].Expression);
        Assert.Equal(("year(t0.made_on)", ValueKind.Integer), (Said(year), year.Kind));

        // The node below is read within a row of the node above, whose rank is still the one that node gave: among
        // its members, as the node below finds them, and none of what the node below adds.
        var within = Assert.Single(fifths.Members.Rows);
        Assert.Equal(
            ["tenths: decile(t0.seconds) in 10 among tenths is :tenths.tenth, year(t0.made_on) is :tenths.placed-in"], Rows(fifths.Members));
        var above = Assert.IsType<PlannedRank>(within.Values[0].Expression);
        Assert.Equal(["NodeFilter tenths: greater-than(t0.seconds, :c)"], Conditions(above.Among));
        Assert.Empty(above.Among.Rows);

        // Its own rank is among its own members: those of the row above, and its own filter.
        var fifth = Assert.IsType<PlannedRank>(fifths.Identity[0].Expression);
        Assert.Equal(("ntile", 5, "fifths"), (fifth.Function, fifth.Groups, fifth.Node));
        Assert.Same(fifths.Members, fifth.Among);
        Assert.Equal(
            ["NodeFilter tenths: greater-than(t0.seconds, :c)", "NodeFilter fifths: equals(t0.outcome, :c)"],
            Conditions(fifth.Among));

        // The plan says it in words.
        var text = plan.ToText();
        Assert.Contains("tenth = decile(t0.seconds) among the members of tenths, Integer, may be empty, as :tenths.tenth below, shown as tenth", text);
        Assert.Contains("placed-in = year(t0.made_on), Integer, may be empty, as :tenths.placed-in below, shown as year", text);
        Assert.Contains("fifth = ntile(t0.seconds, 5) among the members of fifths, Integer, may be empty", text);
        Assert.Contains(
            "is within the row of tenths: tenth = decile(t0.seconds) among the members of tenths is :tenths.tenth, or both are nothing, " +
            "placed-in = year(t0.made_on) is :tenths.placed-in, or both are nothing",
            text);
    }

    [Fact]
    public void AMeasureIsWorkedOutByTheExpressionAllCallsDeclareOverTheMembersItsFilterLetsIn()
    {
        var states = Child(Bound(QueryFixtures.Read("calls-by-country.query.json")).Root, "states");
        var hot = Measure(states, "hot");

        // Where it is declared, and what works it out.
        Assert.Equal((PopulationRef.Of("calls"), "total-calls", "count", null, ValueKind.Integer),
            (hot.DeclaredBy, hot.Attribute, hot.Aggregate, hot.Argument, hot.Kind));

        // Whose rows it counts: the hot leads, by the filter the measure states, of this state of this country.
        Assert.Equal(["Measure equals(status, \"hot\"): equals(t0.outcome, :c2)"], Predicates(hot.Members));
        Assert.Equal(["countries: j1.nation is :countries.country"], Rows(hot.Members));
        Assert.True(hot.IsPerRow);
    }

    [Fact]
    public void EachPartOfADivisionCountsItsOwnRows()
    {
        var states = Child(Bound(QueryFixtures.Read("calls-by-country.query.json")).Root, "states");

        // The rate: the hot leads of the row over the calls of the row.
        var rate = Divided(states, "hot-rate");
        Assert.Equal(["Measure equals(status, \"hot\"): equals(t0.outcome, :c3)"], Predicates(rate[0].Members));
        Assert.Empty(Predicates(rate[1].Members));
        Assert.All(rate, part => Assert.True(part.IsPerRow));

        // The share of the row above: the calls of the row over the calls of its country, which is one number for all the states of a page.
        var share = Divided(states, "share-of-parent");
        Assert.Equal((QueryMeasureScope.Current, true), (share[0].Scope, share[0].IsPerRow));
        Assert.Equal((QueryMeasureScope.Parent, false), (share[1].Scope, share[1].IsPerRow));
        Assert.Equal(["countries: j1.nation is :countries.country"], Rows(share[0].Members));
        Assert.Equal(["countries: j1.nation is :countries.country"], Rows(share[1].Members));
    }

    [Fact]
    public void OtherNamesInTheDataChangeThePlanAndNothingOfTheDescription()
    {
        var query = QueryFixtures.Parse(QueryFixtures.Read("calls-by-country.query.json"));
        var renamed = Layer(
            null,
            Mapped("calls", "landed", "t_0041", ("id", "c1"), ("status", "c2"), ("duration", "c3"), ("placed-on", "c4"), ("person", "c5")),
            Mapped("people", "landed", "t_0042", ("id", "k"), ("name", "n"), ("country", "a"), ("state", "b")));
        var elsewhere = Catalog(
            Relation("landed", "t_0041", CatalogRelationKind.Transformation, ["c1"],
                ("c1", SqlDataKind.Int64, false), ("c2", SqlDataKind.String, true), ("c3", SqlDataKind.Decimal, true), ("c4", SqlDataKind.Date, true), ("c5", SqlDataKind.Int32, true)),
            Relation("landed", "t_0042", CatalogRelationKind.SourceDataset, null,
                ("k", SqlDataKind.Int32, false), ("n", SqlDataKind.String, true), ("a", SqlDataKind.String, true), ("b", SqlDataKind.String, true)));

        var one = query.Bind(Layer(), Catalog());
        var other = query.Bind(renamed, elsewhere);

        Assert.True(other.IsBound);
        Assert.Equal(SemanticQueryDocument.Write(one.Description), SemanticQueryDocument.Write(other.Description));
        Assert.Equal(QueryFixtures.Read("calls-by-country.description.json"), SemanticQueryDocument.Write(other.Description));

        // The plan is the same plan in other columns: put the names back, and the two read alike down to what they were made from.
        var text = other.Plan!.ToText();
        Assert.NotEqual(one.Plan!.ToText(), text);
        Assert.Contains("reads entity 'call' from landed.t_0041 as t0 (c1, c2, c5)", text);
        var samePlan = text[..text.IndexOf("made from", StringComparison.Ordinal)]
            .Replace("landed.t_0041", "warehouse.fact_contact").Replace("landed.t_0042", "crm.party")
            .Replace("j1.k", "j1.party_key").Replace("j1.n,", "j1.full_name,").Replace("j1.n\n", "j1.full_name\n").Replace("j1.a", "j1.nation").Replace("j1.b", "j1.region")
            .Replace("t0.c1", "t0.contact_key").Replace("t0.c2", "t0.outcome").Replace("t0.c5", "t0.callee_ref")
            .Replace("(c1, c2, c5)", "(callee_ref, contact_key, outcome)").Replace("(c1)", "(contact_key)").Replace("(k)", "(party_key)")
            .Replace("(a, k)", "(nation, party_key)").Replace("(a, b, k)", "(nation, party_key, region)").Replace("(a, b, k, n)", "(full_name, nation, party_key, region)");
        Assert.Equal(one.Plan.ToText()[..one.Plan.ToText().IndexOf("made from", StringComparison.Ordinal)], samePlan);
    }

    // Which rows count

    private static readonly QueryContext ThisYearAndAnswered = new()
    {
        Restrictions =
        [
            new("answered", "call", CallFixture.Apply("not-equals", CallFixture.Field("status"), CallFixture.Value(ValueKind.Text, "missed"))),
        ],
        Filters =
        [
            new("period", "call", CallFixture.Apply("greater-than-or-equals", CallFixture.Field("placed-on"), CallFixture.Value(ValueKind.Date, "2026-01-01"))),
        ],
    };

    private const string StatesWithEveryShare =
        """
        {
          "root": {
            "id": "countries", "kind": "aggregate", "source": { "population": "calls" },
            "segments": [{ "id": "label", "segment": "country" }],
            "children": [{
              "scope": "parentMembers",
              "node": {
                "id": "states", "kind": "aggregate", "source": { "population": "calls" },
                "filter": "greater-than(duration, 60)",
                "segments": [{ "id": "label", "segment": "state" }],
                "attributes": [{ "id": "average", "attribute": "average-duration" }],
                "calculations": [
                  { "id": "of-country", "divide": [{ "attribute": "total-calls", "scope": "current" }, { "attribute": "total-calls", "scope": "parent" }] },
                  { "id": "of-all", "divide": [{ "attribute": "total-calls", "scope": "current" }, { "attribute": "total-calls", "scope": "total" }] },
                  { "id": "average-above", "measure": { "attribute": "average-duration", "scope": "parent" } }
                ]
              }
            }]
          }
        }
        """;

    [Fact]
    public void WhatTheApplicationRequiresHoldsForEveryMeasureWhateverItIsOver()
    {
        var plan = Bound(StatesWithEveryShare, context: ThisYearAndAnswered);
        var states = Child(plan.Root, "states");
        var ofCountry = Divided(states, "of-country");
        var ofAll = Divided(states, "of-all");

        // The row itself: the restriction, the filter, the node's own filter, within its country.
        Assert.Equal(
            [
                "Restriction answered: not-equals(t0.outcome, :c", "Filter period: greater-than-or-equals(t0.made_on, :c",
                "NodeFilter states: greater-than(t0.seconds, :c",
            ],
            Predicates(ofCountry[0].Members).Select(said => said[..said.LastIndexOf(":c", StringComparison.Ordinal)] + ":c"));
        Assert.Equal(["countries: j1.nation is :countries.country"], Rows(ofCountry[0].Members));

        // The row above: without the filter of the node below, and still with what the context gives.
        Assert.Equal(
            [PredicateOrigin.Restriction, PredicateOrigin.Filter], ofCountry[1].Members.Predicates.Select(predicate => predicate.Origin));
        Assert.Equal(["countries: j1.nation is :countries.country"], Rows(ofCountry[1].Members));

        // All rows: no row above, and every condition, the node's own filter among them.
        Assert.Equal(
            [PredicateOrigin.Restriction, PredicateOrigin.Filter, PredicateOrigin.NodeFilter], ofAll[1].Members.Predicates.Select(predicate => predicate.Origin));
        Assert.Empty(Rows(ofAll[1].Members));
        Assert.False(ofAll[1].IsPerRow);

        // No measure of the plan is without the restriction.
        var measures = states.Outputs.SelectMany(output => Measures(output.Value)).ToArray();
        Assert.Equal(6, measures.Length);
        Assert.All(measures, measure => Assert.Contains(measure.Members.Predicates, predicate => predicate is { Origin: PredicateOrigin.Restriction, Reference: "answered" }));
        Assert.Contains(states.Members.Predicates, predicate => predicate.Origin is PredicateOrigin.Restriction);

        // The values the conditions state are parameters, and no text of the plan holds one.
        Assert.Contains(plan.Constants, constant => constant is { Kind: ValueKind.Text, Text: "missed" });
        Assert.Contains(plan.Constants, constant => constant is { Kind: ValueKind.Date, Text: "2026-01-01" });
        Assert.DoesNotContain("missed", plan.ToText());
        Assert.DoesNotContain("2026-01-01", plan.ToText());
    }

    [Fact]
    public void AnAverageIsWorkedOutFromTheValuesOfItsOwnRows()
    {
        var states = Child(Bound(StatesWithEveryShare).Root, "states");
        var ofTheRow = Measure(states, "average");
        var ofTheRowAbove = Measure(states, "average-above");

        // Both are the average of the durations of the calls they are over, never an average of averages.
        Assert.All(new[] { ofTheRow, ofTheRowAbove }, measure =>
            Assert.Equal(("average", "t0.seconds", ValueKind.Number), (measure.Aggregate, Said(measure.Argument), measure.Kind)));
        Assert.True(ofTheRow.IsPerRow);
        Assert.Equal(["NodeFilter states: greater-than(t0.seconds, :c)"], Conditions(ofTheRow.Members));
        Assert.False(ofTheRowAbove.IsPerRow);
        Assert.Empty(Predicates(ofTheRowAbove.Members));
        Assert.Equal(["countries: j1.nation is :countries.country"], Rows(ofTheRowAbove.Members));
    }

    [Fact]
    public void ATotalUnderAMemberIsOfAllTheMembersThereWere()
    {
        var calls = Bound(
            """
            {
              "root": {
                "id": "calls", "kind": "members", "source": { "population": "calls" }, "filter": "equals(status, \"hot\")",
                "fields": [{ "id": "status", "path": "status" }],
                "children": [{ "scope": "parentMembers", "node": {
                    "id": "of-the-call", "kind": "aggregate", "source": { "population": "calls" },
                    "calculations": [
                      { "id": "this", "measure": { "attribute": "total-calls", "scope": "current" } },
                      { "id": "above", "measure": { "attribute": "total-calls", "scope": "parent" } },
                      { "id": "all", "measure": { "attribute": "total-calls", "scope": "total" } }
                    ] } }]
              }
            }
            """).Root;
        var ofTheCall = Child(calls, "of-the-call");

        // Under one call: the call itself, by its key.
        Assert.Equal(["calls: t0.contact_key is :calls.id"], Rows(Measure(ofTheCall, "this").Members));
        Assert.Equal(["calls: t0.contact_key is :calls.id"], Rows(Measure(ofTheCall, "above").Members));

        // A total has no row above it, not even the one member: it is of every hot lead, and so the same under each of them.
        var all = Measure(ofTheCall, "all");
        Assert.Empty(Rows(all.Members));
        Assert.Equal(["NodeFilter calls: equals(t0.outcome, :c)"], Conditions(all.Members));
        Assert.Empty(ofTheCall.Identity);
        Assert.Equal(new PlannedAncestor("calls", []).Node, Assert.Single(ofTheCall.Ancestors).Node);
        Assert.Equal(new PlannedAncestorValue("id", "calls.id", ValueKind.Integer, false), Assert.Single(ofTheCall.Ancestors[0].Identity));
    }

    [Fact]
    public void WhatOneChildFiltersIsNoConditionOfItsSibling()
    {
        var countries = Bound(
            """
            {
              "root": {
                "id": "countries", "kind": "aggregate", "source": { "population": "calls" },
                "segments": [{ "id": "label", "segment": "country" }],
                "children": [
                  { "scope": "parentMembers", "node": { "id": "long", "kind": "members", "source": { "population": "calls" },
                      "filter": "greater-than(duration, 60)", "fields": [{ "id": "duration", "path": "duration" }] } },
                  { "scope": "parentMembers", "node": { "id": "short", "kind": "aggregate", "source": { "population": "calls" },
                      "filter": "less-than(duration, 10)", "attributes": [{ "id": "calls", "attribute": "total-calls" }] } }
                ]
              }
            }
            """).Root;

        Assert.Equal(["NodeFilter long: greater-than(t0.seconds, :c0)"], Predicates(Child(countries, "long").Members));
        Assert.Equal(["NodeFilter short: less-than(t0.seconds, :c1)"], Predicates(Child(countries, "short").Members));
    }

    // From one entity to another

    private static readonly SemanticLayer Shop = Layer(
        QueryFixtures.Shop,
        Mapped("customers", "crm", "account", ("id", "account_no"), ("name", "title")),
        Mapped("orders", "warehouse", "fact_sale", ("id", "sale_key"), ("status", "state_code"), ("amount", "net"), ("customer", "account_ref")));

    private static readonly BindingCatalog ShopCatalog = Catalog(
        Relation("crm", "account", CatalogRelationKind.Reference, ["account_no"], ("account_no", SqlDataKind.Int32, false), ("title", SqlDataKind.String, true)),
        Relation("warehouse", "fact_sale", CatalogRelationKind.Transformation, ["sale_key"],
            ("sale_key", SqlDataKind.Int64, false), ("state_code", SqlDataKind.String, true), ("net", SqlDataKind.Decimal, true), ("account_ref", SqlDataKind.Int32, true)));

    [Fact]
    public void WhatARowLeadsToIsSetAgainstTheKeyOfThatRow()
    {
        var customers = Bound(
            """
            {
              "root": {
                "id": "customers", "kind": "members", "source": { "population": "customers" }, "fields": [{ "id": "name", "path": "name" }],
                "children": [{ "scope": "related", "through": "open-orders", "node": {
                    "id": "open", "kind": "aggregate", "source": { "population": "orders" },
                    "segments": [{ "id": "status", "segment": "status" }],
                    "calculations": [{ "id": "share", "divide": [{ "attribute": "total-amount", "scope": "current" }, { "attribute": "total-amount", "scope": "total" }] }] } }]
              }
            }
            """,
            Shop, ShopCatalog).Root;
        var open = Child(customers, "open");

        // The open orders of the customer: those whose customer is the row above, that the expression of the field takes.
        var start = open.Members.Start!;
        Assert.Equal(("customers", "open-orders", true, "t0.account_ref"), (start.Node, start.Through, start.IsToMany, Said(start.Column)));
        Assert.Equal(["customers.id"], start.Parameters);
        Assert.Equal(["Taken equals(status, \"open\"): equals(t0.state_code, :c)"], Conditions(open.Members));
        Assert.Equal(new PlannedAncestorValue("id", "customers.id", ValueKind.Integer, false), Assert.Single(Assert.Single(open.Ancestors).Identity));

        // A total stays with the open orders of that customer: it keeps where they start and what the field takes them by,
        // and drops the status alone.
        var share = Divided(open, "share");
        Assert.All(share, part =>
        {
            Assert.Equal("t0.account_ref", Said(part.Members.Start!.Column));
            Assert.Equal(("sum", "t0.net"), (part.Aggregate, Said(part.Argument)));
            Assert.Empty(part.Members.Rows);
            Assert.Equal(["Taken equals(status, \"open\"): equals(t0.state_code, :c)"], Conditions(part.Members));
        });
        Assert.Equal([true, false], share.Select(part => part.IsPerRow));
    }

    [Fact]
    public void TheOneEntityARowLeadsToIsLookedUpInTheRowsOwnRelation()
    {
        var orders = Bound(
            """
            {
              "root": {
                "id": "orders", "kind": "members", "source": { "population": "orders" }, "fields": [{ "id": "amount", "path": "amount" }],
                "children": [{ "scope": "related", "through": "customer", "node": {
                    "id": "buyer", "kind": "members", "source": { "population": "customers" }, "fields": [{ "id": "name", "path": "name" }] } }]
              }
            }
            """,
            Shop, ShopCatalog).Root;

        var start = Child(orders, "buyer").Members.Start!;
        Assert.Equal(("orders", "customer", false, "t0.account_no"), (start.Node, start.Through, start.IsToMany, Said(start.Column)));
        Assert.Equal(["orders.id"], start.Parameters);
        Assert.Equal((new SqlObjectName("warehouse", "fact_sale"), "account_ref"), (start.ParentRelation, start.ParentColumn!.Value.Name));
        Assert.Equal(["sale_key"], start.ParentKeyColumns.Select(column => column.Name));

        // The row above is looked up by its key, so that key has to hold there as well.
        Assert.Equal(
            ["crm.account", "warehouse.fact_sale"],
            Child(orders, "buyer").KeyChecks.Select(check => $"{check.Relation.Schema}.{check.Relation.Name}"));
    }

    [Fact]
    public void TwoWaysToTheSameEntityAreTwoJoins()
    {
        var call = new Population
        {
            SingularId = "call",
            PluralId = "calls",
            EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }],
            EntityRelationFields = [new() { Id = "caller", Target = "person" }, new() { Id = "agent", Target = "person" }],
            KeyFields = ["id"],
            PopulationSegmentFields =
            [
                new() { Id = "caller-country", Kind = ValueKind.Text, Expression = CallFixture.Field("caller", "country") },
                new() { Id = "agent-country", Kind = ValueKind.Text, Expression = CallFixture.Field("agent", "country") },
            ],
            PopulationAttributeFields = [new() { Id = "calls", Kind = ValueKind.Integer, Expression = CallFixture.Members("count") }],
        };
        var layer = Layer(
            new SemanticModel { Populations = [CallFixture.People, call] },
            Mapped("calls", "warehouse", "fact_contact", ("id", "contact_key"), ("caller", "from_ref"), ("agent", "by_ref")),
            PersonMapping);
        var catalog = Catalog(
            Relation("warehouse", "fact_contact", CatalogRelationKind.Transformation, ["contact_key"],
                ("contact_key", SqlDataKind.Int64, false), ("from_ref", SqlDataKind.Int32, true), ("by_ref", SqlDataKind.Int32, false)),
            People);

        var node = Bound(
            """
            {
              "root": {
                "id": "calls", "kind": "aggregate", "source": { "population": "calls" },
                "filter": "equals(caller.country, agent.country)",
                "segments": [{ "id": "from", "segment": "caller-country" }, { "id": "by", "segment": "agent-country" }],
                "attributes": [{ "id": "calls", "attribute": "calls" }]
              }
            }
            """,
            layer, catalog).Root;

        Assert.Equal(
            ["caller as j1 on t0.from_ref", "agent as j2 on t0.by_ref"],
            node.Source.Joins.Select(join => $"{string.Join('.', join.Path)} as {join.Alias} on {join.FromAlias}.{join.FromColumn.Name}"));
        Assert.All(node.Source.Joins, join => Assert.Equal((new SqlObjectName("crm", "party"), "party_key"), (join.Relation, join.KeyColumn.Name)));
        Assert.Equal(["j1.nation", "j2.nation"], node.Identity.Select(part => Said(part.Expression)));
        Assert.Equal(["NodeFilter calls: equals(j1.nation, j2.nation)"], Predicates(node.Members));

        // What is reached through a join may be nothing even where its own column cannot be.
        Assert.All(node.Identity, part => Assert.True(((PlannedColumn)part.Expression).IsNullable));
    }

    [Fact]
    public void AKeyOfSeveralFieldsTellsARowAndIsAskedForInFull()
    {
        var line = new Population
        {
            SingularId = "order-line",
            PluralId = "order-lines",
            EntityAttributeFields =
            [
                new() { Id = "order-number", Kind = ValueKind.Text }, new() { Id = "line-number", Kind = ValueKind.Integer },
                new() { Id = "amount", Kind = ValueKind.Number },
            ],
            KeyFields = ["order-number", "line-number"],
            PopulationAttributeFields = [new() { Id = "total", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", CallFixture.Field("amount")) }],
        };
        var layer = Layer(
            new SemanticModel { Populations = [line] },
            Mapped("order-lines", "warehouse", "fact_line", ("order-number", "doc"), ("line-number", "pos"), ("amount", "net")));
        var catalog = Catalog(Relation(
            "warehouse", "fact_line", CatalogRelationKind.Transformation, ["doc", "pos"],
            ("doc", SqlDataKind.String, false), ("pos", SqlDataKind.Int32, false), ("net", SqlDataKind.Decimal, true)));

        var lines = Bound(
            """
            {
              "root": {
                "id": "lines", "kind": "members", "source": { "population": "order-lines" }, "fields": [{ "id": "amount", "path": "amount" }],
                "children": [{ "scope": "parentMembers", "node": {
                    "id": "of-the-line", "kind": "aggregate", "source": { "population": "order-lines" }, "attributes": [{ "id": "total", "attribute": "total" }] } }]
              }
            }
            """,
            layer, catalog).Root;

        Assert.Equal(["order-number = t0.doc", "line-number = t0.pos"], lines.Identity.Select(part => $"{part.Component} = {Said(part.Expression)}"));
        Assert.All(lines.Identity, part => Assert.Null(part.Output));
        Assert.Equal(["order-number", "line-number"], lines.Sorts.Select(sort => sort.Identity));
        Assert.Equal(KeyProof.EnforcedByDatabase, lines.KeyChecks[0].Proof);
        Assert.Equal(["doc", "pos"], lines.KeyChecks[0].Columns.Select(column => column.Name));

        // The node below is read within one line, by both parts of its key.
        Assert.Equal(["lines: t0.doc is :lines.order-number, t0.pos is :lines.line-number"], Rows(Child(lines, "of-the-line").Members));
        Assert.Equal(
            [("order-number", ValueKind.Text), ("line-number", ValueKind.Integer)],
            Child(lines, "of-the-line").Ancestors[0].Identity.Select(part => (part.Component, part.Kind)));
    }

    // One row for each thing

    [Fact]
    public void WhatHoldsARelationToOneRowForEachKeyIsSaidForEveryRelationANodeReads()
    {
        var countries = Bound(QueryFixtures.Read("calls-by-country.query.json")).Root;

        // The calls are in a table with a key. The people are in a view, which nothing holds to one: that is checked as the node is read.
        Assert.Equal(
            [
                new PlannedKeyCheck("calls", new("warehouse", "fact_contact"), [new("contact_key")], KeyProof.EnforcedByDatabase),
                new PlannedKeyCheck("people", new("crm", "party"), [new("party_key")], KeyProof.CheckedAtExecution),
            ],
            countries.KeyChecks,
            (one, other) => (one.Population, one.Relation, one.Proof) == (other.Population, other.Relation, other.Proof) && one.Columns.SequenceEqual(other.Columns));

        // A unique constraint over part of the key is proof as well, and a key over other columns is none.
        static KeyProof ProofWith(string[]? key) => Bound(
            QueryFixtures.Read("hot-leads.query.json"),
            catalog: Catalog(
                Relation("warehouse", "fact_contact", CatalogRelationKind.Transformation, key,
                    ("contact_key", SqlDataKind.Int64, false), ("outcome", SqlDataKind.String, true), ("callee_ref", SqlDataKind.Int32, true)),
                People)).Root.KeyChecks[0].Proof;
        Assert.Equal(KeyProof.EnforcedByDatabase, ProofWith(["contact_key"]));
        Assert.Equal(KeyProof.CheckedAtExecution, ProofWith(["outcome"]));
        Assert.Equal(KeyProof.CheckedAtExecution, ProofWith(["contact_key", "outcome"]));
        Assert.Equal(KeyProof.CheckedAtExecution, ProofWith(null));
    }

    [Fact]
    public void AKeyOverPartOfAnEntitysKeyIsNoProofWhileAnotherPartMayBeEmpty()
    {
        // Two fields tell a thing. The table has its key on the column of the first alone, which holds it to one row
        // for each pair as well, and says nothing of the second column being filled.
        var thing = new Population
        {
            SingularId = "thing",
            PluralId = "things",
            EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "secondary-id", Kind = ValueKind.Integer }],
            KeyFields = ["id", "secondary-id"],
        };
        var layer = Layer(
            new SemanticModel { Populations = [thing] }, Mapped("things", "warehouse", "example", ("id", "id"), ("secondary-id", "secondary_id")));
        const string things =
            """{ "root": { "id": "things", "kind": "members", "source": { "population": "things" }, "fields": [{ "id": "id", "path": "id" }] } }""";

        static BindingCatalog Example(bool idMayBeEmpty, bool secondaryMayBeEmpty, bool canCheckKeys = true) => Catalog(new CatalogRelation
        {
            Name = new("warehouse", "example"),
            Kind = CatalogRelationKind.Transformation,
            Columns = [new("id", SqlDataKind.Int64, idMayBeEmpty), new("secondary_id", SqlDataKind.Int64, secondaryMayBeEmpty)],
            Keys = [["id"]],
            CanCheckKeys = canCheckKeys,
        });

        // While the second may be empty, the key is checked as the node is read, over both columns.
        var check = Assert.Single(Bound(things, layer, Example(idMayBeEmpty: false, secondaryMayBeEmpty: true)).Root.KeyChecks);
        Assert.Equal(KeyProof.CheckedAtExecution, check.Proof);
        Assert.Equal(["id", "secondary_id"], check.Columns.Select(column => column.Name));

        // Once neither may be empty, the key on the first is proof for the pair.
        Assert.Equal(
            KeyProof.EnforcedByDatabase,
            Assert.Single(Bound(things, layer, Example(idMayBeEmpty: false, secondaryMayBeEmpty: false)).Root.KeyChecks).Proof);

        // A key a catalog names is not taken at its word either: a column of it that may be empty is no proof.
        Assert.Equal(
            KeyProof.CheckedAtExecution,
            Assert.Single(Bound(things, layer, Example(idMayBeEmpty: true, secondaryMayBeEmpty: false)).Root.KeyChecks).Proof);

        // Where it cannot be checked either, the relation is not read.
        var refused = QueryFixtures.Parse(things).Bind(layer, Example(idMayBeEmpty: false, secondaryMayBeEmpty: true, canCheckKeys: false));
        var told = Assert.Single(refused.Diagnostics);
        Assert.Null(refused.Plan);
        Assert.Equal((BindingDiagnosticCode.UnprovenKey, "population 'things'"), (told.Code, told.Reference));
        Assert.EndsWith(
            "Load the dataset into a table of the warehouse with a transformation whose key is on these columns, none of " +
            "which may be empty, and map the population to that table.",
            told.Message);
        Assert.Equal("warehouse.example (id, secondary_id)", told.Physical);

        // The same holds for what a node joins: a key on the people's column is proof only while that column cannot be empty.
        static KeyProof OfPeople(bool keyMayBeEmpty) => Bound(
            QueryFixtures.Read("hot-leads.query.json"),
            catalog: Catalog(Calls, new CatalogRelation
            {
                Name = People.Name,
                Kind = People.Kind,
                Columns = [new("party_key", SqlDataKind.Int32, keyMayBeEmpty), .. People.Columns.Skip(1)],
                Keys = [["party_key"]],
            })).Root.KeyChecks.Single(each => each.Population == "people").Proof;
        Assert.Equal(KeyProof.EnforcedByDatabase, OfPeople(keyMayBeEmpty: false));
        Assert.Equal(KeyProof.CheckedAtExecution, OfPeople(keyMayBeEmpty: true));
    }

    [Fact]
    public void APlanSaysWhatItWasMadeFromAndChangesItsSignatureWithIt()
    {
        var query = QueryFixtures.Parse(QueryFixtures.Read("hot-leads.query.json"));
        var plan = query.Bind(Layer(), Catalog()).Plan!;
        var counted = CallFixture.CallModel(CallFixture.Calls with
        {
            PopulationAttributeFields = [new() { Id = "total-calls", Kind = ValueKind.Integer, Expression = CallFixture.Members("count") }],
        });
        var redefined = query.Bind(Layer(counted), Catalog()).Plan!;

        // Which calls are hot is said by the query itself, so the plan is made from the populations, their mappings, and the relations.
        Assert.Equal(
            ["mapping calls", "mapping people", "population calls", "population people", "relation crm.party", "relation warehouse.fact_contact"],
            plan.Dependencies.Select(dependency => $"{dependency.Kind} {dependency.Id}"));
        Assert.Equal(
            "callee_ref Int32, contact_key Int64, outcome String",
            plan.Dependencies.Single(dependency => dependency.Id == "warehouse.fact_contact").Signature);

        // Something else said of all calls is another signature of their population, and of nothing else.
        Assert.Equal(
            ["population calls"],
            plan.Dependencies.Zip(redefined.Dependencies).Where(pair => pair.First != pair.Second).Select(pair => $"{pair.First.Kind} {pair.First.Id}"));
    }

    // What a population says of the members a row leads to

    private static QueryPlan Spending(string json, SemanticModel? model = null, QueryContext? context = null, BindingCatalog? catalog = null) =>
        Bound(json, SpendingLayer(model), catalog ?? SpendingCatalog(), context);

    private static string OfCustomers(string rest, string kind = "members", string source = """{ "population": "customers" }""") =>
        $$"""{ "root": { "id": "customers", "kind": "{{kind}}", "source": {{source}}, {{rest}} } }""";

    private static PlannedRelated Related(PlannedNode node, string through) => node.Source.Related.Single(related => related.Through == through);

    /// <summary>One thing the members a row leads to come to, and after it the conditions those it is made of meet, where it is of some of them.</summary>
    private static string Said(PlannedRelatedMeasure measure) =>
        $"{measure.Aggregate}({Said(measure.Argument)})"
        + (measure.Conditions.Count == 0 ? "" : $" where {string.Join(" and ", measure.Conditions.Select(condition => Said(condition.Condition)))}");

    private static string[] Checks(IEnumerable<PlannedKeyCheck> checks) =>
        checks.Select(check => $"{check.Population} in {check.Relation.Schema}.{check.Relation.Name} ({string.Join(", ", check.Columns.Select(column => column.Name))}): {check.Proof}").ToArray();

    [Fact]
    public void WhatAPopulationSaysOfTheMembersARowLeadsToIsWorkedOutBesideTheRow()
    {
        var customers = Spending(QueryFixtures.Read("customer-orders.query.json")).Root;

        // The customers are read as ever: from their own relation, told by their key, which no field shows.
        Assert.Equal(("customer", new SqlObjectName("crm", "account"), "t0"), (customers.Source.Entity, customers.Source.Relation, customers.Source.Alias));
        Assert.Equal(["account_no", "title"], customers.Source.Columns.Select(column => column.Name));
        Assert.Empty(customers.Source.Joins);
        Assert.Equal(("id", "t0.account_no", null), (customers.Identity[0].Component, Said(customers.Identity[0].Expression), customers.Identity[0].Output));

        // The orders of a customer are read beside it once, under a name of their own. The open orders are no second
        // read: a field that an expression works out is the customer's orders, of which each total counts the open ones.
        Assert.Equal(["orders as r1"], customers.Source.Related.Select(related => $"{related.Through} as {related.Alias}"));
        var all = Related(customers, "orders");
        Assert.Equal(
            ("orders", "customer", "order", new SqlObjectName("warehouse", "fact_sale"), "r1"),
            (all.Through, all.Relation, all.Source.Entity, all.Source.Relation, all.Source.Alias));
        Assert.Equal(new PlannedKeyColumn("id", new("sale_key"), ValueKind.Integer, SqlDataKind.Int64), Assert.Single(all.Source.Key));
        Assert.Equal(["account_ref", "net", "sale_key", "state_code"], all.Source.Columns.Select(column => column.Name));

        // What sets an order against its customer: the column that holds the customer's key, and that key in the customer's row.
        Assert.Equal(("r1.account_ref", "t0.account_no"), (Said(all.Back), Said(all.Owner)));
        Assert.Equal(("customer", ValueKind.Integer, SqlDataKind.Int32, true), (all.Back.Entity, all.Back.Kind, all.Back.DataKind, all.Back.IsNullable));
        Assert.False(all.Owner.IsNullable);

        // What is worked out from them: the count and the total that all orders declare, each once, with what a
        // customer that has no order gets for it, and the same two of the open ones, each with the condition that
        // takes them as its own.
        Assert.Equal(
            [
                ("order-count", "count()", ValueKind.Integer, false), ("total-amount", "sum(r1.net)", ValueKind.Number, true),
                ("order-count", "count() where equals(r1.state_code, :c)", ValueKind.Integer, false),
                ("total-amount", "sum(r1.net) where equals(r1.state_code, :c)", ValueKind.Number, true),
            ],
            all.Measures.Select(measure => (measure.Attribute, Plain(Said(measure)), measure.Kind, measure.IsNullable)));
        Assert.Equal(["equals(status, \"open\")"], all.Measures[2].Conditions.Select(condition => condition.Reference));
        Assert.All(all.Measures, measure => Assert.Equal(PopulationRef.Of("orders"), measure.DeclaredBy));

        // Each output is a value of the row, of the kind and with the emptiness the description gives.
        Assert.Equal(
            [
                "t0.title", "count() of r1", "sum(r1.net) of r1", "sum(r1.net) of r1",
                "count() where equals(r1.state_code, :c) of r1", "sum(r1.net) where equals(r1.state_code, :c) of r1",
            ],
            customers.Outputs.Select(output => Plain(output.Value)));
        Assert.Equal(
            [(ValueKind.Text, true), (ValueKind.Integer, false), (ValueKind.Number, true), (ValueKind.Number, true), (ValueKind.Integer, false), (ValueKind.Number, true)],
            customers.Outputs.Select(output => (output.Kind, output.IsNullable)));

        // The total by way of the field, and by way of the customer's own field that is worked out as that way, is
        // one thing worked out once: the two cannot come apart.
        var direct = Assert.IsType<PlannedRelatedValue>(Output(customers, "direct").Value);
        var spend = Assert.IsType<PlannedRelatedValue>(Output(customers, "spend").Value);
        Assert.Same(direct.Measure, spend.Measure);
        Assert.Same(all.Measures[1], spend.Measure);
        Assert.Equal(("r1", "orders.total-amount", "orders.total-amount", true), (spend.Input, direct.Path, spend.Path, spend.IsNullable));
        Assert.False(Assert.IsType<PlannedRelatedValue>(Output(customers, "orders").Value).IsNullable);

        // The key of the orders keeps each from being counted twice, and is said with them. The node's own is the customers'.
        Assert.Equal(["orders in warehouse.fact_sale (sale_key): EnforcedByDatabase"], Checks(all.KeyChecks));
        Assert.Equal(["customers in crm.account (account_no): EnforcedByDatabase"], Checks(customers.KeyChecks));

        // Orders in a view, which nothing holds to its key, are checked as the node is read, like any relation a node reads.
        var view = Spending(
            QueryFixtures.Read("customer-orders.query.json"),
            catalog: SpendingCatalog(Accounts, new CatalogRelation { Name = Sales.Name, Kind = CatalogRelationKind.SourceDataset, Columns = Sales.Columns })).Root;
        Assert.Equal(["orders in warehouse.fact_sale (sale_key): CheckedAtExecution"], Checks(Related(view, "orders").KeyChecks));
    }

    [Fact]
    public void ItIsAConditionOnTheRowsWhereverOneIsStated()
    {
        var context = new QueryContext
        {
            Restrictions = [new("without", "customer", CallFixture.Apply("equals", CallFixture.Field("purchases"), CallFixture.Value(ValueKind.Integer, "0")))],
            Filters =
            [
                new(
                    "recent", "customer",
                    CallFixture.Apply("greater-than-or-equals", CallFixture.Apply("year", CallFixture.Field("orders", "last-order")), CallFixture.Value(ValueKind.Integer, "2026"))),
            ],
        };

        var buyers = Spending(
            OfCustomers(
                """
                "filter": "and(greater-than(spend, 10), greater-than(open-orders.total-amount, 5))",
                "fields": [{ "id": "name", "path": "name" }, { "id": "spend", "path": "spend" }],
                "sorts": [{ "output": "spend", "direction": "descending" }]
                """),
            context: context).Root;

        // What the application requires, what the person filtered, and the node's own filter each compare what a
        // customer has of its orders, as they would a column.
        Assert.Equal(
            [
                "Restriction without: equals(count() of r1, :c)",
                "Filter recent: greater-than-or-equals(year(maximum(r1.booked) of r1), :c)",
                "NodeFilter customers: and(greater-than(sum(r1.net) of r1, :c), greater-than(sum(r1.net) where equals(r1.state_code, :c) of r1, :c))",
            ],
            Conditions(buyers.Members));

        // One read of a customer's orders serves everything that is asked of them, shown or compared, of all of them
        // and of the open ones.
        Assert.Equal(["orders as r1"], buyers.Source.Related.Select(related => $"{related.Through} as {related.Alias}"));
        Assert.Equal(
            ["count()", "maximum(r1.booked)", "sum(r1.net)", "sum(r1.net) where equals(r1.state_code, :c)"],
            Related(buyers, "orders").Measures.Select(measure => Plain(Said(measure))));
        var both = (PlannedFunction)buyers.Members.Predicates[2].Condition;
        Assert.Same(
            ((PlannedRelatedValue)Output(buyers, "spend").Value!).Measure,
            ((PlannedRelatedValue)((PlannedFunction)both.Arguments[0]).Arguments[0]).Measure);

        // None of it narrows the orders: every order of a customer is read, and a condition is of the one total it takes.
        Assert.Empty(Related(buyers, "orders").Measures[0].Conditions);

        // The rows are ordered by it as by anything a row shows, and then by the key.
        Assert.Equal(
            [new PlannedSort("spend", null, QuerySortDirection.Descending, false), new PlannedSort(null, "id", QuerySortDirection.Ascending, true)],
            buyers.Sorts);

        // A measure counts among the customers its own filter lets in, by the same comparison.
        var counted = Spending(
            """
            {
              "root": {
                "id": "all", "kind": "aggregate", "source": { "population": "customers" },
                "calculations": [
                  { "id": "customers", "measure": { "attribute": "customer-count", "scope": "current" } },
                  { "id": "buyers", "measure": { "attribute": "customer-count", "scope": "current", "filter": "greater-than(spend, 10)" } }
                ]
              }
            }
            """).Root;
        Assert.Empty(Predicates(Measure(counted, "customers").Members));
        Assert.Equal(
            ["Measure greater-than(spend, 10): greater-than(sum(r1.net) of r1, :c)"], Conditions(Measure(counted, "buyers").Members));
        Assert.Equal(["sum(r1.net)"], Related(counted, "orders").Measures.Select(Said));
    }

    [Fact]
    public void ARankByItIsAmongTheRowsThatAreLeftAfterEverythingThatNarrowsThem()
    {
        var context = new QueryContext
        {
            Restrictions = [new("paying", "customer", CallFixture.Apply("greater-than", CallFixture.Field("spend"), CallFixture.Value(ValueKind.Integer, "0")))],
        };

        var plan = Spending(
            """
            {
              "root": {
                "id": "bands", "kind": "aggregate", "source": { "population": "customers" },
                "segments": [{ "id": "band", "segment": "spend-band" }],
                "attributes": [{ "id": "customers", "attribute": "customer-count" }],
                "children": [{ "scope": "parentMembers", "node": {
                  "id": "customers", "kind": "members", "source": { "population": "customers" },
                  "fields": [{ "id": "name", "path": "name" }, { "id": "spend", "path": "spend" }] } }]
              }
            }
            """,
            context: context);
        var bands = plan.Root;
        var customers = Child(bands, "customers");

        // The customers are put in quarters by what their orders come to, among those the application lets through.
        var band = Assert.IsType<PlannedRank>(bands.Identity[0].Expression);
        Assert.Equal(("quartile", 4, "bands", "sum(r1.net) of r1"), (band.Function, band.Groups, band.Node, Said(band.Value)));
        Assert.Same(bands.Members, band.Among);
        Assert.Equal(["Restriction paying: greater-than(sum(r1.net) of r1, :c)"], Conditions(band.Among));

        // The customers of a band are read within its row. The rank is still the one the node above gave, among that
        // node's customers, found in the source of the node below, which reads the orders for itself.
        var within = Assert.IsType<PlannedRank>(Assert.Single(customers.Members.Rows).Values[0].Expression);
        Assert.Equal(("bands", "sum(r1.net) of r1"), (within.Node, Said(within.Value)));
        Assert.Equal(["Restriction paying: greater-than(sum(r1.net) of r1, :c)"], Conditions(within.Among));
        Assert.Empty(within.Among.Rows);
        Assert.Equal("orders as r1", Assert.Single(customers.Source.Related.Select(related => $"{related.Through} as {related.Alias}")));
        Assert.Equal("sum(r1.net) of r1", Said(Output(customers, "spend").Value));
        Assert.NotSame(Related(bands, "orders"), Related(customers, "orders"));

        Assert.Contains(
            "spend-band = quartile(sum(r1.net) of r1) among the members of bands, Integer, may be empty, as :bands.spend-band below, shown as band",
            plan.ToText());
    }

    [Fact]
    public void ASegmentTellsTheRowsApartByItAsByAnyValueEachRowHas()
    {
        var spending = QueryFixtures.Spending;
        var customer = spending.Populations[0];
        var model = new SemanticModel
        {
            Populations =
            [
                customer with
                {
                    PopulationSegmentFields =
                    [
                        .. customer.PopulationSegmentFields,
                        new() { Id = "purchases", Kind = ValueKind.Integer, Expression = CallFixture.Field("purchases") },
                        new() { Id = "last-year", Kind = ValueKind.Integer, Expression = CallFixture.Apply("year", CallFixture.Field("orders", "last-order")) },
                    ],
                },
                spending.Populations[1],
            ],
        };
        model.Check();

        var groups = Spending(
            """
            {
              "root": {
                "id": "groups", "kind": "aggregate", "source": { "population": "customers" },
                "segments": [{ "id": "purchases", "segment": "purchases" }, { "id": "year", "segment": "last-year" }],
                "attributes": [{ "id": "customers", "attribute": "customer-count" }]
              }
            }
            """,
            model).Root;

        // The customers by how many orders each has, and by the year of its last one: each a value of the customer
        // that is worked out before the customers are told apart by it.
        Assert.Equal(
            [("purchases", "count() of r1", ValueKind.Integer), ("last-year", "year(maximum(r1.booked) of r1)", ValueKind.Integer)],
            groups.Identity.Select(part => (part.Component, Said(part.Expression), part.Expression.Kind)));
        Assert.Equal(["count()", "maximum(r1.booked)"], Related(groups, "orders").Measures.Select(Said));
        Assert.Equal("count", Measure(groups, "customers").Aggregate);
    }

    [Fact]
    public void TheSmallestTheLargestAndTheAverageAreWorkedOutAsTheCountAndTheSumAre()
    {
        var plan = Spending(OfCustomers(
            """
            "fields": [
              { "id": "first", "path": "orders.first-order" }, { "id": "last", "path": "orders.last-order" },
              { "id": "average", "path": "orders.average-amount" }, { "id": "march", "path": "march-orders.total-amount" }
            ]
            """));
        var customers = plan.Root;

        Assert.Equal(
            [
                ("minimum(r1.booked) of r1", ValueKind.Date, true), ("maximum(r1.booked) of r1", ValueKind.Date, true),
                ("average(r1.net) of r1", ValueKind.Number, true),
                ("sum(r1.net) where and(greater-than-or-equals(r1.booked, :c0), less-than(r1.booked, :c1)) of r1", ValueKind.Number, true),
            ],
            customers.Outputs.Select(output => (Said(output.Value), output.Kind, output.IsNullable)));

        // The orders of a period are what a field of their own takes of the customer's orders: its condition says the
        // period, both ends of it, and each day is a value held apart from the plan.
        Assert.Equal(
            ["and(greater-than-or-equals(placed-on, 2026-03-01), less-than(placed-on, 2026-04-01))"],
            Related(customers, "orders").Measures[^1].Conditions.Select(condition => condition.Reference));
        Assert.Equal(
            [new PlannedConstantValue("c0", ValueKind.Date, "2026-03-01"), new PlannedConstantValue("c1", ValueKind.Date, "2026-04-01")], plan.Constants);
    }

    [Fact]
    public void WhatIsJoinedForTheMembersARowLeadsToIsNamedAfterThem()
    {
        // What all orders say goes through the customer of each order, which is joined to the orders and not to the row.
        var model = QueryFixtures.SpendingModel(
            ofAllOrders: [new() { Id = "latest-buyer", Kind = ValueKind.Integer, Expression = CallFixture.Members("maximum", CallFixture.Field("customer", "id")) }]);

        var plan = Spending(OfCustomers(""" "fields": [{ "id": "name", "path": "name" }, { "id": "buyer", "path": "orders.latest-buyer" }] """), model);
        var customers = plan.Root;
        var orders = Related(customers, "orders");

        var join = Assert.Single(orders.Source.Joins);
        Assert.Equal(
            ("r1j1", "r1", "account_ref", "customer", new SqlObjectName("crm", "account"), "account_no"),
            (join.Alias, join.FromAlias, join.FromColumn.Name, join.Entity, join.Relation, join.KeyColumn.Name));
        Assert.Equal("maximum(r1j1.account_no) of r1", Said(Output(customers, "buyer").Value));
        Assert.Equal(
            ["orders in warehouse.fact_sale (sale_key): EnforcedByDatabase", "customers in crm.account (account_no): EnforcedByDatabase"],
            Checks(orders.KeyChecks));

        // Nothing is joined to the row for it, and no name is used twice in the node.
        Assert.Empty(customers.Source.Joins);
        Assert.Equal(("t0", "r1", "r1j1"), (customers.Source.Alias, orders.Alias, join.Alias));
        Assert.Contains(
            "joins entity 'customer' by way of customer from crm.account as r1j1, where r1.account_ref = r1j1.account_no; a row with none keeps its place (account_no)",
            plan.ToText());
    }

    [Fact]
    public void AFieldWorkedOutAsTheWayToAnotherFieldIsReadWhereThatWayLeads()
    {
        var model = QueryFixtures.SpendingModel(
            ofCustomer: [new() { Id = "label", Kind = ValueKind.Text, Expression = CallFixture.Field("name") }],
            ofOrder:
            [
                // By way of another field that is worked out as a way, of what the order leads to.
                new() { Id = "buyer", Kind = ValueKind.Text, Expression = CallFixture.Field("customer", "label") },
                new() { Id = "worth", Kind = ValueKind.Number, Expression = CallFixture.Field("amount") },

                // A number, worked out as the way to a field that holds whole numbers.
                new() { Id = "number", Kind = ValueKind.Number, Expression = CallFixture.Field("id") },
            ]);
        model.Check();

        var orders = Spending(
            """
            {
              "root": {
                "id": "orders", "kind": "members", "source": { "population": "orders" },
                "filter": "and(equals(buyer, \"Ada\"), greater-than(worth, 5))",
                "fields": [
                  { "id": "buyer", "path": "buyer" }, { "id": "worth", "path": "worth" }, { "id": "number", "path": "number" },
                  { "id": "label", "path": "customer.label" }
                ],
                "sorts": [{ "output": "buyer" }]
              }
            }
            """,
            model).Root;

        // Each is followed to the column the way ends at, through the one join the way goes through.
        var join = Assert.Single(orders.Source.Joins);
        Assert.Equal(("customer", "j1", "account_ref", "account_no"), (string.Join('.', join.Path), join.Alias, join.FromColumn.Name, join.KeyColumn.Name));
        Assert.Equal(["j1.title", "t0.net", "t0.sale_key", "j1.title"], orders.Outputs.Select(output => Said(output.Value)));
        Assert.Equal(["customer.name", "amount", "id", "customer.name"], orders.Outputs.Select(output => ((PlannedColumn)output.Value!).Path));

        // What is shown is of the kind the field that was asked for declares, whatever its column holds.
        Assert.Equal([ValueKind.Text, ValueKind.Number, ValueKind.Number, ValueKind.Text], orders.Outputs.Select(output => output.Kind));
        var number = (PlannedColumn)Output(orders, "number").Value!;
        Assert.Equal((ValueKind.Number, SqlDataKind.Int64), (number.Kind, number.DataKind));

        // A condition compares it where the way leads too, and nothing is worked out beside the row for any of it.
        Assert.Equal(["NodeFilter orders: and(equals(j1.title, :c0), greater-than(t0.net, :c1))"], Predicates(orders.Members));
        Assert.Empty(orders.Source.Related);
        Assert.Equal(["account_ref", "net", "sale_key"], orders.Source.Columns.Select(column => column.Name));
    }

    [Fact]
    public void WhatStandsForAnEntityIsReadThroughAFieldWorkedOutAsAWayToo()
    {
        var customer = new Population
        {
            SingularId = "customer",
            PluralId = "customers",
            EntityAttributeFields =
            [
                new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "name", Kind = ValueKind.Text },
                new() { Id = "label", Kind = ValueKind.Text, Expression = CallFixture.Field("name") },
            ],
            KeyFields = ["id"],
            RepresentationField = "label",
        };
        var order = new Population
        {
            SingularId = "order",
            PluralId = "orders",
            EntityAttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }],
            EntityRelationFields = [new() { Id = "customer", Target = "customer" }],
            KeyFields = ["id"],
        };
        var model = new SemanticModel { Populations = [customer, order] };
        model.Check();

        var orders = Bound(
            """{ "root": { "id": "orders", "kind": "members", "source": { "population": "orders" }, "fields": [{ "id": "buyer", "path": "customer" }] } }""",
            SpendingLayer(model, CustomerMapping, Mapped("orders", "warehouse", "fact_sale", ("id", "sale_key"), ("customer", "account_ref"))),
            SpendingCatalog()).Root;

        // The customer of an order is its key, and is shown as its label, which is its name.
        var buyer = Output(orders, "buyer");
        Assert.Equal(("t0.account_ref", "j1.title", "label", null), (Said(buyer.Value), Said(buyer.Shown), buyer.ShownField, buyer.NotShown));
    }

    [Fact]
    public void APlanThatReadsWhatIsSaidOfTheEntitiesAFieldLeadsToIsMadeFromBothPopulationsAndTheirMappings()
    {
        var query = QueryFixtures.Parse(QueryFixtures.Read("customer-orders.query.json"));
        IReadOnlyList<PlanDependency> MadeFrom(SemanticLayer layer, BindingCatalog? catalog = null) =>
            query.Bind(layer, catalog ?? SpendingCatalog()).Plan!.Dependencies;
        static string[] Named(IEnumerable<PlanDependency> dependencies) => dependencies.Select(dependency => $"{dependency.Kind} {dependency.Id}").ToArray();
        string[] Changed(IReadOnlyList<PlanDependency> other)
        {
            var plan = MadeFrom(SpendingLayer());
            Assert.Equal(Named(plan), Named(other));
            return Named(plan.Zip(other).Where(pair => pair.First != pair.Second).Select(pair => pair.First));
        }

        // The customers, whose population says which orders each field leads to, and everything their orders are read
        // from: the population of the orders, which declares what is worked out, its mapping, and the columns that
        // are read of both relations.
        var made = MadeFrom(SpendingLayer());
        Assert.Equal(
            ["mapping customers", "mapping orders", "population customers", "population orders", "relation crm.account", "relation warehouse.fact_sale"],
            Named(made));
        Assert.Equal("account_no Int32, title String", made.Single(dependency => dependency.Id == "crm.account").Signature);
        Assert.Equal(
            "account_ref Int32, net Decimal, sale_key Int64, state_code String", made.Single(dependency => dependency.Id == "warehouse.fact_sale").Signature);

        // Other orders that a field leads to: another signature of the population that has the field, and of nothing of the orders.
        var customer = QueryFixtures.Spending.Populations[0];
        var shipped = new SemanticModel
        {
            Populations =
            [
                customer with
                {
                    EntityPopulationFields =
                    [
                        .. customer.EntityPopulationFields.Select(field => field.Id != "open-orders"
                            ? field
                            : new()
                            {
                                Id = field.Id,
                                Target = field.Target,
                                Expression = CallFixture.Where(
                                    "orders", CallFixture.Apply("equals", CallFixture.Field("status"), CallFixture.Value(ValueKind.Text, "shipped"))),
                            }),
                    ],
                },
                QueryFixtures.Spending.Populations[1],
            ],
        };
        shipped.Check();
        Assert.Equal(["population customers"], Changed(MadeFrom(SpendingLayer(shipped))));

        // The orders read from another column: another mapping of the orders, and other columns of their relation.
        var gross = Relation(
            "warehouse", "fact_sale", CatalogRelationKind.Transformation, ["sale_key"],
            ("sale_key", SqlDataKind.Int64, false), ("state_code", SqlDataKind.String, true), ("gross", SqlDataKind.Decimal, true),
            ("booked", SqlDataKind.Date, true), ("account_ref", SqlDataKind.Int32, true));
        var remapped = Mapped(
            "orders", "warehouse", "fact_sale",
            ("id", "sale_key"), ("status", "state_code"), ("amount", "gross"), ("placed-on", "booked"), ("customer", "account_ref"));
        Assert.Equal(
            ["mapping orders", "relation warehouse.fact_sale"],
            Changed(MadeFrom(SpendingLayer(null, CustomerMapping, remapped), SpendingCatalog(Accounts, gross))));

        // The same column holding another kind of data: other columns of the relation, and nothing else.
        var wider = Relation(
            "warehouse", "fact_sale", CatalogRelationKind.Transformation, ["sale_key"],
            ("sale_key", SqlDataKind.Int64, false), ("state_code", SqlDataKind.String, true), ("net", SqlDataKind.Float64, true),
            ("booked", SqlDataKind.Date, true), ("account_ref", SqlDataKind.Int32, true));
        Assert.Equal(["relation warehouse.fact_sale"], Changed(MadeFrom(SpendingLayer(), SpendingCatalog(Accounts, wider))));

        // What all orders declare worked out another way: another signature of the population that declares it.
        var counted = QueryFixtures.SpendingModel(
            ofAllOrders: [new() { Id = "order-total", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", CallFixture.Field("amount")) }]);
        Assert.Equal(["population orders"], Changed(MadeFrom(SpendingLayer(counted))));
    }

    // What a population says, made one of again a level up

    private static readonly string CustomerOrderLines = QueryFixtures.Read("customer-order-lines.query.json");

    private static QueryPlan Lined(string json, SemanticModel? model = null, QueryContext? context = null, BindingCatalog? catalog = null) =>
        Bound(json, LinesLayer(model), catalog ?? LinesCatalog(), context);

    [Fact]
    public void TheCustomersWithTheLinesOfTheirOrdersAreBoundAsTheirPlanSays()
    {
        var plan = Lined(CustomerOrderLines);

        IsAsKept("customer-order-lines", plan);
    }

    [Fact]
    public void TheMembersARowLeadsToLeadToMembersOfTheirOwnAndEachLevelIsTakenTogetherForItsOwnRows()
    {
        var customers = Child(Lined(CustomerOrderLines).Root, "customers");

        // The orders of a customer are read beside the customer, and the lines of an order beside the order: the
        // same thing one level in, under a name that says where it stands.
        var orders = Related(customers, "orders");
        var lines = Assert.Single(orders.Source.Related);
        Assert.Equal(("r1", "r1r1", "lines", "order"), (orders.Alias, lines.Alias, lines.Through, lines.Relation));
        Assert.Equal(("line", new SqlObjectName("staging", "sale_item"), "r1r1"), (lines.Source.Entity, lines.Source.Relation, lines.Source.Alias));
        Assert.Empty(lines.Source.Related);

        // Each level is set against the row it belongs to, and no further up: a line against its order, by the order's
        // own key as the orders are read here, and an order against its customer.
        Assert.Equal(("r1r1.sale_ref", "r1.sale_key"), (Said(lines.Back), Said(lines.Owner)));
        Assert.Equal(("r1.account_ref", "t0.account_no"), (Said(orders.Back), Said(orders.Owner)));
        Assert.Equal(["account_ref", "net", "sale_key"], orders.Source.Columns.Select(column => column.Name));
        Assert.Equal(["item_key", "item_net", "sale_ref"], lines.Source.Columns.Select(column => column.Name));

        // What the lines of an order come to is worked out for each order, and is then one value of the order like
        // its amount: what the orders of a customer add up, take the largest of, or average. A count of lines is
        // zero for an order with none, so the average is over every order.
        Assert.Equal(["sum(r1r1.item_net)", "count()"], lines.Measures.Select(Said));
        Assert.Equal(
            [
                ("order-count", "count()"), ("total-amount", "sum(r1.net)"), ("total-worth", "sum(sum(r1r1.item_net) of r1r1)"),
                ("most-lines", "maximum(count() of r1r1)"), ("average-lines", "average(count() of r1r1)"),
            ],
            orders.Measures.Where(measure => measure.Conditions.Count == 0).Select(measure => (measure.Attribute, Said(measure))));
        var worth = orders.Measures.Single(measure => measure.Attribute == "total-worth");
        var ofLines = Assert.IsType<PlannedRelatedValue>(worth.Argument);
        Assert.Equal(("r1r1", "lines.total-value", ValueKind.Number, true), (ofLines.Input, ofLines.Path, ofLines.Kind, ofLines.IsNullable));
        Assert.Same(lines.Measures[0], ofLines.Measure);
        Assert.False(Assert.IsType<PlannedRelatedValue>(orders.Measures.Single(measure => measure.Attribute == "most-lines").Argument).IsNullable);

        // By the customer's own field, which is worked out as the way through its orders, and by that way: one thing.
        Assert.Equal("sum(sum(r1r1.item_net) of r1r1) of r1", Said(Output(customers, "worth").Value));
        Assert.Same(
            Assert.IsType<PlannedRelatedValue>(Output(customers, "worth").Value).Measure,
            Assert.IsType<PlannedRelatedValue>(Output(customers, "direct").Value).Measure);

        // The large orders are those of the customer's orders that a condition on what an order has of its lines
        // holds for. They are the same orders, read once, with the lines beside each for the condition too: the
        // totals of the large ones carry it.
        Assert.Equal(
            ["count() where greater-than(count() of r1r1, :c)", "sum(r1.net) where greater-than(count() of r1r1, :c)"],
            orders.Measures.Where(measure => measure.Conditions.Count > 0).Select(measure => Plain(Said(measure))));
        Assert.Same(lines, Assert.Single(orders.Source.Related));

        // Every relation that is read has its key made sure of, at the level it is read at. The lines are in a view the
        // database holds to nothing, so their key is checked as the node is read.
        Assert.Equal(["orders in warehouse.fact_sale (sale_key): EnforcedByDatabase"], Checks(orders.KeyChecks));
        Assert.Equal(["lines in staging.sale_item (item_key): CheckedAtExecution"], Checks(lines.KeyChecks));
        Assert.Equal(["customers in crm.account (account_no): EnforcedByDatabase"], Checks(customers.KeyChecks));
    }

    [Fact]
    public void WhatEachMemberHasOfTheMembersItLeadsToIsMadeOneOfOverAllTheMembers()
    {
        var all = Lined(CustomerOrderLines).Root;

        // What a sum adds up is whatever each customer has, a column or not: here what its orders come to, which is
        // worked out for each customer beside it before the customers are taken together.
        Assert.Equal(
            [
                ("customers", "count", ""), ("spend", "sum", "sum(r1.net) of r1"), ("average", "average", "sum(r1.net) of r1"),
                ("most", "maximum", "count() of r1"), ("worth", "sum", "sum(sum(r1r1.item_net) of r1r1) of r1"),
            ],
            all.Outputs.Select(output => (output.Id, Measure(output).Aggregate, Said(Measure(output).Argument))));
        Assert.Equal(
            [(ValueKind.Integer, false), (ValueKind.Number, true), (ValueKind.Number, true), (ValueKind.Integer, true), (ValueKind.Number, true)],
            all.Outputs.Select(output => (output.Kind, output.IsNullable)));

        // The orders are read once for the node, with what any of its measures takes from them and nothing else, and
        // the lines beside the orders for the one measure that goes that far down.
        var orders = Assert.Single(all.Source.Related);
        Assert.Equal(["sum(r1.net)", "count()", "sum(sum(r1r1.item_net) of r1r1)"], orders.Measures.Select(Said));
        Assert.Equal(["sum(r1r1.item_net)"], Assert.Single(orders.Source.Related).Measures.Select(Said));
        Assert.Same(
            Assert.IsType<PlannedRelatedValue>(Measure(all, "spend").Argument).Measure,
            Assert.IsType<PlannedRelatedValue>(Measure(all, "average").Argument).Measure);

        // By a segment, over the row above, and over all rows it is the same value of each customer, over other customers.
        var byOrders = Lined(
            """
            {
              "root": {
                "id": "groups", "kind": "aggregate", "source": { "population": "customers" },
                "segments": [{ "id": "orders", "segment": "orders-made" }],
                "attributes": [{ "id": "spend", "attribute": "total-spend" }],
                "calculations": [
                  { "id": "share", "divide": [{ "attribute": "total-spend", "scope": "current" }, { "attribute": "total-spend", "scope": "total" }] }
                ],
                "filter": "greater-than(worth, 1)"
              }
            }
            """).Root;
        Assert.Equal("count() of r1", Said(byOrders.Identity[0].Expression));
        var share = Divided(byOrders, "share");
        Assert.Equal(["sum(r1.net) of r1", "sum(r1.net) of r1"], share.Select(part => Said(part.Argument)));
        Assert.Equal([true, false], share.Select(part => part.IsPerRow));
        Assert.Equal(["NodeFilter groups: greater-than(sum(sum(r1r1.item_net) of r1r1) of r1, :c)"], Conditions(share[1].Members));
    }

    [Fact]
    public void ARankByWhatIsWorkedOutALevelFurtherDownIsAmongTheRowsOfTheNode()
    {
        var plan = Lined(
            """
            {
              "root": {
                "id": "halves", "kind": "aggregate", "source": { "population": "customers" },
                "segments": [{ "id": "half", "segment": "worth-half" }],
                "attributes": [{ "id": "worth", "attribute": "total-worth" }]
              }
            }
            """);

        // The customers are put in halves by what the lines of their orders come to, and each half adds that up.
        var half = Assert.IsType<PlannedRank>(plan.Root.Identity[0].Expression);
        Assert.Equal(("ntile", 2, "halves", "sum(sum(r1r1.item_net) of r1r1) of r1"), (half.Function, half.Groups, half.Node, Said(half.Value)));
        Assert.Same(plan.Root.Members, half.Among);
        Assert.Equal("sum(sum(r1r1.item_net) of r1r1) of r1", Said(Measure(plan.Root, "worth").Argument));
        Assert.Same(
            Assert.IsType<PlannedRelatedValue>(half.Value).Measure,
            Assert.IsType<PlannedRelatedValue>(Measure(plan.Root, "worth").Argument).Measure);
    }

    [Fact]
    public void APlanIsMadeFromEveryLevelItReads()
    {
        var query = QueryFixtures.Parse(CustomerOrderLines);
        IReadOnlyList<PlanDependency> MadeFrom(SemanticLayer layer, BindingCatalog? catalog = null) =>
            query.Bind(layer, catalog ?? LinesCatalog()).Plan!.Dependencies;
        static string[] Named(IEnumerable<PlanDependency> dependencies) => dependencies.Select(dependency => $"{dependency.Kind} {dependency.Id}").ToArray();
        string[] Changed(IReadOnlyList<PlanDependency> other)
        {
            var plan = MadeFrom(LinesLayer());
            Assert.Equal(Named(plan), Named(other));
            return Named(plan.Zip(other).Where(pair => pair.First != pair.Second).Select(pair => pair.First));
        }

        // The customers, their orders, and the lines of the orders: every population, mapping, and relation on the way down.
        Assert.Equal(
            [
                "mapping customers", "mapping lines", "mapping orders", "population customers", "population lines", "population orders",
                "relation crm.account", "relation staging.sale_item", "relation warehouse.fact_sale",
            ],
            Named(MadeFrom(LinesLayer())));

        // The lines read from another column: nothing of the customers or the orders changed, and the plan is another.
        var other = Relation(
            "staging", "sale_item", CatalogRelationKind.SourceDataset, key: null,
            ("item_key", SqlDataKind.Int64, false), ("units", SqlDataKind.Int32, true), ("item_gross", SqlDataKind.Decimal, true),
            ("sale_ref", SqlDataKind.Int64, true));
        var remapped = Mapped("lines", "staging", "sale_item", ("id", "item_key"), ("quantity", "units"), ("value", "item_gross"), ("order", "sale_ref"));
        Assert.Equal(
            ["mapping lines", "relation staging.sale_item"],
            Changed(MadeFrom(LinesLayer(null, CustomerMapping, LinedOrderMapping, remapped), LinesCatalog(Accounts, Sales, other))));

        // What all lines come to worked out another way: the population two levels down has another signature.
        var lines = QueryFixtures.Lines;
        var line = lines.Populations[2];
        var valued = new SemanticModel
        {
            Populations =
            [
                lines.Populations[0],
                lines.Populations[1],
                line with
                {
                    PopulationAttributeFields =
                    [
                        line.PopulationAttributeFields[0],
                        new() { Id = "total-value", Kind = ValueKind.Number, Expression = CallFixture.Members("maximum", CallFixture.Field("value")) },
                    ],
                },
            ],
        };
        valued.Check();
        Assert.Equal(["population lines"], Changed(MadeFrom(LinesLayer(valued))));
    }

    // Numbers that are worked out, and conditions as values

    /// <summary>An expression with the kind of each thing a function gives in it, and each parameter unnumbered.</summary>
    private static string Kinds(PlannedExpression? expression) => expression switch
    {
        PlannedFunction function => $"{function.Function}:{function.Kind}({string.Join(", ", function.Arguments.Select(Kinds))})",
        PlannedRank rank => $"{rank.Function}({Kinds(rank.Value)})",
        PlannedConstant => ":c",
        _ => Said(expression),
    };

    /// <summary>All calls, also told apart by what is worked out from the duration and the ID of each, and adding that up.</summary>
    private static readonly Population WorkedCalls = CallFixture.Calls with
    {
        PopulationSegmentFields =
        [
            .. CallFixture.Calls.PopulationSegmentFields,
            new()
            {
                Id = "is-long", Kind = ValueKind.Boolean,
                Expression = CallFixture.Apply(
                    "greater-than", CallFixture.Apply("divide", CallFixture.Field("duration"), CallFixture.Value(ValueKind.Integer, "60")),
                    CallFixture.Value(ValueKind.Integer, "1")),
            },
            new() { Id = "minutes", Kind = ValueKind.Number, Expression = CallFixture.Apply("divide", CallFixture.Field("duration"), CallFixture.Value(ValueKind.Integer, "60")) },
            new() { Id = "next-id", Kind = ValueKind.Integer, Expression = CallFixture.Apply("add", CallFixture.Field("id"), CallFixture.Value(ValueKind.Integer, "1")) },
            new()
            {
                Id = "minutes-tenth", Kind = ValueKind.Integer,
                Expression = CallFixture.Apply("decile", CallFixture.Apply("divide", CallFixture.Field("duration"), CallFixture.Value(ValueKind.Integer, "60"))),
            },
        ],
        PopulationAttributeFields =
        [
            .. CallFixture.Calls.PopulationAttributeFields,
            new()
            {
                Id = "total-minutes", Kind = ValueKind.Number,
                Expression = CallFixture.Members("sum", CallFixture.Apply("divide", CallFixture.Field("duration"), CallFixture.Value(ValueKind.Integer, "60"))),
            },
        ],
    };

    [Fact]
    public void ACalculationIsFoundInTheDataPieceForPieceAndIsOfTheKindItsFunctionGives()
    {
        var plan = Bound(
            """
            {
              "root": {
                "id": "calls", "kind": "aggregate", "source": { "population": "calls" },
                "filter": "greater-than(multiply(add(duration, 1.5), id, 2), subtract(id, 2))",
                "segments": [
                  { "id": "long", "segment": "is-long" }, { "id": "minutes", "segment": "minutes" }, { "id": "next", "segment": "next-id" },
                  { "id": "tenth", "segment": "minutes-tenth" }
                ],
                "attributes": [{ "id": "minutes-in-all", "attribute": "total-minutes" }],
                "calculations": [
                  { "id": "of-the-long", "measure": { "attribute": "total-calls", "filter": "not(less-than(divide(duration, 60), person.id))" } }
                ]
              }
            }
            """,
            Layer(CallFixture.CallModel(WorkedCalls)));
        var calls = plan.Root;

        // Whole numbers added, subtracted, or multiplied are a whole number, a number that may have a fraction makes
        // what it is worked out with one, and so does a division, also of whole numbers. A comparison is true or false.
        Assert.Equal(
            "greater-than:Boolean(multiply:Number(add:Number(t0.seconds, :c), t0.contact_key, :c), subtract:Integer(t0.contact_key, :c))",
            Kinds(Assert.Single(calls.Members.Predicates).Condition));

        // What tells a row apart is the expression of its segment, a condition and a calculation among them, and a
        // rank by what is worked out. Each is of the kind its expression gives.
        Assert.Equal(
            [
                ("long", ValueKind.Boolean, "greater-than:Boolean(divide:Number(t0.seconds, :c), :c)"),
                ("minutes", ValueKind.Number, "divide:Number(t0.seconds, :c)"),
                ("next", ValueKind.Integer, "add:Integer(t0.contact_key, :c)"),
                ("tenth", ValueKind.Integer, "decile(divide:Number(t0.seconds, :c))"),
            ],
            calls.Outputs.Take(4).Select(output => (output.Id, output.Kind, Kinds(output.Value))));
        Assert.Equal(["is-long", "minutes", "next-id", "minutes-tenth"], calls.Identity.Select(part => part.Component));

        // What is added up is whatever each member has, a column or not. What a measure asks of its members is one
        // more condition, which reads what its calculation needs: here the person, by a join.
        var total = Measure(calls, "minutes-in-all");
        Assert.Equal(("sum", "divide:Number(t0.seconds, :c)", ValueKind.Number), (total.Aggregate, Kinds(total.Argument), total.Kind));
        Assert.Equal(
            "not:Boolean(less-than:Boolean(divide:Number(t0.seconds, :c), j1.party_key))",
            Kinds(Measure(calls, "of-the-long").Members.Predicates.Last().Condition));
        Assert.Equal(["person"], Assert.Single(calls.Source.Joins).Path);

        // The plan says each piece as it was written.
        Assert.Contains(
            "meets the filter of node calls: greater-than(multiply(add(t0.seconds, :c0), t0.contact_key, :c1), subtract(t0.contact_key, :c2))\n",
            plan.ToText());
        Assert.Contains("is-long = greater-than(divide(t0.seconds, :c", plan.ToText());
    }

    // Fields an expression works out, and what an entity a row leads to has of its members

    /// <summary>An expression as it was found in the data, with each parameter unnumbered.</summary>
    private static string Plain(PlannedExpression? expression) => Plain(Said(expression));

    /// <summary>What a test wrote of the plan with its parameters unnumbered, where it is not about which parameter holds a value.</summary>
    private static string Plain(string said) => System.Text.RegularExpressions.Regex.Replace(said, @":c\d+", ":c");

    /// <summary>
    /// The customers and their orders with fields that are worked out: of a customer, twice what
    /// it spent, twice its purchases, whether it is a buyer, and whether it is a large one, which
    /// is said by the two before it. Of an order, its amount with tax, whether it is open,
    /// whether its customer is a buyer, and its amount beside twice what its customer spent. All
    /// orders add up the amounts with tax, and the orders of buyers.
    /// </summary>
    private static readonly SemanticModel WorkedOut = QueryFixtures.SpendingModel(
        ofCustomer:
        [
            new() { Id = "double", Kind = ValueKind.Number, Expression = CallFixture.Apply("multiply", CallFixture.Field("spend"), CallFixture.Value(ValueKind.Integer, "2")) },
            new()
            {
                Id = "purchases-twice", Kind = ValueKind.Number,
                Expression = CallFixture.Apply("multiply", CallFixture.Field("purchases"), CallFixture.Value(ValueKind.Integer, "2")),
            },
            new() { Id = "is-buyer", Kind = ValueKind.Boolean, Expression = CallFixture.Apply("greater-than", CallFixture.Field("spend"), CallFixture.Value(ValueKind.Integer, "10")) },
            new()
            {
                Id = "is-large-buyer", Kind = ValueKind.Boolean,
                Expression = CallFixture.Apply(
                    "and", CallFixture.Field("is-buyer"), CallFixture.Apply("greater-than", CallFixture.Field("double"), CallFixture.Value(ValueKind.Integer, "100"))),
            },
        ],
        ofOrder:
        [
            new() { Id = "with-tax", Kind = ValueKind.Number, Expression = CallFixture.Apply("multiply", CallFixture.Field("amount"), CallFixture.Value(ValueKind.Number, "1.2")) },
            new() { Id = "is-open", Kind = ValueKind.Boolean, Expression = QueryFixtures.IsOpen },
            new() { Id = "is-of-a-buyer", Kind = ValueKind.Boolean, Expression = CallFixture.Field("customer", "is-buyer") },
            new()
            {
                Id = "beside-double", Kind = ValueKind.Number,
                Expression = CallFixture.Apply("add", CallFixture.Field("amount"), CallFixture.Field("customer", "double")),
            },
            new() { Id = "others-of-customer", Kind = ValueKind.Integer, Expression = CallFixture.Field("customer", "purchases") },
        ],
        ofAllOrders:
        [
            new() { Id = "total-with-tax", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", CallFixture.Field("with-tax")) },
            new() { Id = "total-beside-double", Kind = ValueKind.Number, Expression = CallFixture.Members("sum", CallFixture.Field("beside-double")) },
        ]);

    private static string OfOrders(string rest, string kind = "members") =>
        $$"""{ "root": { "id": "orders", "kind": "{{kind}}", "source": { "population": "orders" }, {{rest}} } }""";

    [Fact]
    public void AFieldAnExpressionWorksOutIsThatExpressionFoundInTheDataWhereverTheFieldIsAsked()
    {
        WorkedOut.Check();
        var customers = Spending(
            OfCustomers(
                """
                "filter": "is-large-buyer",
                "fields": [
                  { "id": "name", "path": "name" }, { "id": "double", "path": "double" }, { "id": "twice", "path": "purchases-twice" },
                  { "id": "buyer", "path": "is-buyer" }, { "id": "large", "path": "is-large-buyer" }
                ],
                "sorts": [{ "output": "double", "direction": "descending" }]
                """),
            WorkedOut).Root;

        // A field is what its expression comes to, with every field that names found in the data in turn, however
        // many are worked out from one another: whether a customer is a large buyer reads whether it is a buyer and
        // twice what it spent, each of which reads what its orders come to.
        Assert.Equal(
            [
                "t0.title",
                "multiply(sum(r1.net) of r1, :c)",
                "multiply(count() of r1, :c)",
                "greater-than(sum(r1.net) of r1, :c)",
                "and(greater-than(sum(r1.net) of r1, :c), greater-than(multiply(sum(r1.net) of r1, :c), :c))",
            ],
            customers.Outputs.Select(output => Plain(output.Value)));

        // It is of the kind the field declares, whatever its expression gives: twice a whole number of purchases is
        // a whole number, and the field says a number.
        Assert.Equal(
            [ValueKind.Text, ValueKind.Number, ValueKind.Number, ValueKind.Boolean, ValueKind.Boolean],
            customers.Outputs.Select(output => output.Kind));

        // Nothing is read twice for it: the orders of a customer are taken together once, and each thing they come to once.
        var orders = Assert.Single(customers.Source.Related);
        Assert.Equal(["count()", "sum(r1.net)"], orders.Measures.Select(Said).Order());

        // As a filter it is the same expression, and no field of the list.
        Assert.Equal(
            ["NodeFilter customers: and(greater-than(sum(r1.net) of r1, :c), greater-than(multiply(sum(r1.net) of r1, :c), :c))"],
            Conditions(customers.Members));

        // What all members come to adds up what is worked out for each, and a condition that is worked out narrows a measure.
        var all = Spending(
            OfOrders(
                """
                "attributes": [{ "id": "taxed", "attribute": "total-with-tax" }],
                "calculations": [{ "id": "open", "measure": { "attribute": "total-with-tax", "filter": "is-open" } }]
                """,
                kind: "aggregate"),
            WorkedOut).Root;
        var taxed = Measure(all, "taxed");
        Assert.Equal(("sum", "multiply(t0.net, :c)", ValueKind.Number), (taxed.Aggregate, Plain(taxed.Argument), taxed.Kind));
        Assert.Equal(["Measure is-open: equals(t0.state_code, :c)"], Conditions(Measure(all, "open").Members));
    }

    [Fact]
    public void WhatAnEntityARowLeadsToHasOfItsMembersIsWorkedOutBesideTheRowAndSetAgainstTheKeyOfThatEntity()
    {
        var plan = Spending(
            OfOrders(
                """
                "fields": [
                  { "id": "id", "path": "id" }, { "id": "who", "path": "customer.name" },
                  { "id": "count", "path": "customer.orders.order-count" }, { "id": "others", "path": "others-of-customer" },
                  { "id": "of-buyer", "path": "is-of-a-buyer" }, { "id": "beside", "path": "beside-double" },
                  { "id": "open", "path": "customer.open-orders.order-count" }
                ]
                """),
            WorkedOut);
        var orders = plan.Root;

        // From an order to its customer, and from there to that customer's orders: by the path, by a field of the order
        // that is worked out as that way, and by fields of the customer that an expression works out.
        Assert.Equal(
            [
                "t0.sale_key", "j1.title", "count() of r1", "count() of r1", "greater-than(sum(r1.net) of r1, :c)",
                "add(t0.net, multiply(sum(r1.net) of r1, :c))", "count() where equals(r1.state_code, :c) of r1",
            ],
            orders.Outputs.Select(output => Plain(output.Value)));

        // The customer is joined once, and its orders are taken together beside the order once, named by the way to
        // the field that leads to them: the open ones among them are counted where all of them are read.
        var join = Assert.Single(orders.Source.Joins);
        Assert.Equal(("customer", "j1", "account_no"), (string.Join('.', join.Path), join.Alias, join.KeyColumn.Name));
        Assert.Equal(["customer.orders as r1"], orders.Source.Related.Select(related => $"{related.Through} as {related.Alias}"));

        // They are the orders that lead back to the customer the order leads to: set against the key of that customer,
        // where it is joined, and never against what the order itself holds, which may name a customer that is not there.
        var all = Related(orders, "customer.orders");
        Assert.Equal(("r1.account_ref", "j1.account_no", "customer"), (Said(all.Back), Said(all.Owner), all.Relation));
        Assert.True(all.Owner.IsNullable);

        // An order that leads to no customer has nothing for what a customer has, also for a count: there is nobody
        // to have none. The same count asked of a customer itself is never nothing.
        var count = Assert.IsType<PlannedRelatedValue>(Output(orders, "count").Value);
        Assert.True(count.IsOfAnEntityLedTo);
        Assert.True(count.IsNullable);
        Assert.False(count.Measure.IsNullable);
        Assert.Same(count.Measure, Assert.IsType<PlannedRelatedValue>(Output(orders, "others").Value).Measure);

        // The plan says whose members they are.
        var text = plan.ToText();
        Assert.Contains("    works out for each row, from the members it leads to through customer.orders, as r1\n", text);
        Assert.Contains("        leads back to the entity the row leads to by customer: r1.account_ref is j1.account_no\n", text);
        Assert.Contains(
            "        count() Integer, which is attribute 'order-count' of population 'orders': zero where the entity leads to no " +
            "member, and nothing for a row that leads to no such entity\n",
            text);

        // A level further down it is the same: what all orders add up of each order, asked of the orders of a customer,
        // goes on from each order to its customer, and to that customer's orders, beside the order.
        var customers = Spending(OfCustomers(""" "fields": [{ "id": "asked", "path": "orders.total-beside-double" }] """), WorkedOut).Root;
        var theirs = Related(customers, "orders");
        Assert.Equal("sum(add(r1.net, multiply(sum(r1r1.net) of r1r1, :c)))", System.Text.RegularExpressions.Regex.Replace(Said(Assert.Single(theirs.Measures)), @":c\d+", ":c"));
        Assert.Equal(("customer", "r1j1"), (string.Join('.', Assert.Single(theirs.Source.Joins).Path), theirs.Source.Joins[0].Alias));
        var further = Assert.Single(theirs.Source.Related);
        Assert.Equal(("customer.orders", "r1r1", "r1r1.account_ref", "r1j1.account_no"), (further.Through, further.Alias, Said(further.Back), Said(further.Owner)));
    }

    // What a population says by more than one thing its members come to

    /// <summary>
    /// The customers and their orders, with more said of all orders: by two aggregates set
    /// beside each other, by what else is said of them, and by a condition of that. A
    /// customer has what an order of theirs comes to on average, and all customers say the
    /// average of that, and how far the best customer is from the worst.
    /// </summary>
    private static SemanticModel Margins
    {
        get
        {
            static FunctionExpression Apply(string function, params Expression[] arguments) => CallFixture.Apply(function, arguments);
            static OperationExpression Members(string operation, params Expression[] arguments) => CallFixture.Members(operation, arguments);
            static FieldExpression Field(params string[] path) => CallFixture.Field(path);
            var spending = QueryFixtures.SpendingModel(
                ofCustomer: [new() { Id = "mean-order", Kind = ValueKind.Number, Expression = Field("orders", "mean-amount") }],
                ofAllOrders:
                [
                    new() { Id = "spread", Kind = ValueKind.Number, Expression = Apply("subtract", Members("maximum", Field("amount")), Members("minimum", Field("amount"))) },

                    // Declared before the attribute it names, which in turn names two more.
                    new() { Id = "twice-mean", Kind = ValueKind.Number, Expression = Apply("multiply", Field("mean-amount"), CallFixture.Value(ValueKind.Integer, "2")) },
                    new() { Id = "mean-amount", Kind = ValueKind.Number, Expression = Apply("divide", Field("total-amount"), Field("order-count")) },
                    new() { Id = "is-busy", Kind = ValueKind.Boolean, Expression = Apply("greater-than", Field("order-count"), CallFixture.Value(ValueKind.Integer, "2")) },
                ]);
            var customers = spending.Populations[0];
            var model = new SemanticModel
            {
                Populations =
                [
                    customers with
                    {
                        PopulationAttributeFields =
                        [
                            .. customers.PopulationAttributeFields,
                            new() { Id = "mean-of-means", Kind = ValueKind.Number, Expression = Members("average", Field("mean-order")) },
                            new()
                            {
                                Id = "best-to-worst", Kind = ValueKind.Number,
                                Expression = Apply("subtract", Members("maximum", Field("mean-order")), Members("minimum", Field("mean-order"))),
                            },
                        ],
                    },
                    spending.Populations[1],
                ],
            };
            model.Check();
            return model;
        }
    }

    [Fact]
    public void WhatIsSaidBySeveralThingsTheMembersComeToIsEachOfThemOverTheSameRowsAndACalculationOfThose()
    {
        var plan = Spending(
            """
            {
              "root": {
                "id": "by-status", "kind": "aggregate", "source": { "population": "orders" },
                "segments": [{ "id": "status", "segment": "status" }],
                "attributes": [
                  { "id": "spread", "attribute": "spread" }, { "id": "mean", "attribute": "mean-amount" },
                  { "id": "twice", "attribute": "twice-mean" }, { "id": "busy", "attribute": "is-busy" }
                ],
                "calculations": [
                  { "id": "large-mean", "measure": { "attribute": "mean-amount", "scope": "current", "filter": "greater-than(amount, 100)" } },
                  { "id": "mean-of-all", "measure": { "attribute": "mean-amount", "scope": "total" } },
                  { "id": "share", "divide": [{ "attribute": "total-amount", "scope": "current" }, { "attribute": "twice-mean", "scope": "total" }] }
                ]
              }
            }
            """,
            Margins);
        var rows = plan.Root;

        // The expression as the attribute states it, with each piece that makes one of many where it stands, and the
        // expression of another attribute in the place of its name, however far that goes. A stated value is sent
        // with the read. What is asked is of the kind the attribute declares.
        Assert.Equal(
            [
                ("status", "t0.state_code", ValueKind.Text),
                ("spread", "subtract(maximum(t0.net), minimum(t0.net))", ValueKind.Number),
                ("mean", "divide(sum(t0.net), count())", ValueKind.Number),
                ("twice", "multiply(divide(sum(t0.net), count()), :c)", ValueKind.Number),
                ("busy", "greater-than(count(), :c)", ValueKind.Boolean),
                ("large-mean", "divide(sum(t0.net), count())", ValueKind.Number),
                ("mean-of-all", "divide(sum(t0.net), count())", ValueKind.Number),
                ("share", "divide(sum(t0.net), multiply(divide(sum(t0.net), count()), :c))", ValueKind.Number),
            ],
            rows.Outputs.Select(output => (output.Id, Plain(output.Value), output.Kind)));

        // Each piece is a measure of its own: of the attribute whose expression it stands in, the whole of it or a
        // piece, and of the kind that gives. Every piece of one measure is over the same rows.
        var spread = Measures(Output(rows, "spread").Value).ToArray();
        Assert.Equal(
            [("spread", "maximum", true, ValueKind.Number), ("spread", "minimum", true, ValueKind.Number)],
            spread.Select(piece => (piece.Attribute, piece.Aggregate, piece.IsPart, piece.Kind)));
        Assert.Same(spread[0].Members, spread[1].Members);
        var mean = Measures(Output(rows, "mean").Value).ToArray();
        Assert.Equal(
            [("total-amount", "sum", false, ValueKind.Number), ("order-count", "count", false, ValueKind.Integer)],
            mean.Select(piece => (piece.Attribute, piece.Aggregate, piece.IsPart, piece.Kind)));
        Assert.All(spread.Concat(mean), piece =>
        {
            Assert.Equal((PopulationRef.Of("orders"), QueryMeasureScope.Current, true), (piece.DeclaredBy, piece.Scope, piece.IsPerRow));
            Assert.Empty(piece.Members.Predicates);
        });

        // What a measure asks of the members it is over narrows every piece of it alike: the total and the count are
        // of the same orders, and their quotient is the average of those.
        var large = Measures(Output(rows, "large-mean").Value).ToArray();
        Assert.Equal(2, large.Length);
        Assert.All(large, piece => Assert.Equal(["Measure greater-than(amount, 100): greater-than(t0.net, :c)"], Conditions(piece.Members)));
        Assert.Same(large[0].Members, large[1].Members);

        // So are the rows it is over: all rows for every piece, worked out once for the node.
        Assert.All(Measures(Output(rows, "mean-of-all").Value), piece =>
        {
            Assert.Equal((QueryMeasureScope.Total, false), (piece.Scope, piece.IsPerRow));
            Assert.Empty(Rows(piece.Members));
        });

        // A division of the query takes such an attribute as either of its two: the total of the row over twice the
        // average of all rows, each over its own rows.
        var share = Assert.IsType<PlannedFunction>(Output(rows, "share").Value);
        Assert.Equal(QueryMeasureScope.Current, Assert.IsType<PlannedMeasure>(share.Arguments[0]).Scope);
        Assert.All(Measures(share.Arguments[1]), piece => Assert.Equal((QueryMeasureScope.Total, false), (piece.Scope, piece.IsPerRow)));

        // The plan says each as it is written, and then every measure in it with its own rows.
        var text = plan.ToText();
        Assert.Contains(
            "    spread: Number, may be empty = subtract(maximum(t0.net), minimum(t0.net)), from what is worked out first, each over its own rows:\n" +
            "      maximum(t0.net) Number, a piece of attribute 'spread' of population 'orders', over the row itself: once for each row of the node, over\n" +
            "        starts from every row of the source\n" +
            "      minimum(t0.net) Number, a piece of attribute 'spread' of population 'orders', over the row itself: once for each row of the node, over\n",
            text);
        Assert.Contains(
            "    mean: Number, may be empty = the first divided by the second, and nothing where the second is nothing or zero\n" +
            "      sum(t0.net) Number, which is attribute 'total-amount' of population 'orders', over the row itself: once for each row of the node, over\n",
            text);
        Assert.Contains("    busy: Boolean, may be empty = greater-than(count(), :c1), from what is worked out first, each over its own rows:\n", text);
        Assert.Contains(
            "      count() Integer, which is attribute 'order-count' of population 'orders', over all rows: once for all rows of the node, over\n", text);
    }

    [Fact]
    public void ItIsWorkedOutForEachRowOverTheMembersTheRowLeadsToWithEachPieceReadOnce()
    {
        var plan = Spending(
            OfCustomers(
                """
                "filter": "greater-than(orders.mean-amount, 10)",
                "fields": [
                  { "id": "name", "path": "name" }, { "id": "mean", "path": "mean-order" }, { "id": "total", "path": "orders.total-amount" },
                  { "id": "busy", "path": "orders.is-busy" }, { "id": "twice", "path": "orders.twice-mean" },
                  { "id": "open-spread", "path": "open-orders.spread" }
                ],
                "sorts": [{ "output": "mean", "direction": "descending" }]
                """),
            Margins);
        var customers = plan.Root;

        // A value of the row like any other: the expression of the attribute, with each piece as what the customer's
        // own orders come to. It is shown, compared in the filter, and ordered by.
        Assert.Equal(
            [
                ("name", "t0.title", ValueKind.Text),
                ("mean", "divide(sum(r1.net) of r1, count() of r1)", ValueKind.Number),
                ("total", "sum(r1.net) of r1", ValueKind.Number),
                ("busy", "greater-than(count() of r1, :c)", ValueKind.Boolean),
                ("twice", "multiply(divide(sum(r1.net) of r1, count() of r1), :c)", ValueKind.Number),
                (
                    "open-spread",
                    "subtract(maximum(r1.net) where equals(r1.state_code, :c) of r1, minimum(r1.net) where equals(r1.state_code, :c) of r1)",
                    ValueKind.Number),
            ],
            customers.Outputs.Select(output => (output.Id, Plain(output.Value), output.Kind)));
        Assert.Equal(["NodeFilter customers: greater-than(divide(sum(r1.net) of r1, count() of r1), :c)"], Conditions(customers.Members));
        Assert.Equal(new PlannedSort("mean", null, QuerySortDirection.Descending, false), customers.Sorts[0]);

        // The orders of a customer are taken together once, and each thing they come to is worked out once, whichever
        // attributes are worked out from it and however often they are asked: the total and the count serve the
        // average, twice the average, the total itself, and the condition. The open orders are some of the same
        // orders, so what they come to is worked out beside it, each piece over those the field takes.
        Assert.Equal(["orders as r1"], customers.Source.Related.Select(related => $"{related.Through} as {related.Alias}"));
        Assert.Equal(
            [
                ("total-amount", "sum(r1.net)", ValueKind.Number, false, true),
                ("order-count", "count()", ValueKind.Integer, false, false),
                ("spread", "maximum(r1.net) where equals(r1.state_code, :c)", ValueKind.Number, true, true),
                ("spread", "minimum(r1.net) where equals(r1.state_code, :c)", ValueKind.Number, true, true),
            ],
            Related(customers, "orders").Measures.Select(measure => (measure.Attribute, Plain(Said(measure)), measure.Kind, measure.IsPart, measure.IsNullable)));
        var total = Assert.IsType<PlannedRelatedValue>(Output(customers, "total").Value).Measure;
        Assert.Same(total, Assert.IsType<PlannedRelatedValue>(Assert.IsType<PlannedFunction>(Output(customers, "mean").Value).Arguments[0]).Measure);

        // The plan says what the orders give, and which attribute each piece is of. What a piece takes some of the
        // orders by is said as it is found in the data, with a parameter where the condition states a value.
        var text = plan.ToText();
        Assert.Contains("        sum(r1.net) Number, which is attribute 'total-amount' of population 'orders': nothing for a row that leads to no member, or to none that has a value\n", text);
        Assert.Matches(
            @"\n        maximum\(r1\.net\) where equals\(r1\.state_code, :c\d+\) Number, a piece of attribute 'spread' of population 'orders': " +
            @"nothing for a row that leads to no member, or to none that has a value\n",
            text);
        Assert.DoesNotContain("\"open\"", text);
    }

    [Fact]
    public void NoTextOfAPlanHoldsAValueAnExpressionStatesWhereverItIsWritten()
    {
        static Expression Read(string text) => ExpressionText.Read(text);

        // A value is stated in each place an expression can be written: a field that leads to many by an expression,
        // a field of an entity that takes some of what it leads to, a subset, what a population says of its
        // members, a calculation, and a segment.
        var spending = QueryFixtures.SpendingModel(
            ofCustomer:
            [
                new() { Id = "picked-count", Kind = ValueKind.Integer, Expression = Read("picked-orders.count()") },
                new() { Id = "at-once", Kind = ValueKind.Number, Expression = Read("orders.where(equals(status, \"kept-out-inline\")).sum(amount)") },
                new() { Id = "of-some", Kind = ValueKind.Integer, Expression = Read("orders.some-orders.order-count") },
            ],
            ofOrder: [new() { Id = "scaled", Kind = ValueKind.Number, Expression = Read("multiply(amount, 4321.5)") }],
            ofAllOrders:
            [
                new() { Id = "some-total", Kind = ValueKind.Number, Expression = Read("members().where(equals(status, \"kept-out-attribute\")).sum(scaled)") },
            ]);
        var (customers, orders) = (spending.Populations[0], spending.Populations[1]);
        var model = new SemanticModel
        {
            Populations =
            [
                customers with
                {
                    EntityPopulationFields =
                    [
                        .. customers.EntityPopulationFields,
                        new() { Id = "picked-orders", Target = "orders", Expression = Read("orders.where(equals(status, \"kept-out-field\"))") },
                    ],
                },
                orders with
                {
                    PopulationSubsetFields = [new() { Id = "some-orders", Target = "orders", Expression = Read("members().where(equals(placed-on, 2026-07-19))") }],
                    PopulationSegmentFields =
                    [
                        .. orders.PopulationSegmentFields,
                        new() { Id = "is-big", Kind = ValueKind.Boolean, Expression = Read("greater-than(amount, 87654321)") },
                    ],
                },
            ],
        };
        model.Check();

        // And in each place a query and what narrows it from outside can write one: a restriction, a filter of the
        // context, the filter of a node, and that of a measure.
        var context = new QueryContext
        {
            Restrictions = [new("required", "customer", Read("not-equals(name, \"kept-out-restriction\")"))],
            Filters = [new("set", "customer", Read("not-equals(name, \"kept-out-filter\")"))],
        };
        var plan = Spending(
            """
            {
              "root": {
                "id": "customers", "kind": "members", "source": { "population": "customers" },
                "filter": "not-equals(name, \"kept-out-root\")",
                "fields": [
                  { "id": "name", "path": "name" }, { "id": "picked", "path": "picked-count" },
                  { "id": "at-once", "path": "at-once" }, { "id": "of-some", "path": "of-some" }
                ],
                "children": [{
                  "scope": "related", "through": "picked-orders",
                  "node": {
                    "id": "orders", "kind": "aggregate", "source": { "population": "orders" },
                    "filter": "not-equals(status, \"kept-out-node\")",
                    "segments": [{ "id": "big", "segment": "is-big" }],
                    "attributes": [{ "id": "total", "attribute": "some-total" }],
                    "calculations": [{
                      "id": "counted",
                      "measure": { "attribute": "order-count", "scope": "current", "filter": "not-equals(status, \"kept-out-measure\")" }
                    }],
                    "subsets": [{ "id": "held", "subset": "some-orders" }]
                  }
                }]
              }
            }
            """,
            model,
            context);

        // Every one of them is a value the plan sends as a parameter.
        string[] stated =
        [
            "kept-out-inline", "kept-out-attribute", "kept-out-field", "kept-out-restriction", "kept-out-filter", "kept-out-root",
            "kept-out-node", "kept-out-measure", "4321.5", "87654321", "2026-07-19",
        ];
        Assert.All(stated, value => Assert.Contains(plan.Constants, constant => constant.Text == value));

        // No text of the plan holds one: each condition is written with the parameter that holds its value, also
        // where the plan tells conditions apart by how they were written.
        var text = plan.ToText();
        Assert.All(stated, value => Assert.DoesNotContain(value, text));
        Assert.DoesNotContain("kept-out", text);
        Assert.Contains(
            plan.Root.Source.Related.SelectMany(related => related.Measures),
            measure => measure.Said.Contains("kept-out-field", StringComparison.Ordinal));
        Assert.Contains(Child(plan.Root, "orders").Members.Predicates, predicate => predicate.Reference.Contains("kept-out-field", StringComparison.Ordinal));

        // The conditions are all there, each with a parameter where its value was.
        Assert.Matches(@"picked: Integer(, may be empty)? = count\(\) where equals\(r1\.state_code, :c\d+\) of r1\n", text);
        Assert.Matches(@"\n\s+is taken by an expression: equals\(t0\.state_code, :c\d+\)\n", text);
        Assert.Matches(@"\n\s+meets restriction required: not-equals\(t0\.title, :c\d+\)\n", text);
        Assert.Matches(@"\n\s+meets the filter of the measure: not-equals\(t0\.state_code, :c\d+\)\n", text);
    }

    [Fact]
    public void WhatIsWorkedOutForEachMemberThatWayIsMadeOneOfAgainOverTheMembers()
    {
        var all = Spending(
            """
            {
              "root": {
                "id": "all", "kind": "aggregate", "source": { "population": "customers" },
                "attributes": [{ "id": "mean", "attribute": "mean-of-means" }, { "id": "range", "attribute": "best-to-worst" }],
                "calculations": [{ "id": "of-buyers", "measure": { "attribute": "best-to-worst", "scope": "current", "filter": "greater-than(mean-order, 10)" } }]
              }
            }
            """,
            Margins).Root;

        // What an order of a customer comes to on average is worked out for each customer first, from that customer's
        // orders, and the customers are made one of afterwards: each level at its own grain.
        const string each = "divide(sum(r1.net) of r1, count() of r1)";
        Assert.Equal(
            [$"average({each})", $"subtract(maximum({each}), minimum({each}))", $"subtract(maximum({each}), minimum({each}))"],
            all.Outputs.Select(output => Plain(output.Value)));
        Assert.Equal(["sum(r1.net)", "count()"], Related(all, "orders").Measures.Select(Said));
        Assert.Single(all.Source.Related);

        // A measure's own filter compares the same, and narrows both pieces.
        Assert.All(
            Measures(Output(all, "of-buyers").Value),
            piece => Assert.Equal([$"Measure greater-than(mean-order, 10): greater-than({each}, :c)"], Conditions(piece.Members)));
    }
}
