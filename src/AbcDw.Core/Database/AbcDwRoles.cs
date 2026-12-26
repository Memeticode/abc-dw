namespace AbcDw;

/// <summary>
/// The roles AbcDw keeps in its database, which mirror the roles of its users: what a
/// consumer, an engineer, and an administrator may do there, each as a role that nobody
/// signs in as.
/// </summary>
/// <remarks>
/// <para>
/// Each role has the one before it, so an engineer may do what a consumer may, and an
/// administrator what an engineer may. The login AbcDw connects with has the administrator's.
/// </para>
/// <para>
/// <see cref="Consumer"/> reads the schemas of the data sources and of the warehouse. It is
/// what the login of a person or a tool that queries the warehouse is given, and the role
/// that what a person asks of the data through AbcDw is read as: such a read has its rights
/// and no others, whatever the login AbcDw connects with may do.
/// <see cref="Engineer"/> also changes the rows of the warehouse's tables, and is the role
/// that SQL written by AbcDw's users runs as: the views that hold such SQL belong to it, so
/// they read only what it may read, and they are read, and the tables loaded from them, with
/// its rights and no others. Neither role is given anything in the schemas that describe the
/// data or the deployment, so SQL that a user wrote reaches neither, whatever it calls.
/// </para>
/// <para>
/// <see cref="Administrator"/> is how the login AbcDw connects with has the engineer's role,
/// which it needs to make a view the engineer's and to run a statement as the engineer. It
/// owns nothing, and is not meant to: what AbcDw makes belongs to the login that makes it, or
/// to whom the engine gives what that login makes.
/// </para>
/// <para>
/// The roles are made when the database is set up, on an engine whose
/// <see cref="ISqlDialect.RunsAsRoles"/> is true.
/// </para>
/// </remarks>
public static class AbcDwRoles
{
    /// <summary>Reads the schemas of the data sources and of the warehouse.</summary>
    public const string Consumer = "abcdw_consumer";

    /// <summary>Also changes the rows of the warehouse's tables. SQL that users write runs as it.</summary>
    public const string Engineer = "abcdw_engineer";

    /// <summary>
    /// Has the engineer's role, and is given to the login AbcDw connects with, which through
    /// it may run SQL as the engineer. It owns nothing.
    /// </summary>
    public const string Administrator = "abcdw_administrator";

    /// <summary>The roles, the least first, each with what it may do in a sentence.</summary>
    public static IReadOnlyList<AbcDwRole> All { get; } =
    [
        new(
            Consumer,
            "Reads the schemas of the data sources and of the warehouse. For the logins of people and tools that query " +
            "the warehouse, and what a query of the semantic layer reads is read as it."),
        new(Engineer, "Also changes the rows of the warehouse's tables. The SQL of transformations and validations runs as it."),
        new(
            Administrator,
            "Has the engineer's role, and is given to the login AbcDw connects with: through it AbcDw may run the " +
            "SQL of transformations and validations as the engineer. It owns nothing."),
    ];

    /// <summary>The role SQL that users write is run as, and the routine it is run through.</summary>
    public static SqlRunAs UserSql { get; } =
        new(Engineer, new SqlObjectName(DataTransformationInternalDefinition.InputSchema, "up_run_as_engineer"));

    /// <summary>
    /// The role that what a person asks of the data is read as, and the routine it is read
    /// through. A read through it has what a consumer may read and nothing else.
    /// </summary>
    public static SqlRunAs ConsumerReads { get; } =
        new(Consumer, new SqlObjectName(DataTransformationInternalDefinition.InputSchema, "up_run_as_consumer"));

    /// <summary>Checks that the database has the roles, which setting it up creates.</summary>
    /// <exception cref="DatabaseNotSetUpException">The engine has such roles and the database lacks one.</exception>
    public static async Task RequireAsync(
        ISqlDbController sql, SqlContext? context = null, CancellationToken cancellationToken = default)
    {
        // The routine SQL is run through is the last thing setting the roles up makes, in each
        // database, so it tells that the roles are there and have what they are to have here.
        if (sql.Dialect.RunsAsRoles
            && !await sql.QueryAsync(new RunAsRoutineExistsQuery(UserSql), context, cancellationToken))
        {
            throw new DatabaseNotSetUpException($"role '{Engineer}'");
        }
    }
}

/// <summary>A role AbcDw keeps in its database.</summary>
/// <param name="Name">The role's name.</param>
/// <param name="May">What the role may do, in a sentence.</param>
public sealed record AbcDwRole(string Name, string May);
