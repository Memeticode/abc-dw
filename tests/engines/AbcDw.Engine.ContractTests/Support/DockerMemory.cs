using System.Diagnostics;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The memory of the machine Docker runs in, where that is a virtual machine on Windows: a
/// run of the tests has it looked at before it starts its servers, and its caches freed when
/// too little of what is free is in large pieces.
/// </summary>
/// <remarks>
/// <para>
/// Every connection from Windows into a container is carried by a Hyper-V socket, and the
/// machine's kernel needs 512 KB of memory in one piece for each new one. After an hour or so
/// of tests that machine's memory is full of what it remembers of files, and what is free is
/// in small pieces. The kernel then refuses the socket, and the test that asked sees a
/// connection that was established and then closed by the other end: half a minute later
/// from a SQL Server, a minute and a half later from a PostgreSQL, and every test of a class
/// with it where the connection was to make the class its database. Measured on a whole run
/// of the SQL Server suite: nine tests failed that way, each at the second the kernel's log
/// has such a refusal, and the classes they were in passed whole once the caches were freed.
/// </para>
/// <para>
/// What is looked at and done is in <c>tests/free-docker-memory.sh</c>, which the browser
/// tests run as well. It is run in a container of an image the run is about to use anyway,
/// as root, with what Docker usually hides of the system or keeps from being written open to
/// it, which the kernel's settings are part of. That is less than a privileged container: it
/// has no right that another container is without. It says in one line what it found and
/// did, which is written to the run's output. Whatever goes wrong with it, the run goes on:
/// the step makes failures rarer, and is not something a test depends on.
/// </para>
/// </remarks>
public static class DockerMemory
{
    /// <summary>Where the script is, from the top of the repository.</summary>
    private static readonly string[] Script = ["tests", "free-docker-memory.sh"];

    /// <summary>
    /// How long the script is given before the run goes on without it. Freeing the caches of
    /// a machine that remembers millions of files took three quarters of a minute.
    /// </summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(3);

    /// <summary>
    /// Has the memory of Docker's machine looked at, and its caches freed where too little of
    /// its free memory is in pieces a new connection can use. It does nothing where the tests
    /// do not run on Windows.
    /// </summary>
    /// <param name="image">An image that Docker has, with a shell in it, to run the script in.</param>
    public static async Task MakeRoomForConnectionsAsync(string image)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            // The shell takes the script as it is written for it, whatever line ends Git gave the file here.
            var script = (await File.ReadAllTextAsync(Path.Combine([RepositoryDirectory(), .. Script]))).ReplaceLineEndings("\n");
            var docker = new ProcessStartInfo("docker")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            string[] arguments =
            [
                "run", "--rm", "--pull", "never", "--user", "0", "--security-opt", "systempaths=unconfined", "--entrypoint", "sh", image, "-c", script,
            ];
            foreach (var argument in arguments)
            {
                docker.ArgumentList.Add(argument);
            }

            using var process = Process.Start(docker)
                ?? throw new InvalidOperationException("Docker's command line did not start.");
            using var patience = new CancellationTokenSource(Patience);
            try
            {
                var said = process.StandardOutput.ReadToEndAsync(patience.Token);
                var refused = process.StandardError.ReadToEndAsync(patience.Token);
                await process.WaitForExitAsync(patience.Token);
                Console.WriteLine(process.ExitCode == 0 ? (await said).Trim() : LeftAsItIs(await refused));
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }

                Console.WriteLine(LeftAsItIs($"looking at it took longer than {Patience.TotalMinutes:0} minutes."));
            }
        }
        catch (Exception problem)
        {
            // No Docker command line on the path, no script where it is looked for, a machine that does not allow it.
            Console.WriteLine(LeftAsItIs(problem.Message));
        }
    }

    /// <summary>What is written when nothing was done, with the first line of why: Docker adds advice to what it refuses.</summary>
    private static string LeftAsItIs(string why) =>
        $"The memory of Docker's machine was left as it is: {why.Trim().ReplaceLineEndings("\n").Split('\n')[0]}";

    /// <summary>The top of the repository: the nearest folder above the tests as they were built that Git keeps.</summary>
    private static string RepositoryDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Path.Exists(Path.Combine(directory.FullName, ".git")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("The tests were not built inside the repository, so its script was not found.");
    }
}
