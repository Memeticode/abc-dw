namespace AbcDw;

/// <summary>
/// The tables that record who may sign in to the deployment, in the <see cref="Schema"/>
/// schema: the users with the role of each, the hash of the password a user signs in with,
/// and the sessions of those who are signed in. And how a row of each is written and read.
/// </summary>
/// <remarks>
/// <para>
/// The tables are AbcDw's own. They are created when the database is set up, as
/// <see cref="AbcDwDatabase"/> describes, and never on the way to changing what they hold.
/// </para>
/// <para>
/// Nothing here can be signed in with as it is kept. A password is here as its
/// <see cref="PasswordHash"/>, and a session as the hash of the token the browser holds, so
/// someone who reads these tables has neither.
/// </para>
/// </remarks>
internal static class AccessRegistry
{
    public const string Schema = "access_registry";

    public static readonly SqlObjectName Users = new(Schema, "user_account");
    public static readonly SqlObjectName Passwords = new(Schema, "user_password");
    public static readonly SqlObjectName Sessions = new(Schema, "user_session");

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

    /// <summary>The longest name of a role that is kept, which leaves room for roles to come.</summary>
    private const int MaxRoleLength = 20;

    /// <summary>The length of the hash of a session's token: SHA-256, as hexadecimal.</summary>
    private const int TokenHashLength = 64;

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
