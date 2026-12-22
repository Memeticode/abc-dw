using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Transformation;

/// <summary>
/// A schedule of refreshes: the rules it keeps, when it is due in words and as a moment, and
/// when two say the same.
/// </summary>
public sealed class DataRefreshScheduleTests
{
    private static readonly DataRefreshSchedule Nightly = new()
    {
        Id = "nightly", Cron = "0 6 * * MON-FRI", TimeZone = "Europe/Oslo", All = true,
    };

    private static readonly DataRefreshSchedule Sales = new()
    {
        Id = "sales_hourly", Cron = "0 * * * *", TimeZone = "UTC", TransformationIds = ["sales", "customers"], WithDownstream = true,
    };

    [Fact]
    public void AScheduleSaysWhenItIsDueInWordsAndAsAMoment()
    {
        Nightly.Check();
        Sales.Check();
        Assert.Equal("Monday to Friday at 06:00 (Europe/Oslo)", Nightly.Describe());
        Assert.Equal("Every hour, on the hour (UTC)", Sales.Describe());

        // Friday morning has passed: Monday morning in Oslo is next, which in July is two hours ahead of UTC.
        Assert.Equal(
            new DateTimeOffset(2026, 7, 13, 4, 0, 0, TimeSpan.Zero), Nightly.NextAfter(new DateTimeOffset(2026, 7, 10, 12, 0, 0, TimeSpan.Zero)));

        // One that is switched off still says when it would be due: whether it is, is for what starts runs to look at.
        Assert.NotNull((Nightly with { IsEnabled = false }).NextAfter(DateTimeOffset.UtcNow));
    }

    public static TheoryData<DataRefreshSchedule, string> Broken => new()
    {
        { Nightly with { Id = "" }, "The schedule ID ''" },
        { Nightly with { Id = "Nightly" }, "The schedule ID 'Nightly'" },
        { Nightly with { Id = new string('n', DataRefreshSchedule.MaxIdLength + 1) }, "must be 1 to 63 characters" },
        { Nightly with { Description = new string('d', DescriptionRules.MaxLength + 1) }, "schedule 'nightly'" },
        { Nightly with { Cron = "0 6 * *" }, "has five fields" },
        { Nightly with { Cron = "0 25 * * *" }, "'25' is not what the hour" },
        { Nightly with { TimeZone = "" }, "is not a time zone" },
        { Nightly with { TimeZone = "Nowhere/Land" }, "'Nowhere/Land' is not a time zone" },
        { Nightly with { TimeZone = "W. Europe Standard Time" }, "Name it as the tz database does" },
        { Nightly with { All = false }, "names no transformation and does not say to refresh everything" },
        { Sales with { All = true }, "says to refresh everything and also names transformations" },
        { Nightly with { WithUpstream = true }, "has nothing more to take along" },
        { Sales with { TransformationIds = ["sales", "Sales"] }, "'Sales'" },
        { Sales with { TransformationIds = ["sales", "sales"] }, "names transformation 'sales' twice" },
    };

    [Theory]
    [MemberData(nameof(Broken))]
    public void AScheduleThatBreaksARuleIsRefusedInWords(DataRefreshSchedule schedule, string why) =>
        Assert.Contains(why, Assert.Throws<ArgumentException>(schedule.Check).Message);

    [Fact]
    public void TwoSchedulesSayTheSameWhateverTheirOwnersWhenAllElseOfThemIsTheSame()
    {
        Assert.True(Sales.SaysWhat(Sales with { Owner = "ada", TransformationIds = ["sales", "customers"] }));
        Assert.False(Sales.SaysWhat(Sales with { TransformationIds = ["customers", "sales"] }));
        Assert.False(Sales.SaysWhat(Sales with { Cron = "30 * * * *" }));
        Assert.False(Sales.SaysWhat(Sales with { IsEnabled = false }));
        Assert.False(Sales.SaysWhat(Sales with { Description = "Every hour." }));
        Assert.False(Sales.SaysWhat(Sales with { WithDownstream = false }));
    }
}
