using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Transformation;

/// <summary>
/// What a refresh run came to, at a glance: how its transformations ended, how their
/// validations went taken together, and which of them there is something to say about.
/// </summary>
public sealed class DataRefreshSummaryTests
{
    private static readonly DateTimeOffset Started = new(2026, 1, 5, 6, 0, 0, TimeSpan.Zero);

    /// <summary>An execution that ended in a way, with how its validations went when they were all checked.</summary>
    private static DataRefreshExecution Execution(
        string transformationId,
        DataRefreshStatus status,
        string? reason = null,
        (int Total, int Warnings, int Errors)? validations = null) => new(
        Guid.NewGuid(),
        Guid.Empty,
        Started,
        transformationId,
        Position: 0,
        Requested: true,
        Revision: 1,
        status,
        StartedAt: null,
        CompletedAt: null,
        reason,
        RowsRead: null,
        RowsAdded: null,
        RowsChanged: null,
        RowsDeleted: null,
        RowsBefore: null,
        RowsAfter: null,
        validations?.Total,
        validations?.Warnings,
        validations?.Errors);

    private static DataRefreshRun Run(DataRefreshStatus status, params DataRefreshExecution[] executions) =>
        new(Guid.NewGuid(), DataRefreshScope.All, "ada", null, status, Started, null, null, executions);

    [Fact]
    public void ARunThatLoadedEverythingAndPassedEveryValidationIsHealthyAndNamesNothing()
    {
        var summary = Run(
            DataRefreshStatus.Succeeded,
            Execution("customers", DataRefreshStatus.Succeeded, validations: (2, 0, 0)),
            Execution("orders", DataRefreshStatus.Succeeded, validations: (0, 0, 0)),
            Execution("sales", DataRefreshStatus.Succeeded, validations: (3, 0, 0))).Summary;

        Assert.Equal(new DataRefreshTransformationCounts(3, 3, 0, 0, 0, 0, 0), summary.Transformations);
        Assert.Equal(new DataRefreshValidationCounts(DataValidationStatus.Healthy, 5, 5, 0, 0, 0), summary.Validations);
        Assert.Empty(summary.NotPublished);
        Assert.Empty(summary.ValidationProblems);
    }

    [Fact]
    public void WhatDidNotPublishAndWhatAValidationDidNotPassIsCountedAndNamedInTheOrderOfTheRun()
    {
        var summary = Run(
            DataRefreshStatus.Failed,
            Execution("customers", DataRefreshStatus.Succeeded, validations: (2, 0, 1)),
            Execution("orders", DataRefreshStatus.Succeeded, validations: (4, 2, 0)),
            Execution("products", DataRefreshStatus.Succeeded, validations: (1, 0, 0)),
            Execution("sales", DataRefreshStatus.Failed, "Its input was refused."),
            Execution("sales_by_month", DataRefreshStatus.Skipped, "sales, which it reads, failed in this run.")).Summary;

        Assert.Equal(new DataRefreshTransformationCounts(5, 3, 1, 1, 0, 0, 0), summary.Transformations);
        Assert.Equal(new DataRefreshValidationCounts(DataValidationStatus.Invalid, 7, 4, 2, 1, 0), summary.Validations);
        Assert.Equal(
            [("sales", DataRefreshStatus.Failed, "Its input was refused."),
             ("sales_by_month", DataRefreshStatus.Skipped, "sales, which it reads, failed in this run.")],
            summary.NotPublished.Select(execution => (execution.TransformationId, execution.Status, execution.Reason!)));
        Assert.Equal(
            [("customers", 0, 1), ("orders", 2, 0)],
            summary.ValidationProblems.Select(execution => (execution.TransformationId, execution.ValidationWarnings!.Value, execution.ValidationErrors!.Value)));
    }

    [Fact]
    public void WarningsAloneAreWarningsAndARunThatCheckedNoValidationSaysNothingOfThem()
    {
        var warned = Run(
            DataRefreshStatus.Succeeded,
            Execution("customers", DataRefreshStatus.Succeeded, validations: (2, 1, 0)),
            Execution("orders", DataRefreshStatus.Succeeded, validations: (1, 0, 0))).Summary;
        var without = Run(DataRefreshStatus.Succeeded, Execution("customers", DataRefreshStatus.Succeeded, validations: (0, 0, 0))).Summary;
        var empty = Run(DataRefreshStatus.Succeeded).Summary;

        Assert.Equal(new DataRefreshValidationCounts(DataValidationStatus.Warnings, 3, 2, 1, 0, 0), warned.Validations);
        Assert.Equal(new DataRefreshValidationCounts(null, 0, 0, 0, 0, 0), without.Validations);
        Assert.Equal(
            (new DataRefreshTransformationCounts(0, 0, 0, 0, 0, 0, 0), new DataRefreshValidationCounts(null, 0, 0, 0, 0, 0)),
            (empty.Transformations, empty.Validations));
    }

    [Fact]
    public void ARunThatIsGoingOnSaysWhatHasComeOfItSoFarAndCallsNothingHealthyYet()
    {
        var going = Run(
            DataRefreshStatus.Running,
            Execution("customers", DataRefreshStatus.Succeeded, validations: (2, 0, 0)),
            Execution("orders", DataRefreshStatus.Running),
            Execution("sales", DataRefreshStatus.Pending)).Summary;

        Assert.Equal(new DataRefreshTransformationCounts(3, 1, 0, 0, 0, 0, 2), going.Transformations);
        Assert.Equal(new DataRefreshValidationCounts(null, 2, 2, 0, 0, 0), going.Validations);
        Assert.Empty(going.NotPublished);

        // What is known to be wrong is said at once, whatever is still to come.
        var wrongAlready = Run(
            DataRefreshStatus.Running,
            Execution("customers", DataRefreshStatus.Succeeded, validations: (2, 0, 1)),
            Execution("orders", DataRefreshStatus.Pending)).Summary;
        Assert.Equal(DataValidationStatus.Invalid, wrongAlready.Validations.Status);
    }

    [Fact]
    public void ARunThatWasStoppedSaysWhatWasCutShortAndWhatPublishedWithoutBeingChecked()
    {
        var cancelled = Run(
            DataRefreshStatus.Cancelled,
            Execution("customers", DataRefreshStatus.Succeeded, validations: (1, 0, 0)),
            Execution("orders", DataRefreshStatus.Succeeded),
            Execution("sales", DataRefreshStatus.Cancelled, "It was cancelled before its rows were published."),
            Execution("sales_by_month", DataRefreshStatus.Cancelled, "The run was cancelled before its turn came.")).Summary;
        var interrupted = Run(
            DataRefreshStatus.Interrupted,
            Execution("customers", DataRefreshStatus.Succeeded, validations: (1, 0, 0)),
            Execution("orders", DataRefreshStatus.Interrupted),
            Execution("sales", DataRefreshStatus.Interrupted)).Summary;

        // The orders were published, and nobody has said whether they are what they should be.
        Assert.Equal(new DataRefreshTransformationCounts(4, 2, 0, 0, 2, 0, 0), cancelled.Transformations);
        Assert.Equal(new DataRefreshValidationCounts(null, 1, 1, 0, 0, 1), cancelled.Validations);
        Assert.Equal(["sales", "sales_by_month"], cancelled.NotPublished.Select(execution => execution.TransformationId));

        Assert.Equal(new DataRefreshTransformationCounts(3, 1, 0, 0, 0, 2, 0), interrupted.Transformations);
        Assert.Equal(DataValidationStatus.Healthy, interrupted.Validations.Status);
        Assert.Equal(["orders", "sales"], interrupted.NotPublished.Select(execution => execution.TransformationId));
    }
}
