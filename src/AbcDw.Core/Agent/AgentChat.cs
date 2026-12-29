namespace AbcDw;

/// <summary>
/// A chat a user has with the agent: a run of messages that begins with what the user wrote
/// and goes on for as long as they come back to it.
/// </summary>
/// <remarks>
/// A chat is its user's alone. A user has as many as they start, and no other user reads one,
/// whatever their role: <see cref="AgentChatController"/> asks whose chat is meant wherever a
/// chat is read or changed.
/// </remarks>
/// <param name="Id">What tells the chat from every other.</param>
/// <param name="UserName">The user whose chat it is.</param>
/// <param name="Title">
/// What the chat is called where the user picks one of their chats, or null for one that has
/// no title yet. A chat that was given none is called by how its first message begins, until
/// <see cref="AgentChatNamer"/> has a name for it.
/// </param>
/// <param name="CreatedAt">When the chat was started.</param>
/// <param name="ChangedAt">When a message was last added to the chat, or its user gave it another title. When it was started, for one neither happened to.</param>
public sealed record AgentChat(Guid Id, string UserName, string? Title, DateTimeOffset CreatedAt, DateTimeOffset ChangedAt)
{
    /// <summary>
    /// What becomes of a change the agent makes with a tool in this chat, as its user set it.
    /// A chat is in manual mode until its user says otherwise.
    /// </summary>
    public AgentChatMode Mode { get; init; }

    /// <summary>
    /// The model its user chose to answer the chat, or null for a chat that is answered by
    /// the default model of the deployment, whichever that is when an answer is asked for.
    /// </summary>
    public AgentModelChoice? Model { get; init; }

    /// <summary>The longest title a chat can have, in characters.</summary>
    public const int MaxTitleLength = 100;

    /// <summary>
    /// The title a chat is given when this is typed for it: without the blanks around it, and
    /// null when nothing is left, which is a chat that has no title.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The title is longer than <see cref="MaxTitleLength"/>, or holds a line break or
    /// another character that cannot be shown.
    /// </exception>
    public static string? TitleAsTyped(string? typed)
    {
        var title = (typed ?? "").Trim();
        if (title.Length > MaxTitleLength)
        {
            throw new ArgumentException(
                $"The title of the chat has {title.Length} characters. The most allowed is {MaxTitleLength}.");
        }

        if (title.Any(char.IsControl))
        {
            throw new ArgumentException(
                "The title of the chat holds a line break or another character that cannot be shown. It is one line of text.");
        }

        return title.Length == 0 ? null : title;
    }

    /// <summary>
    /// Whether a message is something the user of a chat wrote in it, and not what they decided
    /// of a proposal or the mode they set the chat to, which a chat keeps as theirs too.
    /// </summary>
    internal static bool IsWritten(AgentMessage message) =>
        message.Role == AgentMessageRole.User && !message.IsDecision && !message.IsModeChange;

    /// <summary>
    /// The title a chat has from a message when it was given none: the first line of the
    /// message that says something, as one line, cut short where it is longer than a title.
    /// Null for a message with no text.
    /// </summary>
    internal static string? TitleFrom(AgentMessage message)
    {
        var line = message.Text
            .Split('\n', '\r')
            .Select(each => string.Join(' ', each.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
            .Select(each => new string(each.Where(character => !char.IsControl(character)).ToArray()).Trim())
            .FirstOrDefault(each => each.Length > 0);
        if (line is null || line.Length <= MaxTitleLength)
        {
            return line;
        }

        // A character that takes two places is not cut in half.
        var kept = MaxTitleLength - 1;
        if (char.IsHighSurrogate(line[kept - 1]))
        {
            kept--;
        }

        return line[..kept].TrimEnd() + "…";
    }
}

/// <summary>What becomes of a change the agent makes with a tool in a chat.</summary>
public enum AgentChatMode
{
    /// <summary>The change is put to the chat's user as a proposal, and is made when they confirm it.</summary>
    Manual,

    /// <summary>The change is made at once, as the chat's user, without being put to them first.</summary>
    Auto,
}

/// <summary>
/// A message as a chat holds it: which one it is, when it was added, and, for an answer of
/// the agent, how it ended.
/// </summary>
/// <remarks>
/// An answer that was declined, stopped, or failed before anything of it was written is kept
/// all the same, as an answer with no parts, so that the chat says what became of what its
/// user asked. Such an answer is not sent to a provider again.
/// </remarks>
/// <param name="Number">Which message of its chat it is, from 1, in the order they were added.</param>
/// <param name="Message">The message.</param>
/// <param name="AddedAt">When it was added to the chat.</param>
public sealed record AgentChatMessage(int Number, AgentMessage Message, DateTimeOffset AddedAt)
{
    /// <summary>How the answer ended, for an answer of the agent. Null for every other message.</summary>
    public AgentAnswerEnd? End { get; init; }

    /// <summary>
    /// Why the answer ended as it did, in words for whoever reads the chat: what the provider
    /// said of declining, or of failing. Null when nothing was said, and for an answer that
    /// was had whole.
    /// </summary>
    public string? Explanation { get; init; }

    /// <summary>
    /// Whether the answer is one that can be kept with no parts: one that did not come to an
    /// end of its own.
    /// </summary>
    internal static bool MaySayNothing(AgentAnswerEnd? end) =>
        end is AgentAnswerEnd.Declined or AgentAnswerEnd.Stopped or AgentAnswerEnd.Failed;
}
