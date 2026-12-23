using AbcDw.Semantic;
using Xunit;

namespace AbcDw.Core.Tests.Semantic.Model;

/// <summary>How a stated value is written as text, for each kind.</summary>
public sealed class ValueTextTests
{
    [Theory]
    [InlineData(ValueKind.Text, "open")]
    [InlineData(ValueKind.Text, "")]
    [InlineData(ValueKind.WholeNumber, "42")]
    [InlineData(ValueKind.WholeNumber, "-7")]
    [InlineData(ValueKind.Number, "1234.5")]
    [InlineData(ValueKind.Number, "-0.25")]
    [InlineData(ValueKind.Number, "42")]
    [InlineData(ValueKind.Boolean, "true")]
    [InlineData(ValueKind.Boolean, "false")]
    [InlineData(ValueKind.Date, "2026-03-01")]
    [InlineData(ValueKind.DateTime, "2026-03-01T14:30:00")]
    [InlineData(ValueKind.DateTime, "2026-03-01T14:30:00.125")]
    public void AValueWrittenTheOneWayItsKindIsWrittenReads(ValueKind kind, string text)
    {
        Assert.True(ValueText.Reads(kind, text));
    }

    [Theory]
    [InlineData(ValueKind.WholeNumber, "")]
    [InlineData(ValueKind.WholeNumber, "4.2")]
    [InlineData(ValueKind.WholeNumber, "1,000")]
    [InlineData(ValueKind.WholeNumber, " 42")]
    [InlineData(ValueKind.Number, "1,234.5")]
    [InlineData(ValueKind.Number, "1e3")]
    [InlineData(ValueKind.Number, "twelve")]
    [InlineData(ValueKind.Boolean, "True")]
    [InlineData(ValueKind.Boolean, "yes")]
    [InlineData(ValueKind.Date, "03/01/2026")]
    [InlineData(ValueKind.Date, "2026-3-1")]
    [InlineData(ValueKind.Date, "2026-02-30")]
    [InlineData(ValueKind.DateTime, "2026-03-01")]
    [InlineData(ValueKind.DateTime, "2026-03-01 14:30:00")]
    [InlineData(ValueKind.JSON, "{}")]
    [InlineData((ValueKind)99, "anything")]
    public void AValueWrittenAnotherWayDoesNotRead(ValueKind kind, string text)
    {
        Assert.False(ValueText.Reads(kind, text));
    }

    [Fact]
    public void EveryKindSaysHowItIsWritten()
    {
        foreach (var kind in Enum.GetValues<ValueKind>())
        {
            Assert.False(string.IsNullOrWhiteSpace(ValueText.WritingOf(kind)));
        }

        Assert.Equal("a date such as 2026-03-01", ValueText.WritingOf(ValueKind.Date));
        Assert.True(ValueText.Reads(ValueKind.Date, "2026-03-01"));
        Assert.True(ValueText.Reads(ValueKind.DateTime, "2026-03-01T14:30:00"));
        Assert.True(ValueText.Reads(ValueKind.Number, "1234.5"));
        Assert.True(ValueText.Reads(ValueKind.WholeNumber, "42"));
    }
}
