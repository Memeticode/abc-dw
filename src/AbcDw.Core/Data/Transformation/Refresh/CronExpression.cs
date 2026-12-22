using System.Globalization;

namespace AbcDw;

/// <summary>
/// When something is due, again and again, written as a cron expression: five fields that
/// name the minutes, the hours, the days of the month, the months, and the days of the week
/// it is due in, such as <c>0 6 * * MON-FRI</c> for six in the morning from Monday to Friday.
/// </summary>
/// <remarks>
/// <para>
/// It is the cron of a Unix system and nothing more. A field is <c>*</c> for every value, one
/// value, a range such as <c>8-17</c>, a step such as <c>*/15</c> or <c>8-17/2</c>, or a list
/// of those separated by commas. Months and days of the week can be named by their first
/// three letters in English, in capitals or not, and Sunday is 0 or 7. There are no seconds,
/// no years, no words such as <c>@daily</c>, and none of the letters other schedulers add.
/// </para>
/// <para>
/// Where an expression names days of the month and days of the week both, it is due on a day
/// that is either: <c>0 6 1 * MON</c> is the first of every month and every Monday. That is
/// what cron has always meant by it, and what <see cref="Describe"/> says.
/// </para>
/// <para>
/// An expression is read in the time of a time zone. A time of day that the change to summer
/// time skips is due at the first moment after the gap, and one that the change back makes
/// occur twice is due the first time only.
/// </para>
/// </remarks>
public sealed class CronExpression
{
    private static readonly string[] MonthNames =
        ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC"];

    private static readonly string[] DayNames = ["SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT"];

    private static readonly string[] DaysInWords =
        ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

    /// <summary>How far ahead a due moment is looked for. An expression that names a day there is, is due well within it.</summary>
    private const int YearsAhead = 12;

    private readonly Field _minutes;
    private readonly Field _hours;
    private readonly Field _daysOfMonth;
    private readonly Field _months;
    private readonly Field _daysOfWeek;

    private CronExpression(string text, Field minutes, Field hours, Field daysOfMonth, Field months, Field daysOfWeek)
    {
        Text = text;
        _minutes = minutes;
        _hours = hours;
        _daysOfMonth = daysOfMonth;
        _months = months;
        _daysOfWeek = daysOfWeek;
    }

    /// <summary>The expression as it was written, with one space between its fields.</summary>
    public string Text { get; }

    /// <summary>Reads an expression.</summary>
    /// <exception cref="ArgumentException">
    /// It has not five fields, a field is not written as one is, names a value its field does
    /// not have, or the expression names a day that never comes, such as the 31st of February.
    /// The message says which, for whoever wrote it.
    /// </exception>
    public static CronExpression Parse(string? text)
    {
        var fields = (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5)
        {
            throw new ArgumentException(
                "A cron expression has five fields, separated by spaces: minute, hour, day of the month, month, and day of the " +
                $"week, such as 0 6 * * MON-FRI. This one has {fields.Length}.");
        }

        var months = Field.Read(fields[3], "month", 1, 12, MonthNames, 1);
        var daysOfMonth = Field.Read(fields[2], "day of the month", 1, 31, null, 0);
        var expression = new CronExpression(
            string.Join(' ', fields),
            Field.Read(fields[0], "minute", 0, 59, null, 0),
            Field.Read(fields[1], "hour", 0, 23, null, 0),
            daysOfMonth,
            months,
            Field.Read(fields[4], "day of the week", 0, 7, DayNames, 0, sundayIsAlsoSeven: true));

        // A day of the month that no month it names has, with no day of the week to be due on in its place.
        if (!daysOfMonth.StartsWithStar && expression._daysOfWeek.StartsWithStar
            && months.Values.All(month => daysOfMonth.Values.Min > DateTime.DaysInMonth(2024, month)))
        {
            throw new ArgumentException(
                $"The cron expression '{expression.Text}' is never due: no month it names has the day of the month it names.");
        }

        return expression;
    }

    /// <summary>
    /// The first moment after another at which the expression is due, in the time of a time
    /// zone. Null when it is not due within the next <see cref="YearsAhead"/> years.
    /// </summary>
    /// <param name="after">The moment after which it is looked for. A moment it is due at is not its own next.</param>
    /// <param name="zone">The time zone whose time of day and whose days the expression names.</param>
    public DateTimeOffset? NextAfter(DateTimeOffset after, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var here = TimeZoneInfo.ConvertTime(after, zone).DateTime;
        var local = new DateTime(here.Year, here.Month, here.Day, here.Hour, here.Minute, 0, DateTimeKind.Unspecified).AddMinutes(1);
        for (var last = local.Year + YearsAhead; local.Year <= last;)
        {
            if (!_months.Values.Contains(local.Month))
            {
                local = new DateTime(local.Year, local.Month, 1).AddMonths(1);
            }
            else if (!IsDueOn(local))
            {
                local = local.Date.AddDays(1);
            }
            else if (!_hours.Values.Contains(local.Hour))
            {
                local = local.Date.AddHours(local.Hour + 1);
            }
            else if (!_minutes.Values.Contains(local.Minute))
            {
                local = local.AddMinutes(1);
            }
            else
            {
                var due = MomentOf(local, zone);
                if (due > after)
                {
                    return due;
                }

                local = local.AddMinutes(1);
            }
        }

        return null;
    }

    /// <summary>
    /// The last moment at or before another at which the expression was due, in the time of a
    /// time zone. Null when it was not due within the <see cref="YearsAhead"/> years before.
    /// </summary>
    /// <param name="moment">The moment at or before which it is looked for. A moment it is due at is its own last.</param>
    /// <param name="zone">The time zone whose time of day and whose days the expression names.</param>
    public DateTimeOffset? LastAtOrBefore(DateTimeOffset moment, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var here = TimeZoneInfo.ConvertTime(moment, zone).DateTime;

        // Looked for from a day ahead: where the clocks are set back, a time of day that is
        // later on the clock than the moment's can have come before it.
        var local = new DateTime(here.Year, here.Month, here.Day, here.Hour, here.Minute, 0, DateTimeKind.Unspecified).AddDays(1);
        for (var first = Math.Max(local.Year - YearsAhead, 2); local.Year >= first;)
        {
            if (!_months.Values.Contains(local.Month))
            {
                local = new DateTime(local.Year, local.Month, 1).AddMinutes(-1);
            }
            else if (!IsDueOn(local))
            {
                local = local.Date.AddMinutes(-1);
            }
            else if (!_hours.Values.Contains(local.Hour))
            {
                local = local.Date.AddHours(local.Hour).AddMinutes(-1);
            }
            else if (!_minutes.Values.Contains(local.Minute))
            {
                local = local.AddMinutes(-1);
            }
            else
            {
                var due = MomentOf(local, zone);
                if (due <= moment)
                {
                    return due;
                }

                local = local.AddMinutes(-1);
            }
        }

        return null;
    }

    /// <summary>
    /// The moment a time of day on the clocks of a time zone is due at. A time the clocks skip
    /// is due when they have skipped it. A time they show twice is due the first time.
    /// </summary>
    private static DateTimeOffset MomentOf(DateTime local, TimeZoneInfo zone)
    {
        var shown = local;
        while (zone.IsInvalidTime(shown))
        {
            shown = shown.AddMinutes(1);
        }

        return new DateTimeOffset(
            shown, zone.IsAmbiguousTime(shown) ? zone.GetAmbiguousTimeOffsets(shown).Max() : zone.GetUtcOffset(shown));
    }

    /// <summary>Whether a day is one the expression is due on: by its day of the month, by its day of the week, or by either where it names both.</summary>
    private bool IsDueOn(DateTime day)
    {
        var byDayOfMonth = _daysOfMonth.Values.Contains(day.Day);
        var byDayOfWeek = _daysOfWeek.Values.Contains((int)day.DayOfWeek);
        return (_daysOfMonth.StartsWithStar, _daysOfWeek.StartsWithStar) switch
        {
            (false, false) => byDayOfMonth || byDayOfWeek,
            _ => byDayOfMonth && byDayOfWeek,
        };
    }

    /// <summary>
    /// The expression in words, as a sentence without its full stop, such as
    /// <c>Monday to Friday at 06:00 and 13:00</c>.
    /// </summary>
    public string Describe()
    {
        var days = DaysDueInWords();
        var time = TimeInWords(out var isInterval);
        var months = _months.IsEvery
            ? ""
            : $", in {Listed(_months.Values.Select(month => CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(month)))}";

        // "Every 30 minutes, Monday to Friday" reads better than "Monday to Friday every 30 minutes".
        var said = isInterval
            ? days == "every day" ? time : $"{time}, {days}"
            : $"{days} {time}";
        return char.ToUpperInvariant(said[0]) + said[1..] + months;
    }

    private string DaysDueInWords()
    {
        var ofMonth = _daysOfMonth.StartsWithStar && _daysOfMonth.IsEvery
            ? null
            : _daysOfMonth.Step is { } everyDays
                ? $"every {Ordinal(everyDays)} day of {(_months.IsEvery ? "every" : "the")} month"
                : $"on the {Listed(_daysOfMonth.Values.Select(Ordinal))} of {(_months.IsEvery ? "every" : "the")} month";
        var ofWeek = _daysOfWeek.StartsWithStar && _daysOfWeek.IsEvery ? null : WeekdaysInWords();
        return (ofMonth, ofWeek) switch
        {
            (null, null) => "every day",
            (null, _) => ofWeek!,
            (_, null) => ofMonth!,
            _ => $"{ofMonth}, and also {ofWeek!.Replace("on ", "on every ", StringComparison.Ordinal)},",
        };
    }

    private string WeekdaysInWords()
    {
        var days = _daysOfWeek.Values.ToArray();

        // Monday to Sunday is told as a run of days where it is one, with Sunday last.
        var fromMonday = days.Select(day => day == 0 ? 7 : day).Order().ToArray();
        var isRun = fromMonday.Length > 2 && fromMonday[^1] - fromMonday[0] == fromMonday.Length - 1;
        return isRun
            ? $"{DaysInWords[fromMonday[0] % 7]} to {DaysInWords[fromMonday[^1] % 7]}"
            : $"on {Listed(fromMonday.Select(day => DaysInWords[day % 7]))}";
    }

    private string TimeInWords(out bool isInterval)
    {
        isInterval = true;
        var minute = _minutes.Values.Min;
        var past = minute == 0 ? "" : $" at {minute} minutes past the hour";

        // Every so many minutes, of every hour or of some.
        if (_minutes.IsEvery || _minutes.Step is not null)
        {
            var every = _minutes.IsEvery ? "every minute" : $"every {_minutes.Step} minutes";
            return _hours.IsEvery
                ? every
                : _hours.Range is { } during
                    ? $"{every} from {Clock(during.From, 0)} to {Clock(during.To, 59)}"
                    : $"{every} in the {(_hours.Values.Count == 1 ? "hour" : "hours")} that {(_hours.Values.Count == 1 ? "begins" : "begin")} at {Listed(_hours.Values.Select(hour => Clock(hour, 0)))}";
        }

        // Once an hour: of every hour, of every so many, or of a run of them.
        if (_minutes.Values.Count == 1)
        {
            if (_hours.IsEvery)
            {
                return $"every hour{(minute == 0 ? ", on the hour" : past)}";
            }

            if (_hours.Step is { } hours)
            {
                return $"every {hours} hours{past}";
            }

            if (_hours.Range is { } run && run.To - run.From >= 3)
            {
                return $"every hour from {Clock(run.From, minute)} to {Clock(run.To, minute)}";
            }
        }

        // At times of day, which are said one by one while they are few.
        isInterval = false;
        var times = _hours.Values.SelectMany(hour => _minutes.Values.Select(each => Clock(hour, each))).ToArray();
        return times.Length <= 6
            ? $"at {Listed(times)}"
            : $"at {Listed(_minutes.Values.Select(each => $"{each:00}"))} minutes past " +
              (_hours.IsEvery ? "every hour" : $"the hours {Listed(_hours.Values.Select(hour => $"{hour:00}"))}");
    }

    private static string Clock(int hour, int minute) => $"{hour:00}:{minute:00}";

    private static string Ordinal(int number) => number + (number % 100 is >= 11 and <= 13
        ? "th"
        : (number % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });

    /// <summary>A, B, and C in words: <c>A</c>, <c>A and B</c>, <c>A, B and C</c>.</summary>
    private static string Listed(IEnumerable<string> things)
    {
        var all = things.ToArray();
        return all.Length switch
        {
            1 => all[0],
            _ => $"{string.Join(", ", all[..^1])} and {all[^1]}",
        };
    }

    /// <summary>One field of an expression: the values it names, and how it was written, which is how it is said.</summary>
    /// <param name="Values">The values the field names, in order.</param>
    /// <param name="StartsWithStar">Whether it was written from <c>*</c>: every value, or every so many of them.</param>
    /// <param name="IsEvery">Whether it names every value its field has.</param>
    /// <param name="Step">The step it was written with, when it is one step over all its values: the 15 of <c>*/15</c>.</param>
    /// <param name="Range">The one run of values it was written as, without a step: the 8 and 17 of <c>8-17</c>.</param>
    private sealed record Field(SortedSet<int> Values, bool StartsWithStar, bool IsEvery, int? Step, (int From, int To)? Range)
    {
        public static Field Read(string written, string what, int least, int most, string[]? names, int firstName, bool sundayIsAlsoSeven = false)
        {
            var values = new SortedSet<int>();
            var parts = written.Split(',');
            int? step = null;
            (int, int)? range = null;
            foreach (var part in parts)
            {
                var pieces = part.Split('/');
                if (pieces.Length > 2 || pieces[0].Length == 0)
                {
                    throw Wrong(written, what, least, most, names);
                }

                var by = 1;
                if (pieces.Length == 2 && (!int.TryParse(pieces[1], NumberStyles.None, CultureInfo.InvariantCulture, out by) || by < 1 || by > most))
                {
                    throw Wrong(written, what, least, most, names);
                }

                int from;
                int to;
                if (pieces[0] == "*")
                {
                    (from, to) = (least, sundayIsAlsoSeven ? most - 1 : most);
                }
                else
                {
                    var ends = pieces[0].Split('-');
                    if (ends.Length > 2 || !TryValue(ends[0], out from) || !TryValue(ends[^1], out to) || from > to)
                    {
                        throw Wrong(written, what, least, most, names);
                    }

                    // A value with a step and no end runs to the end of its field: 5/15 is 5, 20, 35, 50.
                    if (ends.Length == 1 && pieces.Length == 2)
                    {
                        to = sundayIsAlsoSeven ? most - 1 : most;
                    }
                }

                for (var value = from; value <= to; value += by)
                {
                    values.Add(sundayIsAlsoSeven && value == most ? 0 : value);
                }

                if (parts.Length == 1)
                {
                    step = pieces[0] == "*" && by > 1 ? by : null;
                    range = pieces[0] != "*" && by == 1 && from < to ? (from, to) : null;
                }
            }

            var all = (sundayIsAlsoSeven ? most - 1 : most) - least + 1;
            return new Field(values, written.StartsWith('*'), values.Count == all, step, range);

            bool TryValue(string text, out int value)
            {
                if (names is not null && Array.FindIndex(names, name => name.Equals(text, StringComparison.OrdinalIgnoreCase)) is >= 0 and var named)
                {
                    value = named + firstName;
                    return true;
                }

                return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= least && value <= most;
            }
        }

        private static ArgumentException Wrong(string written, string what, int least, int most, string[]? names) => new(
            $"'{written}' is not what the {what} of a cron expression is written as. It is * for every one, a number from " +
            $"{least} to {most}{(names is null ? "" : $" or a name such as {names[1]}")}, a range such as {least}-{most}, " +
            $"a step such as */{(most > 12 ? 15 : 2)}, or several of those separated by commas.");
    }
}
