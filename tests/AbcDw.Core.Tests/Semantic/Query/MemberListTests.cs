using AbcDw.Core.Tests.Semantic.Binding;
using AbcDw.Semantic;
using Xunit;
using static AbcDw.Core.Tests.Semantic.Binding.BindingFixture;

namespace AbcDw.Core.Tests.Semantic.Query;

/// <summary>
/// The members of a population as AbcDw lists them by itself: which fields the list shows,
/// the query it is asked as, and what becomes of a field that cannot be read. Nothing here
/// reaches a database: a catalog kept in memory stands for it.
/// </summary>
public sealed class MemberListTests
{
    /// <summary>
    /// The customers and their orders, with more said of a customer than a list shows: a field
    /// that is read from nowhere, one that holds a list, one that holds JSON, one that is
    /// worked out by a calculation, and one that is worked out by a search no query reads yet,
    /// for a text that is not written out. A customer is shown by its name, and its fields are
    /// shown in an order of their own.
    /// </summary>
    private static SemanticLayer Shop(params PopulationMapping[] mappings)
    {
        var spending = QueryFixtures.SpendingModel(
            ofCustomer:
            [
                new() { Id = "note", Kind = ValueKind.Text },
                new() { Id = "tags", Kind = ValueKind.Text, Forms = [ValueForm.List] },
                new() { Id = "profile", Kind = ValueKind.JSON },
                new() { Id = "twice", Kind = ValueKind.Number, Expression = CallFixture.Apply("add", CallFixture.Field("spend"), CallFixture.Field("spend")) },
                new() { Id = "echo", Kind = ValueKind.Boolean, Expression = CallFixture.Apply("contains", CallFixture.Field("name"), CallFixture.Field("name")) },
            ]);
        var customer = spending.Populations[0];
        var model = new SemanticModel
        {
            Populations =
            [
                customer with { RepresentationField = "name", EntityFieldOrder = ["name", "spend", "id"] },
                spending.Populations[1],
            ],
        };
        model.Check();
        return SpendingLayer(
            model,
            mappings.Length > 0
                ? mappings
                : [Mapped("customers", "crm", "account", ("id", "account_no"), ("name", "title"), ("profile", "title"), ("tags", "title")), OrderMapping]);
    }

    private static readonly PopulationRef Customers = PopulationRef.Of("customers");

    private static string Written(MemberList list) => SemanticQueryDocument.Write(list.Query, expressionsAsText: true);

    [Fact]
    public void TheListShowsEveryFieldThatHasSomethingToBeReadFromInTheOrderOfTheEntity()
    {
        var list = MemberList.Of(Shop(), Customers)!;

        // The fields the entity names first, then the rest as they stand. What is read from a column and what an
        // expression works out are both shown, whether or not the data can be asked for the expression: that is
        // found out when the list is read. A field with neither, a list, and JSON are not shown.
        Assert.Equal(["name", "spend", "id", "purchases", "twice", "echo"], list.Fields.Select(field => field.Id));
        Assert.Equal([false, false, true, false, false, false], list.Fields.Select(field => field.IsKey));
        Assert.Equal(
            [null, "orders.total-amount", null, "orders.order-count", "add(spend, spend)", "contains(name, name)"],
            list.Fields.Select(field => field.Expression is { } expression ? ExpressionText.Write(expression) : null));
        Assert.Equal(
            [
                new("name", ValueKind.Text), new("spend", ValueKind.Number), new("id", ValueKind.Integer), new("purchases", ValueKind.Integer),
                new("twice", ValueKind.Number), new("echo", ValueKind.Boolean),
            ],
            list.Fields.Select(field => field.Compared));
        Assert.Empty(list.LeftOut);

        // The orders of the model: a field that leads to a customer is shown where its column is, and is compared by
        // what stands for the customer, which is read from a column there.
        var orders = MemberList.Of(Shop(), PopulationRef.Of("orders"))!;
        Assert.Equal(["id", "status", "amount", "placed-on", "customer"], orders.Fields.Select(field => field.Id));
        Assert.Equal(new MemberListCompared("customer.name", ValueKind.Text), orders.Fields[^1].Compared);

        // Where nothing that stands for a customer is read from a column, it is compared by what tells it apart, and
        // where that is not read either, by nothing.
        var byKey = MemberList.Of(Shop(Mapped("customers", "crm", "account", ("id", "account_no")), OrderMapping), PopulationRef.Of("orders"))!;
        Assert.Equal(new MemberListCompared("customer.id", ValueKind.Integer), byKey.Fields[^1].Compared);
        Assert.Null(MemberList.Of(Shop(OrderMapping), PopulationRef.Of("orders"))!.Fields[^1].Compared);

        // A field that leads to a thing is shown only where a column holds it. What tells a member apart is always asked for.
        var unmapped = MemberList.Of(Shop(Mapped("orders", "warehouse", "fact_sale", ("status", "state_code"))), PopulationRef.Of("orders"))!;
        Assert.Equal(["id", "status"], unmapped.Fields.Select(field => field.Id));

        // A population the model does not have has no members to list, and the singular ID of one names no population.
        Assert.Null(MemberList.Of(Shop(), PopulationRef.Of("suppliers")));
        Assert.Null(MemberList.Of(Shop(), PopulationRef.Of("customer")));
    }

    [Fact]
    public void TheListIsAQueryOfItsMembersByItselfOrUnderTheSegmentsThatAreNamed()
    {
        var filter = CallFixture.Apply("greater-than", CallFixture.Field("spend"), CallFixture.Value(ValueKind.Integer, "10"));
        QuerySort[] sorts = [new("spend", QuerySortDirection.Descending)];

        // By itself it is one node of members, with a column for each field under the field's own ID.
        var plain = MemberList.Of(Shop(), Customers, filter, sorts)!;
        Assert.Equal(
            """
            {
              "root": {
                "id": "members",
                "kind": "members",
                "source": {
                  "population": "customers"
                },
                "filter": "greater-than(spend, 10)",
                "fields": [
                  {
                    "id": "name",
                    "path": "name"
                  },
                  {
                    "id": "spend",
                    "path": "spend"
                  },
                  {
                    "id": "id",
                    "path": "id"
                  },
                  {
                    "id": "purchases",
                    "path": "purchases"
                  },
                  {
                    "id": "twice",
                    "path": "twice"
                  },
                  {
                    "id": "echo",
                    "path": "echo"
                  }
                ],
                "sorts": [
                  {
                    "output": "spend",
                    "direction": "descending"
                  }
                ]
              }
            }
            """.Replace("\r\n", "\n"),
            Written(plain));

        // With segments named it stands under a node that tells the members of the population apart by them, which
        // has neither the filter nor the order: both are the list's own, and move no rank.
        var chosen = (MemberQueryNode)Assert.Single(
            Assert.IsType<AggregateQueryNode>(MemberList.Of(Shop(), Customers, filter, sorts, ["spend-band"])!.Query.Root).Children).Node;
        var above = (AggregateQueryNode)MemberList.Of(Shop(), Customers, filter, sorts, ["spend-band"])!.Query.Root;
        Assert.Equal((MemberList.SegmentsNode, Customers, null), (above.Id, above.Source, above.Filter));
        Assert.Equal([new QuerySegment("spend-band", "spend-band")], above.Segments);
        Assert.Empty(above.Sorts);
        Assert.Equal(QueryChildScope.ParentMembers, above.Children[0].Scope);
        Assert.Equal((MemberList.Node, Customers, filter), (chosen.Id, chosen.Source, chosen.Filter));
        Assert.Equal(sorts, chosen.Sorts);
        Assert.True(MemberList.Of(Shop(), Customers, filter, sorts, ["spend-band"])!.Query.Describe(Shop().Model).IsValid);
    }

    [Fact]
    public void AFieldThatCannotBeReadIsLeftOutWithWhyAndTheRestIsFoundInTheData()
    {
        var layer = Shop();
        var list = MemberList.Of(layer, Customers)!;

        // The search is all that is in the way, and nobody asked for it by name: the list is asked without it. The
        // field a calculation works out is read as any other.
        var first = list.Query.Bind(layer, SpendingCatalog());
        Assert.False(first.IsBound);
        var without = list.Without(first.Diagnostics)!;
        Assert.Equal(["name", "spend", "id", "purchases", "twice"], without.Fields.Select(field => field.Id));
        var left = Assert.Single(without.LeftOut);
        Assert.Equal(("echo", BindingDiagnosticCode.UnsupportedExpression, null), (left.Field, left.Code, left.Physical));
        Assert.Equal(
            "Field 'echo' of entity 'customer' searches a text for another that is not stated. A query searches only for a text " +
            "that is written out yet.",
            left.Message);
        Assert.True(without.Query.Bind(layer, SpendingCatalog()).IsBound);
        Assert.Same(layer, without.Layer);

        // With the orders mapped to nothing, everything that is worked out from them goes the same way, each with why,
        // in the order of the fields. What is read from the customers themselves is still listed.
        var alone = Shop(CustomerMapping);
        var unmapped = MemberList.Of(alone, Customers)!;
        var fewer = unmapped.Without(unmapped.Query.Bind(alone, SpendingCatalog()).Diagnostics)!;
        Assert.Equal(["name", "id"], fewer.Fields.Select(field => field.Id));
        Assert.Equal(
            [
                ("spend", BindingDiagnosticCode.PopulationNotMapped), ("purchases", BindingDiagnosticCode.PopulationNotMapped),
                ("twice", BindingDiagnosticCode.PopulationNotMapped), ("echo", BindingDiagnosticCode.UnsupportedExpression),
            ],
            fewer.LeftOut.Select(each => (each.Field, each.Code)));
        Assert.True(fewer.Query.Bind(alone, SpendingCatalog()).IsBound);

        // Under segments that are named the fields are found one node down, and are left out the same way.
        var under = MemberList.Of(layer, Customers, segments: ["spend-band"])!;
        var told = under.Query.Bind(layer, SpendingCatalog()).Diagnostics;
        Assert.Equal("$.root.children[0].node.fields[5].path", Assert.Single(told).Path);
        Assert.Equal(["echo"], under.Without(told)!.LeftOut.Select(each => each.Field));

        // A column the dataset no longer has is told with where it was to be read, for those who may know.
        var narrower = SpendingCatalog(
            Relation("crm", "account", CatalogRelationKind.Reference, ["account_no"], ("account_no", SqlDataKind.Int32, false)), Sales);
        var missing = list.Without(list.Query.Bind(layer, narrower).Diagnostics)!;
        Assert.Equal(
            [("name", BindingDiagnosticCode.ColumnMissing, "crm.account.title"), ("echo", BindingDiagnosticCode.UnsupportedExpression, null)],
            missing.LeftOut.Select(each => (each.Field, each.Code, each.Physical)));
    }

    [Fact]
    public void WhatIsAskedForByNameOrTellsAMemberApartIsNeverLeftOut()
    {
        var layer = Shop();
        MemberList? Fewer(MemberList list, BindingCatalog? catalog = null) => list.Without(list.Query.Bind(layer, catalog ?? SpendingCatalog()).Diagnostics);

        // The rows are to be ordered by the search: it cannot be done without, and what is in the way is told. Ordered
        // by a field a calculation works out, they are read.
        Assert.Null(Fewer(MemberList.Of(layer, Customers, sorts: [new("echo")])!));
        Assert.NotNull(Fewer(MemberList.Of(layer, Customers, sorts: [new("spend")])!));
        Assert.NotNull(Fewer(MemberList.Of(layer, Customers, sorts: [new("twice")])!));

        // The filter cannot be read: it is in the way where it stands, which is no field of the list.
        var filtered = MemberList.Of(layer, Customers, CallFixture.Apply("not", CallFixture.Field("echo")))!;
        Assert.Contains("$.root.filter", filtered.Query.Bind(layer, SpendingCatalog()).Diagnostics.Select(told => told.Path));
        Assert.Null(Fewer(filtered));

        // The customers themselves cannot be read: the role may not read their dataset.
        var closed = new CatalogRelation { Name = Accounts.Name, Kind = Accounts.Kind, Columns = Accounts.Columns, Keys = Accounts.Keys, IsReadable = false };
        Assert.Null(Fewer(MemberList.Of(layer, Customers)!, SpendingCatalog(closed, Sales)));

        // Nothing is in the way: there is no other list to ask.
        var readable = Fewer(MemberList.Of(layer, Customers)!)!;
        Assert.Null(readable.Without([]));
        Assert.Null(readable.Without(readable.Query.Bind(layer, SpendingCatalog()).Diagnostics));
    }
}
