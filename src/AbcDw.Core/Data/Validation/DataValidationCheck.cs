namespace AbcDw;

/// <summary>One check of a validation: when it was made, and what it found.</summary>
/// <param name="Id">The check's ID, which the host gives it. A later check has a later ID.</param>
/// <param name="Subject">What the validation checks the data of.</param>
/// <param name="Number">The validation's number among those of its subject.</param>
/// <param name="Revision">The revision of the validation's SQL that was checked.</param>
/// <param name="Severity">How much it mattered that the validation failed, as it was set when the check was made.</param>
/// <param name="Outcome">What the check found.</param>
/// <param name="FailingRows">
/// How many rows the validation's statement returned: 0 for a check that passed. Null when
/// the check could not be made.
/// </param>
/// <param name="Reason">Why the check could not be made, in words. Null when it was made.</param>
/// <param name="CheckedAt">When the check ended.</param>
/// <param name="CheckedBy">Who asked for it, or for the refresh it followed. Null when that was not known.</param>
/// <param name="ExecutionId">
/// The execution of a refresh run that the check followed: the one that published the rows it
/// looked at. Null for a check that was asked for by itself.
/// </param>
/// <param name="DurationMs">How long the check took, in milliseconds.</param>
/// <remarks>
/// A check counts the rows the validation's view returns at that moment. What it found holds
/// for the data as it was then: for the rows its subject held, and for whatever else the
/// statement reads.
/// </remarks>
public sealed record DataValidationCheck(
    Guid Id,
    DataValidationSubject Subject,
    int Number,
    int Revision,
    DataValidationSeverity Severity,
    DataValidationOutcome Outcome,
    long? FailingRows,
    string? Reason,
    DateTimeOffset CheckedAt,
    string? CheckedBy,
    Guid? ExecutionId,
    long DurationMs);

/// <summary>What a check of a validation found.</summary>
public enum DataValidationOutcome
{
    /// <summary>The validation's statement returned no rows: nothing fails it.</summary>
    Passed,

    /// <summary>The statement returned rows, each of which fails the validation.</summary>
    Failed,

    /// <summary>
    /// The check could not be made: the database refused the statement, or it took longer
    /// than a check is given. Whether anything fails the validation is not known.
    /// </summary>
    Broken,
}

/// <summary>A registered validation, and how it stands.</summary>
/// <param name="Validation">The definition as it is registered.</param>
/// <param name="CreatedAt">When it was added.</param>
/// <param name="CreatedBy">Who added it, when that was known.</param>
/// <param name="ChangedAt">When it was last changed, which is when it was added for one that never was.</param>
/// <param name="ChangedBy">Who changed it last, when that was known.</param>
/// <param name="RemovedAt">When it was removed. Null for a validation that is there.</param>
/// <param name="RemovedBy">Who removed it, when that was known.</param>
/// <param name="Check">
/// The check that holds now: the latest one, when it was made of the SQL the validation has
/// now and since the data it looks at was last published. Null when there is no such check,
/// so that whether the validation passes is not known.
/// </param>
/// <remarks>
/// A validation that was removed keeps its record, so that its number is not given to another
/// and what was found of it can still be read. Its view is gone, and it is not checked.
/// </remarks>
public sealed record DataValidationState(
    DataValidation Validation,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    DateTimeOffset? RemovedAt,
    string? RemovedBy,
    DataValidationCheck? Check)
{
    /// <summary>True for a validation that was removed.</summary>
    public bool IsRemoved => RemovedAt is not null;
}

/// <summary>How the validations of one subject stand, in numbers.</summary>
/// <param name="Total">How many validations the subject has.</param>
/// <param name="Passed">How many of them passed when they were last checked.</param>
/// <param name="Warnings">
/// How many validations of severity <see cref="DataValidationSeverity.Warning"/> did not pass:
/// they failed, or could not be checked.
/// </param>
/// <param name="Errors">
/// How many validations of severity <see cref="DataValidationSeverity.Error"/> did not pass:
/// they failed, or could not be checked.
/// </param>
/// <param name="NotChecked">
/// How many have no check that holds: they were added or changed and not checked yet, or the
/// data they look at was published since and they have yet to be checked against it.
/// </param>
/// <remarks>
/// A validation that could not be checked counts as not passing, with its severity: what it
/// was written to find may well be there, and nobody has looked.
/// </remarks>
public sealed record DataValidationSummary(int Total, int Passed, int Warnings, int Errors, int NotChecked)
{
    /// <summary>The summary of a subject that has no validations.</summary>
    public static DataValidationSummary None { get; } = new(0, 0, 0, 0, 0);

    /// <summary>
    /// What the numbers come to. Null when there is nothing to say: the subject has no
    /// validations, or none is known to fail and not every one has been checked.
    /// </summary>
    public DataValidationStatus? Status =>
        Errors > 0 ? DataValidationStatus.Invalid
        : Warnings > 0 ? DataValidationStatus.Warnings
        : Total > 0 && NotChecked == 0 ? DataValidationStatus.Healthy
        : null;

    /// <summary>How many validations did not pass, of either severity.</summary>
    public int Failing => Warnings + Errors;

    /// <summary>The summary of some validations, each with the outcome of the check that holds for it, or null when none does.</summary>
    public static DataValidationSummary Of(IEnumerable<(DataValidationSeverity Severity, DataValidationOutcome? Outcome)> validations)
    {
        ArgumentNullException.ThrowIfNull(validations);
        int total = 0, passed = 0, warnings = 0, errors = 0, notChecked = 0;
        foreach (var (severity, outcome) in validations)
        {
            total++;
            switch (outcome)
            {
                case null:
                    notChecked++;
                    break;
                case DataValidationOutcome.Passed:
                    passed++;
                    break;
                default:
                    if (severity is DataValidationSeverity.Warning)
                    {
                        warnings++;
                    }
                    else
                    {
                        errors++;
                    }

                    break;
            }
        }

        return new DataValidationSummary(total, passed, warnings, errors, notChecked);
    }

    /// <summary>The summary of the validations of one subject as they stand. One that was removed is not counted.</summary>
    public static DataValidationSummary Of(IEnumerable<DataValidationState> validations)
    {
        ArgumentNullException.ThrowIfNull(validations);
        return Of(validations
            .Where(each => !each.IsRemoved)
            .Select(each => (each.Validation.Severity, each.Check?.Outcome)));
    }
}

/// <summary>What the validations of a subject come to, taken together.</summary>
public enum DataValidationStatus
{
    /// <summary>Every validation passed.</summary>
    Healthy,

    /// <summary>
    /// A validation of severity <see cref="DataValidationSeverity.Warning"/> did not pass, and
    /// none of severity <see cref="DataValidationSeverity.Error"/> is known not to.
    /// </summary>
    Warnings,

    /// <summary>A validation of severity <see cref="DataValidationSeverity.Error"/> did not pass.</summary>
    Invalid,
}
