using System.Text.Json;
using System.Text.Json.Nodes;
using AbcDw.Core.Tests.Semantic;
using AbcDw.Core.Tests.Semantic.Query;
using AbcDw.Reporting;
using AbcDw.Semantic;
using Xunit;
using static AbcDw.Core.Tests.Reporting.SalesReport;

namespace AbcDw.Core.Tests.Reporting;

/// <summary>
/// Version 3 of the report format: several parameters, a selection of the entities of a
/// population beside a period, each bound to a query by a path. How it is written while
/// versions 1 and 2 stay as they were, what can be wrong with a parameter and a binding, how
/// what a reader chose is read, and what each query is asked under. No data is read.
/// </summary>
public sealed class ReportSelectionTests
{
    private static readonly SemanticModel Model = PathFilterFixture.Model;

    /// <summary>The sales report as text, after something of it was changed.</summary>
    private static string Changed(Action<JsonObject> change)
    {
        var report = JsonNode.Parse(ReportDocument.Write(SideBySide))!.AsObject();
        change(report);
        return report.ToJsonString();
    }

    private static JsonNode Product(JsonObject report) => report["parameters"]![0]!;

    private static JsonNode Dates(JsonObject report) => report["parameters"]![1]!;

    private static JsonNode Binding(JsonNode parameter, int at) => parameter["bindings"]![at]!;

    private static (string Code, string Path)[] Read(string json)
    {
        Assert.Null(ReportDocument.Read(json, out var errors));
        return errors.Select(error => (error.Code, error.Path)).ToArray();
    }

    private static (string Code, string Path, string? Query)[] Faults(ReportDefinition report, SemanticModel? model = null) =>
        report.Describe(model ?? Model).Errors.Select(error => (error.Code, error.Path, error.Query)).ToArray();

    private static (string Code, string Path, string? Query)[] Faults(Action<JsonObject> change, SemanticModel? model = null) =>
        Faults(ReportFixtures.Parse(Changed(change)), model);

    private static ReportValues Values(string json)
    {
        using var document = JsonDocument.Parse(json);
        var values = ReportValues.Read(document.RootElement, out var errors);
        Assert.Empty(errors);
        return Assert.IsType<ReportValues>(values);
    }

    private static (string Code, string Path)[] ValueFaults(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.Null(ReportValues.Read(document.RootElement, out var errors));
        return errors.Select(error => (error.Code, error.Path)).ToArray();
    }

    /// <summary>What a query is asked under, a line for each thing that narrows it, in the order a context has them.</summary>
    private static string[] Written(QueryContext? context) => context is null
        ? []
        :
        [
            .. context.Restrictions.Select(each => $"restriction {each.Id} {each.Entity}: {ExpressionText.Write(each.Condition)}"),
            .. context.Filters.Select(each => $"filter {each.Id} {each.Entity}: {ExpressionText.Write(each.Condition)}"),
            .. context.PathFilters.Select(each =>
                $"path {each.Id} {string.Join('.', each.Through)} {(each.RequireMatch ? "match" : "no match")}: {ExpressionText.Write(each.Condition)}"),
        ];

    private static string[] Asked(ReportDefinition report, string query, string values, QueryContext? trusted = null, SemanticModel? model = null)
    {
        var asked = report.ContextOf(query, Values(values), trusted, model ?? Model);
        Assert.True(asked.IsUsable, string.Join(" ", asked.ValueErrors.Concat(asked.BindingErrors).Select(error => error.Message)));
        return Written(asked.Context);
    }

    private static (string Code, string Path)[] Refused(ReportDefinition report, string values, string query = "sales")
    {
        var asked = report.ContextOf(query, Values(values), null, Model);
        Assert.False(asked.IsUsable);
        Assert.Null(asked.Context);
        Assert.Empty(asked.BindingErrors);
        return asked.ValueErrors.Select(error => (error.Code, error.Path)).ToArray();
    }

    private const string December = "\"period\":{\"from\":\"2026-12-01\",\"through\":\"2026-12-31\"}";
    private const string InDecember = "and(greater-than-or-equals(placed-on, 2026-12-01), less-than-or-equals(placed-on, 2026-12-31))";

    /// <summary>A selection of customers, whose key is an integer, that narrows the orders by the customer each is of.</summary>
    private static SelectionParameter Customers(params ParameterBinding[] bindings) =>
        new() { Id = "customer", Label = "Customer", Population = "customers", Bindings = bindings.Length > 0 ? bindings : [By("orders", "customer")] };

    // The format

    [Fact]
    public void AReportOfVersion3SaysItsParametersOfEitherKindEachBoundByAPathAndIsWrittenTheSameWayEveryTime()
    {
        // The report is kept as a file, so that what version 3 looks like can be read where it is reviewed.
        var written = ReportDocument.Write(SideBySide);
        var kept = Path.Combine(QueryFixtures.RepositoryRoot(), "tests", "AbcDw.Core.Tests", "Reporting", "Fixtures", "customer-sales.v3.report.json");
        var expected = File.Exists(kept) ? File.ReadAllText(kept).Replace("\r\n", "\n").TrimEnd('\n') : "";
        if (expected != written)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "customer-sales.v3.report.json"), written + "\n");
        }

        Assert.Equal(expected, written);

        var report = ReportFixtures.Parse(written);
        Assert.Equal(3, report.SchemaVersion);
        Assert.Equal(written, ReportDocument.Write(report));
        Assert.True(report.Describe(Model).IsValid);

        var product = Assert.IsType<SelectionParameter>(report.Parameters[0]);
        Assert.Equal(("product", "Product", "products"), (product.Id, product.Label, product.Population));
        Assert.Equal(
            [("sales", "orders.lines.product", (bool?)true), ("comparison", "open-orders.lines.product", false)],
            product.Bindings.Select(binding => (binding.Query, binding.Path, binding.RequireMatch)));
        var period = Assert.IsType<DateRangeParameter>(report.Parameters[1]);
        Assert.Equal([("sales", "orders.placed-on", (bool?)true)], period.Bindings.Select(binding => (binding.Query, binding.Path, binding.RequireMatch)));

        // Version 3 says its parameters also when it has none, and is another text than version 2 then.
        var none = ReportFixtures.Parse(Changed(document => document["parameters"] = new JsonArray()));
        Assert.Equal(3, none.SchemaVersion);
        Assert.True(none.Describe(Model).IsValid);
        Assert.Contains("\"parameters\": []", ReportDocument.Write(none), StringComparison.Ordinal);
        Assert.Equal([(ReportErrorCode.MissingProperty, "$.parameters")], Read(Changed(document => document.Remove("parameters"))));
    }

    [Fact]
    public void WhetherAMatchIsAskedForMayBeLeftOutWhichIsAsTrueAndIsAlwaysWrittenOfAPathThroughACollection()
    {
        var unsaid = ReportFixtures.Parse(Changed(document => Binding(Product(document), 0).AsObject().Remove("requireMatch")));
        Assert.Null(unsaid.Parameters[0].Bindings[0].RequireMatch);
        Assert.True(unsaid.Describe(Model).IsValid);

        // Written, it says what not saying it means, and that is the text the report is kept as.
        Assert.Equal(ReportDocument.Write(SideBySide), ReportDocument.Write(unsaid));

        // A path of one field narrows the rows themselves, and says nothing of a match: read, written, and read again.
        var ofRows = With(Period(By("orders", "placed-on")));
        var text = ReportDocument.Write(ofRows);
        Assert.DoesNotContain("requireMatch", text, StringComparison.Ordinal);
        Assert.Equal(text, ReportDocument.Write(ReportFixtures.Parse(text)));
        Assert.True(ofRows.Describe(Model).IsValid);

        Assert.Equal(
            [(ReportErrorCode.InvalidValue, "$.parameters[0].bindings[0].requireMatch")],
            Read(Changed(document => Binding(Product(document), 0)["requireMatch"] = "yes")));
    }

    [Fact]
    public void AParameterOfVersion3IsWrittenAsItsKindSaysOrItIsNoReport()
    {
        const string product = "$.parameters[0]";
        const string period = "$.parameters[1]";

        Assert.Equal([(ReportErrorCode.MissingKind, $"{period}.kind")], Read(Changed(document => Dates(document).AsObject().Remove("kind"))));
        Assert.Equal([(ReportErrorCode.UnknownKind, $"{period}.kind")], Read(Changed(document => Dates(document)["kind"] = "choice")));

        // A selection says the population whose entities are chosen, and a period has none to say.
        Assert.Equal([(ReportErrorCode.MissingProperty, $"{product}.population")], Read(Changed(document => Product(document).AsObject().Remove("population"))));
        Assert.Equal([(ReportErrorCode.InvalidValue, $"{product}.population")], Read(Changed(document => Product(document)["population"] = 3)));
        Assert.Equal([(ReportErrorCode.UnknownProperty, $"{period}.population")], Read(Changed(document => Dates(document)["population"] = "orders")));

        // A binding says its query and its path, and whether a match is asked for. The field of version 2 is not said here.
        Assert.Equal([(ReportErrorCode.MissingProperty, $"{product}.bindings[0].path")], Read(Changed(document => Binding(Product(document), 0).AsObject().Remove("path"))));
        Assert.Equal(
            [(ReportErrorCode.UnknownProperty, $"{product}.bindings[0].field"), (ReportErrorCode.MissingProperty, $"{product}.bindings[0].path")],
            Read(Changed(document =>
            {
                var binding = Binding(Product(document), 0).AsObject();
                binding.Remove("path");
                binding["field"] = "product";
            })));
        Assert.Equal([(ReportErrorCode.UnknownProperty, $"{period}.bindings[0].node")], Read(Changed(document => Binding(Dates(document), 0)["node"] = "orders")));
        Assert.Equal([(ReportErrorCode.MissingProperty, $"{product}.bindings")], Read(Changed(document => Product(document).AsObject().Remove("bindings"))));
    }

    [Fact]
    public void AReportOfVersion2HasNoSelectionAndNoPathAndIsToldToSayVersion3()
    {
        // The same text under version 2: its selection, its paths, and whether a match is asked for are of version 3.
        var asVersion2 = Changed(document => document["schemaVersion"] = 2);
        Assert.Equal(
            [
                (ReportErrorCode.UnknownKind, "$.parameters[0].kind"),
                (ReportErrorCode.UnknownProperty, "$.parameters[0].population"),
                (ReportErrorCode.UnknownProperty, "$.parameters[0].bindings[0].path"),
                (ReportErrorCode.UnknownProperty, "$.parameters[0].bindings[0].requireMatch"),
                (ReportErrorCode.MissingProperty, "$.parameters[0].bindings[0].field"),
            ],
            Read(asVersion2).Take(5));
        ReportDocument.Read(asVersion2, out var errors);
        Assert.Equal(
            "Parameter 'product' is a selection, which version 2 of the format does not have: a parameter is a dateRange there. " +
            "A report that declares a selection says schemaVersion 3.",
            errors[0].Message);
        Assert.EndsWith("A report that binds by a path says schemaVersion 3.", errors[2].Message, StringComparison.Ordinal);

        // Made in code, such a report is told of the same where it is checked, and nothing it holds is lost when it is written.
        var made = new ReportDefinition
        {
            SchemaVersion = 2, Id = SideBySide.Id, Title = SideBySide.Title, Queries = SideBySide.Queries, Root = SideBySide.Root,
            Parameters = [Products(By("totals", "orders.lines.product", true))],
        };
        Assert.Equal([(ReportErrorCode.ParameterKindNotInVersion, "$.parameters[0].kind", null)], Faults(made));
        Assert.Contains("\"population\": \"products\"", ReportDocument.Write(made), StringComparison.Ordinal);

        var matched = new ReportDefinition
        {
            SchemaVersion = 2, Id = SideBySide.Id, Title = SideBySide.Title, Queries = SideBySide.Queries, Root = SideBySide.Root,
            Parameters = [Period(By("orders", "placed-on", true))],
        };
        Assert.Equal([(ReportErrorCode.UnsupportedRequireMatch, "$.parameters[0].bindings[0].requireMatch", "orders")], Faults(matched));
        Assert.Equal([(ReportErrorCode.UnknownProperty, "$.parameters[0].bindings[0].requireMatch")], Read(ReportDocument.Write(matched)));

        // And version 2 still has one parameter at most, bound to a query whose every node is about its rows.
        var two = new ReportDefinition
        {
            SchemaVersion = 2, Id = SideBySide.Id, Title = SideBySide.Title, Queries = SideBySide.Queries, Root = SideBySide.Root,
            Parameters = [Period(By("orders", "placed-on")), new DateRangeParameter { Id = "other", Label = "Other", Bindings = [By("orders", "placed-on")] }],
        };
        Assert.Equal([(ReportErrorCode.TooManyParameters, "$.parameters[1]", null)], Faults(two));
        var related = new ReportDefinition
        {
            SchemaVersion = 2, Id = SideBySide.Id, Title = SideBySide.Title, Queries = SideBySide.Queries, Root = SideBySide.Root,
            Parameters = [new DateRangeParameter { Id = "period", Label = "Order date", Bindings = [By("sales", "name")] }],
        };
        Assert.Contains((ReportErrorCode.UnsupportedBindingScope, "$.parameters[0].bindings[0].query", "sales"), Faults(related));
    }

    // What can be wrong with a parameter

    [Fact]
    public void AReportOfVersion3HasAsManyParametersAsItSaysEachWithAnIdOfItsOwn()
    {
        var three = With(
            Products(By("sales", "orders.lines.product")),
            Period(By("sales", "orders.placed-on")),
            Products("open-product", By("comparison", "open-orders.lines.product", false)),
            Customers());
        Assert.Empty(Faults(three));

        Assert.Equal(
            [(ReportErrorCode.DuplicateParameterId, "$.parameters[1].id", null)],
            Faults(With(Products(By("sales", "orders.lines.product")), new DateRangeParameter { Id = "product", Label = "Dates", Bindings = [By("orders", "placed-on")] })));
        Assert.Equal([(ReportErrorCode.InvalidId, "$.parameters[0].id", null)], Faults(document => Product(document)["id"] = "The Product"));
        Assert.Equal([(ReportErrorCode.MissingLabel, "$.parameters[0].label", null)], Faults(document => Product(document)["label"] = ""));
        Assert.Equal([(ReportErrorCode.NoBindings, "$.parameters[1].bindings", null)], Faults(document => Dates(document)["bindings"] = new JsonArray()));
    }

    [Fact]
    public void ASelectionIsOfAPopulationOfTheModelWhoseEntitiesAreToldApartByOneTextOrOneInteger()
    {
        // Products are told apart by a code that is a text, and customers by a number.
        Assert.Empty(Faults(SideBySide));
        Assert.Empty(Faults(With(Customers())));

        // A population is named by its plural ID, and what cannot be chosen from narrows nothing: its bindings are not judged.
        var unknown = ReportFixtures.Parse(Changed(document => Product(document)["population"] = "product")).Describe(Model);
        var fault = Assert.Single(unknown.Errors);
        Assert.Equal((ReportErrorCode.UnknownSelectionPopulation, "$.parameters[0].population"), (fault.Code, fault.Path));
        Assert.Equal(
            "Parameter 'product' chooses entities of population 'product', and the model has no such population. " +
            "A population is named by its plural ID: products, customers, orders, lines.",
            fault.Message);

        // Two fields together, a number with a fraction, a date, and a field that is worked out are no key a selection gives.
        SemanticModel WithProducts(Population products) => new() { Populations = [products, PathFilterFixture.Customers, PathFilterFixture.Orders, PathFilterFixture.Lines] };
        foreach (var products in new[]
                 {
                     PathFilterFixture.Products with { KeyFields = ["code", "name"] },
                     PathFilterFixture.Products with { EntityAttributeFields = [new() { Id = "code", Kind = ValueKind.Number }, new() { Id = "name", Kind = ValueKind.Text }] },
                     PathFilterFixture.Products with { EntityAttributeFields = [new() { Id = "code", Kind = ValueKind.Date }, new() { Id = "name", Kind = ValueKind.Text }] },
                     PathFilterFixture.Products with
                     {
                         EntityAttributeFields = [new() { Id = "code", Kind = ValueKind.Text, Expression = ExpressionText.Read("name") }, new() { Id = "name", Kind = ValueKind.Text }],
                     },
                 })
        {
            Assert.Equal([(ReportErrorCode.UnsupportedSelectionKey, "$.parameters[0].population", null)], Faults(SideBySide, WithProducts(products)));
        }

        var together = SideBySide.Describe(WithProducts(PathFilterFixture.Products with { KeyFields = ["code", "name"] })).Errors[0];
        Assert.Equal(
            "Parameter 'product' chooses entities of population 'products', whose entities are told apart by 2 fields together: code, name. " +
            "A selection is of a population whose entities are told apart by one field that holds a text or an integer.",
            together.Message);
    }

    // What can be wrong with a binding

    [Fact]
    public void ABindingNamesAQueryOfTheReportAndMayNameItAgainByAnotherPath()
    {
        const string second = "$.parameters[0].bindings[1]";

        Assert.Equal([(ReportErrorCode.UnknownQuery, $"{second}.query", "by-region")], Faults(document => Binding(Product(document), 1)["query"] = "by-region"));

        // The same query by two paths: the product narrows the orders of a customer and, besides, its open orders.
        Assert.Empty(Faults(document => Binding(Product(document), 1)["query"] = "sales"));

        // By the same path twice it is said twice, also where one says whether a match is asked for and the other does not.
        Assert.Equal(
            [(ReportErrorCode.DuplicateBinding, $"{second}.path", "sales")],
            Faults(document =>
            {
                Binding(Product(document), 1)["query"] = "sales";
                Binding(Product(document), 1)["path"] = "orders.lines.product";
            }));

        // A query that is wrong is told of where it stands, and what is bound to it is not judged as well.
        var wrong = Faults(document => document["queries"]![0]!["query"]!["root"]!["source"]!["population"] = "clients");
        Assert.DoesNotContain(wrong, fault => fault.Path.StartsWith("$.parameters", StringComparison.Ordinal));
        Assert.Contains(wrong, fault => fault.Path.StartsWith("$.queries[0]", StringComparison.Ordinal));

        // A parameter that is bound to one query more than once is named with a number from the second binding on, and a name is only so long.
        var longest = new string('p', ReportParameter.MaxIdLength);
        Assert.Empty(Faults(With(Products(longest, By("sales", "orders.lines.product")))));
        Assert.Equal(
            [(ReportErrorCode.InvalidId, "$.parameters[0].id", "sales")],
            Faults(With(Products(longest, By("sales", "orders.lines.product"), By("sales", "open-orders.lines.product")))));
        Assert.Empty(Faults(With(Products(longest[..^2], By("sales", "orders.lines.product"), By("sales", "open-orders.lines.product")))));
    }

    [Fact]
    public void APathFollowsFieldsThatLeadToManyEntitiesFromTheEntityTheQueryAsks()
    {
        const string product = "$.parameters[0].bindings[0].path";
        (string Code, string Path, string? Query)[] Along(string path) => Faults(document => Binding(Product(document), 0)["path"] = path);

        // Every field but the last is one the entity before it has, and leads to many.
        Assert.Equal([(ReportErrorCode.UnknownBindingField, product, "sales")], Along("order.lines.product"));
        Assert.Equal([(ReportErrorCode.UnknownBindingField, product, "sales")], Along("orders.items.product"));
        Assert.Equal([(ReportErrorCode.BindingStepNotCollection, product, "sales")], Along("orders.placed-on.product"));
        Assert.Equal([(ReportErrorCode.BindingStepNotCollection, product, "sales")], Along("orders.customer.product"));

        // A path names a field at every step.
        Assert.Equal([(ReportErrorCode.UnknownBindingField, product, "sales")], Along(""));
        Assert.Equal([(ReportErrorCode.UnknownBindingField, product, "sales")], Along("orders..product"));
        Assert.Equal([(ReportErrorCode.UnknownBindingField, product, "sales")], Along("orders.lines."));
        Assert.Equal([(ReportErrorCode.UnknownBindingField, product, "sales")], Along(".orders.lines.product"));

        var unknown = ReportFixtures.Parse(Changed(document => Binding(Product(document), 0)["path"] = "orders.items.product")).Describe(Model).Errors[0];
        Assert.Equal(
            "Parameter 'product' is bound to query 'sales' by 'orders.items.product', and entity 'order' has no field 'items'. " +
            "The fields of entity 'order' that lead to many entities are: lines.",
            unknown.Message);
        var value = ReportFixtures.Parse(Changed(document => Binding(Product(document), 0)["path"] = "orders.placed-on.product")).Describe(Model).Errors[0];
        Assert.Equal(
            "Parameter 'product' is bound to query 'sales' by 'orders.placed-on.product', which goes on after field 'placed-on' of entity 'order'. " +
            "That field is a value and leads nowhere. A path goes on through a field that leads to many entities, and ends with a field that " +
            "leads to one entity of population 'products'. The fields of entity 'order' that lead to many entities are: lines.",
            value.Message);

        // A field that an expression works out from another is followed like any: the open orders of a customer, and the large ones.
        Assert.Empty(Along("open-orders.lines.product"));
        Assert.Empty(Along("large-orders.lines.product"));
    }

    [Fact]
    public void ASelectionEndsWithAFieldThatLeadsToOneEntityOfItsPopulationAndAPeriodWithOneThatHoldsOneDate()
    {
        const string product = "$.parameters[0].bindings[0].path";
        const string period = "$.parameters[1].bindings[0].path";
        (string Code, string Path, string? Query)[] Chosen(string path) => Faults(document => Binding(Product(document), 0)["path"] = path);
        (string Code, string Path, string? Query)[] Dated(string path) => Faults(document => Binding(Dates(document), 0)["path"] = path);

        // A selection: not a value, not many entities, not an entity of another population, and a field the entity has.
        Assert.Equal([(ReportErrorCode.IncompatibleBindingField, product, "sales")], Chosen("orders.lines.amount"));
        Assert.Equal([(ReportErrorCode.IncompatibleBindingField, product, "sales")], Chosen("orders.lines"));
        Assert.Equal([(ReportErrorCode.IncompatibleBindingField, product, "sales")], Chosen("orders.customer"));
        Assert.Equal([(ReportErrorCode.UnknownBindingField, product, "sales")], Chosen("orders.lines.colour"));

        var other = ReportFixtures.Parse(Changed(document => Binding(Product(document), 0)["path"] = "orders.customer")).Describe(Model).Errors[0];
        Assert.Equal(
            "Parameter 'product' is bound to query 'sales' by 'orders.customer', which ends with field 'customer' of entity 'order', which " +
            "leads to one entity 'customer'. The selection is of population 'products', whose entity is 'product'.",
            other.Message);

        // A period: one date, and a field the entity has.
        Assert.Equal([(ReportErrorCode.IncompatibleBindingField, period, "sales")], Dated("orders.status"));
        Assert.Equal([(ReportErrorCode.IncompatibleBindingField, period, "sales")], Dated("orders.lines.product"));
        Assert.Equal([(ReportErrorCode.IncompatibleBindingField, period, "sales")], Dated("orders.lines"));
        Assert.Equal([(ReportErrorCode.UnknownBindingField, period, "sales")], Dated("orders.placed"));

        // Each binding is told of by itself, where it is.
        Assert.Equal(
            [(ReportErrorCode.IncompatibleBindingField, product, "sales"), (ReportErrorCode.UnknownBindingField, period, "sales")],
            Faults(document =>
            {
                Binding(Product(document), 0)["path"] = "orders.lines.amount";
                Binding(Dates(document), 0)["path"] = "orders.placed";
            }));
    }

    [Fact]
    public void APathOfOneFieldNarrowsTheRowsThemselvesAndSaysNothingOfAMatch()
    {
        // The orders by the day each was placed on, and by the customer each is of: fields of the rows the query asks.
        Assert.Empty(Faults(With(Period(By("orders", "placed-on")), Customers())));

        Assert.Equal(
            [(ReportErrorCode.UnsupportedRequireMatch, "$.parameters[0].bindings[0].requireMatch", "orders")],
            Faults(With(Period(By("orders", "placed-on", true)))));
        Assert.Equal(
            [(ReportErrorCode.UnsupportedRequireMatch, "$.parameters[0].bindings[0].requireMatch", "orders")],
            Faults(With(Customers(By("orders", "customer", false)))));

        // A date that is worked out from what an entity leads to many of narrows the rows themselves, and not what a row
        // leads to along a path: there a period narrows by a date an entity has itself.
        var shipped = new SemanticModel
        {
            Populations =
            [
                PathFilterFixture.Products,
                PathFilterFixture.Customers,
                PathFilterFixture.Orders with
                {
                    EntityAttributeFields =
                    [
                        .. PathFilterFixture.Orders.EntityAttributeFields,
                        new() { Id = "last-shipped-on", Kind = ValueKind.Date, Expression = ExpressionText.Read("lines.maximum(shipped-on)") },
                    ],
                },
                PathFilterFixture.Lines with
                {
                    EntityAttributeFields = [.. PathFilterFixture.Lines.EntityAttributeFields, new() { Id = "shipped-on", Kind = ValueKind.Date }],
                },
            ],
        };
        Assert.Empty(Faults(With(Period(By("orders", "last-shipped-on"))), shipped));
        Assert.Empty(Faults(With(Period(By("sales", "orders.lines.shipped-on"))), shipped));
        var worked = With(Period(By("sales", "orders.last-shipped-on"))).Describe(shipped).Errors;
        Assert.Equal([(ReportErrorCode.IncompatibleBindingField, "$.parameters[0].bindings[0].path")], worked.Select(error => (error.Code, error.Path)));
        Assert.Contains("is worked out from field 'lines' of entity 'order', which leads to many entities", worked[0].Message, StringComparison.Ordinal);
    }

    // What a reader set, as it is written

    [Fact]
    public void ValuesAreReadAsTheTwoDaysOfAPeriodAndAsTheKeysOfASelection()
    {
        var values = Values("{\"product\":[\"W\",\"G\"]," + December + "}");
        Assert.Equal(new object[] { "W", "G" }, values.Selections["product"]);
        Assert.Equal(new DateRange(new(2026, 12, 1), new(2026, 12, 31)), values.Ranges["period"]);

        // A key is a text or a whole number, however the number is written, and is kept as it was given: what type the
        // key of the population is, and whether a key is said twice, is for the report to judge.
        Assert.Equal(new object[] { 1L, 2L, 300L, -4L, 2L }, Values("{\"customer\":[1,2.0,3e2,-4,2]}").Selections["customer"]);
        Assert.Equal(new object[] { "W", 7L }, Values("{\"product\":[\"W\",7]}").Selections["product"]);
        Assert.Empty(Values("{}").Selections);

        // To choose nothing, a selection is left out: a list with no key is told of, and so is what is no key.
        Assert.Equal([(ReportErrorCode.EmptySelection, "$.values.product")], ValueFaults("{\"product\":[]}"));
        foreach (var key in new[] { "null", "true", "1.5", "{}", "[\"W\"]", "1e30" })
        {
            Assert.Equal([(ReportErrorCode.InvalidValue, "$.values.product[1]")], ValueFaults($"{{\"product\":[\"W\",{key}]}}"));
        }

        foreach (var value in new[] { "\"W\"", "7", "null", "true" })
        {
            Assert.Equal([(ReportErrorCode.InvalidValue, "$.values.product")], ValueFaults($"{{\"product\":{value}}}"));
        }

        // Everything that is wrong is told at once, each where it is.
        Assert.Equal(
            [(ReportErrorCode.EmptySelection, "$.values.product"), (ReportErrorCode.MissingProperty, "$.values.period.through")],
            ValueFaults("{\"product\":[],\"period\":{\"from\":\"2026-12-01\"}}"));
    }

    // What a query is asked under

    [Fact]
    public void WhatAReaderChoseNarrowsEachQueryAlongThePathItsBindingSays()
    {
        const string chosen = "{\"product\":[\"W\"]," + December + "}";

        // The product narrows the whole hierarchy of one query and only the open orders of the other, by one control.
        Assert.Equal(
            [
                "path parameter-product orders.lines match: equals(product.code, \"W\")",
                $"path parameter-period orders match: {InDecember}",
            ],
            Asked(SideBySide, "sales", chosen));
        Assert.Equal(["path parameter-product open-orders.lines no match: equals(product.code, \"W\")"], Asked(SideBySide, "comparison", chosen));

        // A query nothing is bound to is asked as the application gave it, and so is every query when nothing is set.
        var trusted = new QueryContext { Restrictions = [new("own", "customer", ExpressionText.Read("greater-than(id, 0)"))] };
        Assert.Same(trusted, SideBySide.ContextOf("totals", Values(chosen), trusted, Model).Context);
        Assert.Same(trusted, SideBySide.ContextOf("sales", null, trusted, Model).Context);
        Assert.Null(SideBySide.ContextOf("sales", ReportValues.None, null, Model).Context);

        // One control is set and the other left as it is.
        Assert.Equal([$"path parameter-period orders match: {InDecember}"], Asked(SideBySide, "sales", "{" + December + "}"));
        Assert.Empty(Asked(SideBySide, "comparison", "{" + December + "}"));

        // One day is that day, and several products are any of them.
        Assert.Equal(
            [
                "path parameter-product orders.lines match: or(equals(product.code, \"G\"), equals(product.code, \"W\"))",
                "path parameter-period orders match: equals(placed-on, 2026-12-05)",
            ],
            Asked(SideBySide, "sales", "{\"product\":[\"W\",\"G\"],\"period\":{\"from\":\"2026-12-05\",\"through\":\"2026-12-05\"}}"));

        // What a query is asked under is a context the semantic layer takes as it is.
        foreach (var query in new[] { "sales", "comparison" })
        {
            var asked = SideBySide.ContextOf(query, Values(chosen), trusted, Model);
            Assert.True(SideBySide.Queries.Single(each => each.Id == query).Query.Describe(Model, asked.Context).IsValid);
        }
    }

    [Fact]
    public void APathOfOneFieldNarrowsTheRowsOfTheQueryAsAFilterAndALongerOneWhatARowLeadsTo()
    {
        var report = With(Period(By("orders", "placed-on"), By("sales", "orders.placed-on")), Customers(By("orders", "customer")));
        Assert.Equal(
            [$"filter parameter-period order: {InDecember}", "filter parameter-customer order: or(equals(customer.id, 1), equals(customer.id, 3))"],
            Asked(report, "orders", "{" + December + ",\"customer\":[3,1]}"));
        Assert.Equal([$"path parameter-period orders match: {InDecember}"], Asked(report, "sales", "{" + December + ",\"customer\":[3,1]}"));
        Assert.Equal(["filter parameter-customer order: equals(customer.id, 2)"], Asked(report, "orders", "{\"customer\":[2]}"));

        var asked = report.ContextOf("orders", Values("{" + December + ",\"customer\":[3,1]}"), null, Model);
        Assert.True(report.Queries.Single(each => each.Id == "orders").Query.Describe(Model, asked.Context).IsValid);
    }

    [Fact]
    public void AParameterBoundToOneQueryByTwoPathsNarrowsItAlongBothEachUnderANameOfItsOwn()
    {
        var report = With(Products(By("sales", "orders.lines.product", false), By("comparison", "orders.lines.product"), By("sales", "open-orders.lines.product")));
        Assert.Equal(
            [
                "path parameter-product orders.lines no match: equals(product.code, \"W\")",
                "path parameter-product-2 open-orders.lines match: equals(product.code, \"W\")",
            ],
            Asked(report, "sales", "{\"product\":[\"W\"]}"));
        Assert.Equal(["path parameter-product orders.lines match: equals(product.code, \"W\")"], Asked(report, "comparison", "{\"product\":[\"W\"]}"));
    }

    [Fact]
    public void TheSameKeysAreTheSameSelectionInWhateverOrderAndHoweverOftenTheyAreGiven()
    {
        var once = Asked(SideBySide, "sales", "{\"product\":[\"G\",\"W\"]}");
        Assert.Equal(["path parameter-product orders.lines match: or(equals(product.code, \"G\"), equals(product.code, \"W\"))"], once);
        Assert.Equal(once, Asked(SideBySide, "sales", "{\"product\":[\"W\",\"G\",\"W\",\"G\"]}"));
        Assert.Equal(["path parameter-product orders.lines match: equals(product.code, \"W\")"], Asked(SideBySide, "sales", "{\"product\":[\"W\",\"W\"]}"));

        // A text is another key than the same letters in other capitals or with a space after them, as the data has it.
        Assert.Equal(
            ["path parameter-product orders.lines match: or(equals(product.code, \"W\"), equals(product.code, \"W \"), equals(product.code, \"w\"))"],
            Asked(SideBySide, "sales", "{\"product\":[\"w\",\"W \",\"W\"]}"));

        // A number is the same key however it is written.
        var customers = With(Customers());
        Assert.Equal(["filter parameter-customer order: or(equals(customer.id, 2), equals(customer.id, 10))"], Asked(customers, "orders", "{\"customer\":[10,2.0,2,1e1]}"));
    }

    [Fact]
    public void AValueIsOfAParameterTheReportDeclaresOfTheKindItTakesAndOfTheTypeItsPopulationIsToldApartBy()
    {
        Assert.Equal([(ReportErrorCode.UnknownParameter, "$.values.colour")], Refused(SideBySide, "{\"colour\":[\"red\"]}"));

        // A period for a selection, and keys for a period.
        Assert.Equal([(ReportErrorCode.IncompatibleValue, "$.values.product")], Refused(SideBySide, "{\"product\":{\"from\":\"2026-12-01\",\"through\":\"2026-12-31\"}}"));
        Assert.Equal([(ReportErrorCode.IncompatibleValue, "$.values.period")], Refused(SideBySide, "{\"period\":[\"2026-12-01\"]}"));
        Assert.Equal([(ReportErrorCode.ReversedRange, "$.values.period")], Refused(SideBySide, "{\"period\":{\"from\":\"2026-12-31\",\"through\":\"2026-12-01\"}}"));

        // A key of another type than the key of the population is told of where it stands, every one of them.
        Assert.Equal(
            [(ReportErrorCode.InvalidKey, "$.values.product[1]"), (ReportErrorCode.InvalidKey, "$.values.product[2]")],
            Refused(SideBySide, "{\"product\":[\"W\",7,8]}"));
        var customers = With(Customers());
        Assert.Equal([(ReportErrorCode.InvalidKey, "$.values.customer[0]")], Refused(customers, "{\"customer\":[\"1\",2]}", "orders"));
        var typed = customers.ContextOf("orders", Values("{\"customer\":[\"1\"]}"), null, Model).ValueErrors[0];
        Assert.Equal(
            "The selection given for 'customer' holds the text \"1\", and the entities of population 'customers' are told apart by field 'id', " +
            "which holds a whole number. A key is written as a whole number.",
            typed.Message);

        // A selection holds so many keys at most, counted once each.
        string Keys(int count) => string.Join(",", Enumerable.Range(1, count).Select(key => $"\"K{key}\""));
        Assert.Single(Asked(SideBySide, "comparison", $"{{\"product\":[{Keys(SelectionParameter.MaxKeys)},\"K1\"]}}"));
        Assert.Equal([(ReportErrorCode.TooManyKeys, "$.values.product")], Refused(SideBySide, $"{{\"product\":[{Keys(SelectionParameter.MaxKeys + 1)}]}}"));

        // What is wrong with the values is wrong whichever query is asked, also one they narrow nothing of, and all of it is told.
        Assert.Equal(
            [(ReportErrorCode.UnknownParameter, "$.values.colour"), (ReportErrorCode.ReversedRange, "$.values.period"), (ReportErrorCode.InvalidKey, "$.values.product[0]")],
            Refused(SideBySide, "{\"product\":[1],\"colour\":[\"red\"],\"period\":{\"from\":\"2026-12-31\",\"through\":\"2026-12-01\"}}", "totals"));

        // A selection made in code with no key in it is told of as one that was read with none.
        var none = SideBySide.ContextOf("sales", new() { Selections = new Dictionary<string, IReadOnlyList<object>> { ["product"] = [] } }, null, Model);
        Assert.Equal([(ReportErrorCode.EmptySelection, "$.values.product")], none.ValueErrors.Select(error => (error.Code, error.Path)));
    }

    [Fact]
    public void WhatTheApplicationNarrowsAQueryByStaysWholeWhateverAReaderChoosesOrClears()
    {
        var trusted = new QueryContext
        {
            Restrictions = [new("own-region", "customer", ExpressionText.Read("less-than(revenue, 500)"))],
            Filters = [new("shown", "customer", ExpressionText.Read("greater-than(id, 0)"))],
            PathFilters = [new("recent", ["orders"], ExpressionText.Read("greater-than-or-equals(placed-on, 2026-01-01)"), RequireMatch: false)],
        };
        Assert.Equal(
            [
                "restriction own-region customer: less-than(revenue, 500)",
                "filter shown customer: greater-than(id, 0)",
                "path recent orders no match: greater-than-or-equals(placed-on, 2026-01-01)",
                "path parameter-product orders.lines match: equals(product.code, \"W\")",
            ],
            Asked(SideBySide, "sales", "{\"product\":[\"W\"]}", trusted));

        // The very lists the application gave are given on, and cleared, the context is the very one it gave.
        var narrowed = SideBySide.ContextOf("sales", Values("{\"product\":[\"W\"]}"), trusted, Model).Context!;
        Assert.Same(trusted.Restrictions, narrowed.Restrictions);
        Assert.Same(trusted, SideBySide.ContextOf("sales", Values("{}"), trusted, Model).Context);
    }

    [Fact]
    public void AQueryWhoseBindingNoLongerHoldsIsNotAskedWhetherOrNotAnythingIsChosenAndTheOthersAre()
    {
        // The model changes under a report that was saved: an order no longer says the day it was placed on. No query shows
        // that day, so every query is still one the model describes, and the period no longer finds what it narrows by.
        var withoutTheDay = new SemanticModel
        {
            Populations =
            [
                PathFilterFixture.Products, PathFilterFixture.Customers,
                PathFilterFixture.Orders with { EntityAttributeFields = [.. PathFilterFixture.Orders.EntityAttributeFields.Where(field => field.Id != "placed-on")] },
                PathFilterFixture.Lines,
            ],
        };
        Assert.Equal([(ReportErrorCode.UnknownBindingField, "$.parameters[1].bindings[0].path", "sales")], Faults(SideBySide, withoutTheDay));

        foreach (var values in new ReportValues?[] { null, Values("{\"product\":[\"W\"]}"), Values("{" + December + "}") })
        {
            // The query the period is bound to is not asked, whether or not a period is set: it is never read as if nothing narrowed it.
            var asked = SideBySide.ContextOf("sales", values, null, withoutTheDay);
            Assert.False(asked.IsUsable);
            Assert.Null(asked.Context);
            Assert.Empty(asked.ValueErrors);
            var broken = Assert.Single(asked.BindingErrors);
            Assert.Equal((ReportErrorCode.UnknownBindingField, "sales"), (broken.Code, broken.Query));

            // What the period is not bound to is asked as ever, under what the product narrows it by.
            foreach (var query in new[] { "comparison", "totals", "orders" })
            {
                Assert.True(SideBySide.ContextOf(query, values, null, withoutTheDay).IsUsable);
            }
        }

        Assert.Equal(
            ["path parameter-product open-orders.lines no match: equals(product.code, \"W\")"],
            Asked(SideBySide, "comparison", "{\"product\":[\"W\"]}", model: withoutTheDay));

        // A selection whose population is gone keeps every query it is bound to from being asked, and its keys are not judged.
        var withoutProducts = new SemanticModel { Populations = [PathFilterFixture.Customers, PathFilterFixture.Orders, PathFilterFixture.Lines] };
        var gone = SideBySide.ContextOf("comparison", Values("{\"product\":[7]}"), null, withoutProducts);
        Assert.False(gone.IsUsable);
        Assert.Empty(gone.ValueErrors);
        Assert.Contains(gone.BindingErrors, error => error.Code == ReportErrorCode.UnknownSelectionPopulation);
    }

    // What can be chosen

    [Fact]
    public void WhatCanBeChosenOfASelectionIsAskedAsTheEntitiesOfItsPopulationEachWithItsKeyAndWhatStandsForIt()
    {
        static string Asked(ReportOptions options) => SemanticQueryDocument.Write(Assert.IsType<SemanticQuery>(options.Query));
        static string[] Sorted(ReportOptions options) => options.Query!.Root.Sorts.Select(sort => $"{sort.Output} {sort.Direction}").ToArray();
        static string? Filtered(ReportOptions options) => options.Query!.Root.Filter is { } filter ? ExpressionText.Write(filter) : null;
        static string[] Shown(ReportOptions options) => ((MemberQueryNode)options.Query!.Root).Fields.Select(field => $"{field.Id}: {field.Path}").ToArray();

        // The products name no field that stands for one, so each is shown by its key, in the order of the keys.
        var plain = Assert.IsType<ReportOptions>(SideBySide.OptionsOf("product", null, Model));
        Assert.Equal(("products", false, false), (plain.Population, plain.HasLabel, plain.MatchesNothing));
        Assert.Empty(plain.Errors);
        Assert.Equal(["key: code"], Shown(plain));
        Assert.Equal(["key Ascending"], Sorted(plain));
        Assert.Null(Filtered(plain));
        Assert.Equal((ReportOptions.Node, "products"), (plain.Query!.Root.Id, plain.Query.Root.Source.Population));
        Assert.True(plain.Query.Describe(Model).IsValid);

        // Where the population names the field that stands for an entity, that is its label, and what the options are ordered by.
        var named = new SemanticModel
        {
            Populations =
            [
                PathFilterFixture.Products with { RepresentationField = "name" },
                PathFilterFixture.Customers with { RepresentationField = "name" },
                PathFilterFixture.Orders,
                PathFilterFixture.Lines,
            ],
        };
        var labelled = SideBySide.OptionsOf("product", null, named)!;
        Assert.True(labelled.HasLabel);
        Assert.Equal(["key: code", "label: name"], Shown(labelled));
        Assert.Equal(["label Ascending", "key Ascending"], Sorted(labelled));
        Assert.True(labelled.Query!.Describe(named).IsValid);
        Assert.Contains("\"fields\"", Asked(labelled), StringComparison.Ordinal);

        // What was typed finds an entity by its label or by its key, whatever its capitals. Spaces around it are not typed.
        Assert.Equal("or(contains(name, \"wid\"), contains(code, \"wid\"))", Filtered(SideBySide.OptionsOf("product", "  wid ", named)!));
        Assert.Equal("contains(code, \"wid\")", Filtered(SideBySide.OptionsOf("product", "wid", Model)!));
        Assert.Null(Filtered(SideBySide.OptionsOf("product", "   ", named)!));
        Assert.True(SideBySide.OptionsOf("product", "wid", named)!.Query!.Describe(named).IsValid);

        // Entities told apart by a number are found by that number, and by their label where one stands for them.
        var customers = With(Customers());
        Assert.Equal("or(contains(name, \"12\"), equals(id, 12))", Filtered(customers.OptionsOf("customer", "12", named)!));
        Assert.Equal("contains(name, \"ali\")", Filtered(customers.OptionsOf("customer", "ali", named)!));
        Assert.Equal("equals(id, 12)", Filtered(customers.OptionsOf("customer", "12", Model)!));
        var nothing = customers.OptionsOf("customer", "ali", Model)!;
        Assert.True(nothing.MatchesNothing);
        Assert.Null(nothing.Query);
        Assert.Empty(nothing.Errors);

        // Only a selection has options: a period has none, and neither has a parameter the report does not declare.
        Assert.Null(SideBySide.OptionsOf("period", null, Model));
        Assert.Null(SideBySide.OptionsOf("colour", null, Model));

        // A selection that does not hold has none to ask for, and says why as describing the report does. A binding
        // that does not hold keeps a query from being read, and not the entities from being listed.
        var gone = SideBySide.OptionsOf("product", null, new() { Populations = [PathFilterFixture.Customers, PathFilterFixture.Orders, PathFilterFixture.Lines] })!;
        Assert.Null(gone.Query);
        Assert.Equal([(ReportErrorCode.UnknownSelectionPopulation, "$.parameters[0].population")], gone.Errors.Select(error => (error.Code, error.Path)));
        var together = SideBySide.OptionsOf("product", null, new()
        {
            Populations = [PathFilterFixture.Products with { KeyFields = ["code", "name"] }, PathFilterFixture.Customers, PathFilterFixture.Orders, PathFilterFixture.Lines],
        })!;
        Assert.Equal([(ReportErrorCode.UnsupportedSelectionKey, "$.parameters[0].population")], together.Errors.Select(error => (error.Code, error.Path)));
        var astray = With(Products(By("sales", "orders.items.product")));
        Assert.False(astray.Describe(Model).IsValid);
        Assert.NotNull(astray.OptionsOf("product", null, Model)!.Query);
    }

    // The cases of the file

    public static TheoryData<string> CaseIds() => [.. PathFilterFixture.CaseIds];

    [Theory]
    [MemberData(nameof(CaseIds))]
    public void ACaseOfTheFileSaidAsAReportIsAskedUnderWhatTheFileAppliesToIt(string caseId)
    {
        var expected = PathFilterFixture.ContextOf(caseId);
        if (OfCase(caseId) is not { } said)
        {
            // One case narrows the lines by their amount, which is neither some products nor a period.
            Assert.Equal("same-line", caseId);
            return;
        }

        var (report, values) = said;

        Assert.True(report.Describe(Model).IsValid, string.Join(" ", report.Describe(Model).Errors.Select(error => error.Message)));

        // What the application requires comes with the request and not with the report: it is given beside the values.
        QueryContext? trusted = expected.Restrictions.Count > 0 ? new() { Restrictions = expected.Restrictions } : null;
        foreach (var query in new[] { "sales", "totals" })
        {
            // The values go the way a request writes them.
            var asked = report.ContextOf(query, Values(AsRequest(values)), trusted, Model);
            Assert.True(asked.IsUsable, string.Join(" ", asked.ValueErrors.Concat(asked.BindingErrors).Select(error => error.Message)));
            var context = asked.Context ?? new();
            Assert.Equal(Written(new QueryContext { Restrictions = expected.Restrictions }), Written(new QueryContext { Restrictions = context.Restrictions }));
            Assert.Empty(context.Filters);

            // Each path filter of the file, by the same fields and with the same answer to whether a match is asked for.
            // Keys are in one order here whatever order the file writes them in, so several are set beside each other in one.
            static string Condition(QueryPathFilter filter) => filter.Condition is FunctionExpression { Function: "or" } any
                ? $"or({string.Join(", ", any.Arguments.Select(ExpressionText.Write).Order(StringComparer.Ordinal))})"
                : ExpressionText.Write(filter.Condition);
            Assert.Equal(
                expected.PathFilters.Select(filter => $"{string.Join('.', filter.Through)} {filter.RequireMatch}: {Condition(filter)}"),
                context.PathFilters.Select(filter => $"{string.Join('.', filter.Through)} {filter.RequireMatch}: {Condition(filter)}"));
            Assert.All(context.PathFilters, filter => Assert.StartsWith("parameter-", filter.Id, StringComparison.Ordinal));
            Assert.Equal(context.PathFilters.Count, context.PathFilters.Select(filter => filter.Id).Distinct().Count());

            // And the query is one the semantic layer describes under it.
            Assert.True(report.Queries.Single(each => each.Id == query).Query.Describe(Model, asked.Context).IsValid);
        }
    }
}
