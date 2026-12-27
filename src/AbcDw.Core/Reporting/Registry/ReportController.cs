using AbcDw.Semantic;

namespace AbcDw.Reporting;

/// <summary>Reads and changes the reports that are kept, each with a history of its own.</summary>
/// <remarks>
/// <para>
/// A report is saved only when it holds against the semantic layer as it is at that moment:
/// <see cref="ReportDefinition.Describe"/> finds nothing wrong with it. The semantic layer
/// is never held to the reports in turn. A change to it that a report does not survive is
/// made all the same, and the report stays as it was kept: describing it then tells what it
/// no longer finds, and it is saved again once it is put right.
/// </para>
/// <para>
/// A change says the revision of the report it was made from, and is refused when that is
/// no longer the latest. So of two who change the same report, the second is told that the
/// report changed under them, and nothing either of them did is lost without a word. A new
/// report says no revision, and is refused when there is a report of its ID.
/// </para>
/// <para>
/// Each report keeps its history: what it said after each time it was registered or
/// changed, and that it was removed, with who did it, when, and why. Saving what a report
/// says already does nothing, and is no entry.
/// </para>
/// <para>
/// One change to the reports is written at a time, whichever host makes it: each holds the
/// lock named <see cref="Lock"/> from before it reads what is kept until it has written, so
/// that the revision it found to be the latest still is when it writes the next.
/// </para>
/// </remarks>
public sealed class ReportController(ISqlDbController sql)
{
    /// <summary>The name of the lock a change to the reports holds while it is checked and written.</summary>
    public const string Lock = "abcdw_reports";

    /// <summary>How long a change waits for another that is under way before it gives up.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    /// <summary>Reads every report that is kept now, in the order of their IDs.</summary>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the reports are missing.</exception>
    public async Task<IReadOnlyList<SavedReport>> GetAllAsync(SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        await RequireAsync(context, cancellationToken);
        return (await RegistryRow.ReadAllAsync(sql, ReportRegistry.Reports, [], [], context, cancellationToken))
            .Select(ReportRegistry.ToReport)
            .OrderBy(kept => kept.Id, StringComparer.Ordinal)
            .Select(kept => Saved(kept.Id, kept.Revision, kept.Document))
            .ToArray();
    }

    /// <summary>Reads one report as it is kept now, or null when there is no report of that ID.</summary>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the reports are missing.</exception>
    public async Task<SavedReport?> GetAsync(string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(id);
        await RequireAsync(context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(sql, ReportRegistry.Reports, ReportRegistry.Is(id), [], context, cancellationToken);
        return rows.Select(ReportRegistry.ToReport).Select(kept => Saved(kept.Id, kept.Revision, kept.Document)).SingleOrDefault();
    }

    /// <summary>Reads the history of one report, the latest entry first. Empty when there never was such a report.</summary>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the reports are missing.</exception>
    public async Task<IReadOnlyList<ReportRevision>> GetRevisionsAsync(
        string id, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(id);
        await RequireAsync(context, cancellationToken);
        var rows = await RegistryRow.ReadAllAsync(
            sql, ReportRegistry.Revisions, ReportRegistry.Is(id), ReportRegistry.LatestFirst, context, cancellationToken);
        return rows.Select(ReportRegistry.ToRevision).ToArray();
    }

    /// <summary>Registers a report, or gives the report of its ID this definition in place of the one it has.</summary>
    /// <param name="report">The report.</param>
    /// <param name="basedOn">
    /// The revision of the kept report that this one was made from, as <see cref="SavedReport.Revision"/>
    /// gave it. Null for a report that is to be new.
    /// </param>
    /// <param name="context">Who is saving it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>
    /// The report as it is kept now, or everything that is wrong with it. A report that is
    /// wrong is not saved, and nothing is recorded.
    /// </returns>
    /// <exception cref="ReportConflictException">
    /// The report is not at the revision the change was made from: it was changed or removed
    /// in between, or a report that was to be new has the ID of one that is there.
    /// </exception>
    /// <exception cref="InvalidOperationException">Another change to the reports is under way, and did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the reports or the semantic layer are missing.</exception>
    public async Task<ReportSaveResult> SaveAsync(
        ReportDefinition report, int? basedOn, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        await using var only = await LockAsync(context, cancellationToken);

        // A report with no ID is told of that when it is described. Nothing is kept under no ID to find first.
        var id = report.Id ?? "";
        var latest = (await GetRevisionsAsync(id, context, cancellationToken)).FirstOrDefault();
        var isThere = latest is { Change: not ReportChange.Removed };
        CheckBase(id, basedOn, latest, "saved");

        var model = (await new SemanticController(sql).GetAsync(context, cancellationToken)).Model;
        var description = report.Describe(model);
        if (!description.IsValid)
        {
            return new() { Errors = description.Errors };
        }

        var document = ReportDocument.Write(report);
        if (isThere && latest!.Document == document)
        {
            return new() { Saved = new(report, latest.Revision) };
        }

        var revision = new ReportRevision(
            id,
            (latest?.Revision ?? 0) + 1,
            isThere ? ReportChange.Changed : ReportChange.Registered,
            document,
            DateTimeOffset.UtcNow,
            context?.User,
            context?.Comment);
        await sql.ExecuteAsync(new BatchCommand([ReportRegistry.Keep(revision), ReportRegistry.Record(revision)]), context, cancellationToken);
        return new() { Saved = new(report, revision.Revision), IsChanged = true };
    }

    /// <summary>Removes a report. Its history stays, with an entry that says it was removed.</summary>
    /// <param name="id">The ID of the report.</param>
    /// <param name="basedOn">The revision of the report that is removed, as <see cref="SavedReport.Revision"/> gave it.</param>
    /// <param name="context">Who is removing it and why, or null when that is not known.</param>
    /// <param name="cancellationToken">Cancels the removal.</param>
    /// <exception cref="ReportConflictException">
    /// The report is not at that revision: it was changed or removed in between, or there never was such a report.
    /// </exception>
    /// <exception cref="InvalidOperationException">Another change to the reports is under way, and did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the reports are missing.</exception>
    public async Task RemoveAsync(string id, int basedOn, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(id);
        await using var only = await LockAsync(context, cancellationToken);
        var latest = (await GetRevisionsAsync(id, context, cancellationToken)).FirstOrDefault();
        CheckBase(id, basedOn, latest, "removed");

        var removal = new ReportRevision(
            id, latest!.Revision + 1, ReportChange.Removed, null, DateTimeOffset.UtcNow, context?.User, context?.Comment);
        await sql.ExecuteAsync(new BatchCommand([ReportRegistry.Forget(id), ReportRegistry.Record(removal)]), context, cancellationToken);
    }

    /// <summary>Checks that a change was made from the report as it is kept now.</summary>
    /// <param name="id">The ID of the report.</param>
    /// <param name="basedOn">The revision the change was made from, or null when the report is to be new.</param>
    /// <param name="latest">The latest entry of the report's history, or null when it has none.</param>
    /// <param name="done">What the change would have done, as the message says it: <c>saved</c>, <c>removed</c>.</param>
    /// <exception cref="ReportConflictException">It was not.</exception>
    private static void CheckBase(string id, int? basedOn, ReportRevision? latest, string done)
    {
        var isThere = latest is { Change: not ReportChange.Removed };
        var at = isThere ? latest!.Revision : (int?)null;
        if (basedOn == at)
        {
            return;
        }

        var why = (basedOn, latest) switch
        {
            (null, _) =>
                $"There is a report '{id}' already, at revision {at}. A report that is to be new takes another ID, and a change to this " +
                "one says the revision it was made from.",
            (_, null) => $"There is no report '{id}', and never was.",
            (_, { Change: ReportChange.Removed }) => $"Report '{id}' was removed, at revision {latest.Revision}.",
            _ when basedOn > at => $"Report '{id}' is at revision {at}, and has no revision {basedOn}.",
            _ =>
                $"Report '{id}' was changed since revision {basedOn}, and is at revision {at} now. Read it again, and make the change " +
                "to what it says now.",
        };
        throw new ReportConflictException(id, basedOn, at, $"{why} Nothing was {done}.");
    }

    /// <summary>A report as a row of the registry keeps it.</summary>
    /// <exception cref="InvalidOperationException">The text that is kept is not one this version of AbcDw reads as a report.</exception>
    private static SavedReport Saved(string id, int revision, string document) =>
        ReportDocument.Read(document, out var errors) is { } report
            ? new(report, revision)
            : throw new InvalidOperationException(
                $"Report '{id}' is kept, at revision {revision}, as a text that this version of AbcDw does not read as a report. " +
                $"{errors[0].Message}");

    /// <summary>
    /// Takes the lock a change holds while it is checked and written, waiting a short while
    /// for a change that is under way. The caller disposes it to let it go.
    /// </summary>
    /// <exception cref="InvalidOperationException">The other change did not end in time.</exception>
    /// <exception cref="DatabaseNotSetUpException">The tables that keep the reports are missing.</exception>
    private async Task<ISqlLock> LockAsync(SqlContext? context, CancellationToken cancellationToken)
    {
        // Said first, so that a database that was never set up says that and not that it is busy.
        await RequireAsync(context, cancellationToken);

        // The lock is not waited for by the database: it is asked for again until it is had.
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (await sql.TryLockAsync(Lock, cancellationToken) is { } held)
            {
                return held;
            }

            if (waited.Elapsed > Patience)
            {
                throw new InvalidOperationException("The reports are being changed by someone else at this moment. Nothing was changed: try again.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(40), cancellationToken);
        }
    }

    private Task RequireAsync(SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(sql, [ReportRegistry.Reports, ReportRegistry.Revisions], context, cancellationToken);
}
