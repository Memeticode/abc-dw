using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Transformation;

/// <summary>
/// A cron expression: what is read as one, how it is said in words, and when it is next due
/// and was last due in the time of a time zone, also on the days the clocks are changed.
/// </summary>
public sealed class CronExpressionTests
{
    private static readonly TimeZoneInfo Oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");

    private static DateTimeOffset At(string moment) => DateTimeOffset.Parse(moment, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("0 6 * * *", "Every day at 06:00")]
    [InlineData("0 6,13 * * MON-FRI", "Monday to Friday at 06:00 and 13:00")]
    [InlineData("0 22 * * 1-5", "Monday to Friday at 22:00")]
    [InlineData("0,30 6 * * *", "Every day at 06:00 and 06:30")]
    [InlineData("*/30 8-17 * * *", "Every 30 minutes from 08:00 to 17:59")]
    [InlineData("* * * * *", "Every minute")]
    [InlineData("*/15 * * * *", "Every 15 minutes")]
    [InlineData("*/15 8,12 * * *", "Every 15 minutes in the hours that begin at 08:00 and 12:00")]
    [InlineData("0 * * * *", "Every hour, on the hour")]
    [InlineData("30 * * * *", "Every hour at 30 minutes past the hour")]
    [InlineData("0 */2 * * *", "Every 2 hours")]
    [InlineData("15 */6 * * *", "Every 6 hours at 15 minutes past the hour")]
    [InlineData("0 8-17 * * mon-fri", "Every hour from 08:00 to 17:00, Monday to Friday")]
    [InlineData("5/15 * * * *", "Every day at 05, 20, 35 and 50 minutes past every hour")]
    [InlineData("0 2 1 * *", "On the 1st of every month at 02:00")]
    [InlineData("0 2 1,15 * *", "On the 1st and 15th of every month at 02:00")]
    [InlineData("0 6 */2 * *", "Every 2nd day of every month at 06:00")]
    [InlineData("0 6 * * 0", "On Sunday at 06:00")]
    [InlineData("0 6 * * 7", "On Sunday at 06:00")]
    [InlineData("0 6 * * 6,0", "On Saturday and Sunday at 06:00")]
    [InlineData("0 6 * * MON,WED,FRI", "On Monday, Wednesday and Friday at 06:00")]
    [InlineData("0 6 * 1,7 *", "Every day at 06:00, in January and July")]
    [InlineData("0 6 1 JAN *", "On the 1st of the month at 06:00, in January")]
    public void AnExpressionIsSaidInWords(string expression, string words) =>
        Assert.Equal(words, CronExpression.Parse(expression).Describe());

    [Fact]
    public void AnExpressionThatNamesDaysOfTheMonthAndOfTheWeekIsDueOnEitherAndSaysSo()
    {
        var either = CronExpression.Parse("0 6 1 * MON");
        Assert.Equal("On the 1st of every month, and also on every Monday, at 06:00", either.Describe());

        // Thursday the 1st of January 2026 has passed: the Monday after it comes first, and later the Sunday that is the 1st of February.
        Assert.Equal(At("2026-01-05T06:00+01:00"), either.NextAfter(At("2026-01-01T07:00+01:00"), Oslo));
        Assert.Equal(At("2026-02-01T06:00+01:00"), either.NextAfter(At("2026-01-26T06:00+01:00"), Oslo));

        // A step over every day is no naming of days: with it, the day of the week still has to be the one named.
        var both = CronExpression.Parse("0 6 */2 * MON");
        Assert.Equal(At("2026-01-05T06:00+01:00"), both.NextAfter(At("2026-01-01T07:00+01:00"), Oslo));
        Assert.Equal(At("2026-01-19T06:00+01:00"), both.NextAfter(At("2026-01-05T06:00+01:00"), Oslo));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0 6 * *")]
    [InlineData("0 6 * * * *")]
    [InlineData("@daily")]
    [InlineData("60 6 * * *")]
    [InlineData("0 24 * * *")]
    [InlineData("0 6 0 * *")]
    [InlineData("0 6 32 * *")]
    [InlineData("0 6 * 13 *")]
    [InlineData("0 6 * * 8")]
    [InlineData("0 6 * * MONDAY")]
    [InlineData("0 6 * MON *")]
    [InlineData("*/0 * * * *")]
    [InlineData("0 6 5-1 * *")]
    [InlineData("0 6 1,,2 * *")]
    [InlineData("0 6 1-2-3 * *")]
    [InlineData("0 6 L * *")]
    [InlineData("0 6 ? * MON")]
    [InlineData("-5 6 * * *")]
    [InlineData("0 6 31 2 *")]
    [InlineData("0 6 31 4,6 *")]
    public void WhatIsNoExpressionIsRefusedInWords(string expression)
    {
        var refused = Assert.Throws<ArgumentException>(() => CronExpression.Parse(expression));
        Assert.False(string.IsNullOrWhiteSpace(refused.Message));
    }

    [Fact]
    public void AnExpressionIsReadWhateverItsSpacingAndTheCaseOfItsNames()
    {
        Assert.Equal("0 6 * jan Mon", CronExpression.Parse("  0   6 *\tjan Mon ").Text);
        Assert.Equal("On Monday at 06:00, in January", CronExpression.Parse("0 6 * jan Mon").Describe());

        // What is refused says what was wrong, for whoever wrote it.
        Assert.Contains("has five fields", Assert.Throws<ArgumentException>(() => CronExpression.Parse("0 6 * *")).Message);
        Assert.Contains("'25' is not what the hour", Assert.Throws<ArgumentException>(() => CronExpression.Parse("0 25 * * *")).Message);
        Assert.Contains("is never due", Assert.Throws<ArgumentException>(() => CronExpression.Parse("0 6 31 2 *")).Message);

        // The 29th of February comes, if not every year, and the 31st does where a month that has one is named with it.
        CronExpression.Parse("0 6 29 2 *");
        CronExpression.Parse("0 6 31 2,3 *");
    }

    [Fact]
    public void AnExpressionIsNextDueAtTheFirstMomentAfterAnotherThatItNames()
    {
        var mornings = CronExpression.Parse("0 6 * * *");
        Assert.Equal(At("2026-01-10T06:00+01:00"), mornings.NextAfter(At("2026-01-10T05:00+01:00"), Oslo));

        // A moment it is due at is not its own next, and a second into it is past it.
        Assert.Equal(At("2026-01-11T06:00+01:00"), mornings.NextAfter(At("2026-01-10T06:00+01:00"), Oslo));
        Assert.Equal(At("2026-01-11T06:00+01:00"), mornings.NextAfter(At("2026-01-10T06:00:01+01:00"), Oslo));

        // The time is the time zone's, whatever offset the moment is given with.
        Assert.Equal(At("2026-01-10T06:00+01:00"), mornings.NextAfter(At("2026-01-10T03:30Z"), Oslo));
        Assert.Equal(At("2026-01-10T06:00Z"), mornings.NextAfter(At("2026-01-10T06:30+01:00"), TimeZoneInfo.Utc));

        // Across a weekend, a month, and to a day that comes every fourth year.
        Assert.Equal(At("2026-01-12T06:00+01:00"), CronExpression.Parse("0 6 * * MON-FRI").NextAfter(At("2026-01-09T06:00+01:00"), Oslo));
        Assert.Equal(At("2026-02-01T02:00+01:00"), CronExpression.Parse("0 2 1 * *").NextAfter(At("2026-01-01T02:00+01:00"), Oslo));
        Assert.Equal(At("2028-02-29T06:00+01:00"), CronExpression.Parse("0 6 29 2 *").NextAfter(At("2026-01-01T00:00+01:00"), Oslo));
        Assert.Equal(At("2026-01-10T08:30+01:00"), CronExpression.Parse("*/30 8-17 * * *").NextAfter(At("2026-01-10T08:00+01:00"), Oslo));
        Assert.Equal(At("2026-01-11T08:00+01:00"), CronExpression.Parse("*/30 8-17 * * *").NextAfter(At("2026-01-10T17:30+01:00"), Oslo));
    }

    [Fact]
    public void ATimeTheClocksSkipIsDueWhenTheyHaveSkippedItAndOneTheyShowTwiceIsDueOnce()
    {
        var nightly = CronExpression.Parse("30 2 * * *");

        // On the 29th of March 2026 the clocks in Oslo go from 02:00 to 03:00: there is no 02:30 that night.
        Assert.Equal(At("2026-03-29T03:00+02:00"), nightly.NextAfter(At("2026-03-28T03:00+01:00"), Oslo));
        Assert.Equal(At("2026-03-30T02:30+02:00"), nightly.NextAfter(At("2026-03-29T03:00+02:00"), Oslo));
        Assert.Equal(At("2026-03-29T03:00+02:00"), CronExpression.Parse("* * * * *").NextAfter(At("2026-03-29T01:59+01:00"), Oslo));

        // On the 25th of October 2026 they go from 03:00 back to 02:00: 02:30 comes twice, and is due the first time.
        Assert.Equal(At("2026-10-25T02:30+02:00"), nightly.NextAfter(At("2026-10-24T03:00+02:00"), Oslo));
        Assert.Equal(At("2026-10-26T02:30+01:00"), nightly.NextAfter(At("2026-10-25T02:30+02:00"), Oslo));
        Assert.Equal(At("2026-10-26T02:30+01:00"), nightly.NextAfter(At("2026-10-25T02:10+01:00"), Oslo));

        // Something that is due every hour is not due twice in the hour that comes twice.
        var hourly = CronExpression.Parse("0 * * * *");
        Assert.Equal(At("2026-10-25T02:00+02:00"), hourly.NextAfter(At("2026-10-25T01:00+02:00"), Oslo));
        Assert.Equal(At("2026-10-25T03:00+01:00"), hourly.NextAfter(At("2026-10-25T02:00+02:00"), Oslo));
    }

    [Fact]
    public void AnExpressionWasLastDueAtTheLastMomentAtOrBeforeAnotherThatItNames()
    {
        var mornings = CronExpression.Parse("0 6 * * *");
        Assert.Equal(At("2026-01-10T06:00+01:00"), mornings.LastAtOrBefore(At("2026-01-10T07:00+01:00"), Oslo));

        // A moment it is due at is its own last, and a second before it is not there yet.
        Assert.Equal(At("2026-01-10T06:00+01:00"), mornings.LastAtOrBefore(At("2026-01-10T06:00+01:00"), Oslo));
        Assert.Equal(At("2026-01-09T06:00+01:00"), mornings.LastAtOrBefore(At("2026-01-10T05:59:59+01:00"), Oslo));

        // The time is the time zone's, whatever offset the moment is given with.
        Assert.Equal(At("2026-01-09T06:00+01:00"), mornings.LastAtOrBefore(At("2026-01-10T04:30Z"), Oslo));
        Assert.Equal(At("2026-01-10T06:00Z"), mornings.LastAtOrBefore(At("2026-01-10T07:30+01:00"), TimeZoneInfo.Utc));

        // Back across a weekend, a month, and to a day that comes every fourth year.
        Assert.Equal(At("2026-01-09T06:00+01:00"), CronExpression.Parse("0 6 * * MON-FRI").LastAtOrBefore(At("2026-01-12T05:00+01:00"), Oslo));
        Assert.Equal(At("2026-01-01T02:00+01:00"), CronExpression.Parse("0 2 1 * *").LastAtOrBefore(At("2026-01-31T23:00+01:00"), Oslo));
        Assert.Equal(At("2024-02-29T06:00+01:00"), CronExpression.Parse("0 6 29 2 *").LastAtOrBefore(At("2026-12-31T00:00+01:00"), Oslo));
        Assert.Equal(At("2026-01-09T17:30+01:00"), CronExpression.Parse("*/30 8-17 * * *").LastAtOrBefore(At("2026-01-10T07:59+01:00"), Oslo));

        // The night the clocks skip 02:30 it was due when they had skipped it, and the night they show it twice, the first time.
        var nightly = CronExpression.Parse("30 2 * * *");
        Assert.Equal(At("2026-03-28T02:30+01:00"), nightly.LastAtOrBefore(At("2026-03-29T01:59+01:00"), Oslo));
        Assert.Equal(At("2026-03-29T03:00+02:00"), nightly.LastAtOrBefore(At("2026-03-29T03:10+02:00"), Oslo));
        Assert.Equal(At("2026-10-24T02:30+02:00"), nightly.LastAtOrBefore(At("2026-10-25T02:10+02:00"), Oslo));
        Assert.Equal(At("2026-10-25T02:30+02:00"), nightly.LastAtOrBefore(At("2026-10-25T02:10+01:00"), Oslo));
        Assert.Equal(At("2026-10-25T02:30+02:00"), nightly.LastAtOrBefore(At("2026-10-25T02:40+01:00"), Oslo));
    }

    [Theory]
    [InlineData("* * * * *")]
    [InlineData("*/7 * * * *")]
    [InlineData("0 * * * *")]
    [InlineData("30 2 * * *")]
    [InlineData("0 6,13 * * MON-FRI")]
    [InlineData("15 3 1,15 * *")]
    [InlineData("0 6 1 * MON")]
    [InlineData("45 23 31 * *")]
    [InlineData("0 0 29 2 *")]
    public void WhenAnExpressionWasLastDueAndWhenItIsNextDueAgree(string expression)
    {
        var cron = CronExpression.Parse(expression);

        // Moments at odd distances, through both nights of 2026 on which the clocks in Oslo are changed.
        foreach (var start in new[] { At("2026-03-27T00:00:20+01:00"), At("2026-10-23T00:00:20+02:00"), At("2026-06-30T12:00+02:00") })
        {
            for (var moment = start; moment < start.AddDays(4); moment = moment.AddMinutes(37))
            {
                var last = cron.LastAtOrBefore(moment, Oslo);

                // It is a moment the expression is due at, and none comes between it and the moment.
                Assert.NotNull(last);
                Assert.True(last <= moment);
                Assert.Equal(last, cron.NextAfter(last.Value.AddSeconds(-1), Oslo));
                Assert.True(cron.NextAfter(last.Value, Oslo) > moment, $"{expression} at {moment:o}: last {last:o}");
            }
        }
    }
}
