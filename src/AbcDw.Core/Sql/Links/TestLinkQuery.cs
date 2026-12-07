namespace AbcDw;

/// <summary>
/// Reaches through a link to the other server and reports what it found. Nothing is changed,
/// in this database or on the other server.
/// </summary>
/// <param name="Name">The link's name.</param>
/// <remarks>
/// A server that cannot be reached is not an error: the answer says so, with the reason. The
/// query gives up on a server that does not answer within <see cref="SqlLinkTest.TimeoutSeconds"/>
/// seconds. It fails with <see cref="InvalidOperationException"/> when there is no link of
/// that name. Run through an <see cref="ISqlBatch"/>, it tries a link the batch has made and
/// not yet kept, and the batch goes on whatever the answer.
/// </remarks>
public sealed record TestLinkQuery(string Name) : ISqlQuery<SqlLinkTest>;

/// <summary>What reaching through a link found.</summary>
/// <param name="Version">
/// The other server's version in its own words, or null when it was not reached.
/// </param>
/// <param name="Databases">
/// The names of the databases on the other server that take connections, in order. Empty
/// when the server was not reached.
/// </param>
/// <param name="Error">
/// Why the other server was not reached, in the words of the database, or null when it was.
/// It never holds the password.
/// </param>
public sealed record SqlLinkTest(string? Version, IReadOnlyList<string> Databases, string? Error)
{
    /// <summary>How long the other server is given to answer, in seconds.</summary>
    public const int TimeoutSeconds = 10;

    /// <summary>True when the other server answered.</summary>
    public bool Reached => Error is null;
}
