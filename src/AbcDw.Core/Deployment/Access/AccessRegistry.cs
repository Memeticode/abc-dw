using System.Text.Json;
using System.Text.Json.Serialization;

namespace AbcDw;

/// <summary>
/// The tables that record who may sign in to the deployment, in the <see cref="Schema"/>
/// schema: the users with the role of each, the hash of the password a user signs in with,
/// the sessions of those who are signed in, the ways of signing in besides a password, who a
/// user is to the provider of one, the rules that hold for signing in as a whole, and the
/// tokens a system signs in with. And how a row of each is written and read.
/// </summary>
/// <remarks>
/// <para>
/// The tables are AbcDw's own. They are created when the database is set up, as
/// <see cref="AbcDwDatabase"/> describes, and never on the way to changing what they hold.
/// Each is asked for by what needs it and nothing else, so that a database that was set up
/// before a later table was kept goes on letting its users in.
/// </para>
/// <para>
/// Nothing here can be signed in with as it is kept. A password is here as its
/// <see cref="PasswordHash"/>, and a session as the hash of the token the browser holds, so
/// someone who reads these tables has neither. A token a system signs in with is here as its
/// hash as well. A way of signing in names the secret it is let into its provider with, and
/// holds no secret.
/// </para>
/// </remarks>
internal static class AccessRegistry
{
    public const string Schema = "access_registry";

    public static readonly SqlObjectName Users = new(Schema, "user_account");
    public static readonly SqlObjectName Passwords = new(Schema, "user_password");
    public static readonly SqlObjectName Sessions = new(Schema, "user_session");
    public static readonly SqlObjectName SignInMethods = new(Schema, "sign_in_method");
    public static readonly SqlObjectName Identities = new(Schema, "user_identity");
    public static readonly SqlObjectName Rules = new(Schema, "sign_in_rule");
    public static readonly SqlObjectName Tokens = new(Schema, "user_token");

    private static readonly SqlColumnName Name = new("name");
    private static readonly SqlColumnName Role = new("role");
    private static readonly SqlColumnName IsEnabled = new("is_enabled");
    private static readonly SqlColumnName CreatedAt = new("created_at");
    private static readonly SqlColumnName CreatedBy = new("created_by");
    private static readonly SqlColumnName ChangedAt = new("changed_at");
    private static readonly SqlColumnName ChangedBy = new("changed_by");
    private static readonly SqlColumnName UserName = new("user_name");
    private static readonly SqlColumnName Hash = new("password_hash");
    private static readonly SqlColumnName MustChange = new("must_change");
    private static readonly SqlColumnName FailedAttempts = new("failed_attempts");
    private static readonly SqlColumnName LockedUntil = new("locked_until");
    private static readonly SqlColumnName TokenHash = new("token_hash");
    private static readonly SqlColumnName LastSeenAt = new("last_seen_at");
    private static readonly SqlColumnName Id = new("id");
    private static readonly SqlColumnName Kind = new("kind");
    private static readonly SqlColumnName Settings = new("settings");
    private static readonly SqlColumnName Secret = new("secret");
    private static readonly SqlColumnName MethodId = new("method_id");
    private static readonly SqlColumnName NameAtProvider = new("name_at_provider");
    private static readonly SqlColumnName Subject = new("subject");
    private static readonly SqlColumnName LinkedAt = new("linked_at");
    private static readonly SqlColumnName Value = new("value");
    private static readonly SqlColumnName Label = new("label");
    private static readonly SqlColumnName ExpiresAt = new("expires_at");
    private static readonly SqlColumnName LastUsedAt = new("last_used_at");

    /// <summary>The longest name of a role that is kept, which leaves room for roles to come.</summary>
    private const int MaxRoleLength = 20;

    /// <summary>The length of the hash of a session's token: SHA-256, as hexadecimal.</summary>
    private const int TokenHashLength = 64;

    /// <summary>The longest name of a kind of sign-in method that is kept, which leaves room for kinds to come.</summary>
    private const int MaxKindLength = 40;

    /// <summary>The longest name of a rule for signing in, and the longest text one is set to.</summary>
    private const int MaxRuleNameLength = 60;
    private const int MaxRuleValueLength = 400;

    /// <summary>The tables, each after the ones its foreign keys refer to.</summary>
    public static IReadOnlyList<SqlTable> Tables { get; } =
    [
        // Who may sign in, and what each may do.
        new SqlTable
        {
            Name = Users,
            Columns =
            [
                Text(Name, UserRules.MaxNameLength),
                Text(Role, MaxRoleLength),
                new SqlColumn { Name = IsEnabled, DataKind = SqlDataKind.Boolean, IsNullable = false },
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [Name],
        },

        // The password of each user who signs in with one, as its hash and in no other form,
        // with how often it was got wrong in a row and until when that holds the user back.
        new SqlTable
        {
            Name = Passwords,
            Columns =
            [
                Text(UserName, UserRules.MaxNameLength),
                Text(Hash, PasswordHash.MaxLength),
                new SqlColumn { Name = MustChange, DataKind = SqlDataKind.Boolean, IsNullable = false },
                new SqlColumn { Name = FailedAttempts, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = LockedUntil, DataKind = SqlDataKind.DateTimeOffset, IsNullable = true },
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
            ],
            KeyColumns = [UserName],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_user_password_user_account",
                    Columns = [UserName],
                    ReferencedTable = Users,
                    ReferencedColumns = [Name],
                },
            ],
        },

        // Who is signed in. A session is here under the hash of its token, with the role its
        // user had when it began: a user whose role changes signs in again.
        new SqlTable
        {
            Name = Sessions,
            Columns =
            [
                Text(TokenHash, TokenHashLength),
                Text(UserName, UserRules.MaxNameLength),
                Text(Role, MaxRoleLength),
                new SqlColumn { Name = MustChange, DataKind = SqlDataKind.Boolean, IsNullable = false },
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                new SqlColumn { Name = LastSeenAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
            ],
            KeyColumns = [TokenHash],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_user_session_user_account",
                    Columns = [UserName],
                    ReferencedTable = Users,
                    ReferencedColumns = [Name],
                },
            ],
        },

        // The ways of signing in besides the password AbcDw keeps: each an identity provider,
        // with what its kind needs to ask the provider who someone is, who it lets in, and for
        // how long. All of that but its name and whether it is offered is kept as one
        // document, so that a kind to come, or something more to say of a method, needs no
        // other column. The secret a method is let into its provider with is here by its name
        // alone, in a column of its own.
        new SqlTable
        {
            Name = SignInMethods,
            Columns =
            [
                Text(Id, SignInMethod.MaxIdLength),
                Text(Name, SignInMethod.MaxNameLength),
                Text(Kind, MaxKindLength),
                new SqlColumn { Name = IsEnabled, DataKind = SqlDataKind.Boolean, IsNullable = false },
                new SqlColumn { Name = Settings, DataKind = SqlDataKind.String, IsNullable = false },
                Text(Secret, SecretRules.MaxNameLength, isNullable: true),
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [Id],
        },

        // Who a user is to the provider of the method they sign in with: what the provider
        // calls them, by which they are told the first time they come, and from then on the
        // ID the provider knows them by for good, which a new name at the provider leaves as it is.
        new SqlTable
        {
            Name = Identities,
            Columns =
            [
                Text(UserName, UserRules.MaxNameLength),
                Text(MethodId, SignInMethod.MaxIdLength),
                Text(NameAtProvider, UserIdentity.MaxNameAtProviderLength),
                Text(Subject, UserIdentity.MaxSubjectLength, isNullable: true),
                new SqlColumn { Name = LinkedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = true },
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [UserName, MethodId],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_user_identity_user_account",
                    Columns = [UserName],
                    ReferencedTable = Users,
                    ReferencedColumns = [Name],
                },
                new SqlForeignKey
                {
                    Name = "fk_user_identity_sign_in_method",
                    Columns = [MethodId],
                    ReferencedTable = SignInMethods,
                    ReferencedColumns = [Id],
                },
            ],
        },

        // What holds for signing in to the deployment as a whole, each rule by its name with
        // what it is set to. A rule that has no row is as it is when nobody has set it, so a
        // rule to come needs no other table.
        new SqlTable
        {
            Name = Rules,
            Columns =
            [
                Text(Name, MaxRuleNameLength),
                Text(Value, MaxRuleValueLength),
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [Name],
        },

        // The tokens a system signs in with, each under its hash, as a session is, with the
        // user it signs in as, what it was made for, and until when it is taken. A token has
        // an ID to be told by, since its hash is nothing to show.
        new SqlTable
        {
            Name = Tokens,
            Columns =
            [
                Text(TokenHash, TokenHashLength),
                new SqlColumn { Name = Id, DataKind = SqlDataKind.Uuid, IsNullable = false },
                Text(UserName, UserRules.MaxNameLength),
                Text(Label, UserToken.MaxLabelLength),
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
                new SqlColumn { Name = ExpiresAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                new SqlColumn { Name = LastUsedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = true },
            ],
            KeyColumns = [TokenHash],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_user_token_user_account",
                    Columns = [UserName],
                    ReferencedTable = Users,
                    ReferencedColumns = [Name],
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

    // Users.

    /// <summary>The order users are listed in: by name.</summary>
    public static SqlSort[] ByName { get; } = [new(Name)];

    /// <summary>The filter that finds one user.</summary>
    public static SqlFilter[] UserIs(string name) => [new(Name, SqlFilterOperator.Equal, name)];

    /// <summary>The command that adds a user. It fails when there is one of that name already.</summary>
    public static InsertRowsCommand Add(User user) => new(
        Users,
        [Name, Role, IsEnabled, CreatedAt, CreatedBy, ChangedAt, ChangedBy],
        [[user.Name, user.Role.ToString(), user.IsEnabled, user.CreatedAt, user.CreatedBy, user.ChangedAt, user.ChangedBy]]);

    /// <summary>The command that gives a user another role, or lets them sign in or not.</summary>
    public static UpdateRowsCommand Change(User user) => new(
        Users,
        [
            new(Role, user.Role.ToString()),
            new(IsEnabled, user.IsEnabled),
            new(ChangedAt, user.ChangedAt),
            new(ChangedBy, user.ChangedBy),
        ])
    {
        Filters = UserIs(user.Name),
        ExpectedRowCount = 1,
    };

    /// <summary>The command that takes a user away. What they sign in with, and their sessions, go first.</summary>
    public static DeleteRowsCommand Remove(string name) => new(Users) { Filters = UserIs(name), ExpectedRowCount = 1 };

    /// <summary>The user a row of the table records.</summary>
    /// <exception cref="InvalidOperationException">The row has a role this version does not know.</exception>
    public static User ToUser(RegistryRow row) => new(
        row.Text(Name),
        ToRole(row.Text(Role), row.Text(Name)),
        (bool)row[IsEnabled]!,
        (DateTimeOffset)row[CreatedAt]!,
        (string?)row[CreatedBy],
        (DateTimeOffset)row[ChangedAt]!,
        (string?)row[ChangedBy]);

    // A role that is not known is no role to guess at: what it may do cannot be told.
    private static UserRole ToRole(string role, string userName) =>
        Enum.TryParse<UserRole>(role, out var known) && Enum.IsDefined(known)
            ? known
            : throw new InvalidOperationException($"User '{userName}' has the role '{role}', which this version does not know.");

    // Passwords.

    /// <summary>The filter that finds the password of one user.</summary>
    public static SqlFilter[] PasswordOf(string userName) => [new(UserName, SqlFilterOperator.Equal, userName)];

    /// <summary>
    /// The command that keeps what a user's password is now, in place of what was kept of the
    /// one before. What it writes of the password is its hash.
    /// </summary>
    public static UpsertRowsCommand Keep(KeptPassword password) => new(
        Passwords,
        [UserName, Hash, MustChange, FailedAttempts, LockedUntil, ChangedAt],
        [[
            password.UserName,
            password.Hash,
            password.MustChange,
            password.FailedAttempts,
            password.LockedUntil,
            password.ChangedAt,
        ]]);

    /// <summary>The command that stops keeping a user's password, when one is kept.</summary>
    public static DeleteRowsCommand ForgetPassword(string userName) => new(Passwords) { Filters = PasswordOf(userName) };

    /// <summary>What a row of the table keeps of a password.</summary>
    public static KeptPassword ToPassword(RegistryRow row) => new(
        row.Text(UserName),
        row.Text(Hash),
        (bool)row[MustChange]!,
        (int)row[FailedAttempts]!,
        (DateTimeOffset?)row[LockedUntil],
        (DateTimeOffset)row[ChangedAt]!);

    // Sessions.

    /// <summary>The filter that finds the session of one token.</summary>
    public static SqlFilter[] SessionIs(string tokenHash) => [new(TokenHash, SqlFilterOperator.Equal, tokenHash)];

    /// <summary>The command that records that a session began.</summary>
    public static InsertRowsCommand Begin(string tokenHash, UserSession session) => new(
        Sessions,
        [TokenHash, UserName, Role, MustChange, CreatedAt, LastSeenAt],
        [[
            tokenHash,
            session.UserName,
            session.Role.ToString(),
            session.MustChangePassword,
            session.CreatedAt,
            session.LastSeenAt,
        ]]);

    /// <summary>The command that records that a session was used. It does nothing to one that has ended.</summary>
    public static UpdateRowsCommand Touch(string tokenHash, DateTimeOffset at) => new(Sessions, [new(LastSeenAt, at)])
    {
        Filters = SessionIs(tokenHash),
    };

    /// <summary>The command that ends a session, when it has not ended already.</summary>
    public static DeleteRowsCommand End(string tokenHash) => new(Sessions) { Filters = SessionIs(tokenHash) };

    /// <summary>The command that ends every session of a user, such as when what they may do changes.</summary>
    public static DeleteRowsCommand EndAllOf(string userName) => new(Sessions)
    {
        Filters = [new(UserName, SqlFilterOperator.Equal, userName)],
    };

    /// <summary>
    /// The commands that take away the sessions nobody can use any more: those that began
    /// before one moment, and those last used before another.
    /// </summary>
    public static IReadOnlyList<ISqlCommand> EndThoseBefore(DateTimeOffset began, DateTimeOffset lastUsed) =>
    [
        new DeleteRowsCommand(Sessions) { Filters = [new(CreatedAt, SqlFilterOperator.LessThan, began)] },
        new DeleteRowsCommand(Sessions) { Filters = [new(LastSeenAt, SqlFilterOperator.LessThan, lastUsed)] },
    ];

    /// <summary>The session a row of the table records.</summary>
    public static UserSession ToSession(RegistryRow row) => new(
        row.Text(UserName),
        ToRole(row.Text(Role), row.Text(UserName)),
        (bool)row[MustChange]!,
        (DateTimeOffset)row[CreatedAt]!,
        (DateTimeOffset)row[LastSeenAt]!);

    // Sign-in methods.

    /// <summary>The order sign-in methods are listed in: by ID.</summary>
    public static SqlSort[] ById { get; } = [new(Id)];

    /// <summary>The filter that finds one sign-in method.</summary>
    public static SqlFilter[] MethodIs(string id) => [new(Id, SqlFilterOperator.Equal, id)];

    /// <summary>The command that adds a sign-in method. It fails when there is one of that ID already.</summary>
    public static InsertRowsCommand Add(SignInMethod method) => new(
        SignInMethods,
        [Id, Name, Kind, IsEnabled, Settings, Secret, CreatedAt, CreatedBy, ChangedAt, ChangedBy],
        [[
            method.Id,
            method.Name,
            method.Kind.ToString(),
            method.IsEnabled,
            SettingsOf(method),
            method.Secret,
            method.CreatedAt,
            method.CreatedBy,
            method.ChangedAt,
            method.ChangedBy,
        ]]);

    /// <summary>The command that changes everything of a sign-in method but its ID and its kind.</summary>
    public static UpdateRowsCommand Change(SignInMethod method) => new(
        SignInMethods,
        [
            new(Name, method.Name),
            new(IsEnabled, method.IsEnabled),
            new(Settings, SettingsOf(method)),
            new(Secret, method.Secret),
            new(ChangedAt, method.ChangedAt),
            new(ChangedBy, method.ChangedBy),
        ])
    {
        Filters = MethodIs(method.Id),
        ExpectedRowCount = 1,
    };

    /// <summary>The command that takes a sign-in method away. No user may still sign in with it.</summary>
    public static DeleteRowsCommand RemoveMethod(string id) => new(SignInMethods) { Filters = MethodIs(id), ExpectedRowCount = 1 };

    /// <summary>The sign-in method a row of the table records.</summary>
    /// <exception cref="InvalidOperationException">The row is of a kind this version does not know, or lacks what its kind needs.</exception>
    public static SignInMethod ToMethod(RegistryRow row)
    {
        var id = row.Text(Id);
        if (!Enum.TryParse<SignInMethodKind>(row.Text(Kind), out var kind) || !Enum.IsDefined(kind))
        {
            throw new InvalidOperationException(
                $"Sign-in method '{id}' is of the kind '{row.Text(Kind)}', which this version does not know.");
        }

        MethodDocument document;
        try
        {
            document = JsonSerializer.Deserialize<MethodDocument>(row.Text(Settings), DocumentFormat) ?? new MethodDocument();
        }
        catch (JsonException unreadable)
        {
            // Such as who it lets in, in a word a later version kept and this one does not know.
            throw new InvalidOperationException(
                $"What sign-in method '{id}' is set to cannot be read by this version: {unreadable.Message}", unreadable);
        }

        if (kind == SignInMethodKind.OpenIdConnect && (document.Authority is null || document.ClientId is null))
        {
            throw new InvalidOperationException($"Sign-in method '{id}' says nothing of its provider.");
        }

        if (kind == SignInMethodKind.ActiveDirectory && document.Server is null)
        {
            throw new InvalidOperationException($"Sign-in method '{id}' says nothing of its directory.");
        }

        return new SignInMethod
        {
            Id = id,
            Name = row.Text(Name),
            Kind = kind,
            IsEnabled = (bool)row[IsEnabled]!,
            OpenIdConnect = kind == SignInMethodKind.OpenIdConnect
                ? new OpenIdConnectSettings
                {
                    Authority = document.Authority!,
                    ClientId = document.ClientId!,
                    NameClaim = document.NameClaim ?? OpenIdConnectSettings.DefaultNameClaim,
                    GroupClaim = document.GroupClaim,
                    Scopes = document.Scopes,
                }
                : null,
            ActiveDirectory = kind == SignInMethodKind.ActiveDirectory
                ? new ActiveDirectorySettings
                {
                    Server = document.Server!,
                    Port = document.Port,
                    Encryption = document.Encryption ?? DirectoryEncryption.Ldaps,
                    TrustedCertificates = document.TrustedCertificates,

                    // A method that was kept before there was another way takes what is typed.
                    TakesPassword = document.TakesPassword ?? true,
                    ServiceAccount = document.ServiceAccount,
                }
                : null,
            WhoGetsIn = document.WhoGetsIn,
            GroupRoles = document.GroupRoles ?? [],
            SessionHours = document.SessionHours ?? SignInMethod.DefaultSessionHours,
            Secret = (string?)row[Secret],
            CreatedAt = (DateTimeOffset)row[CreatedAt]!,
            CreatedBy = (string?)row[CreatedBy],
            ChangedAt = (DateTimeOffset)row[ChangedAt]!,
            ChangedBy = (string?)row[ChangedBy],
        };
    }

    // The document says a role and who gets in by their names, so that it reads the same
    // whatever order a later version lists them in, and leaves out what a method does not say.
    private static readonly JsonSerializerOptions DocumentFormat = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static string SettingsOf(SignInMethod method) => JsonSerializer.Serialize(
        new MethodDocument
        {
            Authority = method.OpenIdConnect?.Authority,
            ClientId = method.OpenIdConnect?.ClientId,
            NameClaim = method.OpenIdConnect?.NameClaim,
            GroupClaim = method.OpenIdConnect?.GroupClaim,
            Scopes = method.OpenIdConnect?.Scopes,
            Server = method.ActiveDirectory?.Server,
            Port = method.ActiveDirectory?.Port,
            Encryption = method.ActiveDirectory?.Encryption,
            TrustedCertificates = method.ActiveDirectory?.TrustedCertificates,
            TakesPassword = method.ActiveDirectory?.TakesPassword,
            ServiceAccount = method.ActiveDirectory?.ServiceAccount,
            WhoGetsIn = method.WhoGetsIn,
            GroupRoles = method.GroupRoles.Count == 0 ? null : method.GroupRoles,
            SessionHours = method.SessionHours,
        },
        DocumentFormat);

    /// <summary>
    /// What is kept of a sign-in method as one document: what its kind needs to ask its
    /// provider, who it lets in, and for how long. What a method does not say is left out, and
    /// what a document leaves out is as it is for a method that never said it, so a document
    /// that was kept before something more could be said of a method is still read.
    /// </summary>
    private sealed record MethodDocument
    {
        public string? Authority { get; init; }

        public string? ClientId { get; init; }

        public string? NameClaim { get; init; }

        public string? GroupClaim { get; init; }

        public string? Scopes { get; init; }

        public string? Server { get; init; }

        public int? Port { get; init; }

        public DirectoryEncryption? Encryption { get; init; }

        public string? TrustedCertificates { get; init; }

        public bool? TakesPassword { get; init; }

        public string? ServiceAccount { get; init; }

        public WhoGetsIn WhoGetsIn { get; init; }

        public IReadOnlyList<GroupRole>? GroupRoles { get; init; }

        public int? SessionHours { get; init; }
    }

    // Identities.

    /// <summary>The order identities are listed in: by user.</summary>
    public static SqlSort[] ByUser { get; } = [new(UserName), new(MethodId)];

    /// <summary>The filter that finds who one user is to their provider.</summary>
    public static SqlFilter[] IdentityOf(string userName) => [new(UserName, SqlFilterOperator.Equal, userName)];

    /// <summary>The filter that finds the users who sign in with one method.</summary>
    public static SqlFilter[] IdentitiesOf(string methodId) => [new(MethodId, SqlFilterOperator.Equal, methodId)];

    /// <summary>The filter that finds whom a provider knows by an ID.</summary>
    public static SqlFilter[] KnownAs(string methodId, string subject) =>
        [new(MethodId, SqlFilterOperator.Equal, methodId), new(Subject, SqlFilterOperator.Equal, subject)];

    /// <summary>The filter that finds whom a provider calls by a name.</summary>
    public static SqlFilter[] CalledAt(string methodId, string nameAtProvider) =>
        [new(MethodId, SqlFilterOperator.Equal, methodId), new(NameAtProvider, SqlFilterOperator.Equal, nameAtProvider)];

    /// <summary>The command that records who a user is to a provider. It fails when that is recorded for the user and the method already.</summary>
    public static InsertRowsCommand Add(UserIdentity identity) => new(
        Identities,
        [UserName, MethodId, NameAtProvider, Subject, LinkedAt, CreatedAt, CreatedBy],
        [[
            identity.UserName,
            identity.MethodId,
            identity.NameAtProvider,
            identity.Subject,
            identity.LinkedAt,
            identity.CreatedAt,
            identity.CreatedBy,
        ]]);

    /// <summary>
    /// The command that records the ID a provider knows a user by, the first time they come.
    /// It fails when an ID is recorded for them already: someone else got there first.
    /// </summary>
    public static UpdateRowsCommand Link(UserIdentity identity, string subject, DateTimeOffset at) => new(
        Identities, [new(Subject, subject), new(LinkedAt, at)])
    {
        Filters =
        [
            new(UserName, SqlFilterOperator.Equal, identity.UserName),
            new(MethodId, SqlFilterOperator.Equal, identity.MethodId),
            new(Subject, SqlFilterOperator.IsNull),
        ],
        ExpectedRowCount = 1,
    };

    /// <summary>The command that records what a provider calls a user now, who is known to it by an ID.</summary>
    public static UpdateRowsCommand Rename(UserIdentity identity, string nameAtProvider) => new(
        Identities, [new(NameAtProvider, nameAtProvider)])
    {
        Filters =
        [
            new(UserName, SqlFilterOperator.Equal, identity.UserName),
            new(MethodId, SqlFilterOperator.Equal, identity.MethodId),
        ],
    };

    /// <summary>The command that forgets who a user is to any provider, when that is recorded.</summary>
    public static DeleteRowsCommand ForgetIdentitiesOf(string userName) => new(Identities) { Filters = IdentityOf(userName) };

    /// <summary>Who a user is to a provider, as a row of the table records it.</summary>
    public static UserIdentity ToIdentity(RegistryRow row) => new(
        row.Text(UserName),
        row.Text(MethodId),
        row.Text(NameAtProvider),
        (string?)row[Subject],
        (DateTimeOffset?)row[LinkedAt],
        (DateTimeOffset)row[CreatedAt]!,
        (string?)row[CreatedBy]);

    // Rules.

    /// <summary>The name of the rule that says whom a password is taken from.</summary>
    public const string PasswordsAreFor = "passwords_are_for";

    /// <summary>The filter that finds one rule.</summary>
    public static SqlFilter[] RuleIs(string name) => [new(Name, SqlFilterOperator.Equal, name)];

    /// <summary>The command that sets a rule, in place of what it was set to when it was set.</summary>
    public static UpsertRowsCommand Set(string name, string value, DateTimeOffset at, string? by) => new(
        Rules, [Name, Value, ChangedAt, ChangedBy], [[name, value, at, by]]);

    /// <summary>What a row of the table sets its rule to.</summary>
    public static string ToRuleValue(RegistryRow row) => row.Text(Value);

    // Tokens.

    /// <summary>
    /// The order tokens are listed in: by user, and the ones of a user as they were made. Two
    /// that were made at the same moment are in the order of their labels, of which a user has
    /// each once.
    /// </summary>
    public static SqlSort[] ByUserAndAge { get; } = [new(UserName), new(CreatedAt), new(Label)];

    /// <summary>The filter that finds the token of one hash.</summary>
    public static SqlFilter[] TokenIs(string tokenHash) => [new(TokenHash, SqlFilterOperator.Equal, tokenHash)];

    /// <summary>The filter that finds the tokens of one user.</summary>
    public static SqlFilter[] TokensOf(string userName) => [new(UserName, SqlFilterOperator.Equal, userName)];

    /// <summary>The command that keeps a token that was made, under its hash.</summary>
    public static InsertRowsCommand Add(string tokenHash, UserToken token) => new(
        Tokens,
        [TokenHash, Id, UserName, Label, CreatedAt, CreatedBy, ExpiresAt, LastUsedAt],
        [[tokenHash, token.Id, token.UserName, token.Label, token.CreatedAt, token.CreatedBy, token.ExpiresAt, token.LastUsedAt]]);

    /// <summary>The command that records that a token was used. It does nothing to one that was taken away.</summary>
    public static UpdateRowsCommand Used(string tokenHash, DateTimeOffset at) => new(Tokens, [new(LastUsedAt, at)])
    {
        Filters = TokenIs(tokenHash),
    };

    /// <summary>The command that takes one token of a user away. It fails when the user has none of that ID.</summary>
    public static DeleteRowsCommand Revoke(string userName, Guid id) => new(Tokens)
    {
        Filters = [.. TokensOf(userName), new(Id, SqlFilterOperator.Equal, id)],
        ExpectedRowCount = 1,
    };

    /// <summary>The command that takes every token of a user away, when they have any.</summary>
    public static DeleteRowsCommand RevokeAllOf(string userName) => new(Tokens) { Filters = TokensOf(userName) };

    /// <summary>The token a row of the table records. Its hash stays where it is.</summary>
    public static UserToken ToToken(RegistryRow row) => new(
        (Guid)row[Id]!,
        row.Text(UserName),
        row.Text(Label),
        (DateTimeOffset)row[CreatedAt]!,
        (string?)row[CreatedBy],
        (DateTimeOffset)row[ExpiresAt]!,
        (DateTimeOffset?)row[LastUsedAt]);
}

/// <summary>What is kept of a user's password: its hash, and how signing in with it has gone.</summary>
/// <param name="UserName">The user whose password it is.</param>
/// <param name="Hash">The password's <see cref="PasswordHash"/>.</param>
/// <param name="MustChange">Whether the user has to give themselves another password before doing anything else, as after someone else chose this one.</param>
/// <param name="FailedAttempts">How many times in a row a wrong password was given for the user.</param>
/// <param name="LockedUntil">Until when no password is taken for the user, after too many wrong ones. Null when one is.</param>
/// <param name="ChangedAt">When the password became what it is.</param>
internal sealed record KeptPassword(
    string UserName, string Hash, bool MustChange, int FailedAttempts, DateTimeOffset? LockedUntil, DateTimeOffset ChangedAt);
