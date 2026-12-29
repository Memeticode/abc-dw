using System.Text.Json;
using System.Text.Json.Serialization;

namespace AbcDw;

/// <summary>
/// The tables that record the agent of a deployment, in the <see cref="Schema"/> schema: every
/// revision of whether it is offered and who may answer for it, and the chats users
/// have with it, each with its messages. And how a row of each is written and read.
/// </summary>
/// <remarks>
/// <para>
/// The tables are AbcDw's own. They are created when the database is set up, as
/// <see cref="AbcDwDatabase"/> describes, and never on the way to changing what they hold.
/// Each is asked for by what needs it and nothing else.
/// </para>
/// <para>
/// A chat holds what its user wrote and what the agent read for them, which can be rows of
/// the warehouse. The roles of <see cref="AbcDwRoles"/> are given nothing in this schema, so
/// SQL that a user wrote reads no chat, their own included.
/// </para>
/// </remarks>
internal static class AgentRegistry
{
    public const string Schema = "agent_registry";

    public static readonly SqlObjectName Settings = new(Schema, "settings_revision");
    public static readonly SqlObjectName Chats = new(Schema, "chat");
    public static readonly SqlObjectName Messages = new(Schema, "chat_message");

    private static readonly SqlColumnName Revision = new("revision");
    private static readonly SqlColumnName Provider = new("provider");
    private static readonly SqlColumnName Document = new("settings");
    private static readonly SqlColumnName ChangedAt = new("changed_at");
    private static readonly SqlColumnName ChangedBy = new("changed_by");
    private static readonly SqlColumnName Comment = new("comment");
    private static readonly SqlColumnName Id = new("id");
    private static readonly SqlColumnName UserName = new("user_name");
    private static readonly SqlColumnName Title = new("title");
    private static readonly SqlColumnName Mode = new("mode");
    private static readonly SqlColumnName CreatedAt = new("created_at");
    private static readonly SqlColumnName ChatId = new("chat_id");
    private static readonly SqlColumnName Number = new("number");
    private static readonly SqlColumnName Role = new("role");
    private static readonly SqlColumnName Parts = new("parts");
    private static readonly SqlColumnName Model = new("model");
    private static readonly SqlColumnName Original = new("original");
    private static readonly SqlColumnName InputTokens = new("input_tokens");
    private static readonly SqlColumnName OutputTokens = new("output_tokens");
    private static readonly SqlColumnName AddedAt = new("added_at");
    private static readonly SqlColumnName Ended = new("ended");
    private static readonly SqlColumnName Explanation = new("explanation");

    /// <summary>The longest name of a provider that is kept, which leaves room for providers to come.</summary>
    private const int MaxProviderLength = 40;

    /// <summary>The longest name of a mode of a chat that is kept.</summary>
    private const int MaxModeLength = 20;

    /// <summary>The longest name of who a message is said by that is kept.</summary>
    private const int MaxRoleLength = 20;

    /// <summary>The longest name of how an answer ended that is kept.</summary>
    private const int MaxEndLength = 20;

    /// <summary>The tables, each after the ones its foreign keys refer to.</summary>
    public static IReadOnlyList<SqlTable> Tables { get; } =
    [
        // What the deployment said of its agent after each time that was changed. What it says
        // now is its latest row. All it says is kept as one document: whether the agent is
        // offered, the providers it allows with their models and the names of the secrets that
        // hold their keys, and the rest. So something more to say needs no other column.
        new SqlTable
        {
            Name = Settings,
            Columns =
            [
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = Document, DataKind = SqlDataKind.String, IsNullable = false },
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [Revision],
        },

        // The chats, each its user's, with the mode its user set it to and the model they chose
        // to answer it, where they chose one. A user is not taken away while they have chats:
        // those go first.
        new SqlTable
        {
            Name = Chats,
            Columns =
            [
                new SqlColumn { Name = Id, DataKind = SqlDataKind.Uuid, IsNullable = false },
                Text(UserName, UserRules.MaxNameLength),
                Text(Title, AgentChat.MaxTitleLength, isNullable: true),
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(Mode, MaxModeLength),
                Text(Provider, MaxProviderLength, isNullable: true),
                Text(Model, AgentSettings.MaxModelLength, isNullable: true),
            ],
            KeyColumns = [Id],

            // The chats of one user, the one that was last added to first.
            Indexes = [new SqlIndex { Name = "ix_chat_user", KeyColumns = [new SqlSort(UserName), new SqlSort(ChangedAt)] }],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_chat_user_account",
                    Columns = [UserName],
                    ReferencedTable = AccessRegistry.Users,
                    ReferencedColumns = [new SqlColumnName("name")],
                },
            ],
        },

        // The messages of each chat, numbered in the order they were added. What a message
        // says is kept as one document, its parts in order. An answer of the agent also says
        // which provider wrote it and with which model, holds the answer as that provider gave
        // it, what the provider counted, and how the answer ended, with what was said of why
        // when it did not end by itself. A message goes when its chat does.
        new SqlTable
        {
            Name = Messages,
            Columns =
            [
                new SqlColumn { Name = ChatId, DataKind = SqlDataKind.Uuid, IsNullable = false },
                new SqlColumn { Name = Number, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Role, MaxRoleLength),
                new SqlColumn { Name = Parts, DataKind = SqlDataKind.String, IsNullable = false },
                Text(Provider, MaxProviderLength, isNullable: true),
                Text(Model, AgentSettings.MaxModelLength, isNullable: true),
                new SqlColumn { Name = Original, DataKind = SqlDataKind.String, IsNullable = true },
                new SqlColumn { Name = InputTokens, DataKind = SqlDataKind.Int64, IsNullable = true },
                new SqlColumn { Name = OutputTokens, DataKind = SqlDataKind.Int64, IsNullable = true },
                new SqlColumn { Name = AddedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(Ended, MaxEndLength, isNullable: true),
                new SqlColumn { Name = Explanation, DataKind = SqlDataKind.String, IsNullable = true },
            ],
            KeyColumns = [ChatId, Number],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_chat_message_chat",
                    Columns = [ChatId],
                    ReferencedTable = Chats,
                    ReferencedColumns = [Id],
                    OnDelete = SqlForeignKeyAction.Cascade,
                },
            ],
        },
    ];

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    /// <summary>
    /// Checks that the database has one of the registry's tables, which setting it up creates.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">The table is missing.</exception>
    public static Task RequireAsync(
        ISqlDbController sql, SqlObjectName table, SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(sql, [table], context, cancellationToken);

    // The settings

    /// <summary>
    /// The command that records a revision of the settings. It fails when there is a revision
    /// of that number already, which is what keeps two changes that are made at the same
    /// moment from both being recorded as the next.
    /// </summary>
    public static InsertRowsCommand Record(AgentSettingsRevision revision) => new(
        Settings,
        [Revision, Document, ChangedAt, ChangedBy, Comment],
        [[
            revision.Revision,
            JsonSerializer.Serialize(SettingsDocument.Of(revision.Settings), DocumentFormat),
            revision.ChangedAt,
            revision.ChangedBy,
            revision.Comment,
        ]]);

    /// <summary>The order the revisions are listed in: the latest first.</summary>
    public static SqlSort[] LatestFirst { get; } = [new(Revision, Descending: true)];

    /// <summary>
    /// The revision a row of the table records. A provider that is not one this version
    /// knows, which a later one may have kept, is left out of what is read: this version has
    /// nothing to ask that provider with. An agent whose default model was that provider's is
    /// read as not offered.
    /// </summary>
    /// <exception cref="InvalidOperationException">What the row says besides cannot be read by this version.</exception>
    public static AgentSettingsRevision ToRevision(RegistryRow row)
    {
        var revision = (int)row[Revision]!;
        SettingsDocument document;
        try
        {
            document = JsonSerializer.Deserialize<SettingsDocument>(row.Text(Document), DocumentFormat) ?? new SettingsDocument();
        }
        catch (JsonException unreadable)
        {
            throw new InvalidOperationException(
                $"What revision {revision} of the agent's settings says cannot be read by this version: {unreadable.Message}",
                unreadable);
        }

        return new AgentSettingsRevision(
            revision,
            document.ToSettings(),
            (DateTimeOffset)row[ChangedAt]!,
            (string?)row[ChangedBy],
            (string?)row[Comment]);
    }

    private static AgentProviderKind? ToProvider(string? name) =>
        Enum.TryParse<AgentProviderKind>(name, out var provider) && Enum.IsDefined(provider) ? provider : null;

    // The chats

    /// <summary>The command that starts a chat.</summary>
    public static InsertRowsCommand Start(AgentChat chat) => new(
        Chats,
        [Id, UserName, Title, CreatedAt, ChangedAt, Mode, Provider, Model],
        [[
            chat.Id, chat.UserName, chat.Title, chat.CreatedAt, chat.ChangedAt,
            chat.Mode.ToString(), chat.Model?.Provider.ToString(), chat.Model?.Model,
        ]]);

    /// <summary>
    /// The command that sets a chat of a user to a mode, and changes nothing else of it: a
    /// message that is added at the same moment is not undone by it, and does not undo it.
    /// </summary>
    public static UpdateRowsCommand SetMode(Guid id, string userName, AgentChatMode mode) => new(
        Chats,
        [new(Mode, mode.ToString())])
    {
        Filters = ChatIs(id, userName),
        ExpectedRowCount = 1,
    };

    /// <summary>The command that says which model answers a chat of a user, or that the default does, and changes nothing else of it.</summary>
    public static UpdateRowsCommand SetModel(Guid id, string userName, AgentModelChoice? model) => new(
        Chats,
        [new(Provider, model?.Provider.ToString()), new(Model, model?.Model)])
    {
        Filters = ChatIs(id, userName),
        ExpectedRowCount = 1,
    };

    /// <summary>The command that gives a chat the title and the time of its last change that it is said to have now.</summary>
    public static UpdateRowsCommand Change(AgentChat chat) => new(
        Chats,
        [new(Title, chat.Title), new(ChangedAt, chat.ChangedAt)])
    {
        Filters = ChatIs(chat.Id, chat.UserName),
        ExpectedRowCount = 1,
    };

    /// <summary>The command that says when a chat was last added to, and changes nothing else of it.</summary>
    public static UpdateRowsCommand Touch(Guid id, string userName, DateTimeOffset changedAt) => new(
        Chats,
        [new(ChangedAt, changedAt)])
    {
        Filters = ChatIs(id, userName),
        ExpectedRowCount = 1,
    };

    /// <summary>
    /// The command that gives a chat a name in the place of the title it is called by, where
    /// it is still called by that: a chat that was given another title meanwhile is left as it is.
    /// </summary>
    public static UpdateRowsCommand Name(Guid id, string userName, string calledSoFar, string name) => new(
        Chats,
        [new(Title, name)])
    {
        Filters = [.. ChatIs(id, userName), new(Title, SqlFilterOperator.Equal, calledSoFar)],
    };

    /// <summary>The command that takes a chat of a user away, and with it its messages.</summary>
    public static DeleteRowsCommand Remove(Guid id, string userName) => new(Chats)
    {
        Filters = ChatIs(id, userName),
        ExpectedRowCount = 1,
    };

    /// <summary>The command that takes every chat of a user away, each with its messages, such as when the user is.</summary>
    public static DeleteRowsCommand RemoveAllOf(string userName) => new(Chats) { Filters = ChatsOf(userName) };

    /// <summary>The filter that finds the chats of a user.</summary>
    public static SqlFilter[] ChatsOf(string userName) => [new(UserName, SqlFilterOperator.Equal, userName)];

    /// <summary>The filter that finds one chat, when it is that user's.</summary>
    public static SqlFilter[] ChatIs(Guid id, string userName) =>
        [new(Id, SqlFilterOperator.Equal, id), new(UserName, SqlFilterOperator.Equal, userName)];

    /// <summary>The order the chats of a user are listed in: the one that was last added to first.</summary>
    public static SqlSort[] LatestChangedFirst { get; } = [new(ChangedAt, Descending: true), new(Id)];

    /// <summary>The chat a row of the table records.</summary>
    /// <exception cref="InvalidOperationException">The chat is in a mode, or is answered by a provider, that this version does not know.</exception>
    public static AgentChat ToChat(RegistryRow row)
    {
        var id = (Guid)row[Id]!;
        var mode = row.Text(Mode);
        var provider = (string?)row[Provider];
        return new AgentChat(
            id,
            row.Text(UserName),
            (string?)row[Title],
            (DateTimeOffset)row[CreatedAt]!,
            (DateTimeOffset)row[ChangedAt]!)
        {
            Mode = Enum.TryParse<AgentChatMode>(mode, out var known) && Enum.IsDefined(known)
                ? known
                : throw new InvalidOperationException($"The chat '{id}' is in the mode '{mode}', which this version does not know."),
            Model = provider is null
                ? null
                : new AgentModelChoice(
                    ToProvider(provider) ?? throw new InvalidOperationException(
                        $"The chat '{id}' is answered by the provider '{provider}', which this version does not know."),
                    row.Text(Model)),
        };
    }

    // The messages

    /// <summary>
    /// The command that adds a message to a chat. It fails when the chat has a message of that
    /// number already, which is what keeps two messages that are added at the same moment
    /// from both being the next.
    /// </summary>
    public static InsertRowsCommand Add(Guid chatId, AgentChatMessage message) => new(
        Messages,
        [ChatId, Number, Role, Parts, Provider, Model, Original, InputTokens, OutputTokens, AddedAt, Ended, Explanation],
        [[
            chatId,
            message.Number,
            message.Message.Role.ToString(),
            PartsOf(message.Message),
            message.Message.Origin?.Provider.ToString(),
            message.Message.Origin?.Model,
            message.Message.Origin?.Original,
            message.Message.Origin?.InputTokens,
            message.Message.Origin?.OutputTokens,
            message.AddedAt,
            message.End?.ToString(),
            message.Explanation,
        ]]);

    /// <summary>The filter that finds the messages of a chat.</summary>
    public static SqlFilter[] MessagesOf(Guid chatId) => [new(ChatId, SqlFilterOperator.Equal, chatId)];

    /// <summary>The order the messages of a chat are read in: the one that was added first, first.</summary>
    public static SqlSort[] ByNumber { get; } = [new(Number)];

    /// <summary>The query that reads the number of the message a chat was added last, and nothing else of it.</summary>
    public static GetRowsQuery LastNumberOf(Guid chatId) => new(Messages, 1)
    {
        Columns = [Number],
        Filters = MessagesOf(chatId),
        Sorts = [new(Number, Descending: true)],
    };

    /// <summary>The message a row of the table records.</summary>
    /// <exception cref="InvalidOperationException">
    /// The row is said by someone this version does not know, was written by a provider it
    /// does not know, holds a part of a kind it does not know, or ended in a way it does not know.
    /// </exception>
    public static AgentChatMessage ToMessage(RegistryRow row)
    {
        var number = (int)row[Number]!;
        if (!Enum.TryParse<AgentMessageRole>(row.Text(Role), out var role) || !Enum.IsDefined(role))
        {
            throw new InvalidOperationException(
                $"Message {number} of the chat is said by '{row.Text(Role)}', which this version does not know.");
        }

        AgentMessageOrigin? origin = null;
        if ((string?)row[Provider] is { } provider)
        {
            origin = new AgentMessageOrigin(
                ToProvider(provider) ?? throw new InvalidOperationException(
                    $"Message {number} of the chat was written by the provider '{provider}', which this version does not know."),
                (string?)row[Model] ?? "")
            {
                Original = (string?)row[Original],
                InputTokens = (long?)row[InputTokens],
                OutputTokens = (long?)row[OutputTokens],
            };
        }

        AgentAnswerEnd? end = null;
        if ((string?)row[Ended] is { } ended)
        {
            end = Enum.TryParse<AgentAnswerEnd>(ended, out var known) && Enum.IsDefined(known)
                ? known
                : throw new InvalidOperationException(
                    $"Message {number} of the chat ended as '{ended}', which this version does not know.");
        }

        return new AgentChatMessage(
            number,
            new AgentMessage { Role = role, Parts = ToParts(row.Text(Parts), number), Origin = origin },
            (DateTimeOffset)row[AddedAt]!)
        {
            End = end,
            Explanation = (string?)row[Explanation],
        };
    }

    // The documents leave out what is not said, and say a kind by its name.
    private static readonly JsonSerializerOptions DocumentFormat = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private const string TextKind = "text";
    private const string CallKind = "tool_call";
    private const string ResultKind = "tool_result";
    private const string OutcomeKind = "proposal_outcome";
    private const string ModeKind = "mode_change";
    private const string PageKind = "page";

    private static string PartsOf(AgentMessage message) => JsonSerializer.Serialize(
        message.Parts.Select(part => part switch
        {
            AgentText text => new PartDocument { Kind = TextKind, Text = text.Text },
            AgentToolCall call => new PartDocument { Kind = CallKind, Id = call.Id, Tool = call.Tool, Input = call.Input },
            AgentToolResult result => new PartDocument
            {
                Kind = ResultKind,
                Id = result.CallId,
                Content = result.Content,
                IsError = result.IsError ? true : null,
                IsProposal = result.IsProposal ? true : null,
                IsChange = result.IsChange ? true : null,
            },
            AgentModeChange change => new PartDocument { Kind = ModeKind, Mode = change.Mode.ToString() },
            AgentOpenPage page => new PartDocument { Kind = PageKind, Address = page.Address, Title = page.Title },
            AgentProposalOutcome outcome => new PartDocument
            {
                Kind = OutcomeKind,
                Id = outcome.CallId,
                Tool = outcome.Tool,
                Decision = outcome.Decision.ToString(),
                Content = outcome.Content,
                IsError = outcome.IsError ? true : null,
            },
            _ => throw new InvalidOperationException($"A part of the kind {part.GetType().Name} is not one a chat keeps."),
        }),
        DocumentFormat);

    private static AgentPart[] ToParts(string document, int number)
    {
        PartDocument[] parts;
        try
        {
            parts = JsonSerializer.Deserialize<PartDocument[]>(document, DocumentFormat) ?? [];
        }
        catch (JsonException unreadable)
        {
            throw new InvalidOperationException(
                $"What message {number} of the chat says cannot be read by this version: {unreadable.Message}", unreadable);
        }

        return parts
            .Select(part => part.Kind switch
            {
                TextKind => (AgentPart)new AgentText(part.Text ?? ""),
                CallKind => new AgentToolCall(part.Id ?? "", part.Tool ?? "", part.Input ?? "{}"),
                ResultKind => new AgentToolResult(part.Id ?? "", part.Content ?? "", part.IsError ?? false)
                {
                    IsProposal = part.IsProposal ?? false,
                    IsChange = part.IsChange ?? false,
                },
                ModeKind => new AgentModeChange(
                    Enum.TryParse<AgentChatMode>(part.Mode, out var mode) && Enum.IsDefined(mode)
                        ? mode
                        : throw new InvalidOperationException(
                            $"Message {number} of the chat says the mode '{part.Mode}', which this version does not know.")),
                PageKind => new AgentOpenPage(part.Address ?? "", part.Title ?? ""),
                OutcomeKind => new AgentProposalOutcome(
                    part.Id ?? "",
                    part.Tool ?? "",
                    Enum.TryParse<AgentProposalDecision>(part.Decision, out var decision) && Enum.IsDefined(decision)
                        ? decision
                        : throw new InvalidOperationException(
                            $"Message {number} of the chat holds a decision '{part.Decision}', which this version does not know."),
                    part.Content ?? "",
                    part.IsError ?? false),
                _ => throw new InvalidOperationException(
                    $"Message {number} of the chat holds a part of the kind '{part.Kind}', which this version does not know."),
            })
            .ToArray();
    }

    /// <summary>What the settings say besides what has a column of its own.</summary>
    /// <summary>What a deployment says of its agent, as it is kept: a provider by its name.</summary>
    private sealed class SettingsDocument
    {
        public bool IsEnabled { get; init; }

        public bool? AllowsAuto { get; init; }

        public int? MaxRounds { get; init; }

        public ModelDocument? Default { get; init; }

        public ProviderDocument[]? Providers { get; init; }

        public static SettingsDocument Of(AgentSettings settings) => new()
        {
            IsEnabled = settings.IsEnabled,
            AllowsAuto = settings.AllowsAuto ? true : null,
            MaxRounds = settings.MaxRounds,
            Default = settings.Default is { } choice
                ? new ModelDocument { Provider = choice.Provider.ToString(), Model = choice.Model }
                : null,
            Providers = settings.Providers
                .Select(provider => new ProviderDocument
                {
                    Kind = provider.Kind.ToString(),
                    Secret = provider.Secret,
                    Models = [.. provider.Models],
                })
                .ToArray(),
        };

        public AgentSettings ToSettings()
        {
            var providers = (Providers ?? [])
                .Where(provider => ToProvider(provider.Kind) is not null)
                .Select(provider => new AgentProviderSetup
                {
                    Kind = ToProvider(provider.Kind)!.Value,
                    Secret = provider.Secret,
                    Models = provider.Models ?? [],
                })
                .ToArray();
            var choice = Default is { Model: { } model } && ToProvider(Default.Provider) is { } kind
                ? new AgentModelChoice(kind, model)
                : null;
            return new AgentSettings
            {
                IsEnabled = IsEnabled && choice is not null,
                AllowsAuto = AllowsAuto ?? false,
                MaxRounds = MaxRounds ?? AgentSettings.UsualMaxRounds,
                Default = choice,
                Providers = providers,
            };
        }
    }

    private sealed class ModelDocument
    {
        public string? Provider { get; init; }

        public string? Model { get; init; }
    }

    private sealed class ProviderDocument
    {
        public string? Kind { get; init; }

        public string? Secret { get; init; }

        public string[]? Models { get; init; }
    }

    /// <summary>
    /// One part of a message as it is kept. What a call is called with is kept as the text it
    /// was given as, so that it is read back character for character.
    /// </summary>
    private sealed class PartDocument
    {
        public string? Kind { get; init; }

        public string? Text { get; init; }

        public string? Id { get; init; }

        public string? Tool { get; init; }

        public string? Input { get; init; }

        public string? Content { get; init; }

        public bool? IsError { get; init; }

        public bool? IsProposal { get; init; }

        public bool? IsChange { get; init; }

        public string? Decision { get; init; }

        public string? Mode { get; init; }

        public string? Address { get; init; }

        public string? Title { get; init; }
    }
}
