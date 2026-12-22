namespace AbcDw;

/// <summary>
/// What a refresh run came to, at a glance: how many of its transformations ended in which
/// way, how their validations went taken together, and which transformations there is
/// something to say about. It is worked out from the run's executions and recorded nowhere.
/// </summary>
/// <param name="Transformations">How many of the run's transformations ended in which way.</param>
/// <param name="Validations">How the validations of the transformations that published went, taken together.</param>
/// <param name="NotPublished">
/// The executions that ended without publishing, in the order of the run: the ones that
/// failed, were skipped, were cancelled, or were interrupted, each with its reason.
/// </param>
/// <param name="ValidationProblems">
/// The executions that published rows that a validation did not pass, in the order of the run.
/// </param>
/// <remarks>
/// <para>
/// It is for whoever started a run and wants to know how it went without reading every
/// execution, such as a process outside AbcDw: whether everything was loaded is the run's
/// <see cref="DataRefreshRun.Status"/>, and whether what was loaded is what it should be is
/// told by <see cref="Validations"/>. A validation that does not pass changes nothing about
/// the run's status, since the rows are published all the same.
/// </para>
/// <para>
/// Of a run that is still going on it says what has come of it so far.
/// </para>
/// </remarks>
public sealed record DataRefreshSummary(
    DataRefreshTransformationCounts Transformations,
    DataRefreshValidationCounts Validations,
    IReadOnlyList<DataRefreshExecution> NotPublished,
    IReadOnlyList<DataRefreshExecution> ValidationProblems)
{
    /// <summary>The summary of the executions of a run.</summary>
    public static DataRefreshSummary Of(IReadOnlyList<DataRefreshExecution> executions)
    {
        ArgumentNullException.ThrowIfNull(executions);
        int Count(DataRefreshStatus status) => executions.Count(execution => execution.Status == status);

        var transformations = new DataRefreshTransformationCounts(
            executions.Count,
            Count(DataRefreshStatus.Succeeded),
            Count(DataRefreshStatus.Failed),
            Count(DataRefreshStatus.Skipped),
            Count(DataRefreshStatus.Cancelled),
            Count(DataRefreshStatus.Interrupted),
            Count(DataRefreshStatus.Pending) + Count(DataRefreshStatus.Running));

        var checkedOnes = executions.Where(execution => execution.Validations is not null).ToArray();
        var total = checkedOnes.Sum(execution => execution.Validations!.Value);
        var warnings = checkedOnes.Sum(execution => execution.ValidationWarnings ?? 0);
        var errors = checkedOnes.Sum(execution => execution.ValidationErrors ?? 0);
        var notChecked = executions.Count(execution => execution.Status is DataRefreshStatus.Succeeded && execution.Validations is null);

        // Nothing is called healthy while something has yet to be checked, or has yet to be loaded.
        DataValidationStatus? status =
            errors > 0 ? DataValidationStatus.Invalid
            : warnings > 0 ? DataValidationStatus.Warnings
            : total > 0 && notChecked == 0 && transformations.Waiting == 0 ? DataValidationStatus.Healthy
            : null;

        return new DataRefreshSummary(
            transformations,
            new DataRefreshValidationCounts(status, total, total - warnings - errors, warnings, errors, notChecked),
            executions
                .Where(execution => execution.Status is DataRefreshStatus.Failed or DataRefreshStatus.Skipped
                    or DataRefreshStatus.Cancelled or DataRefreshStatus.Interrupted)
                .ToArray(),
            executions.Where(execution => execution.ValidationWarnings > 0 || execution.ValidationErrors > 0).ToArray());
    }
}

/// <summary>How many of the transformations of a refresh run ended in which way.</summary>
/// <param name="Total">How many transformations the run covers.</param>
/// <param name="Succeeded">How many published their rows.</param>
/// <param name="Failed">How many ended without publishing because something went wrong.</param>
/// <param name="Skipped">How many were not started because a transformation they read did not succeed in the run.</param>
/// <param name="Cancelled">How many were stopped on request, or never started because the run was.</param>
/// <param name="Interrupted">How many were cut short, or never started, because the host that ran the run stopped.</param>
/// <param name="Waiting">How many have not ended: the one that is being loaded, and the ones whose turn has not come.</param>
public sealed record DataRefreshTransformationCounts(
    int Total, int Succeeded, int Failed, int Skipped, int Cancelled, int Interrupted, int Waiting);

/// <summary>How the validations of the transformations that a refresh run published went, taken together.</summary>
/// <param name="Status">
/// What the numbers come to: invalid when a validation of severity
/// <see cref="DataValidationSeverity.Error"/> did not pass, warnings when one of severity
/// <see cref="DataValidationSeverity.Warning"/> did not, and healthy when the run has ended
/// and every validation of what it published was checked and passed. Null when there is
/// nothing to say: the run checked no validation, or none is known to fail and not everything
/// has been checked. It says nothing of a transformation that published nothing: that is the
/// run's status to say.
/// </param>
/// <param name="Checked">How many validations were checked against what the run published.</param>
/// <param name="Passed">How many of them passed.</param>
/// <param name="Warnings">How many of severity <see cref="DataValidationSeverity.Warning"/> did not pass: they failed, or could not be checked.</param>
/// <param name="Errors">How many of severity <see cref="DataValidationSeverity.Error"/> did not pass.</param>
/// <param name="TransformationsNotChecked">
/// How many transformations published their rows without all their validations having been
/// checked against them: they are still being checked, or the run was stopped before they
/// all were. How many validations that leaves is not known to the run.
/// </param>
public sealed record DataRefreshValidationCounts(
    DataValidationStatus? Status, int Checked, int Passed, int Warnings, int Errors, int TransformationsNotChecked);
