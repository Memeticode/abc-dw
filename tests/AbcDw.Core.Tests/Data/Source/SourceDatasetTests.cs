using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Source;

public sealed class SourceDatasetTests
{
    /// <summary>A dataset of orders whose columns are given by their names.</summary>
    private static SourceDataset Orders(string sourceId = "erp", string id = "orders", string[]? columns = null) => new()
    {
        SourceId = sourceId,
        Id = id,
        BackingRelation = new SqlObjectName("landed", "ORDERS_V2"),
        Columns = (columns ?? ["id", "amount"])
            .Select(name => new SqlColumn { Name = new(name), DataKind = SqlDataKind.Int64 })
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

    [Fact]
    public void AReadingIsOfAColumnOfTheDatasetAndGivesTheKindTheColumnHas()
    {
        SourceDataset Stores(SqlDataKind kind, string read) => new()
        {
            SourceId = "erp",
            Id = "stores",
            BackingRelation = new SqlObjectName("landed", "stores"),
            Columns =
            [
                new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int64 },
                new SqlColumn { Name = new("position"), DataKind = kind },
            ],
            Readings = new Dictionary<SqlColumnName, SqlColumnReading> { [new(read)] = SqlColumnReading.OnTheEarthLatitudeFirst },
        };

        Stores(SqlDataKind.Geography, "position").Check();

        Assert.Equal(
            "Dataset 'stores' of data source 'erp' says how to read column 'place', which is not one of its columns.",
            Assert.Throws<ArgumentException>(Stores(SqlDataKind.Geography, "place").Check).Message);
        Assert.Equal(
            "Dataset 'stores' of data source 'erp' reads column 'position' as a place on the earth, latitude first, which " +
            "makes it Geography and not Geometry.",
            Assert.Throws<ArgumentException>(Stores(SqlDataKind.Geometry, "position").Check).Message);
        Assert.Empty(Orders().Readings);
        Assert.All(Enum.GetValues<SqlColumnReading>(), reading => Assert.Equal(SqlDataKind.Geography, SqlColumnReadings.KindOf(reading)));
    }
}
