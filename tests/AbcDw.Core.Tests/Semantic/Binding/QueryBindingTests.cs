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
    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(QueryFixtures.Folder, "..", "..", "Binding", "Fixtures", name)).Replace("\r\n", "\n");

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

    /// <summary>A column as the alias and the name it is read under.</summary>
    private static string Said(PlannedExpression? expression) => expression switch
    {
        PlannedColumn column => $"{column.Alias}.{column.Column.Name}",
        PlannedConstant constant => $":{constant.Parameter}",
        PlannedFunction function => $"{function.Function}({string.Join(", ", function.Arguments.Select(Said))})",
        PlannedRank rank => $"{rank.Function}({Said(rank.Value)}) in {rank.Groups} among {rank.Node}",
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

        Assert.Equal(Fixture($"{name}.plan.txt"), plan.ToText());
    }

    [Fact]
    public void EveryValueIsFoundInTheColumnItsFieldIsMappedTo()
    {
        var countries = Bound(QueryFixtures.Read("calls-by-country.query.json")).Root;
        var states = Child(countries, "states");
        var calls = Child(states, "calls");

        // The calls are read from the relation their entity is mapped to, whatever it is called.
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
            """{ "root": { "id": "calls", "kind": "members", "source": { "universalOf": "call" }, "fields": [{ "id": "status", "path": "status" }], "sorts": [{ "output": "status", "direction": "descending" }] } }""").Root;
        Assert.Equal(("id", "t0.contact_key", null), (hidden.Identity[0].Component, Said(hidden.Identity[0].Expression), hidden.Identity[0].Output));
        Assert.Equal(
            [new PlannedSort("status", null, QuerySortDirection.Descending, false), new PlannedSort(null, "id", QuerySortDirection.Ascending, true)],
            hidden.Sorts);
        Assert.Contains("contact_key", hidden.Source.Columns.Select(column => column.Name));
    }

    [Fact]
    public void ASegmentThatRanksIsBoundWithTheMembersOfTheNodeThatAsksForIt()
    {
        var ofAll = new UniversalPopulation
        {
            SegmentFields =
            [
                .. CallFixture.OfAllCalls.SegmentFields,
                new() { Id = "tenth", Kind = ValueKind.Integer, Expression = CallFixture.Apply("decile", CallFixture.Field("duration")) },
                new() { Id = "fifth", Kind = ValueKind.Integer, Expression = CallFixture.Apply("ntile", CallFixture.Field("duration"), CallFixture.Value(ValueKind.Integer, "5")) },
                new() { Id = "placed-in", Kind = ValueKind.Integer, Expression = CallFixture.Apply("year", CallFixture.Field("placed-on")) },
            ],
            AttributeFields = CallFixture.OfAllCalls.AttributeFields,
        };
        var plan = Bound(
            """
            {
              "root": {
                "id": "tenths", "kind": "aggregate", "source": { "population": "hot-leads" },
                "filter": "greater-than(duration, 20)",
                "segments": [{ "id": "tenth", "segment": "tenth" }, { "id": "year", "segment": "placed-in" }],
                "attributes": [{ "id": "calls", "attribute": "total-calls" }],
                "children": [{ "scope": "parentMembers", "node": {
                  "id": "fifths", "kind": "aggregate", "source": { "universalOf": "call" },
                  "filter": "equals(status, \"hot\")",
                  "segments": [{ "id": "fifth", "segment": "fifth" }],
                  "attributes": [{ "id": "calls", "attribute": "total-calls" }] } }]
              }
            }
            """,
            Layer(CallFixture.CallModel(ofAll, CallFixture.HotLeads())));
        var tenths = plan.Root;
        var fifths = Child(tenths, "fifths");

        // A rank is among the members of the node that asks for it: everything that narrows them, and no row of its own.
        var tenth = Assert.IsType<PlannedRank>(tenths.Identity[0].Expression);
        Assert.Equal(
            ("decile", "t0.seconds", 10, "tenths", ValueKind.Integer),
            (tenth.Function, Said(tenth.Value), tenth.Groups, tenth.Node, tenth.Kind));
        Assert.Same(tenths.Members, tenth.Among);
        Assert.Equal(
            ["Population hot-leads: equals(t0.outcome, :c)", "NodeFilter tenths: greater-than(t0.seconds, :c)"], Conditions(tenth.Among));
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
        Assert.Equal(
            ["Population hot-leads: equals(t0.outcome, :c)", "NodeFilter tenths: greater-than(t0.seconds, :c)"], Conditions(above.Among));
        Assert.Empty(above.Among.Rows);

        // Its own rank is among its own members: those of the row above, and its own filter.
        var fifth = Assert.IsType<PlannedRank>(fifths.Identity[0].Expression);
        Assert.Equal(("ntile", 5, "fifths"), (fifth.Function, fifth.Groups, fifth.Node));
        Assert.Same(fifths.Members, fifth.Among);
        Assert.Equal(
            [
                "Population hot-leads: equals(t0.outcome, :c)",
                "NodeFilter tenths: greater-than(t0.seconds, :c)",
                "NodeFilter fifths: equals(t0.outcome, :c)",
            ],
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
    public void AnInheritedAttributeIsWorkedOutByTheExpressionAllCallsDeclareOverTheMembersAsked()
    {
        var states = Child(Bound(QueryFixtures.Read("calls-by-country.query.json")).Root, "states");
        var hot = Output(states, "hot").Measure!;

        // Where it is declared, and what works it out.
        Assert.Equal((PopulationRef.Universal("call"), "total-calls", "count", null, ValueKind.Integer),
            (hot.DeclaredBy, hot.Attribute, hot.Aggregate, hot.Argument, hot.Kind));

        // Whose rows it counts: the hot leads, by the condition the model states once, of this state of this country.
        Assert.Equal(["Population hot-leads: equals(t0.outcome, :c2)"], Predicates(hot.Members));
        Assert.Equal(["countries: j1.nation is :countries.country"], Rows(hot.Members));
        Assert.True(hot.IsPerRow);
    }

    [Fact]
    public void EachPartOfADivisionCountsItsOwnRows()
    {
        var states = Child(Bound(QueryFixtures.Read("calls-by-country.query.json")).Root, "states");

        // The rate: the hot leads of the row over the calls of the row.
        var rate = Output(states, "hot-rate").Divide!;
        Assert.Equal(["Population hot-leads: equals(t0.outcome, :c3)"], Predicates(rate[0].Members));
        Assert.Empty(Predicates(rate[1].Members));
        Assert.All(rate, part => Assert.True(part.IsPerRow));

        // The share of the row above: the calls of the row over the calls of its country, which is one number for all the states of a page.
        var share = Output(states, "share-of-parent").Divide!;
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
            Mapped("call", "landed", "t_0041", ("id", "c1"), ("status", "c2"), ("duration", "c3"), ("placed-on", "c4"), ("person", "c5")),
            Mapped("person", "landed", "t_0042", ("id", "k"), ("name", "n"), ("country", "a"), ("state", "b")));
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
            "id": "countries", "kind": "aggregate", "source": { "universalOf": "call" },
            "segments": [{ "id": "label", "segment": "country" }],
            "children": [{
              "scope": "parentMembers",
              "node": {
                "id": "states", "kind": "aggregate", "source": { "universalOf": "call" },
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
        var ofCountry = Output(states, "of-country").Divide!;
        var ofAll = Output(states, "of-all").Divide!;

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
        var measures = states.Outputs.SelectMany(output => output.Divide ?? (output.Measure is { } one ? [one] : [])).ToArray();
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
        var ofTheRow = Output(states, "average").Measure!;
        var ofTheRowAbove = Output(states, "average-above").Measure!;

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
                "id": "calls", "kind": "members", "source": { "population": "hot-leads" }, "fields": [{ "id": "status", "path": "status" }],
                "children": [{ "scope": "parentMembers", "node": {
                    "id": "of-the-call", "kind": "aggregate", "source": { "universalOf": "call" },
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
        Assert.Equal(["calls: t0.contact_key is :calls.id"], Rows(Output(ofTheCall, "this").Measure!.Members));
        Assert.Equal(["calls: t0.contact_key is :calls.id"], Rows(Output(ofTheCall, "above").Measure!.Members));

        // A total has no row above it, not even the one member: it is of every hot lead, and so the same under each of them.
        var all = Output(ofTheCall, "all").Measure!;
        Assert.Empty(Rows(all.Members));
        Assert.Equal(["Population hot-leads: equals(t0.outcome, :c)"], Conditions(all.Members));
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
                "id": "countries", "kind": "aggregate", "source": { "universalOf": "call" },
                "segments": [{ "id": "label", "segment": "country" }],
                "children": [
                  { "scope": "parentMembers", "node": { "id": "long", "kind": "members", "source": { "universalOf": "call" },
                      "filter": "greater-than(duration, 60)", "fields": [{ "id": "duration", "path": "duration" }] } },
                  { "scope": "parentMembers", "node": { "id": "hot", "kind": "aggregate", "source": { "population": "hot-leads" },
                      "filter": "less-than(duration, 10)", "attributes": [{ "id": "calls", "attribute": "total-calls" }] } }
                ]
              }
            }
            """).Root;

        Assert.Equal(["NodeFilter long: greater-than(t0.seconds, :c0)"], Predicates(Child(countries, "long").Members));
        Assert.Equal(
            ["Population hot-leads: equals(t0.outcome, :c1)", "NodeFilter hot: less-than(t0.seconds, :c2)"], Predicates(Child(countries, "hot").Members));
    }

    // From one entity to another

    private static readonly SemanticLayer Shop = Layer(
        QueryFixtures.Shop,
        Mapped("customer", "crm", "account", ("id", "account_no"), ("name", "title")),
        Mapped("order", "warehouse", "fact_sale", ("id", "sale_key"), ("status", "state_code"), ("amount", "net"), ("customer", "account_ref")));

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
                "id": "customers", "kind": "members", "source": { "universalOf": "customer" }, "fields": [{ "id": "name", "path": "name" }],
                "children": [{ "scope": "related", "through": "orders", "node": {
                    "id": "open", "kind": "aggregate", "source": { "population": "open-orders" },
                    "segments": [{ "id": "status", "segment": "status" }],
                    "calculations": [{ "id": "share", "divide": [{ "attribute": "total-amount", "scope": "current" }, { "attribute": "total-amount", "scope": "total" }] }] } }]
              }
            }
            """,
            Shop, ShopCatalog).Root;
        var open = Child(customers, "open");

        // The orders of the customer: those whose customer is the row above, whatever population is asked of them.
        var start = open.Members.Start!;
        Assert.Equal(("customers", "orders", true, "t0.account_ref"), (start.Node, start.Through, start.IsToMany, Said(start.Column)));
        Assert.Equal(["customers.id"], start.Parameters);
        Assert.Equal(["Population open-orders: equals(t0.state_code, :c)"], Conditions(open.Members));
        Assert.Equal(new PlannedAncestorValue("id", "customers.id", ValueKind.Integer, false), Assert.Single(Assert.Single(open.Ancestors).Identity));

        // A total stays with the orders of that customer: it keeps where they start, and drops the status alone.
        var share = Output(open, "share").Divide!;
        Assert.All(share, part =>
        {
            Assert.Equal("t0.account_ref", Said(part.Members.Start!.Column));
            Assert.Equal(("sum", "t0.net"), (part.Aggregate, Said(part.Argument)));
            Assert.Empty(part.Members.Rows);
        });
        Assert.Equal([true, false], share.Select(part => part.IsPerRow));
    }

    [Fact]
    public void TheOneThingARowLeadsToIsLookedUpInTheRowsOwnRelation()
    {
        var orders = Bound(
            """
            {
              "root": {
                "id": "orders", "kind": "members", "source": { "universalOf": "order" }, "fields": [{ "id": "amount", "path": "amount" }],
                "children": [{ "scope": "related", "through": "customer", "node": {
                    "id": "buyer", "kind": "members", "source": { "universalOf": "customer" }, "fields": [{ "id": "name", "path": "name" }] } }]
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
        var call = new Entity
        {
            Id = "call",
            AttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }],
            RelationFields = [new() { Id = "caller", Target = "person" }, new() { Id = "agent", Target = "person" }],
            KeyFields = ["id"],
            UniversalPopulation = new()
            {
                SegmentFields =
                [
                    new() { Id = "caller-country", Kind = ValueKind.Text, Expression = CallFixture.Field("caller", "country") },
                    new() { Id = "agent-country", Kind = ValueKind.Text, Expression = CallFixture.Field("agent", "country") },
                ],
                AttributeFields = [new() { Id = "calls", Kind = ValueKind.Integer, Expression = CallFixture.Apply("count") }],
            },
        };
        var layer = Layer(
            new SemanticModel { Entities = [CallFixture.Person, call] },
            Mapped("call", "warehouse", "fact_contact", ("id", "contact_key"), ("caller", "from_ref"), ("agent", "by_ref")),
            PersonMapping);
        var catalog = Catalog(
            Relation("warehouse", "fact_contact", CatalogRelationKind.Transformation, ["contact_key"],
                ("contact_key", SqlDataKind.Int64, false), ("from_ref", SqlDataKind.Int32, true), ("by_ref", SqlDataKind.Int32, false)),
            People);

        var node = Bound(
            """
            {
              "root": {
                "id": "calls", "kind": "aggregate", "source": { "universalOf": "call" },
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
        var line = new Entity
        {
            Id = "order-line",
            AttributeFields =
            [
                new() { Id = "order-number", Kind = ValueKind.Text }, new() { Id = "line-number", Kind = ValueKind.Integer },
                new() { Id = "amount", Kind = ValueKind.Number },
            ],
            KeyFields = ["order-number", "line-number"],
            UniversalPopulation = new() { AttributeFields = [new() { Id = "total", Kind = ValueKind.Number, Expression = CallFixture.Apply("sum", CallFixture.Field("amount")) }] },
        };
        var layer = Layer(
            new SemanticModel { Entities = [line] },
            Mapped("order-line", "warehouse", "fact_line", ("order-number", "doc"), ("line-number", "pos"), ("amount", "net")));
        var catalog = Catalog(Relation(
            "warehouse", "fact_line", CatalogRelationKind.Transformation, ["doc", "pos"],
            ("doc", SqlDataKind.String, false), ("pos", SqlDataKind.Int32, false), ("net", SqlDataKind.Decimal, true)));

        var lines = Bound(
            """
            {
              "root": {
                "id": "lines", "kind": "members", "source": { "universalOf": "order-line" }, "fields": [{ "id": "amount", "path": "amount" }],
                "children": [{ "scope": "parentMembers", "node": {
                    "id": "of-the-line", "kind": "aggregate", "source": { "universalOf": "order-line" }, "attributes": [{ "id": "total", "attribute": "total" }] } }]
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
                new PlannedKeyCheck("call", new("warehouse", "fact_contact"), [new("contact_key")], KeyProof.EnforcedByDatabase),
                new PlannedKeyCheck("person", new("crm", "party"), [new("party_key")], KeyProof.CheckedAtExecution),
            ],
            countries.KeyChecks,
            (one, other) => (one.Entity, one.Relation, one.Proof) == (other.Entity, other.Relation, other.Proof) && one.Columns.SequenceEqual(other.Columns));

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
        var thing = new Entity
        {
            Id = "thing",
            AttributeFields = [new() { Id = "id", Kind = ValueKind.Integer }, new() { Id = "secondary-id", Kind = ValueKind.Integer }],
            KeyFields = ["id", "secondary-id"],
        };
        var layer = Layer(
            new SemanticModel { Entities = [thing] }, Mapped("thing", "warehouse", "example", ("id", "id"), ("secondary-id", "secondary_id")));
        const string things =
            """{ "root": { "id": "things", "kind": "members", "source": { "universalOf": "thing" }, "fields": [{ "id": "id", "path": "id" }] } }""";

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
        Assert.Equal((BindingDiagnosticCode.UnprovenKey, "entity 'thing'"), (told.Code, told.Reference));
        Assert.EndsWith(
            "Load the dataset into a table of the warehouse with a transformation whose key is on these columns, none of " +
            "which may be empty, and map the entity to that table.",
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
            })).Root.KeyChecks.Single(each => each.Entity == "person").Proof;
        Assert.Equal(KeyProof.EnforcedByDatabase, OfPeople(keyMayBeEmpty: false));
        Assert.Equal(KeyProof.CheckedAtExecution, OfPeople(keyMayBeEmpty: true));
    }

    [Fact]
    public void APlanSaysWhatItWasMadeFromAndChangesItsSignatureWithIt()
    {
        var query = QueryFixtures.Parse(QueryFixtures.Read("hot-leads.query.json"));
        var plan = query.Bind(Layer(), Catalog()).Plan!;
        var coldLeads = CallFixture.CallModel(
            CallFixture.OfAllCalls,
            new Population
            {
                Id = "hot-leads", ComprisedOf = "call",
                Condition = CallFixture.Apply("equals", CallFixture.Field("status"), CallFixture.Value(ValueKind.Text, "cold")),
            });
        var redefined = query.Bind(Layer(coldLeads), Catalog()).Plan!;

        Assert.Equal(
            ["entity call", "entity person", "mapping call", "mapping person", "population hot-leads", "relation crm.party", "relation warehouse.fact_contact"],
            plan.Dependencies.Select(dependency => $"{dependency.Kind} {dependency.Id}"));
        Assert.Equal(
            "callee_ref Int32, contact_key Int64, outcome String",
            plan.Dependencies.Single(dependency => dependency.Id == "warehouse.fact_contact").Signature);

        // Another condition of the hot leads is another signature of that population, and of nothing else.
        Assert.Equal(
            ["population hot-leads"],
            plan.Dependencies.Zip(redefined.Dependencies).Where(pair => pair.First != pair.Second).Select(pair => $"{pair.First.Kind} {pair.First.Id}"));
    }
}
