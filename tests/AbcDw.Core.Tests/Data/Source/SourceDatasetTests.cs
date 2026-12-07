using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Source;

public sealed class SourceDatasetTests
{
    /// <summary>A dataset of orders whose columns are given as the name each has in the dataset.</summary>
    private static SourceDataset Orders(string sourceId = "erp", string id = "orders", string[]? columns = null) => new()
    {
        SourceId = sourceId,
        Id = id,
        BackingRelation = new SqlObjectName("landed", "ORDERS_V2"),
        Columns = (columns ?? ["id", "amount"])
            .Select(name => new SourceDatasetColumn(
                new SqlColumn { Name = new(name), DataKind = SqlDataKind.Int64 }, new SqlColumnName("order_id")))
            .ToArray(),
    };

    [Fact]
    public void TheViewIsNamedAfterTheDatasetInTheSchemaOfItsSource()
    {
        var orders = Orders();

        orders.Check();

        Assert.Equal(new SqlObjectName("source_erp", "orders"), orders.Relation);
        Assert.Equal(orders.Relation, SourceDataset.RelationOf("erp", "orders"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Orders")]
    [InlineData("ORDERS")]
    [InlineData("1st")]
    [InlineData("has space")]
    [InlineData("orders-2024")]
    [InlineData("orders\n")]
    public void InvalidIdIsRejected(string id)
    {
        var refusal = Assert.Throws<ArgumentException>(() => SourceDataset.CheckId(id));

        Assert.Contains($"'{id}'", refusal.Message);
        Assert.Contains("lower-case", refusal.Message);
        Assert.Throws<ArgumentException>(() => Orders(id: id).Check());
    }

    [Fact]
    public void TheLongestIdIsTheLongestNamePostgreSqlKeepsForAView()
    {
        var longest = new string('a', SourceDataset.MaxIdLength);

        Orders(id: longest).Check();

        Assert.Equal(63, SourceDataset.MaxIdLength);
        Assert.Throws<ArgumentException>(() => SourceDataset.CheckId(longest + "a"));
    }

    [Fact]
    public void TheIdOfTheSourceIsCheckedWithTheDataset()
    {
        var refusal = Assert.Throws<ArgumentException>(() => Orders(sourceId: "ERP").Check());

        Assert.Contains("data source ID 'ERP'", refusal.Message);
    }

    [Fact]
    public void ADatasetNeedsAColumn()
    {
        var refusal = Assert.Throws<ArgumentException>(() => Orders(columns: []).Check());

        Assert.Equal("Dataset 'orders' of data source 'erp' has no columns.", refusal.Message);
    }

    // Not every engine tells names apart by their capitals, so a view could not have both.
    [Theory]
    [InlineData("amount", "amount")]
    [InlineData("amount", "Amount")]
    [InlineData("AMOUNT", "amount")]
    public void TwoColumnsCannotShareANameWhateverTheirCapitals(string first, string second)
    {
        var refusal = Assert.Throws<ArgumentException>(() => Orders(columns: ["id", first, second]).Check());

        Assert.Equal($"Dataset 'orders' of data source 'erp' lists column '{second}' more than once.", refusal.Message);
    }

    [Fact]
    public void OneColumnOfTheRelationCanBeReadUnderTwoNames()
    {
        // The helper reads the same column of the relation for every column of the dataset.
        Orders(columns: ["id", "order_id", "reference_number"]).Check();
    }

    [Fact]
    public void TheNameOfTheRelationBehindItNeedNotFollowTheRulesOfAnId()
    {
        var orders = Orders();

        orders.Check();

        Assert.Equal("ORDERS_V2", orders.BackingRelation.Name);
    }
}
