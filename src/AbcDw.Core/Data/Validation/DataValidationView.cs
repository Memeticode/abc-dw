using System.Globalization;
using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// The one SQL object a validation is in the database, worked out from its definition: the
/// view whose SELECT statement returns what fails the validation.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here is written by hand. The view's name follows from the validation's subject, its
/// level, and its number, and what the view is follows from the <see cref="DataValidation"/>.
/// </para>
/// <para>
/// The views have a schema of their own, so the name can be the subject's ID with something
/// after it and still fit: PostgreSQL limits names to 63 characters, the ID of a
/// transformation has at most <see cref="DataTransformation.MaxIdLength"/>, and what comes
/// after it has 7.
/// </para>
/// </remarks>
public static class DataValidationView
{
    /// <summary>The schema that holds the view of every validation.</summary>
    public const string Schema = "validation";

    /// <summary>The view that a validation is in the database.</summary>
    /// <param name="validation">The definition, with the number it was given.</param>
    /// <param name="values">
    /// The environment variables the validation's SQL names, whose values stand in the view in
    /// place of the tags that name them. <see cref="EnvironmentValues.None"/> for SQL that names none.
    /// </param>
    public static SqlView Of(DataValidation validation, EnvironmentValues values)
    {
        ArgumentNullException.ThrowIfNull(validation);
        ArgumentNullException.ThrowIfNull(values);
        return new SqlView
        {
            Name = NameOf(validation),
            Definition = values.Apply(validation.Sql.Trim()),

            // Its SQL was written by a user, so it reads what the engineer's role may read and nothing else.
            Owner = AbcDwRoles.Engineer,
        };
    }

    /// <summary>
    /// The name of the view of a validation: its subject's ID, two underscores, a letter for
    /// its level, and its number in four digits, for example <c>validation.sales_orders__r0003</c>.
    /// The letter is <c>r</c> for a validation of rows and <c>a</c> for an aggregate one.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The number is not from 1 to <see cref="DataValidation.MaxNumber"/>.</exception>
    /// <summary>The name of the view of a validation.</summary>
    public static SqlObjectName NameOf(DataValidation validation)
    {
        ArgumentNullException.ThrowIfNull(validation);
        return NameOf(validation.Subject, validation.Level, validation.Number);
    }

    public static SqlObjectName NameOf(DataValidationSubject subject, DataValidationLevel level, int number)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (number is < 1 or > DataValidation.MaxNumber)
        {
            throw new ArgumentOutOfRangeException(
                nameof(number), number, $"A validation has a number from 1 to {DataValidation.MaxNumber}.");
        }

        return new SqlObjectName(
            Schema, $"{subject.Id}__{LetterOf(level)}{number.ToString("D4", CultureInfo.InvariantCulture)}");
    }

    /// <summary>
    /// Whose view a name is the name of: the subject, the level, and the number of the
    /// validation, or null when the name is not written as the name of a validation's view.
    /// Whether there is such a validation is not looked at.
    /// </summary>
    internal static (DataValidationSubject Subject, DataValidationLevel Level, int Number)? Read(SqlObjectName view)
    {
        if (view.Schema != Schema || Regex.Match(view.Name, NamePattern) is not { Success: true } match)
        {
            return null;
        }

        // Transformations are the one kind there is. Another kind will need a way of its own to be told by.
        var level = match.Groups["level"].Value == "r" ? DataValidationLevel.Row : DataValidationLevel.Aggregate;
        var number = int.Parse(match.Groups["number"].Value, CultureInfo.InvariantCulture);
        return number == 0 ? null : (DataValidationSubject.Transformation(match.Groups["id"].Value), level, number);
    }

    private static char LetterOf(DataValidationLevel level) => level switch
    {
        DataValidationLevel.Row => 'r',
        DataValidationLevel.Aggregate => 'a',
        _ => throw new ArgumentException("The validation has a level that does not exist."),
    };

    // The ID is everything before what the name ends with, so an ID that itself ends like the
    // name of a view is read back as it is.
    private const string NamePattern = @"^(?<id>.+)__(?<level>[ra])(?<number>\d{4})\z";
}
