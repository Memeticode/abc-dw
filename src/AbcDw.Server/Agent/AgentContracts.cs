namespace AbcDw.Server;

// The JSON documents the endpoints for chats with the agent take and return.

/// <summary>Whether the deployment's agent can be chatted with right now.</summary>
/// <param name="IsAvailable">
/// Whether it can: the deployment offers an agent, this host can ask its provider, and the
/// secret that holds the provider's key is there. The provider itself is not asked.
/// </param>
/// <param name="Provider">Which provider answers, so that whoever chats knows where what they write goes. Null when the agent is not available.</param>
public sealed record AgentDto(bool IsAvailable, AgentProviderKind? Provider);

/// <summary>A chat a user has with the agent, without its messages.</summary>
/// <param name="Id">What tells the chat from every other.</param>
/// <param name="Title">What the chat is called, or null for one that has no title yet.</param>
/// <param name="CreatedAt">When it was started.</param>
/// <param name="ChangedAt">When a message was last added to it, or it was given another title.</param>
/// <param name="IsAnswering">Whether an answer of the agent is being written in it right now.</param>
public sealed record AgentChatDto(Guid Id, string? Title, DateTimeOffset CreatedAt, DateTimeOffset ChangedAt, bool IsAnswering)
{
    public static AgentChatDto From(AgentChat chat, bool isAnswering) =>
        new(chat.Id, chat.Title, chat.CreatedAt, chat.ChangedAt, isAnswering);
}

/// <summary>A chat with its messages.</summary>
/// <param name="Id">What tells the chat from every other.</param>
/// <param name="Title">What the chat is called, or null for one that has no title yet.</param>
/// <param name="CreatedAt">When it was started.</param>
/// <param name="ChangedAt">When a message was last added to it, or it was given another title.</param>
/// <param name="IsAnswering">Whether an answer of the agent is being written in it right now. What is written of it is told at the chat's events.</param>
/// <param name="AwaitsAnswer">
/// Whether an answer can be asked for without writing anything more: no answer is being
/// written, and the chat ends with what the user wrote, or with an answer that was declined,
/// stopped, or failed.
/// </param>
/// <param name="Messages">What the user wrote and what the agent answered, in the order it was said.</param>
public sealed record AgentChatDetailDto(
    Guid Id,
    string? Title,
    DateTimeOffset CreatedAt,
    DateTimeOffset ChangedAt,
    bool IsAnswering,
    bool AwaitsAnswer,
    IReadOnlyList<AgentChatMessageDto> Messages)
{
    public static AgentChatDetailDto From(AgentChat chat, IReadOnlyList<AgentChatMessage> messages, bool isAnswering) => new(
        chat.Id,
        chat.Title,
        chat.CreatedAt,
        chat.ChangedAt,
        isAnswering,
        !isAnswering && AgentChatAnswerer.AwaitsAnswer(messages),
        messages.Where(message => message.Message.Role != AgentMessageRole.Tool).Select(AgentChatMessageDto.From).ToArray());
}

/// <summary>One message of a chat.</summary>
/// <param name="Number">Which message of its chat it is, from 1.</param>
/// <param name="Role"><c>User</c> for what the user wrote, <c>Agent</c> for an answer.</param>
/// <param name="Text">What it says, which for an answer is Markdown. Empty for an answer that ended before anything of it was written.</param>
/// <param name="AddedAt">When it was added to the chat.</param>
/// <param name="End">
/// How an answer ended: <c>Finished</c>, <c>CutOff</c> for one that grew too long,
/// <c>Declined</c>, <c>Stopped</c>, or <c>Failed</c>. Null for what the user wrote.
/// </param>
/// <param name="Explanation">What was said of why an answer was declined or failed, or null.</param>
public sealed record AgentChatMessageDto(
    int Number, AgentMessageRole Role, string Text, DateTimeOffset AddedAt, AgentAnswerEnd? End, string? Explanation)
{
    public static AgentChatMessageDto From(AgentChatMessage message) => new(
        message.Number, message.Message.Role, message.Message.Text, message.AddedAt, message.End, message.Explanation);
}

/// <summary>The request to start a chat.</summary>
/// <param name="Title">What the chat is called. Left out, it is called by how its first message begins.</param>
public sealed record StartAgentChatRequest(string? Title = null);

/// <summary>The request to give a chat another title.</summary>
/// <param name="Title">What the chat is to be called. Empty takes the title away.</param>
public sealed record RenameAgentChatRequest(string? Title = null);

/// <summary>The request to add what the user wrote to a chat, and have it answered.</summary>
/// <param name="Text">What the user wrote. At most 50,000 characters.</param>
public sealed record SendAgentMessageRequest(string? Text = null);

/// <summary>A piece of an answer that is being written, as the events of a chat tell it.</summary>
/// <param name="Text">The piece, which follows what was told before.</param>
public sealed record AgentAnswerTextDto(string Text);

/// <summary>How an answer ended, as the events of a chat tell it last.</summary>
/// <param name="Message">The answer as the chat holds it now. Null when nothing was kept, and when no answer was being written.</param>
/// <param name="Failure">Why nothing was kept of an answer that was being written, or null.</param>
public sealed record AgentAnswerEndDto(AgentChatMessageDto? Message, string? Failure);
