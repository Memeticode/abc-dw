namespace AbcDw;

/// <summary>
/// The tables that record what the deployment itself is set to, in the <see cref="Schema"/>
/// schema: every revision of its environment, every change to its environment variables, and
/// the secrets it keeps, each as its key sealed it. And how a row of each is written and read.
/// </summary>
/// <remarks>
/// The tables are AbcDw's own. They are created when the database is set up, as
/// <see cref="AbcDwDatabase"/> describes, and never on the way to changing what they hold.
/// </remarks>
internal static class DeploymentRegistry
{
    public const string Schema = "deployment_registry";

    public static readonly SqlObjectName Environments = new(Schema, "environment");
    public static readonly SqlObjectName Secrets = new(Schema, "secret");
    public static readonly SqlObjectName Variables = new(Schema, "environment_variable");

    private static readonly SqlColumnName Revision = new("revision");
    private static readonly SqlColumnName Name = new("name");
    private static readonly SqlColumnName Tag = new("tag");
    private static readonly SqlColumnName Color = new("color");
    private static readonly SqlColumnName ShowsTag = new("shows_tag");
    private static readonly SqlColumnName ChangedAt = new("changed_at");
    private static readonly SqlColumnName ChangedBy = new("changed_by");
    private static readonly SqlColumnName Comment = new("comment");
    private static readonly SqlColumnName SealedValue = new("sealed_value");
    private static readonly SqlColumnName KeyId = new("key_id");
    private static readonly SqlColumnName Description = new("description");
    private static readonly SqlColumnName Kind = new("kind");
    private static readonly SqlColumnName Value = new("value");
    private static readonly SqlColumnName IsRemoved = new("is_removed");

    /// <summary>The longest name of a colour that is kept, which leaves room for colours to come.</summary>
    private const int MaxColorLength = 20;

    /// <summary>The tables, each after the ones its foreign keys refer to.</summary>
    public static IReadOnlyList<SqlTable> Tables { get; } =
    [
        // What the deployment said of itself after each time that was changed. What it says
        // now is its latest row.
        new SqlTable
        {
            Name = Environments,
            Columns =
            [
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Name, DeploymentEnvironment.MaxNameLength, isNullable: true),
                Text(Tag, DeploymentEnvironment.MaxTagLength, isNullable: true),
                Text(Color, MaxColorLength, isNullable: true),
                new SqlColumn { Name = ShowsTag, DataKind = SqlDataKind.Boolean, IsNullable = false },
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [Revision],
        },

        // The secrets the deployment keeps. A secret is here as its key sealed it and in no
        // other form: the key is not in the database. Only what a secret is now is kept, and
        // nothing of what it was before it was given another value.
        new SqlTable
        {
            Name = Secrets,
            Columns =
            [
                Text(Name, SecretRules.MaxNameLength),
                new SqlColumn { Name = SealedValue, DataKind = SqlDataKind.Binary, IsNullable = false },
                Text(KeyId, 16),
                Text(Description, DescriptionRules.MaxLength, isNullable: true),
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [Name],
        },

        // What each environment variable was given each time it was changed, and that it was
        // removed when it was. What a variable is now is its latest row, and a variable whose
        // latest row says it was removed is none. The value is kept as it is written, which
        // is the one way a value of its kind is written.
        new SqlTable
        {
            Name = Variables,
            Columns =
            [
                Text(Name, EnvironmentVariable.MaxNameLength),
                new SqlColumn { Name = Revision, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Kind, 20, isNullable: true),
                Text(Value, EnvironmentVariable.MaxValueLength, isNullable: true),
                Text(Description, DescriptionRules.MaxLength, isNullable: true),
                new SqlColumn { Name = IsRemoved, DataKind = SqlDataKind.Boolean, IsNullable = false },
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [Name, Revision],
        },
    ];

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    /// <summary>
    /// The command that records a revision of the environment. It fails when there is a
    /// revision of that number already, which is what keeps two changes that are made at the
    /// same moment from both being recorded as the next.
    /// </summary>
    public static InsertRowsCommand Record(DeploymentEnvironmentRevision revision) => new(
        Environments,
        [Revision, Name, Tag, Color, ShowsTag, ChangedAt, ChangedBy, Comment],
        [[
            revision.Revision,
            revision.Environment.Name,
            revision.Environment.Tag,
            revision.Environment.Color?.ToString(),
            revision.Environment.ShowsTag,
            revision.ChangedAt,
            revision.ChangedBy,
            revision.Comment,
        ]]);

    /// <summary>
    /// The command that records a change to an environment variable. It fails when the variable
    /// has a change of that number already, which is what keeps two changes that are made at
    /// the same moment from both being recorded as the next.
    /// </summary>
    public static InsertRowsCommand Record(EnvironmentVariableChange change) => new(
        Variables,
        [Name, Revision, Kind, Value, Description, IsRemoved, ChangedAt, ChangedBy, Comment],
        [[
            change.Name,
            change.Revision,
            change.Variable?.Kind.ToString(),
            change.Variable?.Value,
            change.Variable?.Description,
            change.Variable is null,
            change.ChangedAt,
            change.ChangedBy,
            change.Comment,
        ]]);

    /// <summary>The filter that finds the changes to one environment variable.</summary>
    public static SqlFilter[] VariableIs(string name) => [new(Name, SqlFilterOperator.Equal, name)];

    /// <summary>
    /// The change a row of the table records. A kind that is not one this version knows, which
    /// a later one may have kept, is read as text: the value is there as it was written.
    /// </summary>
    public static EnvironmentVariableChange ToVariableChange(RegistryRow row)
    {
        var name = row.Text(Name);
        return new EnvironmentVariableChange(
            name,
            (int)row[Revision]!,
            (bool)row[IsRemoved]!
                ? null
                : new EnvironmentVariable
                {
                    Name = name,
                    Kind = Enum.TryParse<EnvironmentVariableKind>((string?)row[Kind], out var kind) && Enum.IsDefined(kind)
                        ? kind
                        : EnvironmentVariableKind.Text,
                    Value = (string?)row[Value] ?? "",
                    Description = (string?)row[Description],
                },
            (DateTimeOffset)row[ChangedAt]!,
            (string?)row[ChangedBy],
            (string?)row[Comment]);
    }

    /// <summary>
    /// The command that keeps a secret, in place of the one of its name when there is one.
    /// What it writes of the secret is what the key made of it.
    /// </summary>
    public static UpsertRowsCommand Keep(KeptSecret secret) => new(
        Secrets,
        [Name, SealedValue, KeyId, Description, ChangedAt, ChangedBy],
        [[
            secret.Name,
            secret.Sealed,
            secret.Info.KeyId,
            secret.Info.Description,
            secret.Info.ChangedAt,
            secret.Info.ChangedBy,
        ]]);

    /// <summary>The command that stops keeping a secret.</summary>
    public static DeleteRowsCommand Forget(string name) => new(Secrets) { Filters = SecretIs(name), ExpectedRowCount = 1 };

    /// <summary>The filter that finds one secret.</summary>
    public static SqlFilter[] SecretIs(string name) => [new(Name, SqlFilterOperator.Equal, name)];

    /// <summary>The secret a row of the table keeps: what is known of it, and what the key made of it.</summary>
    public static KeptSecret ToSecret(RegistryRow row) => new(
        new SecretInfo(
            row.Text(Name),
            SecretOrigin.Kept,
            (string?)row[Description],
            (DateTimeOffset)row[ChangedAt]!,
            (string?)row[ChangedBy],
            row.Text(KeyId)),
        (byte[])row[SealedValue]!);

    /// <summary>
    /// Checks that the database has one of the registry's tables, which setting it up creates.
    /// Each table is asked for by what needs it and nothing else, so that a database that was
    /// set up before a later table was kept goes on doing what it did.
    /// </summary>
    /// <exception cref="DatabaseNotSetUpException">The table is missing.</exception>
    public static Task RequireAsync(
        ISqlDbController sql, SqlObjectName table, SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(sql, [table], context, cancellationToken);

    /// <summary>The order the revisions are listed in: the latest first.</summary>
    public static SqlSort[] LatestFirst { get; } = [new(Revision, Descending: true)];

    /// <summary>
    /// The revision a row of the table records. A colour that is not one this version knows,
    /// which a later one may have kept, is read as none.
    /// </summary>
    public static DeploymentEnvironmentRevision ToRevision(RegistryRow row) => new(
        (int)row[Revision]!,
        new DeploymentEnvironment
        {
            Name = (string?)row[Name],
            Tag = (string?)row[Tag],
            Color = Enum.TryParse<DeploymentColor>((string?)row[Color], out var color) && Enum.IsDefined(color)
                ? color
                : null,
            ShowsTag = (bool)row[ShowsTag]!,
        },
        (DateTimeOffset)row[ChangedAt]!,
        (string?)row[ChangedBy],
        (string?)row[Comment]);
}
