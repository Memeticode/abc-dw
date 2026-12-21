using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Sql.Rows;

public sealed class SqlValueTextTests
{
    private static SqlColumn Column(SqlDataKind kind) => new() { Name = new("c"), DataKind = kind };

    private static object Read(string text, SqlDataKind kind) => SqlValueText.Read(text, Column(kind));

    private static void AssertRefused(string text, SqlDataKind kind) =>
        Assert.Throws<ArgumentException>(() => Read(text, kind));

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData(" False ", false)]
    public void ABooleanIsTrueOrFalseInCapitalsOrNot(string text, bool expected)
    {
        Assert.Equal(expected, Read(text, SqlDataKind.Boolean));
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("1")]
    [InlineData("")]
    public void NothingElseIsABoolean(string text) => AssertRefused(text, SqlDataKind.Boolean);

    [Theory]
    [InlineData(SqlDataKind.Int16)]
    [InlineData(SqlDataKind.Int32)]
    [InlineData(SqlDataKind.Int64)]
    public void AWholeNumberIsDigitsWithASignInFront(SqlDataKind kind)
    {
        Assert.Equal(42L, Read("42", kind));
        Assert.Equal(-7L, Read(" -7 ", kind));
        Assert.IsType<long>(Read("42", kind));

        AssertRefused("1.0", kind);
        AssertRefused("1,000", kind);
        AssertRefused("1 000", kind);
        AssertRefused("twelve", kind);
        AssertRefused("9223372036854775808", kind);
    }

    [Fact]
    public void ANumberWithDecimalsHasAPointBeforeThemAndNothingBetweenItsDigits()
    {
        Assert.Equal(12.5m, Read("12.5", SqlDataKind.Decimal));
        Assert.Equal(1500m, Read("1.5E3", SqlDataKind.Decimal));
        Assert.Equal(-0.25, Read("-0.25", SqlDataKind.Float64));
        Assert.Equal(0.5, Read("0.5", SqlDataKind.Float32));
        Assert.IsType<double>(Read("0.5", SqlDataKind.Float32));

        // A comma is never read as a decimal point, nor passed over between digits.
        foreach (var kind in new[] { SqlDataKind.Decimal, SqlDataKind.Float32, SqlDataKind.Float64 })
        {
            AssertRefused("12,5", kind);
            AssertRefused("1,234.5", kind);
            AssertRefused("1 234.5", kind);
            AssertRefused("", kind);
        }
    }

    [Fact]
    public void TextIsKeptWithEverySpaceItHas()
    {
        Assert.Equal("  spaced  ", Read("  spaced  ", SqlDataKind.String));
        Assert.Equal("", Read("", SqlDataKind.String));
    }

    [Fact]
    public void AUuidAndBinaryAreReadAsTheyAreWritten()
    {
        var id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

        Assert.Equal(id, Read(" 0f8fad5b-d9cb-469f-a165-70867728950e ", SqlDataKind.Uuid));
        Assert.Equal(new byte[] { 1, 2, 3 }, Read("AQID", SqlDataKind.Binary));

        AssertRefused("0f8fad5b", SqlDataKind.Uuid);
        AssertRefused("***", SqlDataKind.Binary);
    }

    [Fact]
    public void ADateIsYearMonthAndDay()
    {
        Assert.Equal(new DateOnly(2026, 3, 31), Read("2026-03-31", SqlDataKind.Date));
    }

    [Theory]
    [InlineData("31/03/2026")]
    [InlineData("03/31/2026")]
    [InlineData("03/04/2026")]
    [InlineData("31.03.2026")]
    [InlineData("2026-3-1")]
    [InlineData("20260331")]
    [InlineData("2026-03-31T00:00:00")]
    [InlineData("31 March 2026")]
    public void ADateWrittenAnyOtherWayIsRefused(string text) => AssertRefused(text, SqlDataKind.Date);

    [Fact]
    public void ATimeIsHoursAndMinutesWithOrWithoutSeconds()
    {
        Assert.Equal(new TimeOnly(13, 45), Read("13:45", SqlDataKind.Time));
        Assert.Equal(new TimeOnly(13, 45, 30), Read("13:45:30", SqlDataKind.Time));
        Assert.Equal(new TimeOnly(13, 45, 30, 500), Read("13:45:30.5", SqlDataKind.Time));
        Assert.Equal(new TimeOnly(13, 45, 30).Add(TimeSpan.FromTicks(1234567)), Read("13:45:30.1234567", SqlDataKind.Time));

        AssertRefused("1:45 PM", SqlDataKind.Time);
        AssertRefused("25:00", SqlDataKind.Time);
        AssertRefused("13.45", SqlDataKind.Time);
        AssertRefused("1345", SqlDataKind.Time);
    }

    [Theory]
    [InlineData("2026-03-31T13:45:00", 13, 45, 0)]
    [InlineData("2026-03-31 13:45:00", 13, 45, 0)]
    [InlineData("2026-03-31T13:45", 13, 45, 0)]
    [InlineData("2026-03-31 13:45:07", 13, 45, 7)]
    [InlineData("2026-03-31", 0, 0, 0)]
    public void ADateAndTimeIsTheDateThenTheTime(string text, int hour, int minute, int second)
    {
        var moment = Assert.IsType<DateTime>(Read(text, SqlDataKind.DateTime));

        Assert.Equal(new DateTime(2026, 3, 31, hour, minute, second), moment);
        Assert.Equal(DateTimeKind.Unspecified, moment.Kind);
    }

    [Fact]
    public void TheDecimalsOfASecondAreKept()
    {
        var expected = new DateTime(2026, 3, 31, 13, 45, 0).AddTicks(1234567);

        Assert.Equal(expected, Read("2026-03-31T13:45:00.1234567", SqlDataKind.DateTime));
        Assert.Equal(
            new DateTimeOffset(expected, TimeSpan.Zero), Read("2026-03-31T13:45:00.1234567Z", SqlDataKind.DateTimeOffset));
    }

    [Theory]
    [InlineData("03/04/2026")]
    [InlineData("03/04/2026 13:45")]
    [InlineData("31.03.2026 13:45")]
    [InlineData("2026-03-31T13:45:00Z")]
    [InlineData("2026-03-31T13:45:00+02:00")]
    [InlineData("2026-03-31T1:45 PM")]
    [InlineData("March 31, 2026")]
    public void ADateAndTimeWrittenAnyOtherWayOrWithATimeZoneIsRefused(string text) =>
        AssertRefused(text, SqlDataKind.DateTime);

    [Theory]
    [InlineData("2026-03-31T13:45:00+02:00", 11)]
    [InlineData("2026-03-31 13:45:00+02:00", 11)]
    [InlineData("2026-03-31T13:45+02:00", 11)]
    [InlineData("2026-03-31T13:45:00-05:00", 18)]
    [InlineData("2026-03-31T13:45:00Z", 13)]
    [InlineData("2026-03-31T13:45:00", 13)]
    public void AMomentSaysHowFarItIsFromUtcAndIsTakenAsUtcWhenItDoesNot(string text, int hourInUtc)
    {
        var instant = Assert.IsType<DateTimeOffset>(Read(text, SqlDataKind.DateTimeOffset));

        Assert.Equal(new DateTime(2026, 3, 31, hourInUtc, 45, 0), instant.UtcDateTime);
    }

    [Fact]
    public void AMomentThatIsADateAloneIsTheStartOfThatDayInUtc()
    {
        var instant = Assert.IsType<DateTimeOffset>(Read("2026-03-31", SqlDataKind.DateTimeOffset));

        Assert.Equal(new DateTime(2026, 3, 31), instant.UtcDateTime);
    }

    [Theory]
    [InlineData("03/04/2026 13:45")]
    [InlineData("31/03/2026")]
    [InlineData("2026-03-31T13:45:00 PM")]
    public void AMomentWrittenAnyOtherWayIsRefused(string text) => AssertRefused(text, SqlDataKind.DateTimeOffset);

    [Theory]
    [InlineData("{\"a\": 1}")]
    [InlineData("[1, 2]")]
    [InlineData("42")]
    [InlineData("\"text\"")]
    public void JsonIsKeptAsItIsWritten(string text)
    {
        Assert.Equal(text, Read(text, SqlDataKind.JSON));
    }

    [Theory]
    [InlineData("{a: 1}")]
    [InlineData("not json")]
    [InlineData("{\"a\": 1,}")]
    [InlineData("")]
    public void TextThatIsNotJsonIsRefusedForAJsonColumn(string text)
    {
        var refusal = Assert.Throws<ArgumentException>(() => Read(text, SqlDataKind.JSON));

        Assert.Equal("The value for column 'c' is not valid JSON.", refusal.Message);
    }

    [Fact]
    public void ARefusalSaysTheValueTheColumnWhatItHoldsAndHowThatIsWritten()
    {
        var refusal = Assert.Throws<ArgumentException>(() => Read("31/03/2026", SqlDataKind.Date));

        Assert.Equal(
            "'31/03/2026' is not a valid value for column 'c', which holds Date values, written like 2026-03-31.",
            refusal.Message);
    }

    [Fact]
    public void ARefusalRepeatsOnlyTheStartOfALongValue()
    {
        var refusal = Assert.Throws<ArgumentException>(() => Read(new string('x', 500), SqlDataKind.Int32));

        Assert.StartsWith($"'{new string('x', 60)}…' is not a valid value", refusal.Message);
    }

    [Fact]
    public void AShapeIsItsWellKnownTextAndIsReturnedAsShapesAreWritten()
    {
        Assert.Equal("POINT (4.47917 51.9225)", Read(" point(4.47917 51.9225) ", SqlDataKind.Geography));
        Assert.Equal("SRID=28992;LINESTRING (0 0, 3 4)", Read("SRID=28992;LINESTRING(0 0,3 4)", SqlDataKind.Geometry));

        var refusal = Assert.Throws<ArgumentException>(() => Read("4.47917, 51.9225", SqlDataKind.Geography));

        Assert.Equal(
            "'4.47917, 51.9225' is not a valid value for column 'c', which holds Geography values, written like " +
            "POINT (4.47917 51.9225). The name of a form is expected at character 1, such as POINT, LINESTRING, or POLYGON.",
            refusal.Message);
    }
}
