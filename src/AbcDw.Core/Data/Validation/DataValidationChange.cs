namespace AbcDw;

/// <summary>
/// One entry in the record of what was done to a validation: that it was added, changed, or
/// removed, by whom, when, and why, with the validation as it was from then on.
/// </summary>
/// <param name="Subject">What the validation checks the data of.</param>
/// <param name="Number">The validation's number among those of its subject.</param>
/// <param name="Sequence">
/// Which entry of the validation this is: 1 for its first, and one more for each that followed.
/// </param>
/// <param name="Kind">What was done.</param>
/// <param name="Severity">How much it mattered when the validation failed, from then on.</param>
/// <param name="Name">What the validation was called from then on.</param>
/// <param name="Description">What it was said to be for from then on.</param>
/// <param name="Sql">Its SQL from then on.</param>
/// <param name="Revision">
/// The revision its SQL was at from then on. An entry with a higher revision than the one
/// before it changed the SQL, and one with the same revision left it as it was.
/// </param>
/// <param name="ChangedAt">When it was done.</param>
/// <param name="ChangedBy">Who did it, when that was known.</param>
/// <param name="Comment">Why, as whoever did it said. Null when nothing was said.</param>
/// <remarks>
/// <para>
/// Every entry holds the whole validation and not only what differed, so that each can be
/// read by itself, and what a change did is told by setting its entry against the one before
/// it. A change to the name, the description, or the severity is an entry like a change to
/// the SQL: it does not make a revision, which counts the versions of the SQL alone and is
/// what a <see cref="DataValidationCheck"/> says it checked.
/// </para>
/// <para>
/// An entry is never changed. The entries of a validation stay when it is removed, and go
/// when its subject is removed.
/// </para>
/// </remarks>
public sealed record DataValidationChange(
    DataValidationSubject Subject,
    int Number,
    int Sequence,
    DataValidationChangeKind Kind,
    DataValidationSeverity Severity,
    string Name,
    string? Description,
    string Sql,
    int Revision,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    string? Comment)
{
    /// <summary>The entry that says a validation was added, changed, or removed, and is from then on as given.</summary>
    /// <param name="validation">The validation as it is from then on. For one that is removed, as it was when it went.</param>
    /// <param name="sequence">Which entry of the validation it is.</param>
    /// <param name="kind">What was done.</param>
    /// <param name="at">When it was done.</param>
    /// <param name="context">Who did it and why, or null when that is not known.</param>
    public static DataValidationChange Of(
        DataValidation validation, int sequence, DataValidationChangeKind kind, DateTimeOffset at, SqlContext? context)
    {
        ArgumentNullException.ThrowIfNull(validation);
        return new DataValidationChange(
            validation.Subject,
            validation.Number,
            sequence,
            kind,
            validation.Severity,
            validation.Name,
            validation.Description,
            validation.Sql,
            validation.Revision,
            at,
            context?.User,
            context?.Comment);
    }

    /// <summary>
    /// The entries that stand for a validation none were recorded of, because it was added
    /// before changes were kept: what it is, as of when it was last changed, and, for one that
    /// was removed, that it was. What it was before that is not known.
    /// </summary>
    public static IReadOnlyList<DataValidationChange> Unrecorded(DataValidationState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var validation = state.Validation;
        var existing = new DataValidationChange(
            validation.Subject,
            validation.Number,
            1,
            DataValidationChangeKind.Existing,
            validation.Severity,
            validation.Name,
            validation.Description,
            validation.Sql,
            validation.Revision,
            state.ChangedAt,
            state.ChangedBy,
            null);
        if (state.RemovedAt is not { } removedAt)
        {
            return [existing];
        }

        var removed = existing with
        {
            Sequence = 2,
            Kind = DataValidationChangeKind.Removed,
            ChangedAt = removedAt,
            ChangedBy = state.RemovedBy,
        };
        return [existing, removed];
    }

    /// <summary>
    /// Whether two definitions of one validation differ in something an entry records: the
    /// severity, the name, the description, or the SQL.
    /// </summary>
    public static bool Differ(DataValidation one, DataValidation other)
    {
        ArgumentNullException.ThrowIfNull(one);
        ArgumentNullException.ThrowIfNull(other);
        return one.Severity != other.Severity
            || one.Name != other.Name
            || one.Description != other.Description
            || one.Sql != other.Sql;
    }
}

/// <summary>What an entry in the record of a validation's changes says was done.</summary>
public enum DataValidationChangeKind
{
    /// <summary>
    /// Nothing was done: the validation was there already when its changes began to be kept,
    /// and the entry says what it was then. It is the first entry of such a validation.
    /// </summary>
    Existing,

    /// <summary>The validation was added. It is the first entry of a validation.</summary>
    Added,

    /// <summary>Its name, its description, its severity, or its SQL was changed.</summary>
    Changed,

    /// <summary>The validation was removed. It is the last entry of a validation.</summary>
    Removed,
}
