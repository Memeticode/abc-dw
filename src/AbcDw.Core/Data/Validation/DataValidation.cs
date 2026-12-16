namespace AbcDw;

/// <summary>
/// A validation: a check on the data of one thing the warehouse holds, written by a person as
/// one SELECT statement, in the database engine's own SQL, that returns what fails the check.
/// It passes when the statement returns no rows.
/// </summary>
/// <remarks>
/// <para>
/// A validation belongs to its <see cref="Subject"/>, the thing whose data it checks, and has a
/// number of its own among that subject's validations. For now a subject is a transformation,
/// and a validation looks at the rows of its table. Its <see cref="Level"/> says what a row
/// the statement returns stands for: a row of that table that fails the check, or something
/// that is wrong with the rows taken together, such as that there are none.
/// </para>
/// <para>
/// This is the definition as it is written, and the only one that is written.
/// <see cref="DataValidationView"/> is the view that is made from it, and what checking it
/// found is recorded apart from both, as a <see cref="DataValidationCheck"/>. What it was
/// before, each time it was changed, is a <see cref="DataValidationChange"/>.
/// </para>
/// <para>
/// <see cref="DataValidationController"/> adds, changes, removes, and checks validations. What
/// is registered is kept in the <c>validation_registry</c> schema.
/// </para>
/// </remarks>
public sealed class DataValidation
{
    /// <summary>
    /// The highest number a validation can have. A number is written with four digits in the
    /// name of the validation's view.
    /// </summary>
    public const int MaxNumber = 9999;

    /// <summary>The most validations one subject can have at a time.</summary>
    public const int MaxPerSubject = 1000;

    /// <summary>The longest <see cref="Name"/> allowed, in characters.</summary>
    public const int MaxNameLength = 200;

    /// <summary>The longest <see cref="Description"/> allowed, in characters.</summary>
    public const int MaxDescriptionLength = 2000;

    /// <summary>What the validation checks the data of.</summary>
    public required DataValidationSubject Subject { get; init; }

    /// <summary>
    /// Its number among the validations of its subject, from 1 to <see cref="MaxNumber"/>. It
    /// is given when the validation is added, it stays the validation's for good, and it is
    /// not given to another once the validation is removed. 0 for a definition that has not
    /// been added.
    /// </summary>
    public int Number { get; init; }

    /// <summary>
    /// What one row its statement returns stands for. It is set when the validation is added
    /// and cannot be changed afterwards, since the name of the validation's view tells it.
    /// </summary>
    public DataValidationLevel Level { get; init; } = DataValidationLevel.Row;

    /// <summary>How much it matters when the validation fails.</summary>
    public DataValidationSeverity Severity { get; init; } = DataValidationSeverity.Error;

    /// <summary>What the validation is called: what it checks, in a few words.</summary>
    public required string Name { get; init; }

    /// <summary>What the validation is for, in a few sentences.</summary>
    public string? Description { get; init; }

    /// <summary>
    /// One SELECT statement that returns what fails the check. For a validation of a
    /// transformation it reads that transformation's table. At the level of rows it also
    /// returns the table's merge key columns, so that each row it returns can be told to be a row of
    /// the table. Beside that table it may read what the input of a transformation may read,
    /// and nothing else.
    /// </summary>
    public required string Sql { get; init; }

    /// <summary>
    /// Which registered version of the statement this is: 1 when the validation was added, and
    /// one more each time its SQL was changed. 0 for a definition that has not been added.
    /// </summary>
    public int Revision { get; init; }

    /// <summary>How the validation is written in messages, for example <c>validation 3 of transformation 'sales_orders'</c>.</summary>
    public string Label => $"validation {Number} of {Subject.Label}";

    /// <summary>
    /// The validation a transformation is given when it is registered: that its table has
    /// rows. It is the transformation's first validation, an aggregate one, and an error while
    /// it fails. From then on it is a validation like any other, which can be changed and
    /// removed.
    /// </summary>
    /// <param name="subject">The transformation.</param>
    /// <param name="table">The transformation's table.</param>
    /// <param name="dialect">The SQL of the database engine the table is in.</param>
    /// <remarks>
    /// A count without GROUP BY returns one row also for a table without rows, and HAVING
    /// keeps that row only then. So the statement returns one row, which says 0, while the
    /// table is empty, and none once it holds something.
    /// </remarks>
    public static DataValidation HasRows(DataValidationSubject subject, SqlObjectName table, ISqlDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(dialect);
        return new DataValidation
        {
            Subject = subject,
            Number = 1,
            Level = DataValidationLevel.Aggregate,
            Severity = DataValidationSeverity.Error,
            Name = "Has rows",
            Description = "The table holds at least one row.",
            Sql = $"SELECT COUNT(*) AS row_count\nFROM {dialect.Quote(table)}\nHAVING COUNT(*) = 0",
            Revision = 1,
        };
    }

    /// <summary>Checks that the definition can be registered, as far as it can be told without the database.</summary>
    /// <exception cref="ArgumentException">
    /// The subject is not one that can be validated, the number is out of range, there is no
    /// name or no SQL, the name or the description is too long, or the level or the severity
    /// is not one there is.
    /// </exception>
    public void Check()
    {
        ArgumentNullException.ThrowIfNull(Subject);
        Subject.Check();

        if (Number is < 0 or > MaxNumber)
        {
            throw new ArgumentException($"A validation has a number from 1 to {MaxNumber}, and {Number} is not one.");
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            throw new ArgumentException("A validation needs a name that says what it checks.");
        }

        if (Name.Trim().Length > MaxNameLength)
        {
            throw new ArgumentException(
                $"The name of the validation has {Name.Trim().Length} characters. The most allowed is {MaxNameLength}.");
        }

        if (Description is { Length: > MaxDescriptionLength })
        {
            throw new ArgumentException(
                $"The description of the validation has {Description.Length} characters. " +
                $"The most allowed is {MaxDescriptionLength}.");
        }

        if (string.IsNullOrWhiteSpace(Sql))
        {
            throw new ArgumentException("A validation needs SQL that returns what fails it.");
        }

        if (!Enum.IsDefined(Level))
        {
            throw new ArgumentException("The validation has a level that does not exist.");
        }

        if (!Enum.IsDefined(Severity))
        {
            throw new ArgumentException("The validation has a severity that does not exist.");
        }
    }
}

/// <summary>What a validation checks the data of: one thing the warehouse holds, told by its kind and its ID.</summary>
/// <param name="Kind">What kind of thing it is.</param>
/// <param name="Id">Its ID among the things of that kind.</param>
/// <remarks>
/// Validations are recorded by subject and not by transformation, so that other kinds of
/// thing, such as a reference or a dataset, can be given validations without the record of
/// them changing its shape.
/// </remarks>
public sealed record DataValidationSubject(DataValidationSubjectKind Kind, string Id)
{
    /// <summary>The longest <see cref="Id"/> the record of a validation has room for, whatever the kind.</summary>
    public const int MaxIdLength = 200;

    /// <summary>The transformation with the given ID, as the subject of a validation.</summary>
    public static DataValidationSubject Transformation(string id) => new(DataValidationSubjectKind.Transformation, id);

    /// <summary>How the subject is written in messages, for example <c>transformation 'sales_orders'</c>.</summary>
    public string Label => Kind switch
    {
        DataValidationSubjectKind.Transformation => $"transformation '{Id}'",
        _ => $"'{Id}'",
    };

    /// <summary>Checks that the subject is written as one that can be validated. Whether there is such a thing is not looked at.</summary>
    /// <exception cref="ArgumentException">The kind is not one there is, or the ID breaks the rules for an ID of that kind.</exception>
    public void Check()
    {
        switch (Kind)
        {
            case DataValidationSubjectKind.Transformation:
                DataTransformation.CheckId(Id);
                break;
            default:
                throw new ArgumentException($"'{Kind}' is not a kind of thing that can be validated.");
        }
    }
}

/// <summary>The kinds of thing that can be given validations.</summary>
public enum DataValidationSubjectKind
{
    /// <summary>A transformation. Its validations look at the rows of the table it publishes.</summary>
    Transformation,
}

/// <summary>What one row that the statement of a validation returns stands for.</summary>
public enum DataValidationLevel
{
    /// <summary>
    /// One row of the subject's data that fails the check, for example an order that was paid
    /// more than its amount. The statement returns the columns that tell such a row from the
    /// others. The validation fails when there is such a row.
    /// </summary>
    Row,

    /// <summary>
    /// Something that is wrong with the subject's rows taken together, for example that there
    /// are none, that the newest is not of today, or a customer with more orders than there
    /// can be. The statement aggregates the rows and keeps what fails the check, which is what
    /// HAVING is for, so what it returns are not rows of the subject's data and need not tell
    /// one from another. The validation fails when the statement returns anything.
    /// </summary>
    /// <remarks>
    /// Whether a statement aggregates is not looked at. What the level decides is that the
    /// statement does not have to return the columns that tell one row of the data from another.
    /// </remarks>
    Aggregate,
}

/// <summary>How much it matters when a validation fails.</summary>
public enum DataValidationSeverity
{
    /// <summary>The data is wrong while the validation fails: its subject is invalid.</summary>
    Error,

    /// <summary>Something to look at. Its subject is not invalid because of it.</summary>
    Warning,
}

/// <summary>What the database says about a SELECT statement that is to be a validation.</summary>
/// <param name="Columns">The columns the statement returns, in order: what is shown of each row it returns.</param>
/// <param name="Dependencies">What the statement reads, in name order. The subject's own data is among it.</param>
public sealed record DataValidationInspection(
    IReadOnlyList<SqlColumn> Columns, IReadOnlyList<DataTransformationDependency> Dependencies);
