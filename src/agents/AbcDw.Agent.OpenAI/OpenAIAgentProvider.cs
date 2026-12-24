using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;

namespace AbcDw.Agent.OpenAI;

/// <summary>
/// Asks OpenAI for the agent's answers, through its Responses API.
/// </summary>
/// <remarks>
/// <para>
/// A request is sent as a stream, so that the text of an answer is had as it is written. The
/// model, and the key OpenAI lets the deployment in with, are those of the request, which
/// has them from the deployment's settings and its secrets. The key goes to OpenAI's own
/// address and nowhere else, whatever the environment of the host says, and with it goes no
/// name of an organisation or a project: the key says whose it is.
/// </para>
/// <para>
/// Nothing that only some models take is sent: how much a model reasons, how long an answer
/// may be, and how it is sampled are left as the model has them, so that the model the
/// settings name can be any that OpenAI offers. What is sent for every request is that OpenAI
/// is to keep nothing of it. A chat is AbcDw's to keep, and each request holds all of it.
/// </para>
/// <para>
/// An answer holds more than the agent's text and calls: a model that reasons puts how it
/// reasoned into it, sealed, and reads that again when the chat goes on. So an answer is kept
/// as OpenAI gave it, in <see cref="AgentMessageOrigin.Original"/>, and sent back in that
/// form, each item unchanged. What a model sealed is read by the models of its family, and
/// OpenAI leaves it out by itself where the chat goes on with another. A request that is
/// refused as not valid all the same is asked once more with each earlier answer as its text
/// and calls alone, which is always a chat OpenAI reads.
/// </para>
/// <para>
/// The requests are written, and the answers read, as the API itself has them, and not through
/// OpenAI's package for .NET. The package reads an answer into types of its own and writes it
/// from those again, so what goes back is not the answer as OpenAI gave it, and it refuses to
/// read an answer in which an item has a status the package does not know yet.
/// </para>
/// </remarks>
/// <param name="http">
/// What the requests are sent through, which the caller keeps and disposes, or null for a
/// client of the provider's own.
/// </param>
public sealed class OpenAIAgentProvider(HttpClient? http = null) : IAgentProvider, IDisposable
{
    /// <summary>The model that is named where no other is: the one OpenAI says to start with.</summary>
    public const string DefaultModel = "gpt-6.3-astra";

    /// <summary>Where OpenAI answers.</summary>
    public const string Address = "https://api.openai.com";

    /// <summary>Where at <see cref="Address"/> an answer is asked for.</summary>
    private const string Path = "/v1/responses";

    /// <summary>
    /// How often a request that did not reach OpenAI, or that OpenAI could not take at the
    /// moment, is sent again by itself.
    /// </summary>
    private const int MaxRetries = 2;

    // How long OpenAI may take to begin an answer. The stream of one that began is read for as long as it lasts.
    private readonly HttpClient _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
    private readonly bool _ownsHttp = http is null;

    /// <inheritdoc/>
    public AgentProviderKind Kind => AgentProviderKind.OpenAI;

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
        // First with the earlier answers as OpenAI gave them. Should that be refused, once more without.
        var asGiven = request.Messages.Any(IsOwn);
        while (true)
        {
            var whole = new OpenAIAnswer(request.Model);
            AgentAnswered? answered = null;
            var refusedAsGiven = false;
            var events = EventsAsync(request, asGiven, cancellationToken).GetAsyncEnumerator(cancellationToken);
            await using (events.ConfigureAwait(false))
            {
                while (answered is null)
                {
                    string? text;
                    try
                    {
                        if (!await events.MoveNextAsync().ConfigureAwait(false))
                        {
                            throw new InvalidDataException("The stream ended before the answer did.");
                        }

                        text = whole.Read(events.Current.Data);
                        if (whole.HasEnded)
                        {
                            answered = whole.Told();
                        }
                    }
                    catch (OpenAIError refused) when (asGiven && refused.SaysTheRequestIsNotValid)
                    {
                        // A request is refused before anything of an answer is written, so nothing was passed on yet.
                        refusedAsGiven = true;
                        break;
                    }
                    catch (Exception error) when (OpenAIFailure.Of(error, request.Model, cancellationToken) is { } failure)
                    {
                        throw failure;
                    }

                    if (text is { Length: > 0 })
                    {
                        yield return new AgentAnswerText(text);
                    }
                }
            }

            if (refusedAsGiven)
            {
                asGiven = false;
                continue;
            }

            yield return answered!;
            yield break;
        }
    }

    /// <summary>The events of the stream OpenAI answers a request with, as they come.</summary>
    /// <exception cref="OpenAIError">OpenAI refused the request.</exception>
    private async IAsyncEnumerable<SseItem<string>> EventsAsync(
        AgentRequest request, bool asGiven, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var response = await SendAsync(request, asGiven, cancellationToken).ConfigureAwait(false);
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            await foreach (var each in SseParser.Create(stream).EnumerateAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return each;
            }
        }
    }

    /// <summary>
    /// Sends a request, and gives what OpenAI answers once it has begun to. A request that did
    /// not reach OpenAI, or that OpenAI could not take at the moment, is sent again after a
    /// while, at most <see cref="MaxRetries"/> times.
    /// </summary>
    /// <exception cref="OpenAIError">OpenAI refused the request.</exception>
    private async Task<HttpResponseMessage> SendAsync(AgentRequest request, bool asGiven, CancellationToken cancellationToken)
    {
        var written = OpenAIRequest.Of(request, asGiven);
        for (var sent = 1; ; sent++)
        {
            TimeSpan wait;
            try
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, Address + Path)
                {
                    Content = new ByteArrayContent(written) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } },
                };
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", request.Key.Reveal());
                message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

                // The answer is given as soon as it begins, and not once all of it has come.
                var response = await _http
                    .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    return response;
                }

                using (response)
                {
                    var refused = await OpenAIError.OfAsync(response, cancellationToken).ConfigureAwait(false);
                    if (sent > MaxRetries || !refused.MayBeAskedAgain)
                    {
                        throw refused;
                    }

                    wait = refused.Wait ?? UsualWait(sent);
                }
            }
            catch (HttpRequestException) when (sent <= MaxRetries)
            {
                wait = UsualWait(sent);
            }

            await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// How long to wait before a request is sent again where OpenAI did not say: twice as long
    /// each time, and a little less by chance, so that the requests of many do not come back
    /// together.
    /// </summary>
    private static TimeSpan UsualWait(int sent) =>
        TimeSpan.FromSeconds(Math.Min(0.5 * Math.Pow(2, sent - 1), 8) * (1 - (0.25 * Random.Shared.NextDouble())));

    /// <summary>Whether a message is an answer that OpenAI wrote and that is kept as OpenAI gave it.</summary>
    internal static bool IsOwn(AgentMessage message) =>
        message is { Role: AgentMessageRole.Agent, Origin: { Provider: AgentProviderKind.OpenAI, Original: not null } };
}
