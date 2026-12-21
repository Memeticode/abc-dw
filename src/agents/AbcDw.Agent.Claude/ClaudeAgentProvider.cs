using System.Runtime.CompilerServices;
using System.Text.Json;
using Anthropic;
using Anthropic.Core;
using Anthropic.Exceptions;
using Anthropic.Helpers;
using Anthropic.Models.Messages;

namespace AbcDw.Agent.Claude;

/// <summary>
/// Asks Claude for the agent's answers, through the Messages API of Anthropic and its SDK.
/// </summary>
/// <remarks>
/// <para>
/// A request is sent as a stream, so that the text of an answer is had as it is written. The
/// model, and the key Anthropic lets the deployment in with, are those of the request, which
/// has them from the deployment's settings and its secrets. The key goes to Anthropic's own
/// address and nowhere else, whatever the environment of the host says.
/// </para>
/// <para>
/// Nothing that only some models take is sent: how much a model thinks, and how much effort
/// it makes, are left as the model has them, so that the model the settings name can be any
/// that Anthropic offers. What is sent for every request is the most an answer may be, and
/// that what stays the same from one request of a chat to the next may be remembered by
/// Anthropic for a few minutes, which makes the next one cheaper and quicker.
/// </para>
/// <para>
/// An answer holds more than the agent's text and calls: Claude puts how it reasoned into it,
/// sealed, and reads that again when the chat goes on. So an answer is kept as Claude gave it,
/// in <see cref="AgentMessageOrigin.Original"/>, and sent back in that form. What Claude
/// sealed is bound to the chat as it was then: the instructions, the tools, and every message
/// before it. A chat that goes on after one of those changed, as it does when a later version
/// of AbcDw tells the agent something else, can be refused for it. A request that is refused
/// as not valid is therefore asked once more with each earlier answer as its text and calls
/// alone, which is always a chat Claude reads.
/// </para>
/// </remarks>
/// <param name="http">
/// What the requests are sent through, which the caller keeps and disposes, or null for a
/// client of the provider's own.
/// </param>
public sealed class ClaudeAgentProvider(HttpClient? http = null) : IAgentProvider, IDisposable
{
    /// <summary>The model that is named where no other is: the one Anthropic recommends for most work.</summary>
    public const string DefaultModel = "claude-opus-5-5";

    /// <summary>Where Anthropic answers.</summary>
    public const string Address = "https://api.anthropic.com";

    /// <summary>
    /// The most tokens an answer may be, what the model thinks before it included. Every model
    /// Anthropic offers now writes as much, and an answer that would be longer is cut off there.
    /// </summary>
    private const long MaxAnswerTokens = 64_000;

    // A stream is read for as long as it lasts: how long a request may take is the SDK's to say.
    private readonly HttpClient _http = http ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    private readonly bool _ownsHttp = http is null;

    /// <inheritdoc/>
    public AgentProviderKind Kind => AgentProviderKind.Claude;

    /// <inheritdoc/>
    public string SuggestedModel => DefaultModel;

    /// <inheritdoc/>
    public IAsyncEnumerable<AgentAnswerEvent> AnswerAsync(AgentRequest request, CancellationToken cancellationToken = default)
    {
        // Checked here and not as the events are read, so that a request that breaks a rule is refused where it is made.
        ArgumentNullException.ThrowIfNull(request);
        request.Check();
        return AskAsync(request, cancellationToken);
    }

    /// <summary>Disposes the client of the provider's own. One that was given is the caller's.</summary>
    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    private async IAsyncEnumerable<AgentAnswerEvent> AskAsync(
        AgentRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var client = new AnthropicClient(new ClientOptions
        {
            ApiKey = request.Key.Reveal(),
            BaseUrl = Address,
            HttpClient = _http,
        });

        // First with the earlier answers as Claude gave them. Should that be refused, once more without.
        var asGiven = request.Messages.Any(IsOwn);
        while (true)
        {
            var whole = new MessageContentAggregator();
            var refusedAsGiven = false;
            var events = client.Messages
                .CreateStreaming(ClaudeRequest.Of(request, MaxAnswerTokens, asGiven), cancellationToken)
                .CollectAsync(whole)
                .GetAsyncEnumerator(cancellationToken);
            await using (events.ConfigureAwait(false))
            {
                while (true)
                {
                    RawMessageStreamEvent next;
                    try
                    {
                        if (!await events.MoveNextAsync().ConfigureAwait(false))
                        {
                            break;
                        }

                        next = events.Current;
                    }
                    catch (AnthropicBadRequestException) when (asGiven)
                    {
                        // A request is refused before anything of an answer is written, so nothing was passed on yet.
                        refusedAsGiven = true;
                        break;
                    }
                    catch (Exception error) when (ClaudeFailure.Of(error, request.Model, cancellationToken) is { } failure)
                    {
                        throw failure;
                    }

                    if (next.TryPickContentBlockDelta(out var delta)
                        && delta.Delta.TryPickText(out var text)
                        && text.Text.Length > 0)
                    {
                        yield return new AgentAnswerText(text.Text);
                    }
                }
            }

            if (refusedAsGiven)
            {
                asGiven = false;
                continue;
            }

            yield return ClaudeAnswer.Of(whole.Message());
            yield break;
        }
    }

    /// <summary>Whether a message is an answer that Claude wrote and that is kept as Claude gave it.</summary>
    internal static bool IsOwn(AgentMessage message) =>
        message is { Role: AgentMessageRole.Agent, Origin: { Provider: AgentProviderKind.Claude, Original: not null } };
}
