using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Validation;

/// <summary>The view a validation is in the database: its name, and what it is.</summary>
public sealed class DataValidationViewTests
{
    private static readonly DataValidationSubject SalesOrders = DataValidationSubject.Transformation("sales_orders");

    [Theory]
    [InlineData(1, "sales_orders__r0001")]
    [InlineData(42, "sales_orders__r0042")]
    [InlineData(1000, "sales_orders__r1000")]
    [InlineData(9999, "sales_orders__r9999")]
    public void TheNameIsTheIdOfTheSubjectWithTheLevelAndTheNumberInFourDigits(int number, string name)
    {
        Assert.Equal(
            new SqlObjectName("validation", name), DataValidationView.NameOf(SalesOrders, DataValidationLevel.Row, number));
    }

    [Theory]
    [InlineData(1, "sales_orders__a0001")]
    [InlineData(9999, "sales_orders__a9999")]
    public void TheLetterInTheNameTellsAnAggregateValidationFromOneOfRows(int number, string name)
    {
        Assert.Equal(
            new SqlObjectName("validation", name), DataValidationView.NameOf(SalesOrders, DataValidationLevel.Aggregate, number));
        Assert.NotEqual(
            DataValidationView.NameOf(SalesOrders, DataValidationLevel.Row, number),
            DataValidationView.NameOf(SalesOrders, DataValidationLevel.Aggregate, number));
    }

    [Fact]
    public void ALevelThereIsNotNamesNoView()
    {
        Assert.Throws<ArgumentException>(() => DataValidationView.NameOf(SalesOrders, (DataValidationLevel)7, 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(10000)]
    public void ANumberThatIsNotOneAValidationCanHaveNamesNoView(int number)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => DataValidationView.NameOf(SalesOrders, DataValidationLevel.Row, number));
    }

    [Fact]
    public void TheViewsAreInASchemaOfTheirOwnThatIsSetUpForThem()
    {
        Assert.Equal("validation", DataValidationView.Schema);
        Assert.Contains(AbcDwDatabase.OwnSchemas, schema => schema.Name == DataValidationView.Schema);
    }

    // PostgreSQL limits a name to 63 characters, and SQL Server allows more.
    [Fact]
    public void TheNameOfTheViewOfTheLongestIdAndTheHighestNumberFitsThePostgresLimit()
    {
        var longest = DataValidationSubject.Transformation(new string('a', DataTransformation.MaxIdLength));

        var name = DataValidationView.NameOf(longest, DataValidationLevel.Row, DataValidation.MaxNumber);
        var aggregate = DataValidationView.NameOf(longest, DataValidationLevel.Aggregate, DataValidation.MaxNumber);

        Assert.Equal(58, name.Name.Length);
        Assert.Equal(58, aggregate.Name.Length);
        Assert.True(name.Name.Length <= 63);
    }

    // A transformation can be called what the view of another's validation is called. Their
    // views are still told apart, since each ends with a number of its own.
    [Fact]
    public void TwoValidationsNeverHaveTheSameNameAlsoWhenAnIdEndsLikeTheNameOfAView()
    {
        var names = new[]
        {
            DataValidationView.NameOf(DataValidationSubject.Transformation("sales"), DataValidationLevel.Row, 1),
            DataValidationView.NameOf(DataValidationSubject.Transformation("sales"), DataValidationLevel.Row, 2),
            DataValidationView.NameOf(DataValidationSubject.Transformation("sales__r0001"), DataValidationLevel.Row, 1),
            DataValidationView.NameOf(DataValidationSubject.Transformation("sales_"), DataValidationLevel.Row, 1),
        };

        Assert.Equal(names.Length, names.Distinct().Count());
        Assert.Equal("sales__r0001__r0001", names[2].Name);
    }

    [Fact]
    public void TheViewIsTheSqlOfTheValidationUnderThatName()
    {
        var view = DataValidationView.Of(new DataValidation
        {
            Subject = SalesOrders,
            Number = 7,
            Name = "Paid is not more than the amount",
            Sql = "\n  SELECT order_id FROM warehouse.sales_orders WHERE paid > amount  \n",
                }, EnvironmentValues.None);

        Assert.Equal(new SqlObjectName("validation", "sales_orders__r0007"), view.Name);
        Assert.Equal("SELECT order_id FROM warehouse.sales_orders WHERE paid > amount", view.Definition);
    }

    [Fact]
    public void TheViewOfAnAggregateValidationIsItsSqlUnderTheNameOfItsLevel()
    {
        var view = DataValidationView.Of(new DataValidation
        {
            Subject = SalesOrders,
            Number = 8,
            Level = DataValidationLevel.Aggregate,
            Name = "The newest order is of today",
            Sql = "SELECT MAX(ordered_on) AS newest FROM warehouse.sales_orders HAVING MAX(ordered_on) <> CURRENT_DATE",
        }, EnvironmentValues.None);

        Assert.Equal(new SqlObjectName("validation", "sales_orders__a0008"), view.Name);
        Assert.Equal(
            "SELECT MAX(ordered_on) AS newest FROM warehouse.sales_orders HAVING MAX(ordered_on) <> CURRENT_DATE",
            view.Definition);
    }
}
