using System.Globalization;
using System.Text.Json;

namespace AbcDw.Agent.OpenAI;

/// <summary>
/// What is said when OpenAI did not answer: which of the ways a request can fail it was, in
/// words for whoever reads the chat.
/// </summary>
/// <remarks>
/// What OpenAI said of a request it refused is passed on with it, but for a key it refused,
/// which OpenAI says back in part. The key is never part of what is said: none is made up
/// from the request.
/// </remarks>
internal static class OpenAIFailure
{
    /// <summary>
    /// The failure an error of a request is told as, or null for an error that is no failure
    /// of OpenAI's to answer: the answer was stopped by whoever asked for it.
    /// </summary>
    public static AgentProviderException? Of(Exception error, string model, CancellationToken stopped) => error switch
    {
        OperationCanceledException when stopped.IsCancellationRequested => null,

        // Without the error itself, which holds what OpenAI said of the key.
        OpenAIError { Status: 401 } => new AgentProviderException(
            "OpenAI did not let the deployment in: it refused the key that the agent's secret holds."),
        OpenAIError { Status: 403 } => Failure(
            $"OpenAI does not let the key that the agent's secret holds ask the model '{model}'{Said(error)}", error),
        OpenAIError { Status: 404 } or OpenAIError { Code: "model_not_found" } => Failure(
            $"OpenAI knows no model named '{model}'{Said(error)}", error),
        OpenAIError { Status: 413 } or OpenAIError { Code: "context_length_exceeded" } => Failure(
            "The chat has grown longer than the model reads in one request.", error),
        OpenAIError { Status: 429 } => Failure(
            $"OpenAI is being asked more than the deployment's account allows at the moment{Said(error)}", error),
        OpenAIError { Status: 400 or 422 } => Failure($"OpenAI refused the request as not valid{Said(error)}", error),
        OpenAIError { Status: >= 400 and < 500 } => Failure($"OpenAI refused the request{Said(error)}", error),
        OpenAIError { Status: not null } => Failure(
            $"OpenAI could not answer at the moment{Said(error)} Asking again in a little while may work.", error),

        // An answer that had begun and broke off, which OpenAI says in the stream itself.
        OpenAIError => Failure($"OpenAI's answer broke off{Said(error)}", error),
        HttpRequestException or IOException => Failure($"OpenAI could not be reached: {error.Message}", error),

        // Not stopped by whoever asked, so the request ran out of time.
        OperationCanceledException => Failure("OpenAI did not answer in time.", error),
        JsonException or InvalidDataException => Failure($"OpenAI's answer could not be read: {error.Message}", error),
        _ => null,
    };

    private static AgentProviderException Failure(string message, Exception error) => new(message, error);

    /// <summary>What OpenAI said of the request, to end a sentence with, or the end of the sentence alone.</summary>
    private static string Said(Exception error) =>
        error is OpenAIError { Said: { Length: > 0 } said } ? $": {said.TrimEnd('.')}." : ".";
}

/// <summary>
/// What OpenAI says in the place of an answer: that it refuses a request, with the status it
/// answered the request with, or, in the stream of an answer that had begun, that the answer
/// broke off.
/// </summary>
internal sealed class OpenAIError : Exception
{
    /// <summary>The longest OpenAI is waited for before a request is sent again, where it says how long.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);

    private OpenAIError(int? status, string? code, string? said)
        : base(said is { Length: > 0 } ? said : status is null ? "The answer broke off." : $"The request was answered with status {status}.")
    {
        Status = status;
        Code = code;
        Said = said;
    }

    /// <summary>The status OpenAI answered the request with, or null for an answer that had begun and broke off.</summary>
    public int? Status { get; }

    /// <summary>The name OpenAI has for what went wrong, such as <c>context_length_exceeded</c>, when it gave one.</summary>
    public string? Code { get; }

    /// <summary>What OpenAI said of it, in its own words, when it said anything.</summary>
    public string? Said { get; }

    /// <summary>
    /// Whether the same request may be sent again by itself: OpenAI says so, or, where it
    /// says nothing of it, could not take the request at the moment.
    /// </summary>
    public bool MayBeAskedAgain { get; private init; }

    /// <summary>How long OpenAI says to wait before the request is sent again, when it says.</summary>
    public TimeSpan? Wait { get; private init; }

    /// <summary>
    /// Whether OpenAI refused the request as one it cannot read. A chat that has grown too
    /// long is not that: it is read, and found too long.
    /// </summary>
    public bool SaysTheRequestIsNotValid => Status == 400 && Code != "context_length_exceeded";

    /// <summary>The error OpenAI refused a request with.</summary>
    public static async Task<OpenAIError> OfAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        string? code = null;
        string? said = null;
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error))
            {
                code = OpenAIAnswer.Text(error, "code");
                said = OpenAIAnswer.Text(error, "message");
            }
        }
        catch (JsonException)
        {
            // An error that is not said the way OpenAI says one is told by its status alone.
        }

        return new OpenAIError(status, code, said)
        {
            // What OpenAI says of asking again comes first. Where it says nothing: it did not
            // answer in time, was busy with the same thing, is asked too much, or failed.
            MayBeAskedAgain = Header(response, "x-should-retry") switch
            {
                "true" => true,
                "false" => false,
                _ => status is 408 or 409 or 429 or >= 500,
            },
            Wait = WaitOf(response),
        };
    }

    /// <summary>The error an answer that had begun broke off with, as the stream says it.</summary>
    public static OpenAIError OfABrokenAnswer(JsonElement? error) =>
        new(null, OpenAIAnswer.Text(error, "code"), OpenAIAnswer.Text(error, "message"));

    /// <summary>
    /// How long OpenAI says to wait: in milliseconds, or else in seconds or as the time to
    /// ask again at. Null when it does not say, or says longer than a request waits.
    /// </summary>
    private static TimeSpan? WaitOf(HttpResponseMessage response)
    {
        TimeSpan? wait = null;
        if (double.TryParse(Header(response, "retry-after-ms"), NumberStyles.Float, CultureInfo.InvariantCulture, out var milliseconds))
        {
            wait = TimeSpan.FromMilliseconds(milliseconds);
        }
        else if (response.Headers.RetryAfter is { } after)
        {
            wait = after.Delta ?? after.Date - DateTimeOffset.UtcNow;
        }

        return wait > TimeSpan.Zero && wait <= LongestWait ? wait : null;
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
}
