namespace AbcDw;

/// <summary>
/// Tells, for every kind of link the model knows, whether this database can make links of
/// that kind. The answer has one entry for each <see cref="SqlLinkKind"/>, in the order of
/// the kinds.
/// </summary>
/// <remarks>
/// What a database can link to depends on its engine, on what is installed in it, and on
/// what its login is allowed to do. So the answer is read from the database each time.
/// </remarks>
public sealed record GetLinkKindsQuery : ISqlQuery<IReadOnlyList<SqlLinkKindState>>;

/// <summary>Whether a database can make links of a kind.</summary>
/// <param name="Kind">The kind of link.</param>
/// <param name="Availability">Whether links of the kind can be made.</param>
/// <param name="Reason">
/// Why links of the kind cannot be made as things are, and what would change that, in a
/// sentence or two. Null when they can be made.
/// </param>
public sealed record SqlLinkKindState(SqlLinkKind Kind, SqlLinkAvailability Availability, string? Reason);

/// <summary>Whether a database can make links of a kind.</summary>
public enum SqlLinkAvailability
{
    /// <summary>Links of the kind can be made.</summary>
    Available,

    /// <summary>
    /// Something is missing that <see cref="EnableLinkKindCommand"/> can install with the
    /// login the database is reached with.
    /// </summary>
    CanBeEnabled,

    /// <summary>
    /// Links of the kind cannot be made, and nothing this login may do changes that.
    /// </summary>
    NotAvailable,
}
