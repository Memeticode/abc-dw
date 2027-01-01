using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Source;

public sealed class FileSourceTests
{
    private static FileSourceColumn Column(string name, string? header = null, int? position = null) =>
        new(new SqlColumn { Name = new(name), DataKind = SqlDataKind.String }, header, position);

    private static FileSource Dataset(
        string pattern = "orders_*.csv",
        bool hasHeader = true,
        char delimiter = ',',
        char? quote = '"',
        params FileSourceColumn[] columns) => new()
    {
        SourceId = "orders",
        Pattern = pattern,
        HasHeader = hasHeader,
        Delimiter = delimiter,
        Quote = quote,
        Columns = columns.Length > 0 ? columns : [Column("order_id", "Order ID"), Column("customer", "Customer")],
    };

    [Fact]
    public void DatasetHasTheColumnsOfItsFilesAndThenItsTwoOwn()
    {
        var dataset = Dataset().ToDataset(new DataSource { Id = "orders", DirectoryConnectionId = "share", Directory = "" });

        Assert.Equal(
            new[] { "order_id", "customer", "_source_file", "_loaded_at" },
            dataset.Columns.Select(column => column.Name.Name).ToArray());
        Assert.Equal(new SqlObjectName("ingest_orders", "orders"), dataset.BackingRelation);
        Assert.Equal(new SqlObjectName("source_orders", "orders"), dataset.Relation);
        Assert.All(dataset.Columns.TakeLast(2), column => Assert.False(column.IsNullable));
    }

    [Theory]
    [InlineData("orders_*.csv", "orders_01.csv", true)]
    [InlineData("orders_*.csv", "ORDERS_2026-12-01.CSV", true)]
    [InlineData("orders_*.csv", "orders.csv", false)]
    [InlineData("orders_*.csv", "old_orders_01.csv", false)]
    [InlineData("orders_??.csv", "orders_01.csv", true)]
    [InlineData("orders_??.csv", "orders_001.csv", false)]
    [InlineData("orders.csv", "orders.csv", true)]
    [InlineData("orders.csv", "orders.csv.bak", false)]
    public void PatternTakesTheFilesItNames(string pattern, string file, bool taken)
    {
        Assert.Equal(taken, Dataset(pattern).Takes(file));
    }

    [Fact]
    public void DatasetThatKeepsToTheRulesIsAccepted()
    {
        Dataset().Check();
        Dataset(hasHeader: false, columns: [Column("order_id", position: 1), Column("customer", position: 3)]).Check();
        Dataset(delimiter: '\t', quote: null).Check();
    }

    public static TheoryData<string, FileSource, string> Refused => new()
    {
        { "no pattern", Dataset(pattern: " "), "needs the name of its file" },
        { "a pattern that names a directory", Dataset(pattern: "2026/orders_*.csv"), "names no directory" },
        { "a pattern that leads out", Dataset(pattern: "..\\orders.csv"), "names no directory" },
        { "a delimiter that ends a line", Dataset(delimiter: '\n'), "a character that ends a line" },
        { "a quote that is the delimiter", Dataset(delimiter: ';', quote: ';'), "cannot be the same character" },
        {
            "a column named as one of its own",
            Dataset(columns: [Column("_SOURCE_FILE", "File")]),
            "Every data source of files has the columns _source_file and _loaded_at of its own."
        },
        {
            "a column listed twice",
            Dataset(columns: [Column("customer", "Customer"), Column("Customer", "Client")]),
            "lists column 'Customer' more than once"
        },
        {
            "a column of the files read twice",
            Dataset(columns: [Column("customer", "Customer"), Column("client", " Customer ")]),
            "reads the column 'Customer' of its files more than once"
        },
        { "a column without the name its files give it", Dataset(columns: [Column("customer")]), "needs the name the first line" },
        {
            "a column without its place where the files name none",
            Dataset(hasHeader: false, columns: [Column("customer", "Customer")]),
            "needs its place in a row"
        },
        {
            "a place before the first",
            Dataset(hasHeader: false, columns: [Column("customer", position: 0)]),
            "needs its place in a row"
        },
        {
            "a place read twice",
            Dataset(hasHeader: false, columns: [Column("customer", position: 2), Column("client", position: 2)]),
            "reads column 2 of its files more than once"
        },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void DatasetThatBreaksARuleIsRefusedWithTheRule(string scenario, FileSource dataset, string reason)
    {
        _ = scenario;

        var refusal = Assert.Throws<ArgumentException>(dataset.Check);

        Assert.Contains(reason, refusal.Message);
    }

    [Theory]
    [InlineData("Order ID", "order_id")]
    [InlineData("  Ordered On ", "ordered_on")]
    [InlineData("amount", "amount")]
    [InlineData("Amount (EUR)", "amount_eur")]
    [InlineData("2026 sales", "_2026_sales")]
    [InlineData("N\u00b0 de commande", "n_de_commande")]
    [InlineData("customer.name--first", "customer_name_first")]
    [InlineData("%", null)]
    [InlineData("", null)]
    public void ColumnIsNamedFromWhatTheFirstLineOfAFileCallsIt(string header, string? name)
    {
        Assert.Equal(name, FileSource.ColumnNameOf(header));
    }
}

public sealed class DirectorySourceTests
{
    [Theory]
    [InlineData("orders_01.csv", "archived", 1, "orders_01.archived.20270102-060012.csv")]
    [InlineData("orders_01.csv", "rejected", 1, "orders_01.rejected.20270102-060012.csv")]
    [InlineData("orders_01.csv", "archived", 2, "orders_01.archived.20270102-060012-2.csv")]
    [InlineData("orders.2026.tsv", "archived", 1, "orders.2026.archived.20270102-060012.tsv")]
    [InlineData("orders", "archived", 1, "orders.archived.20270102-060012")]
    [InlineData(".orders", "archived", 1, ".orders.archived.20270102-060012")]
    public void FileThatIsMovedIsNamedWithWhatBecameOfItAndWhenBeforeItsExtension(string name, string mark, int copy, string moved)
    {
        // The moment is said as it is in UTC, whatever offset it was given with.
        var at = new DateTimeOffset(2027, 1, 2, 8, 0, 12, 345, TimeSpan.FromHours(2));

        Assert.Equal(moved, FileSource.MovedName(name, mark, at, copy));
    }

    [Theory]
    [InlineData("")]
    [InlineData("exports/2026")]
    [InlineData("{env:stage}")]
    [InlineData("exports/{env:stage}")]
    [InlineData("exports/{env:stage}/in_{env:region}_files")]
    public void DirectoryIsWrittenAsAPathWhereAPartCanBeAVariable(string written)
    {
        AllowedDirectories.CheckWritten(written);
        new DataSource { Id = "orders", DirectoryConnectionId = "share", Directory = written }.Check();
    }

    [Theory]
    [InlineData("exports/{env stage}", "'{env stage}' is not a tag that can be read.")]
    [InlineData("exports/{env:Stage}", "'{env:Stage}' is not a tag that can be read.")]
    [InlineData("../{env:stage}", "'../{env:stage}' cannot be the directory of a data source.")]
    [InlineData("exports/{env:stage}/", "'exports/{env:stage}/' cannot be the directory of a data source.")]
    [InlineData("C:/{env:stage}", "'C:/{env:stage}' cannot be the directory of a data source.")]
    public void DirectoryThatIsNotWrittenAsOneIsRefusedAsItWasWritten(string written, string reason)
    {
        Assert.StartsWith(reason, Assert.Throws<ArgumentException>(() => AllowedDirectories.CheckWritten(written)).Message);
        Assert.Throws<ArgumentException>(
            () => new DataSource { Id = "orders", DirectoryConnectionId = "share", Directory = written }.Check());

        // What a path comes to with the values in place holds no tag, and is held to the rules as it stands.
        Assert.Throws<ArgumentException>(() => AllowedDirectories.CheckRelative("exports/{env:stage}"));
    }

    [Fact]
    public void FoldersAreDirectoriesOtherThanTheOneTheFilesArriveInAndOtherThanEachOther()
    {
        new FileSourceFolders().Check("exports");
        new FileSourceFolders("exports/archive", "exports/rejected").Check("exports");
        new FileSourceFolders("archive").Check("");
        new FileSourceFolders("", "rejected").Check("exports");
        new FileSourceFolders("archive/{env:stage}", "rejected/{env:stage}").Check("exports/{env:stage}");
        Assert.False(FileSourceFolders.None.Any);
        Assert.True(new FileSourceFolders(Rejected: "rejected").Any);

        Assert.StartsWith(
            "The archive folder is the directory the files arrive in.",
            Assert.Throws<ArgumentException>(() => new FileSourceFolders("Exports").Check("exports")).Message);
        Assert.StartsWith(
            "The rejected folder is the directory the files arrive in.",
            Assert.Throws<ArgumentException>(() => new FileSourceFolders("archive", "").Check("")).Message);
        Assert.StartsWith(
            "The archive folder and the rejected folder are the same directory.",
            Assert.Throws<ArgumentException>(() => new FileSourceFolders("moved", "Moved").Check("exports")).Message);
        Assert.Throws<ArgumentException>(() => new FileSourceFolders("../archive").Check("exports"));
        Assert.Throws<ArgumentException>(() => new FileSourceFolders(Rejected: "C:\\rejected").Check("exports"));
    }

    [Fact]
    public void SourceThatIsADirectoryIsOneAndHasASchemaForTheTablesOfItsFiles()
    {
        var source = new DataSource { Id = "exports", DirectoryConnectionId = "share", Directory = "finance/exports" };

        source.Check();

        Assert.Equal(DataSourceType.Directory, source.Type);
        Assert.Equal("ingest_exports", source.IngestSchema);
        Assert.True(DataSource.IsSourceSchema("ingest_exports"));
        Assert.Equal(DataSourceType.ExistingRelations, new DataSource { Id = "erp" }.Type);
    }

    [Fact]
    public void SourceIsADirectoryOrADatabaseAndSaysAllOfWhichItIs()
    {
        DataSource[] refused =
        [
            new() { Id = "exports", DirectoryConnectionId = "share" },
            new() { Id = "exports", Directory = "exports" },
            new() { Id = "exports", DirectoryConnectionId = "share", Directory = "", ConnectionId = "erp", Database = "erp" },
            new() { Id = "exports", DirectoryConnectionId = "Share", Directory = "" },
        ];

        Assert.All(refused, source => Assert.Throws<ArgumentException>(source.Check));
    }
}

public sealed class AllowedDirectoriesTests : IDisposable
{
    private readonly DirectoryInfo _allowed = Directory.CreateTempSubdirectory("abcdw-allowed-");

    public void Dispose() => _allowed.Delete(recursive: true);

    private AllowedDirectories Allowed => new([_allowed.FullName + Path.DirectorySeparatorChar]);

    private DirectoryConnection Connection(params string[] under) =>
        new() { Id = "share", Path = Path.Combine([_allowed.FullName, .. under]) };

    private static bool MakeJunction(string link, string target)
    {
        using var made = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
            {
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
        made!.WaitForExit();
        return made.ExitCode == 0;
    }

    [Fact]
    public void AllowedDirectoryAndWhatIsUnderItAreResolved()
    {
        Assert.Equal(_allowed.FullName, Allowed.Resolve(Connection()));
        Assert.Equal(Path.Combine(_allowed.FullName, "finance"), Allowed.Resolve(Connection("finance")));
        Assert.Equal(Path.Combine(_allowed.FullName, "finance"), Allowed.Resolve(Connection("finance", "x", "..")));
        Assert.Equal(_allowed.FullName, Allowed.Resolve(Connection(), ""));
        Assert.Equal(
            Path.Combine(_allowed.FullName, "finance", "exports", "2026"),
            Allowed.Resolve(Connection("finance"), "exports/2026"));
    }

    [Fact]
    public void DirectoryThatIsNotUnderAnAllowedOneIsRefused()
    {
        DirectoryConnection[] refused =
        [
            Connection(".."),
            new() { Id = "share", Path = _allowed.FullName + "-other" },
            new() { Id = "share", Path = Path.GetTempPath() },
        ];

        Assert.All(refused, connection => Assert.Throws<InvalidOperationException>(() => Allowed.Resolve(connection)));
    }

    [Fact]
    public void DirectoryOutsideTheLimitIsRefusedWithTheSettingNamed()
    {
        var refusal = Assert.Throws<InvalidOperationException>(
            () => Allowed.Resolve(new DirectoryConnection { Id = "share", Path = _allowed.FullName + "-other" }));

        Assert.Equal(
            $"The directory '{_allowed.FullName}-other' of connection 'share' is not one this deployment lets be read. " +
            "The host's setting AbcDw:Directories:Allowed limits connections to the directories it lists, and it is " +
            "none of them and under none of them.",
            refusal.Message);
    }

    [Fact]
    public void DeploymentThatSetsNoLimitLetsAnyDirectoryBeConnectedTo()
    {
        AllowedDirectories[] unlimited = [new(), new([]), new([" "])];

        Assert.All(unlimited, directories =>
        {
            Assert.Empty(directories.Limit);
            Assert.Equal(_allowed.FullName, directories.Resolve(Connection()));
            Assert.Equal(Path.Combine(_allowed.FullName, "finance"), directories.Resolve(Connection("finance")));
            Assert.Equal(
                Path.Combine(_allowed.FullName, "finance", "exports"), directories.Resolve(Connection("finance"), "exports"));
        });
        Assert.Equal([_allowed.FullName], Allowed.Limit);
        Assert.Throws<ArgumentException>(() => new AllowedDirectories(["data"]));
        Assert.Throws<ArgumentException>(() => new AllowedDirectories(hostFolders: ["host"]));
    }

    [Fact]
    public void HostsOwnFoldersAreNeverReadWithALimitOrWithout()
    {
        var host = Path.Combine(_allowed.FullName, "host");
        AllowedDirectories[] each = [new(hostFolders: [host]), new([_allowed.FullName], [host])];
        DirectoryConnection[] refused =
        [
            Connection("host"),
            Connection("host", "secrets"),
            Connection("data", "..", "host"),

            // A directory that holds a folder of the host has it as a directory a source could be.
            Connection(),
        ];

        Assert.All(each, directories =>
        {
            Assert.All(refused, connection =>
            {
                var refusal = Assert.Throws<InvalidOperationException>(() => directories.Resolve(connection));
                Assert.Equal(
                    $"The directory '{connection.Path}' of connection 'share' is not read: it is one of the host's own " +
                    "folders, is in one, or holds one. Those are the folder the host runs from and the folders its " +
                    "secrets and keys are kept in, and no connection goes to them.",
                    refusal.Message);
            });

            // A directory beside a folder of the host is read, also one whose name starts as the folder's does.
            Assert.Equal(Path.Combine(_allowed.FullName, "data"), directories.Resolve(Connection("data")));
            Assert.Equal(Path.Combine(_allowed.FullName, "hostess"), directories.Resolve(Connection("hostess")));
        });

        // The root of the file system holds every folder of the host.
        Assert.Throws<InvalidOperationException>(() => new AllowedDirectories(hostFolders: [host])
            .Resolve(new DirectoryConnection { Id = "share", Path = Path.GetPathRoot(_allowed.FullName)! }));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("exports/../..")]
    [InlineData("./exports")]
    [InlineData("exports//2026")]
    [InlineData("/etc")]
    [InlineData("exports/")]
    [InlineData("exports\\2026")]
    [InlineData("D:")]
    [InlineData(" exports")]
    public void PathOfASourceThatIsNotTheNamesOfDirectoriesOnTheWayIsRefused(string relative)
    {
        Assert.Throws<ArgumentException>(() => AllowedDirectories.CheckRelative(relative));
        Assert.Throws<ArgumentException>(() => Allowed.Resolve(Connection(), relative));
    }

    [Fact]
    public void FilesAndDirectoriesAreListedByNameAndAMissingDirectoryIsAFailureOfReading()
    {
        _allowed.CreateSubdirectory("b");
        _allowed.CreateSubdirectory("a");
        File.WriteAllText(Path.Combine(_allowed.FullName, "2.csv"), "x");
        File.WriteAllText(Path.Combine(_allowed.FullName, "1.csv"), "x");

        Assert.Equal(new[] { "1.csv", "2.csv" }, AllowedDirectories.FilesIn(_allowed.FullName).Select(file => file.Name).ToArray());
        Assert.Equal(new[] { "a", "b" }, AllowedDirectories.DirectoriesIn(_allowed.FullName));

        var missing = Path.Combine(_allowed.FullName, "missing");
        Assert.Equal(
            $"The directory {missing} is not there, as the host sees it.",
            Assert.ThrowsAny<IOException>(() => AllowedDirectories.FilesIn(missing)).Message);
        Assert.Equal(
            $"The directory {missing} is not there, as the host sees it.",
            Assert.ThrowsAny<IOException>(() => AllowedDirectories.DirectoriesIn(missing)).Message);

        var file = Path.Combine(_allowed.FullName, "1.csv");
        Assert.Equal($"{file} is a file, not a directory.", Assert.ThrowsAny<IOException>(() => AllowedDirectories.FilesIn(file)).Message);
    }

    [Fact]
    public void LinkIsNotFollowed()
    {
        var outside = Directory.CreateTempSubdirectory("abcdw-outside-");
        var link = Path.Combine(_allowed.FullName, "link");
        try
        {
            File.WriteAllText(Path.Combine(outside.FullName, "secret.txt"), "x");
            var filesToo = true;
            try
            {
                Directory.CreateSymbolicLink(link, outside.FullName);
                File.CreateSymbolicLink(Path.Combine(_allowed.FullName, "secret.txt"), Path.Combine(outside.FullName, "secret.txt"));
            }
            catch (Exception notAllowed) when (notAllowed is IOException or UnauthorizedAccessException)
            {
                // Windows lets everyone make a junction, which is a link from one directory to another.
                filesToo = false;
                if (!OperatingSystem.IsWindows() || !MakeJunction(link, outside.FullName))
                {
                    Assert.Skip("This machine does not let a link be made.");
                }
            }

            Assert.Throws<InvalidOperationException>(() => Allowed.Resolve(Connection("link")));
            Assert.Throws<InvalidOperationException>(() => Allowed.Resolve(Connection("link", "deeper")));
            Assert.Throws<InvalidOperationException>(() => Allowed.Resolve(Connection(), "link"));

            // With no limit a link is refused the same, wherever it is on the way.
            var refusal = Assert.Throws<InvalidOperationException>(() => new AllowedDirectories().Resolve(Connection("link", "deeper")));
            Assert.Equal(
                $"The directory {link} is a link to another place, and a link is not followed. A connection is made to the place itself.",
                refusal.Message);

            // A folder of the host that is reached through a link is kept by the place the link leads to as well.
            var kept = new AllowedDirectories(hostFolders: [Path.Combine(link, "keys")]);
            Assert.Throws<InvalidOperationException>(
                () => kept.Resolve(new DirectoryConnection { Id = "share", Path = Path.Combine(outside.FullName, "keys") }));
            Assert.Throws<InvalidOperationException>(
                () => kept.Resolve(new DirectoryConnection { Id = "share", Path = outside.FullName }));
            Assert.Empty(AllowedDirectories.DirectoriesIn(_allowed.FullName));
            if (filesToo)
            {
                Assert.Empty(AllowedDirectories.FilesIn(_allowed.FullName));
            }
        }
        finally
        {
            // The link goes first and by itself, so that nothing is removed through it.
            if (Directory.Exists(link))
            {
                Directory.Delete(link);
            }

            outside.Delete(recursive: true);
        }
    }
}

public sealed class DelimitedTextRowsTests
{
    [Fact]
    public void RowsAreReadOneAtATimeAsTheTextIsRead()
    {
        using var text = new StringReader("a;b\n1;\"x;\ny\"\n\n2;z");
        var problems = new List<DelimitedTextProblem>();

        var rows = DelimitedText.ReadRows(text, ';', '"', problems).ToArray();

        Assert.Equal(
            new string?[][] { ["a", "b"], ["1", "x;\ny"], ["2", "z"] }, rows.Select(row => row.Cells.ToArray()).ToArray());
        Assert.Equal(new[] { 1, 2, 5 }, rows.Select(row => row.Line).ToArray());
        Assert.Empty(problems);
    }

    [Fact]
    public void OnlyAsMuchOfTheTextIsReadAsTheRowsThatAreAskedFor()
    {
        using var text = new StringReader("a,b\n1,2\n3,4\n");

        var first = DelimitedText.ReadRows(text, ',', '"', []).First();

        Assert.Equal(new string?[] { "a", "b" }, first.Cells);
        Assert.Equal("1,2", text.ReadLine());
    }

    [Fact]
    public void ProblemIsSaidWithTheRowItIsFoundAtAndAQuoteThatIsNeverClosedEndsTheRows()
    {
        using var text = new StringReader("a,b\n1,\"x\"y\n2,\"never\n3,4\n");
        var problems = new List<DelimitedTextProblem>();
        var counts = new List<int>();

        var rows = new List<DelimitedTextRow>();
        foreach (var row in DelimitedText.ReadRows(text, ',', '"', problems))
        {
            rows.Add(row);
            counts.Add(problems.Count);
        }

        Assert.Equal(new[] { 0, 1 }, counts);
        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { 2, 3 }, problems.Select(problem => problem.Line).ToArray());
    }
}
