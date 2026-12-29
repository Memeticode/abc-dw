namespace AbcDw.Server;

// The JSON documents the endpoints for chats with the agent take and return.

/// <summary>Whether the deployment's agent can be chatted with right now.</summary>
/// <param name="IsAvailable">
/// Whether it can: the deployment offers an agent, this host can ask its provider, and the
/// secret that holds the provider's key is there. The provider itself is not asked.
/// </param>
/// <param name="Provider">Which provider answers a chat that names no model, so that whoever chats knows where what they write goes. Null when the agent is not available.</param>
/// <param name="Default">The model that answers a chat that names none. Null when the agent is not available.</param>
/// <param name="Models">
/// The models a chat can be given, in the order they are shown: those the deployment allows
/// whose provider this host can ask and whose key is there. None when the agent is not available.
/// </param>
/// <param name="AllowsAuto">
/// Whether whoever asks may set a chat to auto mode: the deployment allows it, and their role
/// lets them change what the warehouse holds.
/// </param>
public sealed record AgentDto(
    bool IsAvailable,
    AgentProviderKind? Provider,
    AgentModelChoiceDto? Default,
    IReadOnlyList<AgentModelChoiceDto> Models,
    bool AllowsAuto);

/// <summary>A chat a user has with the agent, without its messages.</summary>
/// <param name="Id">What tells the chat from every other.</param>
/// <param name="Title">What the chat is called, or null for one that has no title yet.</param>
/// <param name="CreatedAt">When it was started.</param>
/// <param name="ChangedAt">When a message was last added to it, or it was given another title.</param>
/// <param name="IsAnswering">Whether an answer of the agent is being written in it right now.</param>
/// <param name="Mode"><c>Manual</c> or <c>Auto</c>, as its user set it. A chat set to auto is in manual mode all the same while the deployment does not allow auto.</param>
/// <param name="Model">The model its user chose to answer it, or null for a chat the deployment's default model answers.</param>
public sealed record AgentChatDto(
    Guid Id,
    string? Title,
    DateTimeOffset CreatedAt,
    DateTimeOffset ChangedAt,
    bool IsAnswering,
    AgentChatMode Mode,
    AgentModelChoiceDto? Model)
{
    public static AgentChatDto From(AgentChat chat, bool isAnswering) => new(
        chat.Id, chat.Title, chat.CreatedAt, chat.ChangedAt, isAnswering, chat.Mode, AgentChatDetailDto.ModelOf(chat));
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
/// <param name="Mode"><c>Manual</c> or <c>Auto</c>, as its user set it.</param>
/// <param name="Model">The model its user chose to answer it, or null for a chat the deployment's default model answers.</param>
/// <param name="Messages">What the user wrote, what the agent answered, and what its tools found for it, in the order it was said.</param>
public sealed record AgentChatDetailDto(
    Guid Id,
    string? Title,
    DateTimeOffset CreatedAt,
    DateTimeOffset ChangedAt,
    bool IsAnswering,
    bool AwaitsAnswer,
    AgentChatMode Mode,
    AgentModelChoiceDto? Model,
    IReadOnlyList<AgentChatMessageDto> Messages)
{
    internal static AgentModelChoiceDto? ModelOf(AgentChat chat) =>
        chat.Model is { } choice ? new AgentModelChoiceDto(choice.Provider, choice.Model) : null;

    internal static AgentChatDetailDto From(
        AgentChat chat, IReadOnlyList<AgentChatMessage> messages, bool isAnswering, AgentTools tools) => new(
        chat.Id,
        chat.Title,
        chat.CreatedAt,
        chat.ChangedAt,
        isAnswering,
        !isAnswering && AgentChatAnswerer.AwaitsAnswer(messages),
        chat.Mode,
        ModelOf(chat),
        messages.Select(message => AgentChatMessageDto.From(message, tools)).ToArray());
}

/// <summary>One message of a chat.</summary>
/// <param name="Number">Which message of its chat it is, from 1.</param>
/// <param name="Role">
/// <c>User</c> for what the user wrote, <c>Agent</c> for what the agent said, and <c>Tool</c>
/// for what the tools it used came to, which follows the message that used them.
/// </param>
/// <param name="Text">What it says, which for the agent is Markdown. Empty for an answer that ended before anything of it was written, and for what tools came to.</param>
/// <param name="AddedAt">When it was added to the chat.</param>
/// <param name="End">
/// How what the agent said ended: <c>Finished</c>, <c>CallsTools</c> for a message that used
/// tools and is followed by what they came to, <c>CutOff</c> for one that grew too long,
/// <c>Declined</c>, <c>Stopped</c>, or <c>Failed</c>. Null for every other message.
/// </param>
/// <param name="Explanation">What was said of why an answer was declined or failed, or null.</param>
/// <param name="Calls">The tools the agent used in this message, in the order it used them. Empty for every other message.</param>
/// <param name="Results">What the tools of the message before came to, one for each of its calls. Empty for every other message.</param>
/// <param name="Decisions">
/// What the user decided of changes the agent proposed, in a message of the user that is
/// nothing they wrote. Empty for every other message.
/// </param>
/// <param name="Mode">
/// The mode the agent is told the chat is in from here on, in a message of the user that is
/// nothing they wrote. Null for every other message.
/// </param>
/// <param name="Page">
/// The page of the application the user had open as they wrote the message, which the agent
/// was told with it. Null where it is not known, and for every other message.
/// </param>
public sealed record AgentChatMessageDto(
    int Number,
    AgentMessageRole Role,
    string Text,
    DateTimeOffset AddedAt,
    AgentAnswerEnd? End,
    string? Explanation,
    IReadOnlyList<AgentToolCallDto> Calls,
    IReadOnlyList<AgentToolResultDto> Results,
    IReadOnlyList<AgentDecisionDto> Decisions,
    AgentChatMode? Mode,
    AgentOpenPageDto? Page)
{
    internal static AgentChatMessageDto From(AgentChatMessage message, AgentTools tools) => new(
        message.Number,
        message.Message.Role,
        message.Message.Text,
        message.AddedAt,
        message.End,
        message.Explanation,
        message.Message.ToolCalls.Select(call => AgentToolCallDto.From(call, tools)).ToArray(),
        message.Message.Parts.OfType<AgentToolResult>().Select(AgentToolResultDto.From).ToArray(),
        message.Message.Parts.OfType<AgentProposalOutcome>().Select(AgentDecisionDto.From).ToArray(),
        message.Message.Parts.OfType<AgentModeChange>().FirstOrDefault()?.Mode,
        message.Message.Page is { } page ? new AgentOpenPageDto(page.Address, page.Title) : null);
}

/// <summary>A page of the application that a user had open as they wrote a message.</summary>
/// <param name="Address">
/// The address of the page within the application, from the slash it begins with, such as
/// <c>/data-transformation/transformations/orders?tab=rows</c>. At most 500 characters, with no blank.
/// </param>
/// <param name="Title">What the page is called, such as <c>orders · Rows · Data Transformation</c>. At most 300 characters, on one line.</param>
public sealed record AgentOpenPageDto(string? Address = null, string? Title = null);

/// <summary>What the user decided of a change the agent proposed, and what came of it.</summary>
/// <param name="CallId">The call of the agent that proposed the change.</param>
/// <param name="Tool">The name of the tool the call used.</param>
/// <param name="Decision"><c>Confirmed</c> or <c>Dismissed</c>.</param>
/// <param name="IsError">Whether the change was confirmed and the deployment refused to make it.</param>
/// <param name="Content">What the deployment answered when the change was made, or why it refused. The beginning of it, where it is long.</param>
public sealed record AgentDecisionDto(string CallId, string Tool, AgentProposalDecision Decision, bool IsError, string Content)
{
    public static AgentDecisionDto From(AgentProposalOutcome outcome) => new(
        outcome.CallId,
        outcome.Tool,
        outcome.Decision,
        outcome.IsError,
        outcome.Content.Length <= AgentToolResultDto.MaxShownLength ? outcome.Content : outcome.Content[..AgentToolResultDto.MaxShownLength]);
}

/// <summary>A tool the agent used, as a chat shows it.</summary>
/// <param name="Id">What tells the call from every other of its chat, by which its result names it.</param>
/// <param name="Tool">The name of the tool: one of the deployment's, or <c>list_tools</c> where the agent looked at what it can do.</param>
/// <param name="Does">What the tool does, in a line, or null for one that is not known.</param>
/// <param name="Input">What the tool was given, as JSON.</param>
/// <param name="Changes">Whether the tool changes something. Its result says whether its use was put to the user as a proposal, or made.</param>
/// <param name="Preview">
/// What the deployment can say of a proposal before it is confirmed: <c>Plan</c> for the steps
/// the change is made of, <c>Import</c> for how many rows it would add, change, and remove,
/// and <c>None</c> where it can say nothing. Null for a tool that changes nothing.
/// </param>
/// <param name="KeepsWhy">
/// Whether the deployment keeps why the change is made, so that whoever confirms it is asked.
/// False for a change that keeps no reason, and for a tool that changes nothing.
/// </param>
public sealed record AgentToolCallDto(
    string Id, string Tool, string? Does, string Input, bool Changes, AgentToolPreview? Preview, bool KeepsWhy)
{
    internal static AgentToolCallDto From(AgentToolCall call, AgentTools tools)
    {
        var use = tools.Catalog.Describe(call);
        var binding = use.Tool is null ? null : tools.Find(use.Tool.Name);
        return new AgentToolCallDto(
            call.Id,
            use.Name,
            use.Tool?.Summary ?? (use.Name == AgentToolCatalog.ListTool ? "Lists what the agent can do for you here." : null),
            use.Input,
            binding?.Changes == true,
            binding?.Changes == true ? binding.Preview : null,
            binding is { Changes: true, KeepsWhy: true });
    }
}

/// <summary>What a tool the agent used came to, as a chat shows it.</summary>
/// <param name="CallId">The call it answers.</param>
/// <param name="IsError">Whether the tool could not be used as the agent asked.</param>
/// <param name="Content">What the deployment answered, or what was wrong. The beginning of it, where it is long: the agent was given all of it.</param>
/// <param name="IsCut">Whether there was more than is given here.</param>
/// <param name="IsProposal">Whether the tool was not run because it changes something, and its use was put to the user as a proposal.</param>
/// <param name="IsChange">Whether the tool changed something: the chat was in auto mode, and the change was made at once, as the user.</param>
public sealed record AgentToolResultDto(string CallId, bool IsError, string Content, bool IsCut, bool IsProposal, bool IsChange)
{
    /// <summary>The most of what a tool came to that a chat shows, in characters.</summary>
    public const int MaxShownLength = 4_000;

    public static AgentToolResultDto From(AgentToolResult result) => new(
        result.CallId,
        result.IsError,
        result.Content.Length <= MaxShownLength ? result.Content : result.Content[..MaxShownLength],
        result.Content.Length > MaxShownLength,
        result.IsProposal,
        result.IsChange);
}

/// <summary>The request to start a chat.</summary>
/// <param name="Title">What the chat is called. Left out, it is called by how its first message begins.</param>
/// <param name="Provider">The provider of the model that is to answer the chat, by its name. Left out with <paramref name="Model"/>, the default model answers.</param>
/// <param name="Model">The model that is to answer the chat, as its provider writes it: one the deployment allows.</param>
/// <param name="Mode"><c>Manual</c> or <c>Auto</c>. Left out, the chat starts in manual mode.</param>
public sealed record StartAgentChatRequest(
    string? Title = null, AgentProviderKind? Provider = null, string? Model = null, AgentChatMode? Mode = null);

/// <summary>The request to set a chat to a mode.</summary>
/// <param name="Mode"><c>Manual</c> or <c>Auto</c>.</param>
public sealed record SetAgentChatModeRequest(AgentChatMode? Mode = null);

/// <summary>The request to say which model answers a chat. With nothing in it, the default model does.</summary>
/// <param name="Provider">The provider of the model, by its name.</param>
/// <param name="Model">The model, as its provider writes it: one the deployment allows.</param>
public sealed record SetAgentChatModelRequest(AgentProviderKind? Provider = null, string? Model = null);

/// <summary>The request to give a chat another title.</summary>
/// <param name="Title">What the chat is to be called. Empty takes the title away.</param>
public sealed record RenameAgentChatRequest(string? Title = null);

/// <summary>The request to add what the user wrote to a chat, and have it answered.</summary>
/// <param name="Text">What the user wrote. At most 50,000 characters.</param>
/// <param name="Page">
/// The page of the application the user has open as they write, which the agent is told with
/// what they wrote. Left out where the message is written elsewhere, or the page is not to be told.
/// </param>
public sealed record SendAgentMessageRequest(string? Text = null, AgentOpenPageDto? Page = null);

/// <summary>The request to make a change the agent proposed, which the user confirms with it.</summary>
/// <param name="Comment">Why the change is made, in the user's words. Recorded where the change keeps a reason.</param>
/// <param name="AcceptWarnings">
/// True when the user accepts what the preview of the change warned of, such as that tables
/// are cleared. A change that comes with such a cost is refused without it.
/// </param>
public sealed record ConfirmAgentProposalRequest(string? Comment = null, bool? AcceptWarnings = null);

/// <summary>A piece of an answer that is being written, as the events of a chat tell it.</summary>
/// <param name="Text">The piece, which follows what was told before.</param>
public sealed record AgentAnswerTextDto(string Text);

/// <summary>The name a chat was given while an answer of it is written, as the events of the chat tell it.</summary>
/// <param name="Title">What the chat is called from now on.</param>
public sealed record AgentChatTitleDto(string Title);

/// <summary>How an answer ended, as the events of a chat tell it last.</summary>
/// <param name="Message">The answer as the chat holds it now. Null when nothing was kept, and when no answer was being written.</param>
/// <param name="Failure">Why nothing was kept of an answer that was being written, or null.</param>
public sealed record AgentAnswerEndDto(AgentChatMessageDto? Message, string? Failure);
