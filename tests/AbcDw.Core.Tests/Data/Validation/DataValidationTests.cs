using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Validation;

/// <summary>The rules a validation's definition follows, as far as they can be told without a database.</summary>
public sealed class DataValidationTests
{
    /// <summary>A validation of sales orders, which passes every rule unless something is given that does not.</summary>
    private static DataValidation PaidWithinAmount(
        string subject = "sales_orders",
        int number = 0,
        string name = "Paid is not more than the amount",
        string? description = null,
        string sql = "SELECT order_id, amount, paid FROM warehouse.sales_orders WHERE paid > amount") => new()
    {
        Subject = DataValidationSubject.Transformation(subject),
        Number = number,
        Name = name,
        Description = description,
        Sql = sql,
    };

    private static string Refusal(DataValidation validation) => Assert.Throws<ArgumentException>(validation.Check).Message;

    [Fact]
    public void ADefinitionThatFollowsTheRulesPasses()
    {
        var validation = PaidWithinAmount(number: 3, description: "An order cannot be paid more than it came to.");

        validation.Check();

        Assert.Equal("validation 3 of transformation 'sales_orders'", validation.Label);
        Assert.Equal(0, validation.Revision);
    }

    [Fact]
    public void AValidationIsOfTheRowsOfItsSubjectAndAnErrorUnlessItSaysOtherwise()
    {
        var validation = PaidWithinAmount();

        Assert.Equal(DataValidationLevel.Row, validation.Level);
        Assert.Equal(DataValidationSeverity.Error, validation.Severity);
        Assert.Equal(DataValidationSeverity.Error, default(DataValidationSeverity));
    }

    // What it is a validation of

    [Fact]
    public void ASubjectIsAKindAndAnIdAndTwoOfTheSameAreTheSame()
    {
        var subject = DataValidationSubject.Transformation("sales_orders");

        Assert.Equal(DataValidationSubjectKind.Transformation, subject.Kind);
        Assert.Equal("sales_orders", subject.Id);
        Assert.Equal("transformation 'sales_orders'", subject.Label);
        Assert.Equal(subject, DataValidationSubject.Transformation("sales_orders"));
        Assert.NotEqual(subject, DataValidationSubject.Transformation("sales"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Sales_Orders")]
    [InlineData("sales-orders")]
    public void ASubjectWhoseIdBreaksTheRulesOfItsKindIsRefused(string id)
    {
        Assert.Throws<ArgumentException>(DataValidationSubject.Transformation(id).Check);
        Assert.Throws<ArgumentException>(PaidWithinAmount(subject: id).Check);
    }

    [Fact]
    public void ASubjectOfAKindThereIsNotIsRefused()
    {
        var refusal = Assert.Throws<ArgumentException>(new DataValidationSubject((DataValidationSubjectKind)42, "orders").Check);

        Assert.Equal("'42' is not a kind of thing that can be validated.", refusal.Message);
    }

    // The ID of a transformation is the longest ID a subject has so far, and the record has room for more.
    [Fact]
    public void TheRecordHasRoomForTheIdOfEveryKindOfSubject()
    {
        Assert.True(DataTransformation.MaxIdLength <= DataValidationSubject.MaxIdLength);
        Assert.True(DataValidationSubject.MaxIdLength <= SqlColumnRules.MaxIndexedLength);
    }

    // Its number

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(9999)]
    public void ANumberUpToTheHighestIsAcceptedAndNoneStandsForNotAddedYet(int number)
    {
        PaidWithinAmount(number: number).Check();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10000)]
    public void ANumberOutOfRangeIsRefused(int number)
    {
        Assert.Equal(
            $"A validation has a number from 1 to 9999, and {number} is not one.", Refusal(PaidWithinAmount(number: number)));
    }

    [Fact]
    public void ASubjectCanHaveAThousandValidationsAtATimeAndNumbersUpToFourDigits()
    {
        Assert.Equal(1000, DataValidation.MaxPerSubject);
        Assert.Equal(9999, DataValidation.MaxNumber);
    }

    // What describes it

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AValidationNeedsAName(string name)
    {
        Assert.Equal("A validation needs a name that says what it checks.", Refusal(PaidWithinAmount(name: name)));
    }

    [Fact]
    public void ANameOrADescriptionThatIsTooLongIsRefused()
    {
        PaidWithinAmount(name: new string('n', 200), description: new string('d', 2000)).Check();

        Assert.Equal(
            "The name of the validation has 201 characters. The most allowed is 200.",
            Refusal(PaidWithinAmount(name: new string('n', 201))));
        Assert.Equal(
            "The description of the validation has 2001 characters. The most allowed is 2000.",
            Refusal(PaidWithinAmount(description: new string('d', 2001))));
    }

    // Its SQL, its level, and its severity

    [Theory]
    [InlineData("")]
    [InlineData(" \n ")]
    public void AValidationNeedsSql(string sql)
    {
        Assert.Equal("A validation needs SQL that returns what fails it.", Refusal(PaidWithinAmount(sql: sql)));
    }

    [Fact]
    public void ALevelOrASeverityThereIsNotIsRefused()
    {
        var subject = DataValidationSubject.Transformation("sales_orders");

        Assert.Equal(
            "The validation has a level that does not exist.",
            Refusal(new DataValidation { Subject = subject, Name = "n", Sql = "SELECT 1", Level = (DataValidationLevel)7 }));
        Assert.Equal(
            "The validation has a severity that does not exist.",
            Refusal(new DataValidation { Subject = subject, Name = "n", Sql = "SELECT 1", Severity = (DataValidationSeverity)7 }));
    }
}
