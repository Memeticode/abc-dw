namespace AbcDw.Server;

// The JSON documents of the validation endpoints.

/// <summary>The SQL of a validation to look at before it is saved.</summary>
/// <param name="Sql">One SELECT statement that returns what fails.</param>
/// <param name="Level">What a row the statement returns is to stand for. A row of the table when the request does not say.</param>
public sealed record InspectValidationRequest(string? Sql, DataValidationLevel? Level = null);

/// <summary>What the database says a SELECT statement that is to be a validation returns and reads.</summary>
/// <param name="Columns">The columns of each row the statement returns, in order.</param>
/// <param name="Reads">What the statement reads. The table of the transformation is among it.</param>
public sealed record ValidationInspectionDto(IReadOnlyList<ColumnDto> Columns, IReadOnlyList<TransformationReadDto> Reads)
{
    public static ValidationInspectionDto From(DataValidationInspection inspection) => new(
        inspection.Columns.Select(ColumnDto.From).ToArray(), inspection.Dependencies.Select(TransformationReadDto.From).ToArray());
}

/// <summary>
/// A validation to add, or what one that is there is to become. The transformation and, for a
/// change, the number are the ones in the path.
/// </summary>
/// <param name="Name">What the validation is called: what it checks, in a few words.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Severity">How much it matters when it fails. An error when the request does not say.</param>
/// <param name="Sql">One SELECT statement that returns what fails.</param>
/// <param name="Level">
/// What a row the statement returns stands for: Row for a row of the table that fails, which
/// then has to return the table's merge key columns, or Aggregate for what is wrong with the rows
/// taken together. When the request does not say, a validation is added as one of rows, and one
/// that is changed keeps the level it has, which cannot be changed.
/// </param>
/// <param name="Comment">
/// Why the validation is added or changed. It is kept with the entry that the record of the
/// validation's changes gets, and is no part of the validation.
/// </param>
public sealed record ValidationRequest(
    string? Name,
    string? Description,
    DataValidationSeverity? Severity,
    string? Sql,
    DataValidationLevel? Level = null,
    string? Comment = null)
{
    /// <param name="transformationId">The transformation in the path.</param>
    /// <param name="number">The number in the path, or 0 for a validation that is added.</param>
    /// <param name="level">The level to take when the request names none.</param>
    public DataValidation ToValidation(
        string transformationId, int number = 0, DataValidationLevel level = DataValidationLevel.Row) => new()
    {
        Subject = DataValidationSubject.Transformation(transformationId),
        Number = number,
        Level = Level ?? level,
        Severity = Severity ?? DataValidationSeverity.Error,
        Name = Name ?? "",
        Description = Description,
        Sql = Sql ?? "",
    };
}

/// <summary>How the validations of a transformation stand, in numbers, and what that comes to.</summary>
/// <param name="Status">
/// Healthy, Warnings, or Invalid. Null when there is nothing to say: there are no validations,
/// or none is known to fail and not every one has been checked.
/// </param>
/// <param name="Total">How many validations there are.</param>
/// <param name="Passed">How many passed when they were last checked.</param>
/// <param name="Warnings">How many warnings did not pass: they failed, or could not be checked.</param>
/// <param name="Errors">How many errors did not pass.</param>
/// <param name="NotChecked">How many have yet to be checked since they or the rows they look at last changed.</param>
public sealed record ValidationSummaryDto(
    DataValidationStatus? Status, int Total, int Passed, int Warnings, int Errors, int NotChecked)
{
    public static ValidationSummaryDto From(DataValidationSummary summary) => new(
        summary.Status, summary.Total, summary.Passed, summary.Warnings, summary.Errors, summary.NotChecked);
}

/// <summary>One check of a validation: when it was made, and what it found.</summary>
/// <param name="Id">The check's ID.</param>
/// <param name="Revision">The revision of the validation's SQL that was checked.</param>
/// <param name="Severity">How much it mattered that the validation failed, as it was set then.</param>
/// <param name="Outcome">Passed, Failed, or Broken when the rows could not be counted.</param>
/// <param name="FailingRows">How many rows the validation returned, which is how many failed. Null when they could not be counted.</param>
/// <param name="Reason">Why they could not be counted. Null when they were.</param>
/// <param name="CheckedAt">When the check ended.</param>
/// <param name="CheckedBy">Who asked for it, or for the refresh it followed.</param>
/// <param name="ExecutionId">The execution of a refresh run it followed. Null for a check that was asked for by itself.</param>
/// <param name="DurationMs">How long it took, in milliseconds.</param>
public sealed record ValidationCheckDto(
    Guid Id,
    int Revision,
    DataValidationSeverity Severity,
    DataValidationOutcome Outcome,
    long? FailingRows,
    string? Reason,
    DateTimeOffset CheckedAt,
    string? CheckedBy,
    Guid? ExecutionId,
    long DurationMs)
{
    public static ValidationCheckDto? From(DataValidationCheck? check) => check is null
        ? null
        : new(
            check.Id,
            check.Revision,
            check.Severity,
            check.Outcome,
            check.FailingRows,
            check.Reason,
            check.CheckedAt,
            check.CheckedBy,
            check.ExecutionId,
            check.DurationMs);
}

/// <summary>
/// One entry in the record of what was done to a validation, with the validation as it was
/// from then on. What a change did is told by setting its entry against the one before it.
/// </summary>
/// <param name="Sequence">Which entry of the validation it is: 1 for its first.</param>
/// <param name="Kind">
/// Added, Changed, or Removed. Existing for the first entry of a validation that was there
/// before changes were kept: it says what the validation was then, and nothing was done.
/// </param>
/// <param name="Name">What the validation was called from then on.</param>
/// <param name="Description">What it was said to be for from then on.</param>
/// <param name="Severity">How much it mattered when it failed, from then on.</param>
/// <param name="Sql">Its SQL from then on.</param>
/// <param name="Revision">
/// The revision its SQL was at from then on. It is higher than in the entry before when the
/// SQL was changed, and the same when it was not.
/// </param>
/// <param name="ChangedAt">When it was done.</param>
/// <param name="ChangedBy">Who did it.</param>
/// <param name="Comment">Why, when whoever did it said so.</param>
public sealed record ValidationChangeDto(
    int Sequence,
    DataValidationChangeKind Kind,
    string Name,
    string? Description,
    DataValidationSeverity Severity,
    string Sql,
    int Revision,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    string? Comment)
{
    public static ValidationChangeDto From(DataValidationChange change) => new(
        change.Sequence,
        change.Kind,
        change.Name,
        change.Description,
        change.Severity,
        change.Sql,
        change.Revision,
        change.ChangedAt,
        change.ChangedBy,
        change.Comment);
}

/// <summary>A validation as it is listed: what it is called and how it stands, without its SQL.</summary>
/// <param name="Number">Its number among the validations of its transformation.</param>
/// <param name="Name">What it is called.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Level">What a row it returns stands for: Row for a row of the table that fails, Aggregate for what is wrong with the rows taken together.</param>
/// <param name="Severity">How much it matters when it fails, as it is set now.</param>
/// <param name="Revision">The revision its SQL is at.</param>
/// <param name="ChangedAt">When it was last changed, or added.</param>
/// <param name="RemovedAt">When it was removed. Null for one that is there.</param>
/// <param name="Check">
/// In the list of a transformation's validations, the check that holds now, or null when the
/// validation has yet to be checked. In the list of what followed an execution, the check that
/// followed it.
/// </param>
public sealed record ValidationListItemDto(
    int Number,
    string Name,
    string? Description,
    DataValidationLevel Level,
    DataValidationSeverity Severity,
    int Revision,
    DateTimeOffset ChangedAt,
    DateTimeOffset? RemovedAt,
    ValidationCheckDto? Check)
{
    /// <summary>The validation with the check that holds for it.</summary>
    public static ValidationListItemDto From(DataValidationState state) => From(state, state.Check);

    /// <summary>The validation with one of the checks that were made of it.</summary>
    public static ValidationListItemDto From(DataValidationState state, DataValidationCheck? check) => new(
        state.Validation.Number,
        state.Validation.Name,
        state.Validation.Description,
        state.Validation.Level,
        state.Validation.Severity,
        state.Validation.Revision,
        state.ChangedAt,
        state.RemovedAt,
        ValidationCheckDto.From(check));
}

/// <summary>The validations of a transformation, in the order of their numbers, with how they stand taken together.</summary>
/// <param name="Summary">How the validations that are there stand. One that was removed is not counted.</param>
/// <param name="Items">The validations.</param>
public sealed record ValidationListDto(ValidationSummaryDto Summary, IReadOnlyList<ValidationListItemDto> Items)
{
    public static ValidationListDto From(IReadOnlyList<DataValidationState> validations) => new(
        ValidationSummaryDto.From(DataValidationSummary.Of(validations)),
        validations.Select(ValidationListItemDto.From).ToArray());
}

/// <summary>
/// A validation: its definition, the view it is in the database, what that view returns and
/// reads now, how it stands, and what no longer agrees with the database.
/// </summary>
/// <param name="TransformationId">The transformation it checks the rows of.</param>
/// <param name="Number">Its number among the validations of that transformation.</param>
/// <param name="Name">What it is called.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Level">What a row it returns stands for.</param>
/// <param name="Severity">How much it matters when it fails.</param>
/// <param name="Sql">The SELECT statement that returns what fails.</param>
/// <param name="Revision">The revision its SQL is at.</param>
/// <param name="View">The view the validation is in the database.</param>
/// <param name="CreatedAt">When it was added.</param>
/// <param name="CreatedBy">Who added it.</param>
/// <param name="ChangedAt">When it was last changed, or added.</param>
/// <param name="ChangedBy">Who changed it last.</param>
/// <param name="RemovedAt">When it was removed. Null for one that is there.</param>
/// <param name="RemovedBy">Who removed it.</param>
/// <param name="Columns">The columns its view returns now. Empty when the view is not there.</param>
/// <param name="Reads">What its view reads now. Empty when the view is not there.</param>
/// <param name="Check">The check that holds now, or null when it has yet to be checked.</param>
/// <param name="Problems">What no longer agrees with the database, in words. Empty when everything does.</param>
public sealed record ValidationDto(
    string TransformationId,
    int Number,
    string Name,
    string? Description,
    DataValidationLevel Level,
    DataValidationSeverity Severity,
    string Sql,
    int Revision,
    RelationNameDto View,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    DateTimeOffset ChangedAt,
    string? ChangedBy,
    DateTimeOffset? RemovedAt,
    string? RemovedBy,
    IReadOnlyList<ColumnDto> Columns,
    IReadOnlyList<TransformationReadDto> Reads,
    ValidationCheckDto? Check,
    IReadOnlyList<string> Problems);
