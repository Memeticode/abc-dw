namespace AbcDw;

/// <summary>
/// A connection to a directory: a place in the file system of the host, or on a share the host
/// reaches, whose files hold data. It is made once, however many data sources are later read
/// from the directories under it.
/// </summary>
/// <remarks>
/// <para>
/// Where a <see cref="DataConnection"/> is how the database gets into another server, a
/// directory is read by the host itself: the database is told nothing of it, and there is no
/// login and no password. A connection is a record in the <c>data_source_registry</c> schema
/// and nothing else, managed by <see cref="DirectoryConnectionController"/>.
/// </para>
/// <para>
/// Making a connection is what lets a directory be read, so the connections are the list of
/// the directories AbcDw reads. The host's own folders can be none of them, and a deployment
/// can limit the rest, as <see cref="AllowedDirectories"/> describes.
/// </para>
/// <para>
/// A directory connection and a connection to a server never share an ID.
/// </para>
/// </remarks>
public sealed class DirectoryConnection
{
    /// <summary>The longest path a connection can name.</summary>
    public const int MaxPathLength = 1000;

    /// <summary>
    /// A stable ID. It is held to the rules of <see cref="DataConnection.Id"/>: at most
    /// <see cref="DataConnection.MaxIdLength"/> characters, starting with a lower-case letter or
    /// underscore, of lower-case ASCII letters, digits, and underscores only.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// The directory, as a whole path from the root of the host's file system or of a share,
    /// such as <c>/data/finance</c>, <c>D:\exports</c>, or <c>\\files01\finance</c>.
    /// </summary>
    public required string Path { get; init; }

    /// <summary>Checks that the connection can be made, as far as that can be told without looking at the file system.</summary>
    /// <exception cref="ArgumentException">
    /// The ID is not valid, or the path is empty, too long, or not a whole path.
    /// </exception>
    public void Check()
    {
        DataConnection.CheckId(Id);
        if (string.IsNullOrWhiteSpace(Path))
        {
            throw new ArgumentException($"Connection '{Id}' does not say which directory it goes to.");
        }

        if (Path.Length > MaxPathLength)
        {
            throw new ArgumentException(
                $"The path of connection '{Id}' has {Path.Length} characters. It can have at most {MaxPathLength}.");
        }

        if (!System.IO.Path.IsPathFullyQualified(Path))
        {
            throw new ArgumentException(
                $"Connection '{Id}' names the directory '{Path}', which is not a whole path. A path says where " +
                "the directory is from the root of the file system or of a share.");
        }
    }
}

/// <summary>What the directory of a connection looks like at the moment it was asked.</summary>
/// <param name="Error">Why the directory was not read, or null when it was.</param>
/// <param name="Directories">
/// The directories in it, each of which can be the directory of a data source, by name in
/// order. Empty when it was not read.
/// </param>
/// <param name="Files">How many files the directory itself holds. Zero when it was not read.</param>
public sealed record DirectoryConnectionState(string? Error, IReadOnlyList<string> Directories, int Files)
{
    /// <summary>True when the directory was read.</summary>
    public bool Reached => Error is null;
}
