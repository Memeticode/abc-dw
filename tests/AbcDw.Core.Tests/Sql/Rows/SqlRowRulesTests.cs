using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Sql.Rows;

public sealed class SqlRowRulesTests
{
    private static readonly SqlTable Table = new()
    {
        Name = new SqlObjectName("warehouse", "countries"),
        Columns =
        [
            new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, IsNullable = false },
            new SqlColumn { Name = new("population"), DataKind = SqlDataKind.Int64 },
            new SqlColumn { Name = new("flag"), DataKind = SqlDataKind.Binary },
            new SqlColumn { Name = new("founded"), DataKind = SqlDataKind.DateTimeOffset },
            new SqlColumn { Name = new("details"), DataKind = SqlDataKind.JSON },
        ],
        KeyColumns = [new("code")],
    };

    private static SqlColumn Column(string name) => Table.Columns.Single(column => column.Name.Name == name);

    private static SqlColumnName[] Names(params string[] columns) =>
        columns.Select(column => new SqlColumnName(column)).ToArray();

    [Fact]
    public void ValueIsConvertedToTheTypeOfItsColumn()
    {
        Assert.Equal(7L, SqlRowRules.CheckValue(7, Column("population")));
        Assert.IsType<long>(SqlRowRules.CheckValue((short)7, Column("population")));
        Assert.Null(SqlRowRules.CheckValue(null, Column("population")));
    }

    [Fact]
    public void InstantIsStoredInUtc()
    {
        var local = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.FromHours(2));

        var stored = Assert.IsType<DateTimeOffset>(SqlRowRules.CheckValue(local, Column("founded")));

        Assert.Equal(TimeSpan.Zero, stored.Offset);
        Assert.Equal(local, stored);
    }

    [Fact]
    public void BinaryAndJsonValuesCanBeStoredButNotCompared()
    {
        var bytes = new byte[] { 1, 2 };

        Assert.Same(bytes, SqlRowRules.CheckValue(bytes, Column("flag")));
        Assert.Equal("{}", SqlRowRules.CheckValue("{}", Column("details")));
        Assert.Throws<ArgumentException>(() => SqlRowRules.CheckFilter(
            new SqlFilter(new("flag"), SqlFilterOperator.Equal, bytes), Column("flag")));
    }

    [Fact]
    public void NullForAColumnThatDoesNotAllowItIsRejectedAndTheErrorNamesTheColumn()
    {
        var error = Assert.Throws<ArgumentException>(() => SqlRowRules.CheckValue(null, Column("code")));

        Assert.Contains("code", error.Message);
    }

    [Fact]
    public void ValueOfTheWrongTypeIsRejectedAndTheErrorSaysWhatTheColumnHolds()
    {
        var error = Assert.Throws<ArgumentException>(() => SqlRowRules.CheckValue("many", Column("population")));

        Assert.Contains("population", error.Message);
        Assert.Contains("Int64", error.Message);
        Assert.Contains("stored in", error.Message);
    }

    [Fact]
    public void InsertReturnsTheRowsWithConvertedValues()
    {
        var rows = SqlRowRules.CheckInsert(Table, Names("code", "population"), [["NL", 18], ["BE", null]]);

        Assert.Equal(new object?[] { "NL", 18L }, rows[0]);
        Assert.Equal(new object?[] { "BE", null }, rows[1]);
    }

    [Fact]
    public void InsertErrorNamesTheRowAtFault()
    {
        var error = Assert.Throws<ArgumentException>(
            () => SqlRowRules.CheckInsert(Table, Names("code", "population"), [["NL", 18], ["BE"]]));

        Assert.Contains("Row 2", error.Message);
    }

    [Fact]
    public void InsertThatLeavesOutARequiredColumnIsRejectedAndTheErrorNamesIt()
    {
        var error = Assert.Throws<ArgumentException>(
            () => SqlRowRules.CheckInsert(Table, Names("population"), [[18]]));

        Assert.Contains("code", error.Message);
    }

    [Fact]
    public void UpsertRejectsRowsWithTheSameKeyWhateverTheirOtherValues()
    {
        var error = Assert.Throws<ArgumentException>(
            () => SqlRowRules.CheckUpsert(Table, Names("population", "code"), [[1, "NL"], [2, "BE"], [3, "NL"]]));

        Assert.Contains("Row 3", error.Message);
    }

    [Fact]
    public void UpsertTellsKeysApartThatDifferOnlyInCase()
    {
        SqlRowRules.CheckUpsert(Table, Names("code"), [["NL"], ["nl"]]);
    }

    [Fact]
    public void UpdateReturnsTheValuesConverted()
    {
        var values = SqlRowRules.CheckUpdate(Table, [new SqlColumnValue(new("population"), 5)]);

        Assert.Equal(5L, Assert.Single(values).Value);
    }

    [Theory]
    [InlineData(0, false, null)]
    [InlineData(1, true, null)]
    [InlineData(1, false, -1)]
    public void TargetThatIsUnclearOrImpossibleIsRejected(int filters, bool allRows, int? expected)
    {
        var list = Enumerable.Repeat(new SqlFilter(new("code"), SqlFilterOperator.Equal, "NL"), filters).ToArray();

        Assert.Throws<ArgumentException>(() => SqlRowRules.CheckTarget(list, allRows, expected));
    }

    [Theory]
    [InlineData(1, false, null)]
    [InlineData(0, true, 0)]
    [InlineData(2, false, 5)]
    public void ClearTargetPasses(int filters, bool allRows, int? expected)
    {
        var list = Enumerable.Repeat(new SqlFilter(new("code"), SqlFilterOperator.Equal, "NL"), filters).ToArray();

        SqlRowRules.CheckTarget(list, allRows, expected);
    }

    // Values that have to fit the size of their column

    private static SqlColumn Text(int? maxLength) =>
        new() { Name = new("label"), DataKind = SqlDataKind.String, MaxLength = maxLength };

    private static SqlColumn Number(int? precision, int? scale) =>
        new() { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = precision, Scale = scale };

    [Fact]
    public void TextLongerThanItsColumnHoldsIsRejectedAndTheErrorSaysHowLong()
    {
        Assert.Equal("abc", SqlRowRules.CheckValue("abc", Text(3)));
        Assert.Equal("", SqlRowRules.CheckValue("", Text(3)));
        Assert.Equal(new string('x', 10_000), SqlRowRules.CheckValue(new string('x', 10_000), Text(null)));

        var error = Assert.Throws<ArgumentException>(() => SqlRowRules.CheckValue("abcd", Text(3)));

        Assert.Contains("'label'", error.Message);
        Assert.Contains("4 characters", error.Message);
        Assert.Contains("at most 3", error.Message);
    }

    [Fact]
    public void TextIsMeasuredAsDotNetMeasuresAString()
    {
        // The face is one character to a reader and two to .NET.
        var face = char.ConvertFromUtf32(0x1F600);

        Assert.Equal(face, SqlRowRules.CheckValue(face, Text(2)));
        Assert.Throws<ArgumentException>(() => SqlRowRules.CheckValue(face + face, Text(3)));
    }

    [Fact]
    public void FilterCanCompareWithTextLongerThanTheColumnHolds()
    {
        var filter = new SqlFilter(new("label"), SqlFilterOperator.Equal, "longer than three");

        Assert.Equal("longer than three", SqlRowRules.CheckFilter(filter, Text(3)));
    }

    [Theory]
    [InlineData("12345678.12")]
    [InlineData("-99999999.99")]
    [InlineData("0")]
    [InlineData("0.5")]
    [InlineData("1.50")]
    [InlineData("1.5000000")]
    [InlineData("00012.3")]
    public void NumberThatFitsItsColumnIsAccepted(string number)
    {
        var value = decimal.Parse(number, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(value, SqlRowRules.CheckValue(value, Number(10, 2)));
    }

    [Theory]
    [InlineData("1.239", "3 decimal places")]
    [InlineData("0.001", "3 decimal places")]
    [InlineData("123456789", "9 digits before the decimal point")]
    [InlineData("-123456789.5", "9 digits before the decimal point")]
    public void NumberWithMoreDigitsThanItsColumnHoldsIsRejectedAndTheErrorSaysWhich(string number, string expected)
    {
        var value = decimal.Parse(number, System.Globalization.CultureInfo.InvariantCulture);

        var error = Assert.Throws<ArgumentException>(() => SqlRowRules.CheckValue(value, Number(10, 2)));

        Assert.Contains("'amount'", error.Message);
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void ColumnWhoseScaleIsItsPrecisionHoldsOnlyFractions()
    {
        Assert.Equal(0.12345m, SqlRowRules.CheckValue(0.12345m, Number(5, 5)));
        Assert.Throws<ArgumentException>(() => SqlRowRules.CheckValue(1m, Number(5, 5)));
        Assert.Throws<ArgumentException>(() => SqlRowRules.CheckValue(0.123456m, Number(5, 5)));
    }

    [Fact]
    public void NumberOfAnySizeIsAcceptedByAColumnWithNoPrecision()
    {
        var tiny = 0.0000000000000000000000000001m;

        Assert.Equal(decimal.MaxValue, SqlRowRules.CheckValue(decimal.MaxValue, Number(null, null)));
        Assert.Equal(tiny, SqlRowRules.CheckValue(tiny, Number(null, null)));
    }

    [Fact]
    public void WholeNumberGivenForADecimalColumnIsCheckedLikeAnyOther()
    {
        Assert.Equal(12m, SqlRowRules.CheckValue(12, Number(4, 2)));
        Assert.Throws<ArgumentException>(() => SqlRowRules.CheckValue(123, Number(4, 2)));
    }

    // Keys

    /// <summary>A table whose key is a number and a text, in that order.</summary>
    private static readonly SqlTable Keyed = new()
    {
        Name = new SqlObjectName("warehouse", "prices"),
        Columns =
        [
            new SqlColumn { Name = new("year"), DataKind = SqlDataKind.Int16, IsNullable = false },
            new SqlColumn { Name = new("code"), DataKind = SqlDataKind.String, IsNullable = false },
            new SqlColumn { Name = new("price"), DataKind = SqlDataKind.Decimal },
        ],
        KeyColumns = [new("year"), new("code")],
    };

    [Fact]
    public void KeysAreConvertedToTheTypesOfTheKeyColumns()
    {
        var keys = SqlRowRules.CheckKeys(Keyed, [[2026, "NO"], [2025L, "SE"]]);

        Assert.Equal(new object[][] { [(short)2026, "NO"], [(short)2025, "SE"] }, keys.Select(key => key.ToArray()).ToArray());
        Assert.All(keys, key => Assert.IsType<short>(key[0]));
    }

    [Fact]
    public void KeysAreRefusedWhenThereAreNoneOrTooMany()
    {
        var tooMany = Enumerable.Range(0, GetRowsByKeyQuery.MaxKeys + 1).Select(year => new object?[] { 1, $"c{year}" }).ToArray();

        Assert.Contains("0 keys were given", Assert.Throws<ArgumentException>(() => SqlRowRules.CheckKeys(Keyed, [])).Message);
        Assert.Contains("1001 keys were given", Assert.Throws<ArgumentException>(() => SqlRowRules.CheckKeys(Keyed, tooMany)).Message);
        Assert.Equal(GetRowsByKeyQuery.MaxKeys, SqlRowRules.CheckKeys(Keyed, tooMany[1..]).Count);
    }

    [Fact]
    public void AKeyHasOneValueForEachKeyColumnAndNoneIsMissing()
    {
        var short1 = Assert.Throws<ArgumentException>(() => SqlRowRules.CheckKeys(Keyed, [[2026, "NO"], [2026]]));
        var missing = Assert.Throws<ArgumentException>(() => SqlRowRules.CheckKeys(Keyed, [[2026, null]]));
        var wrongType = Assert.Throws<ArgumentException>(() => SqlRowRules.CheckKeys(Keyed, [["2026", "NO"]]));

        Assert.Contains("Key 2 for warehouse.prices has 1 values, but the table's key has 2 columns", short1.Message);
        Assert.Contains("Key 1 for warehouse.prices has no value for key column 'code'", missing.Message);
        Assert.Contains("'year'", wrongType.Message);
    }

    [Fact]
    public void RowsOfATableWithoutAKeyCannotBeFoundByKey()
    {
        var noKey = new SqlTable { Name = Keyed.Name, Columns = Keyed.Columns };

        var error = Assert.Throws<ArgumentException>(() => SqlRowRules.CheckKeys(noKey, [[2026, "NO"]]));

        Assert.Contains("the table has no key", error.Message);
    }

    [Theory]
    [InlineData(SqlDataKind.Geography)]
    [InlineData(SqlDataKind.Geometry)]
    public void AShapeIsStoredAsItIsWrittenAndIsNeitherComparedNorSorted(SqlDataKind kind)
    {
        var place = new SqlColumn { Name = new("place"), DataKind = kind };

        Assert.Equal("POINT (1 2)", SqlRowRules.CheckValue("point(1 2)", place));
        Assert.Null(SqlRowRules.CheckValue(null, place));
        Assert.Throws<ArgumentException>(() => SqlRowRules.CheckValue("nowhere", place));
        Assert.Throws<ArgumentException>(() => SqlRowRules.CheckValue(12, place));

        Assert.False(SqlRowRules.CanCompare(kind));
        Assert.False(SqlRowRules.CanSort(place));
        Assert.Throws<ArgumentException>(() => SqlRowRules.CheckSort(place));
        var refusal = Assert.Throws<ArgumentException>(
            () => SqlRowRules.CheckFilter(new SqlFilter(new("place"), SqlFilterOperator.Equal, "POINT (1 2)"), place));
        Assert.Equal($"The filter operator Equal cannot be used on column 'place', which holds {kind} values.", refusal.Message);

        // Whether a row has a shape at all can be asked.
        Assert.Null(SqlRowRules.CheckFilter(new SqlFilter(new("place"), SqlFilterOperator.IsNotNull, null), place));
    }

    [Fact]
    public void ColumnsOfRowsToAddAreReturnedAsTheTableHasThemInTheOrderTheyWereNamed()
    {
        var columns = SqlRowRules.CheckInsertColumns(Table, Names("population", "code"));

        Assert.Equal(new[] { "population", "code" }, columns.Select(column => column.Name.Name).ToArray());
        Assert.Equal(new[] { SqlDataKind.Int64, SqlDataKind.String }, columns.Select(column => column.DataKind).ToArray());
    }

    [Fact]
    public void ColumnsOfRowsToAddMustBeOfTheTableNamedOnceAndCoverEveryColumnThatDoesNotAllowNull()
    {
        var leftOut = Assert.Throws<ArgumentException>(() => SqlRowRules.CheckInsertColumns(Table, Names("population")));

        Assert.Equal(
            "Rows for warehouse.countries need a value for every column that does not allow null: code.",
            leftOut.Message);
        Assert.Throws<ArgumentException>(() => SqlRowRules.CheckInsertColumns(Table, Names("code", "missing")));
        Assert.Throws<ArgumentException>(() => SqlRowRules.CheckInsertColumns(Table, Names("code", "code")));
        Assert.Throws<ArgumentException>(() => SqlRowRules.CheckInsertColumns(Table, []));
    }

    [Fact]
    public void RowOfABulkInsertIsConvertedAsAValueIs()
    {
        var columns = SqlRowRules.CheckInsertColumns(Table, Names("code", "population"));

        var row = SqlRowRules.CheckBulkRow(Table, columns, ["NO", 5], 1);

        Assert.Equal(new object?[] { "NO", 5L }, row.ToArray());
    }

    [Fact]
    public void RefusedRowOfABulkInsertSaysWhichRowItWas()
    {
        var columns = SqlRowRules.CheckInsertColumns(Table, Names("code", "population"));

        var value = Assert.Throws<ArgumentException>(
            () => SqlRowRules.CheckBulkRow(Table, columns, ["NO", "many"], 1234567));
        var tooFew = Assert.Throws<ArgumentException>(() => SqlRowRules.CheckBulkRow(Table, columns, ["NO"], 2));
        var missing = Assert.Throws<ArgumentException>(() => SqlRowRules.CheckBulkRow(Table, columns, null, 3));

        Assert.Equal(
            "Row 1234567 for warehouse.countries was refused. A value of type String cannot be stored in column " +
            "'population', which holds Int64 values.",
            value.Message);
        Assert.Equal("Row 2 for warehouse.countries has 1 values, but 2 columns were named.", tooFew.Message);
        Assert.Equal("Row 3 for warehouse.countries is missing.", missing.Message);
    }
}
