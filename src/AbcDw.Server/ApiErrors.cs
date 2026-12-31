using System.Data.Common;
using Microsoft.AspNetCore.Http;

namespace AbcDw.Server;

/// <summary>Turns the exceptions of the SQL model into HTTP error responses.</summary>
/// <remarks>
/// Every error is a problem details document (RFC 9457) whose <c>detail</c> is the message to
/// show the user. The status tells the kind of error apart:
/// 400 for a request that is not valid, 404 for something that does not exist, and 409 for a
/// request that is valid but that the database, as it is now, refuses. An expression that is
/// refused says more beside its message: its <c>code</c>, the <c>position</c> of the first
/// character it is about, counted from nothing, and their <c>length</c>, the
/// <c>suggestion</c> to write in their place, and the <c>reference</c> to the field whose
/// expression it is, each where it can be told.
/// </remarks>
internal static class ApiErrors
{
    /// <summary>
    /// The <c>code</c> of the problem that says the database lacks something that setting it up
    /// creates. A client can tell by it to send the user to the page where that is done.
    /// </summary>
    public const string NotSetUpCode = "database-not-set-up";

    /// <summary>Runs an endpoint and answers with a problem when it throws an error the API knows.</summary>
    public static async ValueTask<object?> Filter(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try
        {
            return await next(context);
        }
        catch (Exception error) when (ToProblem(error) is { } problem)
        {
            return problem;
        }
    }

    /// <summary>The response for a thing that does not exist.</summary>
    public static IResult NotFound(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found", detail: detail);

    /// <summary>The response for a request that is not valid.</summary>
    public static IResult BadRequest(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The request is not valid", detail: detail);

    private static IResult? ToProblem(Exception error) => error switch
    {
        // An expression of a definition is refused: where in its line of text it is, and what to write there instead,
        // are told with the reason, each where it can be.
        AbcDw.Semantic.ExpressionException { Diagnostic: var told } => Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: "The request is not valid",
            detail: told.Message,
            extensions: new (string Name, object? Value)[]
                {
                    ("code", told.Code), ("position", told.At), ("length", told.Length), ("suggestion", told.Suggestion), ("reference", told.Reference),
                }
                .Where(each => each.Value is not null)
                .ToDictionary(each => each.Name, each => each.Value)),

        // The request breaks a rule of the model, whatever the database holds.
        ArgumentException or NotSupportedException or FormatException => BadRequest(error.Message),

        // The database lacks something of AbcDw's own, which is created where the database is set up.
        DatabaseNotSetUpException notSetUp => NotSetUp(notSetUp),

        // The database cannot read SQL that was written by hand, and the place of the fault is told with the reason.
        SqlStatementException { Position: { } position, Length: { } length } statement => Results.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "The SQL is not valid",
            detail: statement.Message,
            extensions: new Dictionary<string, object?> { ["position"] = position, ["length"] = length }),

        // A batch was undone. The reason is the failure of one of its commands.
        SqlBatchException batch => Conflict(batch.Failure.Reason),

        // The model or the database refuses the request as things are now: something already
        // exists, a row is referred to, a key is repeated, a row is no longer there.
        InvalidOperationException or DbException => Conflict(error.Message),

        // A directory or a file of the host cannot be read as things are now, or is not written as it is to be.
        IOException or InvalidDataException => Conflict(error.Message),

        _ => null,
    };

    private static IResult Conflict(string detail) => Results.Problem(
        statusCode: StatusCodes.Status409Conflict, title: "The change could not be made", detail: detail);

    private static IResult NotSetUp(DatabaseNotSetUpException error) => Results.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "The database is not set up",
        detail: $"{error.Message} That is done on the Administration page.",
        extensions: new Dictionary<string, object?> { ["code"] = NotSetUpCode });
}
