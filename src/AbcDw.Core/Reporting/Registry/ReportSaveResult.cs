namespace AbcDw.Reporting;

/// <summary>What came of saving a report: the report as it is kept now, or why it was not saved.</summary>
public sealed class ReportSaveResult
{
    /// <summary>The report as it is kept now, with the number of its latest revision. Null when it was not saved.</summary>
    public SavedReport? Saved { get; init; }

    /// <summary>Whether a revision was recorded. False also when the report said already what was saved, which is no change.</summary>
    public bool IsChanged { get; init; }

    /// <summary>
    /// Everything that is wrong with the report, as <see cref="ReportDefinition.Describe"/>
    /// tells it against the model as it is now. None when the report was saved.
    /// </summary>
    public IReadOnlyList<ReportError> Errors { get; init; } = [];

    /// <summary>Whether the report is kept as it was given.</summary>
    public bool IsSaved => Saved is not null;
}

/// <summary>
/// A change to a report was made from a revision that is not its latest: someone else
/// changed or removed the report in between, or there is none to change. Nothing was written.
/// </summary>
/// <param name="report">The ID of the report.</param>
/// <param name="basedOn">The revision the change said it was made from, or null when it was to be a new report.</param>
/// <param name="latest">The revision the report is at now, or null when there is no such report now.</param>
/// <param name="message">Why, and what to do.</param>
public sealed class ReportConflictException(string report, int? basedOn, int? latest, string message) : InvalidOperationException(message)
{
    /// <summary>The ID of the report.</summary>
    public string Report { get; } = report;

    /// <summary>The revision the change said it was made from, or null when it was to be a new report.</summary>
    public int? BasedOn { get; } = basedOn;

    /// <summary>The revision the report is at now, or null when there is no such report now.</summary>
    public int? Latest { get; } = latest;
}
