namespace AbcDw;

/// <summary>
/// Which directories of the host AbcDw may read data from, and the one place where a path that
/// someone gave is turned into a directory or a file of the host.
/// </summary>
/// <remarks>
/// <para>
/// Which directories are read is decided where the connections are made: an administrator makes
/// a <see cref="DirectoryConnection"/> to a directory, and that is what lets it be read. Two
/// things stand over that, and both are the host's to say as it starts.
/// </para>
/// <para>
/// The host's own folders are never read, whatever anyone asks for: the folder it runs from,
/// and the folders that hold what it is given of secrets, such as the key its secrets are kept
/// with. A connection goes to none of them, to no directory in one, and to no directory that
/// holds one, since a data source can be any directory under its connection's.
/// </para>
/// <para>
/// A deployment can limit the rest, in the host's setting <see cref="Setting"/>. With
/// directories listed there, a connection can be made to one of them or to a directory under
/// one, and to nothing else. With none listed there is no such limit.
/// </para>
/// <para>
/// A path is held to this each time it is used, and not only when a connection is made, so a
/// directory that a limit no longer takes in is no longer read. A link in the file system is
/// never followed: a directory that is one, or that is reached through one, is refused, and a
/// file that is one is passed over, since what a link leads to can be anywhere. Under a limit
/// the listed directory and the way to it are taken as they are, as whoever runs the host
/// wrote them.
/// </para>
/// </remarks>
public sealed class AllowedDirectories
{
    /// <summary>The host's setting that limits which directories can be connected to: one path for each entry.</summary>
    public const string Setting = "AbcDw:Directories:Allowed";

    /// <summary>The longest path a data source can have from its connection's directory.</summary>
    public const int MaxRelativeLength = 400;

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string[] _limit;
    private readonly string[] _hostFolders;

    /// <param name="limit">
    /// The directories connections are limited to, each as a whole path. Left out or empty,
    /// there is no limit.
    /// </param>
    /// <param name="hostFolders">The host's own folders, which are never read, each as a whole path.</param>
    /// <exception cref="ArgumentException">One of the paths is not a whole path.</exception>
    public AllowedDirectories(IEnumerable<string>? limit = null, IEnumerable<string>? hostFolders = null)
    {
        _limit = (limit ?? [])
            .Where(directory => !string.IsNullOrWhiteSpace(directory))
            .Select(directory => Path.IsPathFullyQualified(directory)
                ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory))
                : throw new ArgumentException(
                    $"The setting {Setting} lists '{directory}', which is not a whole path."))
            .ToArray();

        // A folder of the host that is reached through a link is the same folder by the path
        // the link leads to, and is kept from being read by either.
        _hostFolders = (hostFolders ?? [])
            .Where(folder => !string.IsNullOrWhiteSpace(folder))
            .Select(folder => Path.IsPathFullyQualified(folder)
                ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))
                : throw new ArgumentException($"'{folder}' is said to be a folder of the host, and is not a whole path."))
            .SelectMany(folder => new[] { folder, WithoutLinks(folder) })
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// The directories connections are limited to, each as a whole path. Empty when the
    /// deployment sets no limit.
    /// </summary>
    public IReadOnlyList<string> Limit => _limit;

    /// <summary>The directory a connection goes to, as the host knows it.</summary>
    /// <exception cref="InvalidOperationException">
    /// The directory is one of the host's own folders, is in one, or holds one; or the
    /// deployment limits connections and not to this directory; or the directory is a link or
    /// is reached through one.
    /// </exception>
    public string Resolve(DirectoryConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(connection.Path));
        if (_hostFolders.Any(folder => IsUnder(directory, folder) || IsUnder(folder, directory)))
        {
            throw new InvalidOperationException(
                $"The directory '{connection.Path}' of connection '{connection.Id}' is not read: it is one of the " +
                "host's own folders, is in one, or holds one. Those are the folder the host runs from and the " +
                "folders its secrets and keys are kept in, and no connection goes to them.");
        }

        if (_limit.Length == 0)
        {
            RefuseLinks(Path.GetPathRoot(directory) ?? directory, directory);
            return directory;
        }

        var root = _limit.FirstOrDefault(allowed => IsUnder(directory, allowed))
            ?? throw new InvalidOperationException(
                $"The directory '{connection.Path}' of connection '{connection.Id}' is not one this deployment lets be " +
                $"read. The host's setting {Setting} limits connections to the directories it lists, and it is none " +
                "of them and under none of them.");
        RefuseLinks(root, directory);
        return directory;
    }

    /// <summary>The directory of a data source, under the directory of its connection, as the host knows it.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="relative">The path from the connection's directory, as <see cref="DataSource.Directory"/> has it.</param>
    /// <exception cref="ArgumentException">The path breaks a rule of <see cref="CheckRelative"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The connection's directory is refused, as <see cref="Resolve(DirectoryConnection)"/> refuses
    /// it, or the source's directory is a link or is reached through one.
    /// </exception>
    public string Resolve(DirectoryConnection connection, string relative)
    {
        CheckRelative(relative);
        var root = Resolve(connection);
        if (relative.Length == 0)
        {
            return root;
        }

        var directory = Path.GetFullPath(Path.Combine([root, .. relative.Split('/')]));
        RefuseLinks(root, directory);
        return directory;
    }

    /// <summary>
    /// Checks the path of a data source's directory from its connection's directory: nothing
    /// for the connection's directory itself, or the names of the directories on the way, with
    /// a <c>/</c> between them.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The path is too long, starts or ends with a <c>/</c>, or has a part that is empty, is
    /// <c>.</c> or <c>..</c>, or holds a character a directory's name cannot have here.
    /// </exception>
    public static void CheckRelative(string relative) => CheckRelative(relative, relative);

    /// <summary>
    /// Checks the path of a directory as it is written, where a part of it can be an
    /// environment variable, written <c>{env:name}</c>: each tag can be read, and what stands
    /// around the tags keeps to <see cref="CheckRelative(string)"/>. What the path comes to
    /// with the values in place is checked when it is used, since a value can change.
    /// </summary>
    /// <exception cref="ArgumentException">A tag cannot be read, or the path breaks a rule of <see cref="CheckRelative(string)"/>.</exception>
    public static void CheckWritten(string written)
    {
        ArgumentNullException.ThrowIfNull(written);
        _ = EnvironmentValues.NamesIn(written);
        CheckRelative(EnvironmentValues.InPlaceOfTags(written, "v"), written);
    }

    /// <summary>Checks a path, and says what is wrong with it of the path as it was written.</summary>
    private static void CheckRelative(string relative, string written)
    {
        ArgumentNullException.ThrowIfNull(relative);
        if (relative.Length == 0)
        {
            return;
        }

        if (Math.Max(relative.Length, written.Length) > MaxRelativeLength)
        {
            throw new ArgumentException(
                $"The directory '{written}' has {Math.Max(relative.Length, written.Length)} characters. It can have at most {MaxRelativeLength}.");
        }

        foreach (var part in relative.Split('/'))
        {
            if (part.Length == 0 || part is "." or ".." || part.Trim() != part || part.IndexOfAny(Forbidden) >= 0)
            {
                throw new ArgumentException(
                    $"'{written}' cannot be the directory of a data source. It is written from its connection's " +
                    "directory, as the names of the directories on the way with a / between them, such as " +
                    "exports/2026, and none of them is . or ..");
            }
        }
    }

    /// <summary>What no part of a source's path can hold: what ends a part on some system, or names a drive or a stream.</summary>
    private static readonly char[] Forbidden = ['\\', ':', '*', '?', '"', '<', '>', '|', '\0'];

    /// <summary>
    /// The files a directory holds itself, by name in order, without those that are links.
    /// </summary>
    /// <param name="directory">The directory, as <see cref="Resolve(DirectoryConnection, string)"/> gave it.</param>
    /// <exception cref="IOException">
    /// The directory is not there, or the account the host runs as may not read it, or reading
    /// it failed, each said as such.
    /// </exception>
    public static IReadOnlyList<FileInfo> FilesIn(string directory) =>
        Read(directory, () => new DirectoryInfo(directory)
            .EnumerateFiles()
            .Where(file => file.LinkTarget is null)
            .OrderBy(file => file.Name, StringComparer.Ordinal)
            .ToArray());

    /// <summary>The directories a directory holds itself, by name in order, without those that are links.</summary>
    /// <exception cref="IOException">As <see cref="FilesIn"/> has it.</exception>
    public static IReadOnlyList<string> DirectoriesIn(string directory) =>
        Read(directory, () => new DirectoryInfo(directory)
            .EnumerateDirectories()
            .Where(inner => inner.LinkTarget is null)
            .Select(inner => inner.Name)
            .Order(StringComparer.Ordinal)
            .ToArray());

    /// <summary>
    /// Reads what a directory holds, and says why in plain words when it cannot be read: it is
    /// not there, or the account the host runs as may not read it.
    /// </summary>
    private static T Read<T>(string directory, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (DirectoryNotFoundException missing)
        {
            throw new DirectoryNotFoundException(
                File.Exists(directory)
                    ? $"{directory} is a file, not a directory."
                    : $"The directory {directory} is not there, as the host sees it.",
                missing);
        }
        catch (Exception refused) when (refused is UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new IOException(
                $"The account the host runs as may not read the directory {directory}. Whoever runs the host " +
                "gives that account the right to read it.",
                refused);
        }
        catch (IOException failed) when (File.Exists(directory))
        {
            throw new IOException($"{directory} is a file, not a directory.", failed);
        }
    }

    private static bool IsUnder(string directory, string root) =>
        directory.Equals(root, PathComparison)
        || (directory.StartsWith(root, PathComparison)
            && (Path.EndsInDirectorySeparator(root) || IsSeparator(directory[root.Length])));

    private static bool IsSeparator(char character) =>
        character == Path.DirectorySeparatorChar || character == Path.AltDirectorySeparatorChar;

    /// <summary>
    /// Refuses a directory when it, or a directory on the way to it from another, is a link.
    /// </summary>
    /// <param name="root">Where the way starts: a directory the limit lists, or the root of the file system or the share.</param>
    /// <param name="directory">The directory, which is <paramref name="root"/> or under it.</param>
    private static void RefuseLinks(string root, string directory)
    {
        for (var at = directory; at.Length > root.Length; at = Path.GetDirectoryName(at) ?? root)
        {
            if (new DirectoryInfo(at).LinkTarget is not null)
            {
                throw new InvalidOperationException(
                    $"The directory {at} is a link to another place, and a link is not followed. A connection is " +
                    "made to the place itself.");
            }
        }
    }

    /// <summary>
    /// A folder's path with every link on the way to it followed. A part that is not there, or
    /// that cannot be looked at, is taken as it is written.
    /// </summary>
    private static string WithoutLinks(string folder)
    {
        var at = Path.GetPathRoot(folder) ?? "";
        foreach (var part in folder[at.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            at = Path.Combine(at, part);
            try
            {
                if (new DirectoryInfo(at).ResolveLinkTarget(returnFinalTarget: true) is { } target)
                {
                    at = target.FullName;
                }
            }
            catch (Exception unread) when (unread is IOException or UnauthorizedAccessException)
            {
            }
        }

        return Path.TrimEndingDirectorySeparator(at);
    }
}
