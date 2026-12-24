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
internal sealed class AgentAnswers(ISqlDbController sql, TimeProvider clock, AgentTools tools, ILogger<AgentAnswers> log) : IHostedService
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
    /// What is written of the answer of a chat: first the text there is so far of what the
    /// agent is saying now, then each piece as it comes and each message as it is kept, and
    /// last how the answer ended. Null when no answer of the chat is being written.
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
        Guid chatId, Answer answer, string userName, IAgentProvider provider, string model, SqlSecret key, int maxRounds)
    {
        AgentAnswerProgress end;
        try
        {
            var kept = await new AgentChatAnswerer(sql, clock)
                .AnswerAsync(chatId, userName, provider, model, key, tools.For(userName, chatId), answer, answer.Stopped, maxRounds);
            end = AgentAnswerProgress.Ended(kept, null);
        }
        catch (Exception error)
        {
            // Nothing was kept: the chat still waits for an answer. Why is for the log, since it can say anything.
            log.LogError(error, "An answer of the agent in chat {Chat} could not be written or kept.", chatId);
            end = AgentAnswerProgress.Ended(
                null, "The answer could not be written. The host's log says why. It can be asked for again.");
        }

        // The chat is free before anyone is told so, so that whoever is told can ask at once.
        _answers.TryRemove(new KeyValuePair<Guid, Answer>(chatId, answer));
        answer.End(end);
    }

    /// <summary>A chat that is held for an answer about to be asked for.</summary>
    public sealed class Hold(AgentAnswers answers, Guid chatId, Answer answer)
    {
        /// <summary>Has the answer written, which goes on after whoever asked has been answered.</summary>
        /// <param name="maxRounds">How often the answer may use its tools in a row, as the deployment says.</param>
        public void Start(string userName, IAgentProvider provider, string model, SqlSecret key, int maxRounds) =>
            _ = Task.Run(() => answers.WriteAsync(chatId, answer, userName, provider, model, key, maxRounds));

        /// <summary>Lets go of the chat without an answer having been asked for.</summary>
        public void Release()
        {
            answers._answers.TryRemove(new KeyValuePair<Guid, Answer>(chatId, answer));
            answer.End(AgentAnswerProgress.Ended(null, null));
        }
    }

    /// <summary>One answer that is being written: the text so far of what the agent is saying now, and who follows it.</summary>
    public sealed class Answer : IAgentAnswerFollower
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
        public void Told(string piece)
        {
            lock (_gate)
            {
                _text.Append(piece);
                foreach (var follower in _followers)
                {
                    follower.Writer.TryWrite(AgentAnswerProgress.Told(piece));
                }
            }
        }

        /// <summary>
        /// Says that a message of the answer is in the chat now. The text so far was that
        /// message's, so what is told from here on begins anew.
        /// </summary>
        public void Kept(AgentChatMessage message)
        {
            lock (_gate)
            {
                _text.Clear();
                foreach (var follower in _followers)
                {
                    follower.Writer.TryWrite(AgentAnswerProgress.Keeping(message));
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
                    follower.Writer.TryWrite(AgentAnswerProgress.Told(_text.ToString()));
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

/// <summary>
/// Something that is told of an answer while it is being written: more of its text, a message
/// of it that was kept in the chat, or how it ended.
/// </summary>
/// <param name="Text">A piece of the text, which follows what was told since the last message was kept. Null in anything else.</param>
/// <param name="Kept">A message of the answer as its chat holds it: one that was just kept, or the last of them where this says how the answer ended.</param>
/// <param name="IsEnd">Whether this says how the answer ended, and is the last that is told of it.</param>
/// <param name="Failure">Why nothing was kept of the answer, when nothing was.</param>
internal sealed record AgentAnswerProgress(string? Text, AgentChatMessage? Kept, bool IsEnd, string? Failure)
{
    public static AgentAnswerProgress Told(string piece) => new(piece, null, false, null);

    public static AgentAnswerProgress Keeping(AgentChatMessage message) => new(null, message, false, null);

    public static AgentAnswerProgress Ended(AgentChatMessage? last, string? failure) => new(null, last, true, failure);
}
