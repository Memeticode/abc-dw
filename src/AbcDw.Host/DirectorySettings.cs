namespace AbcDw.Host;

/// <summary>
/// What the host says of the directories it reads data from: which folders are its own, and
/// never read, and the limit a deployment can set on the rest.
/// </summary>
/// <remarks>
/// <para>
/// Which directories are read is decided on the page, where an administrator makes a
/// connection to each. The host keeps its own folders out of that, whatever is asked for: the
/// folder it runs from, with its settings files, the folder it is given secrets in, and the
/// folders of the files that hold a key, which are the key its secrets are kept with and the
/// certificate it serves HTTPS with.
/// </para>
/// <para>
/// The setting <see cref="AllowedDirectories.Setting"/> limits the rest, for a deployment that
/// wants whoever runs the host to have that say: a list of paths, which in the host's
/// environment are the variables <c>AbcDw__Directories__Allowed__0</c>,
/// <c>AbcDw__Directories__Allowed__1</c>, and so on. With it, a connection can be made to one
/// of the listed directories or to a directory under one, and to nothing else. Left out, there
/// is no limit. A path in it that is not a whole one is taken from the folder the host runs
/// from.
/// </para>
/// </remarks>
internal static class DirectorySettings
{
    /// <summary>The settings that name a file which holds a key, whose folder is one of the host's own.</summary>
    private static readonly string[] KeyFileSettings =
    [
        SecretStoreSettings.KeyFileSetting,
        "Kestrel:Certificates:Default:Path",
        "Kestrel:Certificates:Default:KeyPath",
    ];

    /// <summary>Reads the limit, and gathers the host's own folders.</summary>
    /// <param name="configuration">The host's settings.</param>
    /// <param name="environment">Where the host runs.</param>
    /// <param name="secrets">What the host is given for its secrets, for the folder they are given in.</param>
    public static AllowedDirectories Read(
        IConfiguration configuration, IHostEnvironment environment, SecretStoreSettings secrets)
    {
        var limit = (configuration.GetSection(AllowedDirectories.Setting).Get<string[]>() ?? [])
            .Where(directory => !string.IsNullOrWhiteSpace(directory))
            .Select(directory => Path.GetFullPath(directory, environment.ContentRootPath));

        string?[] own =
        [
            AppContext.BaseDirectory,
            environment.ContentRootPath,
            secrets.Provided.Directory,
            .. KeyFileSettings.SelectMany(setting => FoldersOf(configuration[setting], environment)),
        ];

        return new AllowedDirectories(
            limit, own.Where(folder => !string.IsNullOrWhiteSpace(folder)).Select(folder => Path.GetFullPath(folder!)));
    }

    /// <summary>
    /// The folder a file is in, or nothing when no file is named. A path that is not a whole
    /// one is taken both from the folder the host was started in and from the one it runs
    /// from, since the settings differ in which of the two they mean.
    /// </summary>
    private static IEnumerable<string?> FoldersOf(string? file, IHostEnvironment environment) =>
        string.IsNullOrWhiteSpace(file)
            ? []
            :
            [
                Path.GetDirectoryName(Path.GetFullPath(file)),
                Path.GetDirectoryName(Path.GetFullPath(file, environment.ContentRootPath)),
            ];
}
