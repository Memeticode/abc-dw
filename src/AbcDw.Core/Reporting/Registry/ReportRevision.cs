namespace AbcDw.Reporting;

/// <summary>A report as it is kept now: what it says, and the number of the revision that says it.</summary>
/// <param name="Definition">The report.</param>
/// <param name="Revision">
/// The number of its latest revision. A change to the report says this number, so that it
/// is refused when someone else changed the report in between.
/// </param>
public sealed record SavedReport(ReportDefinition Definition, int Revision);

/// <summary>What was done to a report at one entry of its history.</summary>
public enum ReportChange
{
    /// <summary>It was registered: for the first time, or again after it was removed.</summary>
    Registered,

    /// <summary>It was given another definition.</summary>
    Changed,

    /// <summary>It was removed.</summary>
    Removed,
}

/// <summary>One entry of the history of a report: what was done to it, and what it said from then on.</summary>
/// <param name="Id">The ID of the report.</param>
/// <param name="Revision">The number of the entry, counted from 1 for each ID and never used twice.</param>
/// <param name="Change">What was done.</param>
/// <param name="Document">The report as text after it, as <see cref="ReportDocument"/> writes it. Null when it was removed.</param>
/// <param name="ChangedAt">When.</param>
/// <param name="ChangedBy">Who did it, or null when that is not known.</param>
/// <param name="Comment">Why, as the one who did it said, or null when they said nothing.</param>
public sealed record ReportRevision(
    string Id,
    int Revision,
    ReportChange Change,
    string? Document,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    string? Comment);
