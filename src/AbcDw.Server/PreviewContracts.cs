namespace AbcDw.Server;

// The JSON document every endpoint answers with when asked what a change would do: ?preview=true.

/// <summary>What a change to a database would do, worked out without making it.</summary>
/// <param name="WouldSucceed">Whether every step would succeed.</param>
/// <param name="Steps">The steps the change is made of, in order, up to the one that would fail.</param>
/// <param name="FailureReason">Why the last step would fail, or null when the change would succeed.</param>
/// <param name="Warnings">
/// What the change would cost beyond what was asked for, in words, such as values in a
/// reference's history that would be cleared. Empty when it costs nothing more.
/// </param>
public sealed record PreviewDto(
    bool WouldSucceed, IReadOnlyList<PreviewStepDto> Steps, string? FailureReason, IReadOnlyList<string> Warnings)
{
    /// <summary>Works out what a plan would do against the database as it is now, without running it.</summary>
    public static async Task<PreviewDto> OfAsync(
        ISqlDbController sql,
        BatchCommand plan,
        SqlContext context,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? warnings = null) =>
        From(await sql.QueryAsync(new PreviewBatchQuery(plan.Commands), context, cancellationToken), warnings);

    public static PreviewDto From(SqlBatchPreview preview, IReadOnlyList<string>? warnings = null) => new(
        preview.WouldSucceed,
        preview.Steps.Select(step => new PreviewStepDto(step.Description, step.Statements)).ToArray(),
        preview.Failure?.Reason,
        warnings ?? []);
}

/// <summary>One step of a change: what it does in plain words, and the SQL it runs.</summary>
public sealed record PreviewStepDto(string Description, IReadOnlyList<string> Statements);
