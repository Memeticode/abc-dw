using Xunit;

namespace AbcDw.Core.Tests.Deployment;

/// <summary>The rules an environment variable is held to, and how its value is written and read.</summary>
public sealed class EnvironmentVariableTests
{
    private static EnvironmentVariable Variable(EnvironmentVariableKind kind, string value, string name = "retention_days") =>
        new() { Name = name, Kind = kind, Value = value };

    [Theory]
    [InlineData("retention_days")]
    [InlineData("a")]
    [InlineData("rate2")]
    public void NameOfLowerCaseLettersDigitsAndUnderscoresThatStartsWithALetterIsTaken(string name) =>
        Variable(EnvironmentVariableKind.Integer, "1", name).Check();

    [Theory]
    [InlineData("")]
    [InlineData("Retention")]
    [InlineData("retention days")]
    [InlineData("retention-days")]
    [InlineData("_retention")]
    [InlineData("2nd_rate")]
    [InlineData("rétention")]
    [InlineData("retention_days\n")]
    public void AnyOtherNameIsRefusedWithHowANameIsWritten(string name)
    {
        var refusal = Assert.Throws<ArgumentException>(() => Variable(EnvironmentVariableKind.Integer, "1", name).Check());

        Assert.Contains("lower-case ASCII letters, digits, and underscores, and starts with a letter", refusal.Message);
    }

    [Fact]
    public void NameAndValueHaveALongest()
    {
        Variable(EnvironmentVariableKind.Text, new string('v', EnvironmentVariable.MaxValueLength), new string('n', EnvironmentVariable.MaxNameLength))
            .Check();

        Assert.Throws<ArgumentException>(
            () => Variable(EnvironmentVariableKind.Text, "v", new string('n', EnvironmentVariable.MaxNameLength + 1)).Check());
        var tooLong = Assert.Throws<ArgumentException>(
            () => Variable(EnvironmentVariableKind.Text, new string('v', EnvironmentVariable.MaxValueLength + 1)).Check());
        Assert.Equal(
            "The value of environment variable 'retention_days' has 2001 characters. The most allowed is 2000.", tooLong.Message);
    }

    public static TheoryData<EnvironmentVariableKind, string, object, string> Written => new()
    {
        { EnvironmentVariableKind.Text, " as it is ", " as it is ", " as it is " },
        { EnvironmentVariableKind.Text, "", "", "" },
        { EnvironmentVariableKind.Integer, " 365 ", 365L, "365" },
        { EnvironmentVariableKind.Integer, "-7", -7L, "-7" },
        { EnvironmentVariableKind.Integer, "9223372036854775807", long.MaxValue, "9223372036854775807" },
        { EnvironmentVariableKind.Decimal, "0.210", 0.210m, "0.210" },
        { EnvironmentVariableKind.Decimal, "-12", -12m, "-12" },
        { EnvironmentVariableKind.Date, " 2026-07-01", new DateOnly(2026, 7, 1), "2026-07-01" },
        { EnvironmentVariableKind.Boolean, "TRUE", true, "true" },
        { EnvironmentVariableKind.Boolean, "false", false, "false" },
    };

    [Theory]
    [MemberData(nameof(Written))]
    public void ValueIsReadAsWhatItIsAndKeptTheOneWayItIsWritten(
        EnvironmentVariableKind kind, string value, object read, string kept)
    {
        var variable = Variable(kind, value);

        variable.Check();

        Assert.Equal(read, variable.Read());
        Assert.Equal(kept, variable.Written().Value);
    }

    [Theory]
    [InlineData(EnvironmentVariableKind.Integer, "thirty", "An integer is written as digits")]
    [InlineData(EnvironmentVariableKind.Integer, "30.5", "An integer is written as digits")]
    [InlineData(EnvironmentVariableKind.Integer, "9223372036854775808", "An integer is written as digits")]
    [InlineData(EnvironmentVariableKind.Decimal, "0,21", "A decimal is written as digits with a point before its decimals")]
    [InlineData(EnvironmentVariableKind.Date, "01/07/2026", "A date is written as year, month, and day")]
    [InlineData(EnvironmentVariableKind.Date, "2026-07-01T00:00:00", "A date is written as year, month, and day")]
    [InlineData(EnvironmentVariableKind.Boolean, "yes", "It is written as true or false.")]
    public void ValueThatIsNotOfItsKindIsRefusedWithHowOneIsWritten(EnvironmentVariableKind kind, string value, string how)
    {
        var refusal = Assert.Throws<ArgumentException>(() => Variable(kind, value).Check());

        Assert.StartsWith($"'{value}' is not a value environment variable 'retention_days' can have. ", refusal.Message);
        Assert.Contains(how, refusal.Message);
    }

    [Theory]
    [InlineData(EnvironmentVariableKind.Integer)]
    [InlineData(EnvironmentVariableKind.Decimal)]
    [InlineData(EnvironmentVariableKind.Date)]
    [InlineData(EnvironmentVariableKind.Boolean)]
    public void OnlyTextCanBeEmpty(EnvironmentVariableKind kind)
    {
        var refusal = Assert.Throws<ArgumentException>(() => Variable(kind, "  ").Check());

        Assert.StartsWith("Environment variable 'retention_days' is given no value. ", refusal.Message);
    }

    [Fact]
    public void KindThatIsNoneThereIsAndADescriptionThatBreaksARuleAreRefused()
    {
        Assert.Throws<ArgumentException>(() => Variable((EnvironmentVariableKind)42, "1").Check());
        Assert.Throws<ArgumentException>(
            () => (Variable(EnvironmentVariableKind.Integer, "1") with { Description = new string('d', DescriptionRules.MaxLength + 1) })
                .Check());
    }

    [Fact]
    public void DescriptionThatSaysNothingIsKeptAsNone() =>
        Assert.Null((Variable(EnvironmentVariableKind.Integer, "1") with { Description = "  " }).Written().Description);
}
