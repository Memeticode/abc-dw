using Anthropic.Exceptions;

namespace AbcDw.Agent.Claude;

/// <summary>
/// What is said when Claude did not answer: which of the ways a request can fail it was, in
/// words for whoever reads the chat.
/// </summary>
/// <remarks>
/// What Anthropic said of a request it refused is passed on with it. The key is never part of
/// what is said: it is in no message of Anthropic's, and none is made up from the request.
/// </remarks>
internal static class ClaudeFailure
{
    /// <summary>
    /// The failure an error of a request is told as, or null for an error that is no failure
    /// of Claude's to answer: the answer was stopped by whoever asked for it.
    /// </summary>
    public static AgentProviderException? Of(Exception error, string model, CancellationToken stopped) => error switch
    {
        OperationCanceledException when stopped.IsCancellationRequested => null,

        AnthropicUnauthorizedException => Failure(
            "Claude did not let the deployment in: Anthropic refused the key that the agent's secret holds.", error),
        AnthropicForbiddenException => Failure(
            $"Anthropic does not let the key that the agent's secret holds ask the model '{model}'{Said(error)}", error),
        AnthropicNotFoundException => Failure($"Anthropic knows no model named '{model}'{Said(error)}", error),
        AnthropicContentTooLargeException => Failure("The chat has grown longer than Claude reads in one request.", error),
        AnthropicRateLimitException => Failure(
            $"Anthropic is being asked more than the deployment's account allows at the moment{Said(error)}", error),
        AnthropicBadRequestException or AnthropicUnprocessableEntityException => Failure(
            $"Anthropic refused the request as not valid{Said(error)}", error),
        Anthropic4xxException => Failure($"Anthropic refused the request{Said(error)}", error),
        Anthropic5xxException => Failure(
            $"Anthropic could not answer at the moment{Said(error)} Asking again in a little while may work.", error),

        // An answer that had begun and broke off, which Anthropic says in the stream itself.
        AnthropicSseException => Failure($"Claude's answer broke off{Said(error)}", error),
        AnthropicServiceException => Failure($"Anthropic did not answer{Said(error)}", error),
        AnthropicIOException or HttpRequestException or IOException => Failure(
            $"Anthropic could not be reached: {error.Message}", error),

        // Not stopped by whoever asked, so the request ran out of time.
        OperationCanceledException => Failure("Anthropic did not answer in time.", error),
        AnthropicException => Failure($"Claude's answer could not be read: {error.Message}", error),
        _ => null,
    };

    private static AgentProviderException Failure(string message, Exception error) => new(message, error);

    /// <summary>What Anthropic said of the request, to end a sentence with, or the end of the sentence alone.</summary>
    private static string Said(Exception error) =>
        error is AnthropicServiceException { ApiMessage: { Length: > 0 } said } ? $": {said.TrimEnd('.')}." : ".";
}
