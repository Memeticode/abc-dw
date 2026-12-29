using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace AbcDw;

/// <summary>
/// A provider that asks nobody: it answers each request with the next answer of a script it
/// was given, and keeps what it was asked.
/// </summary>
/// <remarks>
/// <para>
/// It stands where a provider does when none is to be asked: in a test of what the agent does
/// with an answer, and wherever the agent is tried without a key. What it answers is decided
/// before it is asked and has nothing to do with the request, but it holds a request to the
/// rules every provider holds one to, and tells its answer the way every provider does: the
/// text piece by piece, then the answer whole.
/// </para>
/// <para>
/// A request for the name of a chat, as <see cref="AgentChatNamer"/> asks for one, is no
/// request for an answer and takes none of the script's answers: it is answered with the next
/// of the names the script was given, and fails where it was given none, which leaves a chat
/// called as it was. So a script says what the agent answers whether or not chats are named
/// meanwhile, and names them only where it says so.
/// </para>
/// <para>
/// It says it is whichever provider it stands in for, so that the settings of a deployment
/// can name it as they name that one.
/// </para>
/// </remarks>
/// <param name="kind">The provider it stands in for.</param>
public sealed class ScriptedAgentProvider(AgentProviderKind kind) : IAgentProvider
{
    private readonly ConcurrentQueue<Step> _script = new();
    private readonly ConcurrentQueue<AgentRequest> _requests = new();
    private readonly ConcurrentQueue<string> _names = new();
    private readonly ConcurrentQueue<AgentRequest> _namingRequests = new();

    /// <summary>The name of the model it suggests, which is no model of any provider.</summary>
    public const string Model = "scripted-model";

    /// <inheritdoc/>
    public AgentProviderKind Kind => kind;

    /// <inheritdoc/>
    public string SuggestedModel => Model;

    /// <summary>The requests for an answer it was asked with, in order.</summary>
    public IReadOnlyList<AgentRequest> Requests => [.. _requests];

    /// <summary>The requests for the name of a chat it was asked with, in order.</summary>
    public IReadOnlyList<AgentRequest> NamingRequests => [.. _namingRequests];

    /// <summary>How many answers of the script have not been given yet.</summary>
    public int Remaining => _script.Count;

    /// <summary>
    /// Adds an answer to the script: some text, calls of tools, or both. An answer with calls
    /// ends to call them, and one without has said what it had to say.
    /// </summary>
    /// <exception cref="ArgumentException">The answer says nothing, or a call breaks a rule of its own.</exception>
    public ScriptedAgentProvider Says(string? text, params AgentToolCall[] calls)
    {
        ArgumentNullException.ThrowIfNull(calls);
        return Add(text, calls, calls.Length > 0 ? AgentAnswerEnd.CallsTools : AgentAnswerEnd.Finished, null, mustSay: true);
    }

    /// <summary>
    /// Adds an answer to the script that is told as far as some text and then waits, for what
    /// happens while an answer is being written: it goes on when it is let, and is stopped
    /// there when whoever asked stops it.
    /// </summary>
    /// <param name="text">What is told before it waits.</param>
    /// <param name="until">What it waits for.</param>
    /// <param name="then">What is told once it goes on, which ends the answer.</param>
    public ScriptedAgentProvider Waits(string text, Task until, string then)
    {
        ArgumentNullException.ThrowIfNull(until);
        return Waits(text, () => until, then);
    }

    /// <summary>
    /// Adds an answer to the script that is told as far as some text, waits for a time that
    /// begins when it has told that, and then goes on, unless it is stopped while it waits.
    /// </summary>
    /// <param name="text">What is told before it waits.</param>
    /// <param name="time">How long it waits.</param>
    /// <param name="then">What is told once it goes on, which ends the answer.</param>
    public ScriptedAgentProvider Waits(string text, TimeSpan time, string then) =>
        Waits(text, () => Task.Delay(time), then);

    private ScriptedAgentProvider Waits(string text, Func<Task> until, string then)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(then);
        _script.Enqueue(new Step(text, [], AgentAnswerEnd.Finished, null, null) { Until = until, Then = then });
        return this;
    }

    /// <summary>
    /// Adds a name to the script: what it says when it is next asked for the name of a chat,
    /// as a model says it, which need not be a name that is taken.
    /// </summary>
    public ScriptedAgentProvider Names(string said)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(said);
        _names.Enqueue(said);
        return this;
    }

    /// <summary>Adds an answer to the script that is cut off after the text, as one is that grew too long.</summary>
    public ScriptedAgentProvider IsCutOff(string text) => Add(text, [], AgentAnswerEnd.CutOff, null, mustSay: true);

    /// <summary>
    /// Adds an answer to the script that the provider declines: at once, or after the text
    /// when some is given.
    /// </summary>
    /// <param name="explanation">What the provider says of why, or null when it says nothing.</param>
    /// <param name="text">What was written before it declined, or null when nothing was.</param>
    public ScriptedAgentProvider Declines(string? explanation = null, string? text = null) =>
        Add(text, [], AgentAnswerEnd.Declined, explanation, mustSay: false);

    /// <summary>Adds a request to the script that the provider fails to answer, with what it says of the failure.</summary>
    /// <param name="message">What the failure says.</param>
    /// <param name="text">What was written of an answer before it broke off, or null when the request failed at once.</param>
    public ScriptedAgentProvider Fails(string message, string? text = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        _script.Enqueue(new Step(text, [], AgentAnswerEnd.Finished, null, message));
        return this;
    }

    /// <inheritdoc/>
    /// <exception cref="AgentProviderException">The script says the request fails, or has no answer left, or no name for a request that asks for one.</exception>
    public IAsyncEnumerable<AgentAnswerEvent> AnswerAsync(AgentRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Check();
        if (AgentChatNamer.Asks(request))
        {
            _namingRequests.Enqueue(request);
            return NameAsync(request, cancellationToken);
        }

        _requests.Enqueue(request);
        return TellAsync(request, cancellationToken);
    }

    private async IAsyncEnumerable<AgentAnswerEvent> NameAsync(
        AgentRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        if (!_names.TryDequeue(out var said))
        {
            throw new AgentProviderException("The script has no name for this chat.");
        }

        yield return new AgentAnswerText(said);
        yield return new AgentAnswered(
            new AgentMessage
            {
                Role = AgentMessageRole.Agent, Parts = [new AgentText(said)], Origin = new AgentMessageOrigin(kind, request.Model),
            },
            AgentAnswerEnd.Finished);
    }

    private ScriptedAgentProvider Add(
        string? text, AgentToolCall[] calls, AgentAnswerEnd end, string? explanation, bool mustSay)
    {
        var step = new Step(string.IsNullOrWhiteSpace(text) ? null : text, calls, end, explanation, null);
        if (step.MessageOf("a-model", kind) is { } message)
        {
            message.Check();
        }
        else if (mustSay)
        {
            throw new ArgumentException("An answer of the script says something: text, calls of tools, or both.");
        }

        _script.Enqueue(step);
        return this;
    }

    private async IAsyncEnumerable<AgentAnswerEvent> TellAsync(
        AgentRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!_script.TryDequeue(out var step))
        {
            throw new AgentProviderException("The script has no answer left for this request.");
        }

        // The text comes a word at a time, as a provider's comes in pieces.
        foreach (var piece in PiecesOf(step.Text))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return new AgentAnswerText(piece);
        }

        if (step.Until is not null)
        {
            await step.Until().WaitAsync(cancellationToken).ConfigureAwait(false);
            foreach (var piece in PiecesOf(step.Then))
            {
                yield return new AgentAnswerText(piece);
            }

            step = step with { Text = step.Text + step.Then };
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (step.Failure is not null)
        {
            throw new AgentProviderException(step.Failure);
        }

        yield return new AgentAnswered(step.MessageOf(request.Model, kind), step.End) { Explanation = step.Explanation };
    }

    private static IEnumerable<string> PiecesOf(string? text)
    {
        for (var start = 0; start < (text?.Length ?? 0);)
        {
            var end = text!.IndexOf(' ', start);
            end = end < 0 ? text.Length : end + 1;
            yield return text[start..end];
            start = end;
        }
    }

    /// <summary>What the script says of one request.</summary>
    private sealed record Step(string? Text, AgentToolCall[] Calls, AgentAnswerEnd End, string? Explanation, string? Failure)
    {
        /// <summary>What the answer waits for after its text, or null for one that does not wait.</summary>
        public Func<Task>? Until { get; init; }

        /// <summary>What is told once an answer that waited goes on.</summary>
        public string? Then { get; init; }

        /// <summary>The answer as a message, or null for one in which nothing is said.</summary>
        public AgentMessage? MessageOf(string model, AgentProviderKind provider)
        {
            AgentPart[] parts = [.. Text is null ? [] : new AgentPart[] { new AgentText(Text) }, .. Calls];
            return parts.Length == 0
                ? null
                : new AgentMessage
                {
                    Role = AgentMessageRole.Agent, Parts = parts, Origin = new AgentMessageOrigin(provider, model),
                };
        }
    }
}
