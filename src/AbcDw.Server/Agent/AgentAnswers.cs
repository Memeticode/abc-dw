using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AbcDw.Server;

/// <summary>
/// The answers of the agent that the host is having written: each is brought to its end and
/// kept in its chat whether or not the request that asked for it, or anyone at all, is still
/// there, and whoever looks at the chat meanwhile is told the answer as it comes.
/// </summary>
/// <remarks>
/// <para>
/// A chat has one answer written at a time. Which chats are being answered is known to this
/// host alone, in memory: a deployment that runs several hosts over one database would have
/// each of them know only its own.
/// </para>
/// <para>
/// An answer that the host is at when it is told to stop is stopped, and what there was of it
/// is kept in its chat before the host is gone. A host that is ended without being told keeps
/// nothing of it, and the chat then still waits for an answer, which can be asked for again.
/// </para>
/// </remarks>
internal sealed class AgentAnswers(ISqlDbController sql, TimeProvider clock, ILogger<AgentAnswers> log) : IHostedService
{
    private readonly ConcurrentDictionary<Guid, Answer> _answers = new();

    /// <summary>Whether an answer of a chat is being written.</summary>
    public bool IsAnswering(Guid chatId) => _answers.ContainsKey(chatId);

    /// <summary>
    /// Holds a chat for an answer that is about to be asked for, so that no other is asked
    /// for meanwhile. Null when an answer of the chat is being written already. Whoever is
    /// given the hold starts the answer with it, or lets go of it.
    /// </summary>
    public Hold? TryHold(Guid chatId)
    {
        var answer = new Answer();
        return _answers.TryAdd(chatId, answer) ? new Hold(this, chatId, answer) : null;
    }

    /// <summary>
    /// Stops the answer of a chat that is being written, and answers once what there was of
    /// it has been kept. Does nothing for a chat that is not being answered.
    /// </summary>
    public async Task StopAsync(Guid chatId)
    {
        if (_answers.TryGetValue(chatId, out var answer))
        {
            answer.Stop();
            await answer.Ended;
        }
    }

    /// <summary>
    /// What is written of the answer of a chat: first the text there is so far, then each
    /// piece as it comes, and last how it ended. Null when no answer of the chat is being written.
    /// </summary>
    public ChannelReader<AgentAnswerProgress>? Follow(Guid chatId) =>
        _answers.TryGetValue(chatId, out var answer) ? answer.Follow() : null;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Stops every answer that is being written, and waits for what there was of each to be kept.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        var answers = _answers.Values.ToArray();
        foreach (var answer in answers)
        {
            answer.Stop();
        }

        try
        {
            await Task.WhenAll(answers.Select(answer => answer.Ended)).WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            log.LogWarning("The host was stopped before every answer of the agent that was being written had been kept.");
        }
    }

    private async Task WriteAsync(
        Guid chatId, Answer answer, string userName, IAgentProvider provider, string model, SqlSecret key)
    {
        AgentAnswerProgress end;
        try
        {
            var kept = await new AgentChatAnswerer(sql, clock)
                .AnswerAsync(chatId, userName, provider, model, key, answer.Tell, answer.Stopped);
            end = new AgentAnswerProgress(null, kept, null);
        }
        catch (Exception error)
        {
            // Nothing was kept: the chat still waits for an answer. Why is for the log, since it can say anything.
            log.LogError(error, "An answer of the agent in chat {Chat} could not be written or kept.", chatId);
            end = new AgentAnswerProgress(
                null, null, "The answer could not be written. The host's log says why. It can be asked for again.");
        }

        // The chat is free before anyone is told so, so that whoever is told can ask at once.
        _answers.TryRemove(new KeyValuePair<Guid, Answer>(chatId, answer));
        answer.End(end);
    }

    /// <summary>A chat that is held for an answer about to be asked for.</summary>
    public sealed class Hold(AgentAnswers answers, Guid chatId, Answer answer)
    {
        /// <summary>Has the answer written, which goes on after whoever asked has been answered.</summary>
        public void Start(string userName, IAgentProvider provider, string model, SqlSecret key) =>
            _ = Task.Run(() => answers.WriteAsync(chatId, answer, userName, provider, model, key));

        /// <summary>Lets go of the chat without an answer having been asked for.</summary>
        public void Release()
        {
            answers._answers.TryRemove(new KeyValuePair<Guid, Answer>(chatId, answer));
            answer.End(new AgentAnswerProgress(null, null, null));
        }
    }

    /// <summary>One answer that is being written: its text so far, and who follows it.</summary>
    public sealed class Answer
    {
        private readonly object _gate = new();
        private readonly StringBuilder _text = new();
        private readonly List<Channel<AgentAnswerProgress>> _followers = [];
        private readonly CancellationTokenSource _stop = new();
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private AgentAnswerProgress? _end;

        /// <summary>Stops the writing when it is cancelled.</summary>
        public CancellationToken Stopped => _stop.Token;

        /// <summary>Done once the answer has ended and been kept.</summary>
        public Task Ended => _ended.Task;

        public void Stop() => _stop.Cancel();

        /// <summary>Adds a piece to the text, and tells whoever follows.</summary>
        public void Tell(string piece)
        {
            lock (_gate)
            {
                _text.Append(piece);
                foreach (var follower in _followers)
                {
                    follower.Writer.TryWrite(new AgentAnswerProgress(piece, null, null));
                }
            }
        }

        /// <summary>Says how the answer ended to whoever follows, after which nobody follows it any more.</summary>
        public void End(AgentAnswerProgress end)
        {
            lock (_gate)
            {
                _end = end;
                foreach (var follower in _followers)
                {
                    follower.Writer.TryWrite(end);
                    follower.Writer.TryComplete();
                }

                _followers.Clear();
            }

            _ended.TrySetResult();
        }

        /// <summary>Follows the answer from where it is: nothing that is written is missed, and nothing is told twice.</summary>
        public ChannelReader<AgentAnswerProgress> Follow()
        {
            var follower = Channel.CreateUnbounded<AgentAnswerProgress>();
            lock (_gate)
            {
                if (_text.Length > 0)
                {
                    follower.Writer.TryWrite(new AgentAnswerProgress(_text.ToString(), null, null));
                }

                if (_end is not null)
                {
                    follower.Writer.TryWrite(_end);
                    follower.Writer.TryComplete();
                }
                else
                {
                    _followers.Add(follower);
                }
            }

            return follower.Reader;
        }
    }
}

/// <summary>Something that is told of an answer while it is being written: more of its text, or how it ended.</summary>
/// <param name="Text">A piece of the text, which follows what was told before. Null in what says how the answer ended.</param>
/// <param name="Kept">The answer as its chat holds it, once it has ended and been kept.</param>
/// <param name="Failure">Why nothing was kept of the answer, when nothing was.</param>
internal sealed record AgentAnswerProgress(string? Text, AgentChatMessage? Kept, string? Failure)
{
    /// <summary>Whether this says how the answer ended, and is the last that is told of it.</summary>
    public bool IsEnd => Text is null;
}
