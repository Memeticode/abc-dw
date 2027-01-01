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

    [Fact]
    public void AnAggregateValidationIsADefinitionLikeAnyOther()
    {
        var newest = new DataValidation
        {
            Subject = DataValidationSubject.Transformation("sales_orders"),
            Level = DataValidationLevel.Aggregate,
            Name = "The newest order is of today",
            Sql = "SELECT MAX(ordered_on) AS newest FROM warehouse.sales_orders HAVING MAX(ordered_on) <> CURRENT_DATE",
        };

        newest.Check();
        Assert.Equal(DataValidationSeverity.Error, newest.Severity);
    }

    /// <summary>A dialect that quotes names with double quotes, which is all the definition of a validation asks of one.</summary>
    private sealed class QuotingDialect : ISqlDialect
    {
        public string Quote(string identifier) => $"\"{identifier}\"";

        public string Quote(SqlObjectName name) => $"{Quote(name.Schema)}.{Quote(name.Name)}";

        public string Quote(SqlColumnName name) => Quote(name.Name);

        public string ReadAs(SqlColumn column, SqlColumnReading? reading = null) => Quote(column.Name);

        public string Literal(object value) => throw new NotSupportedException();

        public string ColumnSql(SqlColumn column, bool isKey, bool isIndexed) => throw new NotSupportedException();

        public string LoadSql(SqlObjectName from, SqlTable into) => throw new NotSupportedException();

        public string UpsertSql(SqlObjectName from, SqlTable into) => throw new NotSupportedException();

        public bool IsSystemSchema(string schema) => false;

        public bool IsSameObject(SqlObjectName one, SqlObjectName other) => one == other;

        public bool RunsAsRoles => false;

        public string CurrentTimestamp => throw new NotSupportedException();

        public string ContextUser => throw new NotSupportedException();

        public string ContextComment => throw new NotSupportedException();
    }

    [Fact]
    public void TheValidationATransformationIsGivenSaysWhetherItsTableHasRows()
    {
        var subject = DataValidationSubject.Transformation("order");

        var hasRows = DataValidation.HasRows(subject, new SqlObjectName("warehouse", "order"), new QuotingDialect());

        // It is the first validation of its transformation, as it is registered: nothing is left to be given.
        hasRows.Check();
        Assert.Equal(
            (subject, 1, 1, DataValidationLevel.Aggregate, DataValidationSeverity.Error),
            (hasRows.Subject, hasRows.Number, hasRows.Revision, hasRows.Level, hasRows.Severity));
        Assert.Equal(("Has rows", "The table holds at least one row."), (hasRows.Name, hasRows.Description));

        // The table is named as the engine quotes it, so that an ID that is a word of SQL does no harm.
        Assert.Equal("SELECT COUNT(*) AS row_count\nFROM \"warehouse\".\"order\"\nHAVING COUNT(*) = 0", hasRows.Sql);
        Assert.Equal("validation 1 of transformation 'order'", hasRows.Label);
        Assert.Equal(new SqlObjectName("validation", "order__a0001"), DataValidationView.NameOf(hasRows));
    }
}
