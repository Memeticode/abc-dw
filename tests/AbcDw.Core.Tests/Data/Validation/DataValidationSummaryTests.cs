using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Validation;

/// <summary>What the validations of a subject come to, taken together.</summary>
public sealed class DataValidationSummaryTests
{
    private const DataValidationSeverity Error = DataValidationSeverity.Error;
    private const DataValidationSeverity Warning = DataValidationSeverity.Warning;
    private const DataValidationOutcome Passed = DataValidationOutcome.Passed;
    private const DataValidationOutcome Failed = DataValidationOutcome.Failed;
    private const DataValidationOutcome Broken = DataValidationOutcome.Broken;

    private static DataValidationSummary Of(params (DataValidationSeverity, DataValidationOutcome?)[] validations) =>
        DataValidationSummary.Of(validations);

    [Fact]
    public void ASubjectWithoutValidationsHasNoStatus()
    {
        var none = Of();

        Assert.Equal(DataValidationSummary.None, none);
        Assert.Equal(new DataValidationSummary(0, 0, 0, 0, 0), none);
        Assert.Null(none.Status);
    }

    [Fact]
    public void ItIsHealthyWhenEveryValidationPassed()
    {
        var summary = Of((Error, Passed), (Warning, Passed), (Error, Passed));

        Assert.Equal(new DataValidationSummary(Total: 3, Passed: 3, Warnings: 0, Errors: 0, NotChecked: 0), summary);
        Assert.Equal(DataValidationStatus.Healthy, summary.Status);
        Assert.Equal(0, summary.Failing);
    }

    [Fact]
    public void AWarningThatFailsMakesItWarnings()
    {
        var summary = Of((Error, Passed), (Warning, Failed), (Warning, Failed));

        Assert.Equal(new DataValidationSummary(Total: 3, Passed: 1, Warnings: 2, Errors: 0, NotChecked: 0), summary);
        Assert.Equal(DataValidationStatus.Warnings, summary.Status);
        Assert.Equal(2, summary.Failing);
    }

    [Fact]
    public void AnErrorThatFailsMakesItInvalidWhateverElseThereIs()
    {
        var summary = Of((Error, Failed), (Warning, Failed), (Error, Passed), (Error, null));

        Assert.Equal(new DataValidationSummary(Total: 4, Passed: 1, Warnings: 1, Errors: 1, NotChecked: 1), summary);
        Assert.Equal(DataValidationStatus.Invalid, summary.Status);
        Assert.Equal(2, summary.Failing);
    }

    // Nobody has looked, so what the validation was written to find may well be there.
    [Fact]
    public void AValidationThatCouldNotBeCheckedCountsAsNotPassingWithItsSeverity()
    {
        Assert.Equal(DataValidationStatus.Invalid, Of((Error, Broken), (Warning, Passed)).Status);
        Assert.Equal(DataValidationStatus.Warnings, Of((Warning, Broken), (Error, Passed)).Status);
        Assert.Equal(new DataValidationSummary(2, 0, 1, 1, 0), Of((Error, Broken), (Warning, Broken)));
    }

    [Fact]
    public void ItIsNotCalledHealthyWhileAValidationHasYetToBeChecked()
    {
        var summary = Of((Error, Passed), (Error, null));

        Assert.Equal(new DataValidationSummary(Total: 2, Passed: 1, Warnings: 0, Errors: 0, NotChecked: 1), summary);
        Assert.Null(summary.Status);
        Assert.Null(Of((Warning, null)).Status);
    }

    // What is known to fail is said, also while not everything has been checked.
    [Fact]
    public void WhatFailsIsToldAlsoWhileOtherValidationsHaveYetToBeChecked()
    {
        Assert.Equal(DataValidationStatus.Warnings, Of((Warning, Failed), (Error, null)).Status);
        Assert.Equal(DataValidationStatus.Invalid, Of((Error, Failed), (Error, null)).Status);
    }

    private static DataValidationState State(
        int number, DataValidationSeverity severity, DataValidationOutcome? outcome, bool removed = false)
    {
        var subject = DataValidationSubject.Transformation("sales_orders");
        var at = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
        return new DataValidationState(
            new DataValidation
            {
                Subject = subject,
                Number = number,
                Severity = severity,
                Name = $"Validation {number}",
                Sql = "SELECT order_id FROM warehouse.sales_orders WHERE amount < 0",
                Revision = 1,
            },
            CreatedAt: at,
            CreatedBy: null,
            ChangedAt: at,
            ChangedBy: null,
            RemovedAt: removed ? at : null,
            RemovedBy: null,
            // The check was made while the validation was a warning. What it is now is what counts.
            outcome is null
                ? null
                : new DataValidationCheck(
                    Guid.NewGuid(), subject, number, 1, Warning, outcome.Value, outcome is Failed ? 4 : null, null, at, null, null, 12));
    }

    [Fact]
    public void TheValidationsOfASubjectCountByTheSeverityTheyHaveNowAndTheOnesThatWereRemovedDoNot()
    {
        var summary = DataValidationSummary.Of(
        [
            State(1, Error, Passed),
            State(2, Error, Failed),
            State(3, Warning, Failed),
            State(4, Error, null),
            State(5, Error, Failed, removed: true),
        ]);

        Assert.Equal(new DataValidationSummary(Total: 4, Passed: 1, Warnings: 1, Errors: 1, NotChecked: 1), summary);
        Assert.True(State(5, Error, Failed, removed: true).IsRemoved);
        Assert.False(State(1, Error, Passed).IsRemoved);
    }
}
