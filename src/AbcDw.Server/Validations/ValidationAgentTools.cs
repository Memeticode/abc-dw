using System.Text.Json.Nodes;
using static AbcDw.Server.AgentToolSchema;

namespace AbcDw.Server;

/// <summary>
/// The agent's tools for the validations of transformations: every endpoint
/// <see cref="ValidationEndpoints"/> maps, each under a name, with what it does and what it takes.
/// </summary>
/// <remarks>
/// <para>
/// The words here are what the agent reads to choose a tool and to call it rightly, so they
/// say what a validation is, what its statement returns at each level, and that it is found
/// by the ID of its transformation and its own number.
/// </para>
/// <para>
/// Two tools carry SQL and change nothing, as the two of
/// <see cref="TransformationAgentTools"/> do: they are run when the agent uses them, for an
/// engineer. Checking a validation is another matter: a check is recorded, under the name of
/// whoever asked for it, and says from then on how the validation stands. So a check is
/// proposed, like every other change. What a validation returns now can be read without one.
/// </para>
/// </remarks>
internal static class ValidationAgentTools
{
    private const string AreaName = "validations";

    public static AgentToolArea Area { get; } = new(
        AreaName,
        "Validations: the checks people wrote on the rows of a transformation's table, each one SELECT statement that " +
        "returns what fails, so that it passes when it returns no rows. Each has a number among the validations of its " +
        "transformation, a level (Row for rows of the table that fail, Aggregate for what is wrong with the rows taken " +
        "together), a severity (Error or Warning), the checks that were made of it, and the history of its definition. " +
        "A refresh checks the validations of every table it loads.");

    private const string RowSetNote =
        "The answer has 'columns' (each with its name and data kind), 'rows' (each a list of values in the order of " +
        "the columns), and 'totalRowCount', which counts every row that matches, not only those of this page.";

    private const string SqlNote =
        "The SQL is one SELECT statement, in the SQL of the deployment's database, that returns what fails. It reads the " +
        "table of its transformation, and may read datasets, references, and the tables of other transformations " +
        "beside it, each named with its schema as transformation_readable gives it. At the level Row it returns the " +
        "merge key columns of the table, under their names, with whatever else is to be shown of a row that fails. At " +
        "the level Aggregate it returns what it likes, such as a count that is too low. " +
        TransformationAgentTools.VariablesNote;

    // What the tools take, piece by piece.

    private static (string, JsonObject) Id => ("id", Text("The ID of the transformation, as transformation_list gives it."));

    private static (string, JsonObject) Number =>
        ("number", Whole("The number of the validation among those of its transformation, as validation_list gives it.", 1));

    private static (string, JsonObject) Sql => ("sql", Text("One SELECT statement that returns what fails."));

    private static (string, JsonObject) PageLimit => ("limit", Whole("How many to read at most. 50 when left out.", 1, MaxRows));

    private static (string, JsonObject) Level(string leftOut) => ("level", OneOf(
        "What a row the statement returns stands for: Row for a row of the table that fails, or Aggregate for what is " +
        "wrong with the rows taken together. " + leftOut,
        Enum.GetNames<DataValidationLevel>()));

    /// <summary>What a validation is made of, which adding one and changing one both take whole.</summary>
    private static (string, JsonObject)[] Definition(string levelLeftOut) =>
    [
        ("name", Text($"What the validation is called: what it checks, in a few words. At most {DataValidation.MaxNameLength} characters.")),
        ("description", Text($"What it is for, in plain text. At most {DataValidation.MaxDescriptionLength:N0} characters.")),
        ("severity", OneOf(
            "How much it matters when it fails: Error when the data is wrong while it fails, or Warning for something to look at. Left out, Error.",
            Enum.GetNames<DataValidationSeverity>())),
        Sql,
        Level(levelLeftOut),
    ];

    private static AgentToolBinding Reads(string name, string route, string summary, string takes) =>
        new(name, AreaName, "GET", route, summary, takes);

    /// <summary>A tool that carries SQL to an endpoint that changes nothing, and so is run when the agent uses it.</summary>
    private static AgentToolBinding Tries(string name, string route, string summary, string takes) =>
        new(name, AreaName, "POST", route, summary, takes) { ChangesNothing = true };

    /// <summary>A tool whose endpoint says what the change would do before it is made, and keeps why it was made.</summary>
    private static AgentToolBinding Changes(string name, string method, string route, string summary, string takes) =>
        new(name, AreaName, method, route, summary, takes)
        {
            Preview = AgentToolPreview.Plan,
            CommentIn = method == "DELETE" ? AgentToolComment.Query : AgentToolComment.Body,
        };

    public static IReadOnlyList<AgentToolBinding> Tools { get; } =
    [
        // Reading

        Reads(
            "validation_list",
            "/transformations/{id}/validations",
            "Lists the validations of a transformation, each with its number, name, level, severity, and the check that holds for it now, and how they stand taken together.",
            Takes([Id, ("removed", Flag("True to list the validations that were removed as well. Left out, only those that are there."))], "id")) with
        {
            Details =
                "A check's 'outcome' is Passed, Failed, or Broken when the rows could not be counted, with 'failingRows' and " +
                "the 'reason'. 'check' is null for a validation that has yet to be checked since it or the rows it looks at changed.",
        },

        Reads(
            "validation_get",
            "/transformations/{id}/validations/{number:int}",
            "Reads one validation: its name, description, level, severity, and SQL, what its view returns and reads, the check that holds for it now, and what no longer agrees with the database.",
            Takes([Id, Number], "id", "number")),

        Reads(
            "validation_rows",
            "/transformations/{id}/validations/{number:int}/rows",
            "Reads a page of the rows a validation returns now, which are what fails it, sorted and filtered as asked, and counts them.",
            Takes(
                [
                    Id, Number, Limit, Offset,
                    ("sort", Text("Column names separated by commas, each with a leading - to sort from largest to smallest.")),
                    ("filter", Texts(
                        "Conditions every row is to meet, each written column:operator:value, or column:operator for IsNull and " +
                        "IsNotNull, over the columns the validation returns.")),
                ],
                "id",
                "number")) with
        {
            MaxLimit = MaxRows,
            Details =
                "It runs the validation's statement against the table as it is now, and records nothing: it is how to see " +
                "what fails without a check. The operators of a filter are Equal, NotEqual, LessThan, LessThanOrEqual, " +
                "GreaterThan, GreaterThanOrEqual, Contains, StartsWith, IsNull, and IsNotNull. " + RowSetNote,
        },

        Reads(
            "validation_checks",
            "/transformations/{id}/validations/{number:int}/checks",
            "Reads a page of the checks that were made of a validation, the newest first: what each found, when, who asked for it, and the refresh it followed when it followed one.",
            Takes([Id, Number, Limit, Offset], "id", "number")) with
        {
            MaxLimit = MaxRows,
        },

        Reads(
            "validation_changes",
            "/transformations/{id}/validations/{number:int}/changes",
            "Reads what was done to a validation, the latest first: that it was added, each change, and that it was removed, with who, when, and why, and the validation as it was from then on.",
            Takes([Id, Number], "id", "number")),

        Reads(
            "validation_checks_of_execution",
            "/transformations/{id}/executions/{executionId:guid}/validations",
            "Lists the validations that were checked when one execution of a refresh run had loaded a transformation's table, each with what was found then.",
            Takes(
                [Id, ("executionId", Text("The ID of the execution, as transformation_executions and refresh_get give it."))],
                "id",
                "executionId")),

        // Looking at SQL and trying it

        Tries(
            "validation_inspect_sql",
            "/transformations/{id}/validations/inspect",
            "Says what a SELECT statement returns and reads, and whether it can be a validation of the transformation at the level named, without running it or saving anything.",
            Takes([Id, Sql, Level("Left out, Row.")], "id", "sql")) with
        {
            Details = SqlNote,
        },

        Tries(
            "validation_try_sql",
            "/transformations/{id}/validations/inspect/rows",
            "Runs a SELECT statement that could be a validation of the transformation and answers with the first rows it returns, which are what would fail it now, and how many there are in all. Nothing is saved.",
            Takes([Id, Sql, Level("Left out, Row."), PageLimit], "id", "sql")) with
        {
            MaxLimit = MaxRows,
            InQuery = new HashSet<string> { "limit" },
            Details = SqlNote + " The statement does run, and is given a limited time. " + RowSetNote,
        },

        // Changing

        Changes(
            "validation_add",
            "POST",
            "/transformations/{id}/validations",
            "Adds a validation to a transformation, which gets the next number. It is checked by every refresh of the transformation from then on.",
            Takes([Id, .. Definition("Left out, Row. It cannot be changed afterwards.")], "id", "name", "sql")) with
        {
            Details =
                "Try the statement with validation_try_sql first, to see that it can be a validation and what it would " +
                "find now. " + SqlNote + " " + SqlLayoutNote,
        },

        Changes(
            "validation_change",
            "PUT",
            "/transformations/{id}/validations/{number:int}",
            "Changes a validation: it becomes what is given, whole. What is left out is taken away, not kept.",
            Takes([Id, Number, .. Definition("Left out, the level the validation has, which is the only one it can have.")], "id", "number", "name", "sql")) with
        {
            Details =
                "Read the validation with validation_get first and give everything it has that is to stay: name, " +
                "description, severity, and SQL. " + SqlNote + " " + SqlLayoutNote,
        },

        Changes(
            "validation_remove",
            "DELETE",
            "/transformations/{id}/validations/{number:int}",
            "Removes a validation: it is no longer checked. The record of it stays, with its changes and the checks that were made of it, and its number is not given to another.",
            Takes([Id, Number], "id", "number")),

        new(
            "validation_check",
            AreaName,
            "POST",
            "/transformations/{id}/validations/{number:int}/check",
            "Checks one validation now: counts the rows it returns, records what was found under the person's name, and has the validation stand as that from then on.",
            Takes([Id, Number], "id", "number"))
        {
            Details =
                "To see what fails without recording a check, read validation_rows. A check is refused while a refresh " +
                "runs, which checks the validations of what it loads itself.",
        },

        new(
            "validation_check_all",
            AreaName,
            "POST",
            "/transformations/{id}/validations/check",
            "Checks every validation of a transformation now, one after another, records what each found under the person's name, and answers with how they stand then.",
            Takes([Id], "id"))
        {
            Details = "A check is refused while a refresh runs, which checks the validations of what it loads itself.",
        },
    ];
}
