using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Transformation;

/// <summary>The rules a transformation's definition follows, as far as they can be told without a database.</summary>
public sealed class DataTransformationTests
{
    private static SqlColumn Column(string name, SqlDataKind kind = SqlDataKind.Int64) =>
        new() { Name = new(name), DataKind = kind };

    /// <summary>A definition of sales orders, which passes every rule unless something is given that does not.</summary>
    private static DataTransformation SalesOrders(
        string id = "sales_orders",
        IReadOnlyList<SqlColumn>? columns = null,
        string[]? idColumns = null,
        string sql = "SELECT order_id, amount FROM source_erp.orders",
        string? name = null,
        string? description = null) => new()
    {
        Id = id,
        Name = name,
        Description = description,
        InputSql = sql,
        Columns = columns ?? [Column("order_id"), Column("amount", SqlDataKind.Decimal)],
        IdColumns = (idColumns ?? ["order_id"]).Select(column => new SqlColumnName(column)).ToArray(),
    };

    private static string Refusal(DataTransformation transformation) =>
        Assert.Throws<ArgumentException>(transformation.Check).Message;

    [Fact]
    public void ADefinitionThatFollowsTheRulesPasses()
    {
        var orders = SalesOrders(name: "Sales orders", description: "One row for each order.");

        orders.Check();

        Assert.Equal("Sales orders", orders.Label);
        Assert.Equal("sales_orders", SalesOrders().Label);
        Assert.Equal(DataTransformationLoadStrategy.KeyedUpsert, orders.LoadStrategy);
        Assert.Equal(0, orders.Revision);
    }

    // The ID

    [Theory]
    [InlineData("")]
    [InlineData("Sales_Orders")]
    [InlineData("SALES")]
    [InlineData("sales-orders")]
    [InlineData("1st_orders")]
    [InlineData("sales orders")]
    [InlineData("sales\n")]
    public void AnIdThatBreaksTheRulesIsRefused(string id)
    {
        var refusal = Assert.Throws<ArgumentException>(() => DataTransformation.CheckId(id));

        Assert.Contains($"'{id}'", refusal.Message);
        Assert.Contains("lower-case", refusal.Message);
        Assert.Throws<ArgumentException>(SalesOrders(id: id).Check);
    }

    [Fact]
    public void TheLongestIdLeavesRoomForTheLongestNameMadeFromIt()
    {
        var longest = new string('a', DataTransformation.MaxIdLength);

        SalesOrders(id: longest).Check();

        Assert.Equal(51, DataTransformation.MaxIdLength);
        Assert.Throws<ArgumentException>(() => DataTransformation.CheckId(longest + "a"));
        Assert.Throws<ArgumentException>(() => DataTransformation.CheckId(new string('a', 109)));
    }

    // Where a table and a function of one schema cannot have the same name, the table of a
    // transformation called fn_validate_orders would be in the way of the validation function
    // of one called orders.
    [Fact]
    public void AnIdCannotStartWithWhatTheNameOfAValidationFunctionStartsWith()
    {
        var refusal = Assert.Throws<ArgumentException>(() => DataTransformation.CheckId("fn_validate_orders"));

        Assert.Contains("cannot start with 'fn_validate_'", refusal.Message);
        DataTransformation.CheckId("fn_validated");
        DataTransformation.CheckId("orders_fn_validate_");
    }

    // What describes it

    [Fact]
    public void ANameOrADescriptionThatIsTooLongIsRefused()
    {
        SalesOrders(name: new string('n', DataTransformation.MaxNameLength)).Check();
        SalesOrders(description: new string('d', DataTransformation.MaxDescriptionLength)).Check();

        Assert.Equal(
            "The name of transformation 'sales_orders' has 201 characters. The most allowed is 200.",
            Refusal(SalesOrders(name: new string('n', DataTransformation.MaxNameLength + 1))));
        Assert.Equal(
            "The description of transformation 'sales_orders' has 2001 characters. The most allowed is 2000.",
            Refusal(SalesOrders(description: new string('d', DataTransformation.MaxDescriptionLength + 1))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\n")]
    public void ADefinitionWithoutSqlIsRefused(string sql)
    {
        Assert.Equal("Transformation 'sales_orders' has no input SQL.", Refusal(SalesOrders(sql: sql)));
    }

    // The columns

    [Fact]
    public void ADefinitionWithoutColumnsIsRefused()
    {
        Assert.Equal("Transformation 'sales_orders' has no columns.", Refusal(SalesOrders(columns: [])));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?column?")]
    [InlineData("order id")]
    [InlineData("1st")]
    [InlineData("order-id")]
    public void AColumnNameTheModelCannotUseIsRefused(string name)
    {
        var refusal = Refusal(SalesOrders(columns: [Column("order_id"), Column(name)]));

        Assert.StartsWith($"Transformation 'sales_orders' cannot have a column named '{name}'.", refusal);
    }

    [Theory]
    [InlineData("amount")]
    [InlineData("AMOUNT")]
    public void TwoColumnsOfOneNameAreRefusedWhateverTheirCapitals(string second)
    {
        var refusal = Refusal(SalesOrders(columns: [Column("order_id"), Column("amount"), Column(second)]));

        Assert.Equal($"Transformation 'sales_orders' lists column '{second}' more than once.", refusal);
    }

    [Fact]
    public void AnIdentityColumnIsRefused()
    {
        var counted = new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsIdentity = true };

        var refusal = Refusal(SalesOrders(columns: [counted, Column("amount")]));

        Assert.Equal(
            "Column 'order_id' of transformation 'sales_orders' cannot be an identity column. Its values come from the input.",
            refusal);
    }

    [Fact]
    public void AColumnWhoseSizeBreaksTheRulesOfATableIsRefused()
    {
        var tooLong = new SqlColumn { Name = new("note"), DataKind = SqlDataKind.String, MaxLength = 4001 };
        var halfSized = new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 12 };

        Assert.Contains("has a max length of 4001", Refusal(SalesOrders(columns: [Column("order_id"), tooLong])));
        Assert.Contains(
            "needs both a precision and a scale", Refusal(SalesOrders(columns: [Column("order_id"), halfSized])));
    }

    // The ID columns

    [Fact]
    public void ADefinitionWithoutAnIdColumnIsRefused()
    {
        Assert.Equal(
            "Transformation 'sales_orders' needs at least one ID column, to tell its rows apart.",
            Refusal(SalesOrders(idColumns: [])));
    }

    [Fact]
    public void AnIdColumnMustBeOneOfTheColumnsAndListedOnce()
    {
        Assert.Equal(
            "Transformation 'sales_orders' has no column named 'line_no' to use as an ID column.",
            Refusal(SalesOrders(idColumns: ["order_id", "line_no"])));
        Assert.Equal(
            "Transformation 'sales_orders' lists ID column 'order_id' more than once.",
            Refusal(SalesOrders(idColumns: ["order_id", "order_id"])));
    }

    [Fact]
    public void SeveralColumnsCanMakeUpTheId()
    {
        SalesOrders(
            columns: [Column("order_id"), Column("line_no", SqlDataKind.Int32), Column("amount", SqlDataKind.Decimal)],
            idColumns: ["order_id", "line_no"]).Check();
    }

    [Fact]
    public void AColumnOfJsonCannotBeAnIdColumn()
    {
        var refusal = Refusal(SalesOrders(columns: [Column("order_id", SqlDataKind.JSON)]));

        Assert.Equal(
            "Column 'order_id' of transformation 'sales_orders' cannot be an ID column because it holds JSON values.",
            refusal);
    }

    [Fact]
    public void ATextIdColumnHoldsNoMoreThanAKeyCan()
    {
        SqlColumn Code(int? maxLength) => new() { Name = new("code"), DataKind = SqlDataKind.String, MaxLength = maxLength };

        SalesOrders(columns: [Code(null)], idColumns: ["code"]).Check();
        SalesOrders(columns: [Code(SqlColumnRules.MaxIndexedLength)], idColumns: ["code"]).Check();

        var refusal = Refusal(SalesOrders(columns: [Code(SqlColumnRules.MaxIndexedLength + 1)], idColumns: ["code"]));
        Assert.Contains("where a text column can hold at most 450", refusal);
    }

    // What an input reads

    [Fact]
    public void WhatAnInputReadsIsKnownByTheIdOfTheThingItIs()
    {
        var dataset = new DataTransformationDependency(
            DataTransformationDependencyKind.SourceDataset, new SqlObjectName("source_erp", "orders"));
        var reference = new DataTransformationDependency(
            DataTransformationDependencyKind.Reference, new SqlObjectName("reference", "currencies"));
        var history = new DataTransformationDependency(
            DataTransformationDependencyKind.Reference, new SqlObjectName("reference", "currencies__audit"));
        var upstream = new DataTransformationDependency(
            DataTransformationDependencyKind.Transformation, new SqlObjectName("warehouse", "customers"));

        Assert.Equal(("erp", "orders"), (dataset.SourceId, dataset.Id));
        Assert.Equal((null, "currencies"), (reference.SourceId, reference.Id));
        Assert.Equal((null, "currencies"), (history.SourceId, history.Id));
        Assert.Equal((null, "customers"), (upstream.SourceId, upstream.Id));
    }
}
