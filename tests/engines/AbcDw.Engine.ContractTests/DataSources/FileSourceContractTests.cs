using System.Text;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Data sources of files: making one, which is a record, a table, and a view, for the files of
/// a directory that a pattern takes, and loading the rows of the files into it, incrementally
/// and whole.
/// </summary>
public abstract class FileSourceContractTests(SqlEngineFixture engine) : SqlContractTests(engine), IDisposable
{
    private const string Header = "Order ID,Customer,Amount,Ordered On\n";

    /// <summary>The directory the deployment of a test lets be read, with nothing else in it.</summary>
    private readonly DirectoryInfo _allowed = Directory.CreateTempSubdirectory("abcdw-files-");

    public void Dispose()
    {
        _allowed.Delete(recursive: true);
        GC.SuppressFinalize(this);
    }

    private AllowedDirectories Allowed => new([_allowed.FullName]);

    private DataSourceController Sources => new(Controller);

    private DatabaseSourceController Databases => new(Controller);

    private FileSourceController Files => new(Controller, Allowed);

    /// <summary>
    /// A data source that is yet to be made, of files of the directory <c>exports</c> of a
    /// connection to the allowed directory, which is made here.
    /// </summary>
    private async Task<DataSource> NewSourceAsync(string name = "orders")
    {
        var connection = new DirectoryConnection { Id = Unique("share"), Path = _allowed.FullName };
        await new DirectoryConnectionController(Controller, Allowed).CreateAsync(connection);
        _allowed.CreateSubdirectory("exports");
        return new DataSource { Id = Unique(name), DirectoryConnectionId = connection.Id, Directory = "exports" };
    }

    /// <summary>Another data source that is yet to be made, of files of the same directory.</summary>
    private DataSource Beside(DataSource source, string name) =>
        new() { Id = Unique(name), DirectoryConnectionId = source.DirectoryConnectionId, Directory = source.Directory };

    private string PathOf(string file) => Path.Combine(_allowed.FullName, "exports", file);

    /// <summary>Writes a file of the source's directory, as written at a moment that differs for each minute given.</summary>
    private void Write(string file, string text, int minute = 0)
    {
        File.WriteAllText(PathOf(file), text, new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(PathOf(file), new DateTime(2026, 12, 1, 6, minute, 0, DateTimeKind.Utc));
    }

    private static FileSourceColumn Column(string name, SqlDataKind kind, string header, bool isNullable = true) =>
        new(new SqlColumn { Name = new(name), DataKind = kind, IsNullable = isNullable }, Header: header);

    private static FileSource Orders(
        DataSource source,
        string pattern = "orders_*.csv",
        char delimiter = ',',
        char? quote = '"') => new()
    {
        SourceId = source.Id,
        Pattern = pattern,
        Delimiter = delimiter,
        Quote = quote,
        Columns =
        [
            Column("order_id", SqlDataKind.Int64, "Order ID", isNullable: false),
            Column("customer", SqlDataKind.String, "Customer"),
            Column("amount", SqlDataKind.Decimal, "Amount"),
            Column("ordered_on", SqlDataKind.Date, "Ordered On"),
        ],
    };

    private async Task<DataSource> CreateOrdersAsync()
    {
        var source = await NewSourceAsync();
        await Files.CreateAsync(source, Orders(source));
        return source;
    }

    /// <summary>The rows of the orders, each as its ID, customer, amount, and file, in order of the IDs.</summary>
    private async Task<object?[][]> OrdersAsync(DataSource source) =>
        (await RowsAsync(new SqlObjectName(source.Schema, source.Id), "order_id", "customer", "amount", "_source_file"))
        .OrderBy(row => (long)row[0]!)
        .ToArray();

    private static object?[] Order(long id, string customer, decimal amount, string file) => [id, customer, amount, file];

    // Making

    [Fact]
    public async Task SourceOfFilesIsMadeWithItsOneTableWhichHasItsColumnsAndTwoOfItsOwnAndNoRowIsCopied()
    {
        var source = await NewSourceAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");

        await Files.CreateAsync(source, Orders(source));

        var dataset = (await Sources.GetDatasetAsync(source.Id, source.Id))!;
        Assert.Equal(new SqlObjectName($"ingest_{source.Id}", source.Id), dataset.BackingRelation);
        Assert.Equal(
            new[] { "order_id", "customer", "amount", "ordered_on", "_source_file", "_loaded_at" }, ColumnNames(dataset.Columns));
        Assert.Equal(
            new[]
            {
                SqlDataKind.Int64, SqlDataKind.String, SqlDataKind.Decimal, SqlDataKind.Date, SqlDataKind.String,
                SqlDataKind.DateTimeOffset,
            },
            DataKinds(dataset.Columns));

        // What the source is for is said of the source: its table has no description of its own.
        Assert.Null(dataset.Description);
        Assert.Equal(0, (await Sources.GetRowsAsync(dataset, 10)).TotalRowCount);
        Assert.Empty(await Sources.GetProblemsAsync(dataset));
        Assert.Null(await Sources.GetReadRefusalAsync(dataset));

        var file = Assert.Single(await Files.GetFilesAsync(source.Id));
        Assert.Equal(("orders_01.csv", DatasetFileState.New, (long?)null), (file.Name, file.State, file.Rows));
        Assert.Empty(await Files.GetLoadsAsync(source.Id));

        // The source and its table are one: the source is read as any other, with the table as its only dataset.
        var made = (await Sources.GetAsync(source.Id))!;
        Assert.Equal(
            (DataSourceType.Directory, source.DirectoryConnectionId, "exports"),
            (made.Type, made.DirectoryConnectionId, made.Directory));
        Assert.Equal(source.Id, Assert.Single(await Sources.ListDatasetsAsync(source.Id)).Id);
    }

    [Fact]
    public async Task HowTheFilesOfASourceAreReadIsReadBackAsItWasGiven()
    {
        var source = await NewSourceAsync();
        var given = Orders(source, delimiter: ';', quote: '\'');

        await Files.CreateAsync(source, given);

        var read = (await Files.GetAsync(source.Id))!;
        Assert.Equal(
            (given.SourceId, given.Pattern, given.Delimiter, given.Quote, given.HasHeader),
            (read.SourceId, read.Pattern, read.Delimiter, read.Quote, read.HasHeader));
        Assert.Equal(
            given.Columns.Select(column => (column.Column.Name.Name, column.Column.DataKind, column.Header, column.Position)),
            read.Columns.Select(column => (column.Column.Name.Name, column.Column.DataKind, column.Header, column.Position)));
        Assert.False(read.Columns[0].Column.IsNullable);
    }

    [Fact]
    public async Task SourceThatIsNotOfFilesHasNoFilesAndNoLoads()
    {
        var database = new DataSource { Id = Unique("erp") };
        await Databases.CreateAsync(database);

        Assert.Null(await Files.GetAsync(database.Id));
        Assert.Null(await Files.GetAsync(Unique("missing")));
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Files.LoadAsync(database.Id, DatasetLoadType.Incremental));
        Assert.Equal($"Data source '{database.Id}' is not a data source of files, so it has no files and no loads.", refusal.Message);
    }

    [Fact]
    public async Task SourceOfFilesIsMadeWholeAndHoldsNothingButItsOneTable()
    {
        var source = await NewSourceAsync();
        var database = new DataSource { Id = Unique("erp") };

        // Without which files it reads there is no source, and without a directory there are no files.
        var bare = await Assert.ThrowsAsync<InvalidOperationException>(() => Databases.CreateAsync(source));
        var noDirectory = await Assert.ThrowsAsync<ArgumentException>(() => Files.CreateAsync(database, Orders(database)));
        var otherId = await Assert.ThrowsAsync<ArgumentException>(
            () => Files.CreateAsync(source, new FileSource { SourceId = "other", Pattern = "*.csv", Columns = [] }));
        Assert.Equal(
            $"Data source '{source.Id}' names a directory, so it is a data source of files, which is made together " +
            "with which files it reads and how.",
            bare.Message);
        Assert.Equal(
            $"Data source '{database.Id}' names no connection to a directory, so there are no files for it to read.",
            noDirectory.Message);
        Assert.Equal(
            $"Which files data source '{source.Id}' reads is said for data source 'other'. The two are one source.",
            otherId.Message);
        Assert.Null(await Sources.GetAsync(source.Id));

        await Files.CreateAsync(source, Orders(source));

        // No table or view is registered under it, and its table is not removed from under it.
        var table = await Assert.ThrowsAsync<InvalidOperationException>(() => Databases.RegisterAsync(
            source.Id, "more", new SqlObjectName("warehouse", "orders"), [new("order_id")]));
        var removed = await Assert.ThrowsAsync<InvalidOperationException>(() => Databases.RemoveAsync(source.Id, source.Id));
        Assert.StartsWith($"Data source '{source.Id}' is a data source of files", table.Message);
        Assert.Equal(
            $"Dataset '{source.Id}' is the table of data source '{source.Id}', which is a data source of files and is " +
            "nothing without it. It goes when the data source is dropped.",
            removed.Message);
        Assert.NotNull(await Sources.GetDatasetAsync(source.Id, source.Id));
    }

    [Fact]
    public async Task DirectoryIsReadByAsManySourcesAsItHoldsKindsOfFileAndAFileByOne()
    {
        var source = await CreateOrdersAsync();
        Write("orders_01.csv", Header);
        Write("returns_01.csv", Header);

        // Another kind of file of the same directory is a source of its own.
        var returns = Beside(source, "returns");
        await Files.CreateAsync(returns, Orders(returns, pattern: "returns_*.csv"));

        var again = await Assert.ThrowsAsync<InvalidOperationException>(() => Files.CreateAsync(source, Orders(source)));
        var other = Beside(source, "other");
        var samePattern = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Files.CreateAsync(other, Orders(other, pattern: "ORDERS_*.csv")));
        var sameFile = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Files.CreateAsync(other, Orders(other, pattern: "*.csv")));

        Assert.Equal($"Data source '{source.Id}' already exists.", again.Message);
        Assert.Equal(
            $"The files ORDERS_*.csv of directory exports of connection '{source.DirectoryConnectionId}' are already " +
            $"read by data source '{source.Id}'.",
            samePattern.Message);
        Assert.Equal(
            $"Data source '{other.Id}' cannot be made because its pattern *.csv takes the file orders_01.csv, which " +
            $"data source '{source.Id}' reads already. A file is read by one data source.",
            sameFile.Message);
        Assert.Null(await Sources.GetAsync(other.Id));

        // The same pattern in another directory is another matter.
        _allowed.CreateSubdirectory("archive");
        var archived = new DataSource
        {
            Id = Unique("archived"), DirectoryConnectionId = source.DirectoryConnectionId, Directory = "archive",
        };
        await Files.CreateAsync(archived, Orders(archived));
        Assert.NotNull(await Files.GetAsync(archived.Id));
    }

    [Fact]
    public async Task FileThatLacksAColumnOfTheSourceKeepsItFromBeingMade()
    {
        var source = await NewSourceAsync();
        Write("orders_01.csv", "Order ID,Customer\n1,acme\n");

        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => Files.CreateAsync(source, Orders(source)));

        Assert.Equal(
            "File orders_01.csv has no column named 'Amount'. Its first line names: Order ID, Customer.", refusal.Message);
        Assert.Null(await Sources.GetAsync(source.Id));
    }

    [Fact]
    public async Task WhatADirectoryHoldsIsListedBeforeAnySourceReadsItWithTheSourceThatTakesEachFile()
    {
        var source = await NewSourceAsync();
        var connection = source.DirectoryConnectionId!;
        Write("orders_01.csv", Header);
        Write("returns.csv", "a,b\n");
        _allowed.CreateSubdirectory("exports/2026");
        _allowed.CreateSubdirectory("budgets");

        var before = await Files.ListFilesAsync(connection, "exports");
        await Files.CreateAsync(source, Orders(source));
        var after = await Files.ListFilesAsync(connection, "exports");

        Assert.Equal(
            new (string, string?)[] { ("orders_01.csv", null), ("returns.csv", null) },
            before.Select(file => (file.Name, file.SourceId)).ToArray());
        Assert.Equal(
            new (string, string?)[] { ("orders_01.csv", source.Id), ("returns.csv", null) },
            after.Select(file => (file.Name, file.SourceId)).ToArray());
        Assert.Equal(Header.Length, after[0].Size);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero), after[0].ModifiedAt);

        // The directories in it are where to look next, and a way out of the connection's directory is none.
        Assert.Equal(new[] { "budgets", "exports" }, await Files.ListDirectoriesAsync(connection, ""));
        Assert.Equal(new[] { "2026" }, await Files.ListDirectoriesAsync(connection, "exports"));
        Assert.Empty(await Files.ListFilesAsync(connection, ""));
        await Assert.ThrowsAsync<ArgumentException>(() => Files.ListFilesAsync(connection, "../exports"));
        await Assert.ThrowsAnyAsync<IOException>(() => Files.ListFilesAsync(connection, "missing"));
        var unknown = await Assert.ThrowsAsync<InvalidOperationException>(() => Files.ListFilesAsync(Unique("gone"), ""));
        Assert.EndsWith("does not exist.", unknown.Message);
    }

    [Fact]
    public async Task StartOfAFileIsShownWithWhatEachColumnCouldBeAndNothingIsKept()
    {
        var source = await NewSourceAsync();
        var connection = source.DirectoryConnectionId!;
        Write("stock.txt", "Code;Item Name;In Stock;Price;Counted At;Code\n0042;'Bolt; M8';true;1.50;2026-03-31T13:45:00;a\n0043;Nut;false;;;b\n");

        var whole = (await Files.PreviewAsync(connection, "exports", "stock.txt", quote: '\''))!;
        var first = (await Files.PreviewAsync(connection, "exports", "stock.txt", delimiter: ';', quote: '\'', limit: 1))!;
        var unnamed = (await Files.PreviewAsync(connection, "exports", "stock.txt", quote: '\'', hasHeader: false))!;

        Assert.Equal((';', true, false), (whole.Delimiter, whole.HasHeader, whole.HasMoreRows));
        Assert.Equal(
            new[] { "code", "item_name", "in_stock", "price", "counted_at", "code_2" },
            whole.Columns.Select(column => column.Name).ToArray());
        Assert.Equal(
            new[] { "Code", "Item Name", "In Stock", "Price", "Counted At", "Code" },
            whole.Columns.Select(column => column.Header).ToArray());
        Assert.Equal(
            new[]
            {
                SqlDataKind.String, SqlDataKind.String, SqlDataKind.Boolean, SqlDataKind.Decimal, SqlDataKind.DateTime,
                SqlDataKind.String,
            },
            whole.Columns.Select(column => column.DataKind).ToArray());
        Assert.Equal(new string?[] { "0043", "Nut", "false", null, null, "b" }, whole.Rows[1]);
        Assert.Equal("Bolt; M8", whole.Rows[0][1]);
        Assert.Empty(whole.Problems);

        Assert.Equal((1, true), (first.Rows.Count, first.HasMoreRows));
        Assert.Equal((3, "column_1", null), (unnamed.Rows.Count, unnamed.Columns[0].Name, unnamed.Columns[0].Header));
        Assert.Null(await Files.PreviewAsync(connection, "exports", "missing.txt"));
        Assert.Null(await Files.PreviewAsync(connection, "exports", "../stock.txt"));
        await Assert.ThrowsAsync<ArgumentException>(() => Files.PreviewAsync(connection, "exports", "stock.txt", limit: 0));
        Assert.Null(await Sources.GetAsync(source.Id));
    }

    [Fact]
    public async Task SourceOfFilesHasNoDatabaseBehindItToLookAtRegisterOrDrop()
    {
        var source = await CreateOrdersAsync();
        var dataset = (await Sources.GetDatasetAsync(source.Id, source.Id))!;
        var recorded = (await Sources.GetAsync(source.Id))!;

        // What is asked of a source that reads a database is refused, each time with the same reason.
        Func<Task>[] asked =
        [
            () => Databases.GetRegistrableRelationsAsync(recorded),
            () => Databases.GetRelationColumnsAsync(recorded, dataset.BackingRelation),
            () => Databases.GetRelationConstraintsAsync(recorded, dataset.BackingRelation),
            () => Databases.GetRelationIndexesAsync(recorded, dataset.BackingRelation),
            () => Databases.GetRelationRowsAsync(recorded, dataset.BackingRelation, 10),
            () => Databases.GetRelationCommentAsync(recorded, dataset.BackingRelation),
            () => Databases.GetDiagramAsync(recorded),
            () => Databases.GetStateAsync(source.Id),
            () => Databases.DropAsync(source.Id),
        ];
        foreach (var question in asked)
        {
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(question);
            Assert.StartsWith($"Data source '{source.Id}' is a data source of files", refusal.Message);
        }

        // What every source has is read of it as of any other: whether it is as it was made, and whether it can be reached.
        Assert.Empty(await Sources.GetProblemsAsync(dataset));
        Assert.True((await Files.GetStateAsync(source.Id)).Reached);
        Assert.NotNull(await Sources.GetAsync(source.Id));
    }

    [Fact]
    public async Task SourceWhoseDirectoryCannotBeReadSaysSoAndStillListsTheFilesItsLoadsCopied()
    {
        var source = await CreateOrdersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        File.Delete(PathOf("orders_01.csv"));
        Directory.Delete(Path.Combine(_allowed.FullName, "exports"));

        var state = await Files.GetStateAsync(source.Id);
        var copied = await Files.GetCopiedFilesAsync(source.Id);

        Assert.False(state.Reached);
        Assert.NotNull(state.Error);
        Assert.Equal(("orders_01.csv", DatasetFileState.Loaded, (long?)1), (copied[0].Name, copied[0].State, copied[0].Rows));
        await Assert.ThrowsAnyAsync<IOException>(() => Files.GetFilesAsync(source.Id));
    }

    // Loading

    [Fact]
    public async Task IncrementalLoadsCopyNewFilesAndReplaceChangedOnesAndAReloadLeavesWhatTheDirectoryHolds()
    {
        var source = await CreateOrdersAsync();

        // Monday: one file arrives.
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n2,globex,20,2026-01-03\n");
        var monday = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal(
            (1, DatasetLoadStatus.Succeeded, 1, 0, 2L, 0L),
            (monday.Number, monday.Status, monday.FilesLoaded, monday.FilesRemoved, monday.RowsAdded, monday.RowsRemoved));

        // Tuesday: another arrives, and only that one is read.
        Write("orders_02.csv", Header + "3,initech,30,2026-01-04\n", minute: 1);
        var tuesday = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal((2, 1, 1L, 0L), (tuesday.Number, tuesday.FilesLoaded, tuesday.RowsAdded, tuesday.RowsRemoved));

        // Wednesday: the second is written again, and its rows give way to what it holds now.
        Write("orders_02.csv", Header + "3,initech,35,2026-01-04\n4,hooli,40,2026-01-05\n", minute: 2);
        Assert.Equal(
            new[] { DatasetFileState.Loaded, DatasetFileState.Changed },
            (await Files.GetFilesAsync(source.Id)).Select(file => file.State).ToArray());
        var wednesday = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal((1, 2L, 1L), (wednesday.FilesLoaded, wednesday.RowsAdded, wednesday.RowsRemoved));
        Assert.Equal(
            new[]
            {
                Order(1, "acme", 10.5m, "orders_01.csv"), Order(2, "globex", 20m, "orders_01.csv"),
                Order(3, "initech", 35m, "orders_02.csv"), Order(4, "hooli", 40m, "orders_02.csv"),
            },
            await OrdersAsync(source));

        // Thursday: the first is gone from the directory, and an incremental load leaves its rows.
        File.Delete(PathOf("orders_01.csv"));
        var thursday = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal((0, 0, 0L, 0L), (thursday.FilesLoaded, thursday.FilesRemoved, thursday.RowsAdded, thursday.RowsRemoved));
        Assert.Equal(4, (await OrdersAsync(source)).Length);
        var files = await Files.GetFilesAsync(source.Id);
        Assert.Equal(
            new[]
            {
                ("orders_01.csv", DatasetFileState.Gone, (long?)2, (int?)1),
                ("orders_02.csv", DatasetFileState.Loaded, (long?)2, (int?)3),
            },
            files.Select(file => (file.Name, file.State, file.Rows, file.Load)).ToArray());

        // A reload leaves the dataset holding what the directory holds, and nothing else.
        var reload = await Files.LoadAsync(source.Id, DatasetLoadType.Reload);
        Assert.Equal(
            (5, DatasetLoadType.Reload, 1, 1, 2L, 4L),
            (reload.Number, reload.Type, reload.FilesLoaded, reload.FilesRemoved, reload.RowsAdded, reload.RowsRemoved));
        Assert.Equal(
            new[] { Order(3, "initech", 35m, "orders_02.csv"), Order(4, "hooli", 40m, "orders_02.csv") },
            await OrdersAsync(source));
        Assert.Equal(
            new[] { 5, 4, 3, 2, 1 },
            (await Files.GetLoadsAsync(source.Id)).Select(load => load.Number).ToArray());
    }

    [Fact]
    public async Task RowsSayWhichFileTheyCameFromAndWhenTheirLoadStarted()
    {
        var source = await CreateOrdersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        var first = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental, new SqlContext { User = "ana" });
        Write("orders_02.csv", Header + "2,globex,20,2026-01-03\n", minute: 1);
        var second = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);

        var rows = (await RowsAsync(new SqlObjectName(source.Schema, source.Id), "order_id", "_source_file", "_loaded_at"))
            .OrderBy(row => (long)row[0]!)
            .ToArray();

        Assert.Equal(new object?[] { 1L, "orders_01.csv", first.StartedAt }, rows[0]);
        Assert.Equal(new object?[] { 2L, "orders_02.csv", second.StartedAt }, rows[1]);
        Assert.True(second.StartedAt >= first.StartedAt);
        Assert.Equal("ana", (await Files.GetLoadsAsync(source.Id))[1].StartedBy);
        var copied = (await Files.GetFilesAsync(source.Id))[0];
        Assert.Equal(((long?)1, (DateTimeOffset?)first.StartedAt, (int?)1), (copied.Rows, copied.LoadedAt, copied.Load));
    }

    [Fact]
    public async Task ValuesAreReadAsTheyAreWrittenAndACellWithNothingInItHoldsNoValue()
    {
        var source = await NewSourceAsync();
        await Files.CreateAsync(source, new FileSource
        {
            SourceId = source.Id,
            Pattern = "events.csv",
            Columns =
            [
                Column("id", SqlDataKind.Int32, "id", isNullable: false),
                Column("note", SqlDataKind.String, "note"),
                Column("seen_at", SqlDataKind.DateTime, "seen at"),
                Column("is_open", SqlDataKind.Boolean, "open"),
                Column("price", SqlDataKind.Decimal, "price"),
            ],
        });
        Write(
            "events.csv",
            "id,note,seen at,open,price\n" +
            "1,\"said \"\"hello\"\", then\nleft\",2026-03-31T13:45:00,true,-12.50\n" +
            "2,,,,\n" +
            "3,\"\", 2026-03-31 ,false, 7 \n");

        var load = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);

        Assert.Null(load.Error);
        var rows = (await RowsAsync(new SqlObjectName(source.Schema, source.Id), "id", "note", "seen_at", "is_open", "price"))
            .OrderBy(row => (int)row[0]!)
            .ToArray();
        Assert.Equal(new object?[] { 1, "said \"hello\", then\nleft", new DateTime(2026, 3, 31, 13, 45, 0), true, -12.5m }, rows[0]);
        Assert.Equal(new object?[] { 2, null, null, null, null }, rows[1]);
        Assert.Equal(new object?[] { 3, "", new DateTime(2026, 3, 31), false, 7m }, rows[2]);
    }

    [Fact]
    public async Task ColumnIsFoundByItsNameInTheFirstLineWhereverItStandsAndOtherColumnsArePassedOver()
    {
        var source = await CreateOrdersAsync();
        Write("orders_01.csv", "Region;Amount;Ordered On;Customer;Order ID\nnorth;10.5;2026-01-02;acme;1\n".Replace(';', ','));

        var load = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);

        Assert.Null(load.Error);
        Assert.Equal(new[] { Order(1, "acme", 10.5m, "orders_01.csv") }, await OrdersAsync(source));
    }

    [Fact]
    public async Task FilesThatDoNotNameTheirColumnsAreReadByPlace()
    {
        var source = await NewSourceAsync();
        await Files.CreateAsync(source, new FileSource
        {
            SourceId = source.Id,
            Pattern = "orders.txt",
            Delimiter = '\t',
            HasHeader = false,
            Columns =
            [
                new(new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false }, Position: 1),
                new(new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal }, Position: 3),
                new(new SqlColumn { Name = new("customer"), DataKind = SqlDataKind.String }, Position: 2),
            ],
        });
        Write("orders.txt", "1\tacme\t10.5\tignored\n2\tglobex\t20\n");

        var load = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);

        Assert.Null(load.Error);
        Assert.Equal(
            new[] { Order(1, "acme", 10.5m, "orders.txt"), Order(2, "globex", 20m, "orders.txt") }, await OrdersAsync(source));
    }

    public static TheoryData<string, string, string> RefusedFiles => new()
    {
        {
            "text for a number",
            Header + "3,initech,30,2026-01-04\n4,hooli,forty,2026-01-05\n",
            "Line 3 of file orders_02.csv was refused. Column 'Amount': "
        },
        {
            "no value where one is needed",
            Header + ",initech,30,2026-01-04\n",
            "Line 2 of file orders_02.csv was refused. Column 'Order ID': Column 'order_id' does not allow null."
        },
        {
            "a date written another way",
            Header + "3,initech,30,04/01/2026\n",
            "Line 2 of file orders_02.csv was refused. Column 'Ordered On': "
        },
        {
            "a row with too few cells",
            Header + "3,initech,30,2026-01-04\n\n4,hooli\n",
            "Line 4 of file orders_02.csv was refused. It has 2 cells, and the first line of the file names 4 columns."
        },
        {
            "a row with too many cells",
            Header + "3,initech, inc.,30,2026-01-04\n",
            "Line 2 of file orders_02.csv was refused. It has 5 cells, and the first line of the file names 4 columns."
        },
        {
            "a quote that is never closed",
            Header + "3,\"initech,30,2026-01-04\n",
            "Line 2 of file orders_02.csv was refused. A cell that opens with a quote here is never closed"
        },
        {
            "a first line that lacks a column",
            "Order ID,Customer,Ordered On\n3,initech,2026-01-04\n",
            "File orders_02.csv has no column named 'Amount'. Its first line names: Order ID, Customer, Ordered On."
        },
    };

    [Theory]
    [MemberData(nameof(RefusedFiles))]
    public async Task OneFileThatIsRefusedFailsTheWholeLoadAndTheDatasetHoldsWhatItHeld(
        string scenario, string text, string reason)
    {
        _ = scenario;
        var source = await CreateOrdersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Write("orders_02.csv", text, minute: 1);
        Write("orders_03.csv", Header + "9,umbrella,90,2026-01-09\n", minute: 1);

        var failed = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);

        Assert.Equal(
            (2, DatasetLoadStatus.Failed, 0, 0L, 0L),
            (failed.Number, failed.Status, failed.FilesLoaded, failed.RowsAdded, failed.RowsRemoved));
        Assert.StartsWith(reason, failed.Error);
        Assert.Equal(new[] { Order(1, "acme", 10.5m, "orders_01.csv") }, await OrdersAsync(source));
        Assert.Equal(
            new[] { DatasetFileState.Loaded, DatasetFileState.New, DatasetFileState.New },
            (await Files.GetFilesAsync(source.Id)).Select(file => file.State).ToArray());
        Assert.Equal(failed, (await Files.GetLoadsAsync(source.Id))[0]);

        // Once the file is put right, the next load copies it and the file that waited behind it.
        Write("orders_02.csv", Header + "3,initech,30,2026-01-04\n", minute: 2);
        var next = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal((3, DatasetLoadStatus.Succeeded, 2, 2L), (next.Number, next.Status, next.FilesLoaded, next.RowsAdded));
        Assert.Equal(3, (await OrdersAsync(source)).Length);
    }

    [Fact]
    public async Task FileThatIsNotTextInUtf8IsRefused()
    {
        var source = await CreateOrdersAsync();
        File.WriteAllBytes(PathOf("orders_01.csv"), Encoding.Latin1.GetBytes(Header + "1,caf\u00e9,10.5,2026-01-02\n"));

        var failed = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);

        Assert.Equal(DatasetLoadStatus.Failed, failed.Status);
        Assert.Equal("File orders_01.csv is not written in UTF-8, which is how the text of a file is read.", failed.Error);
        Assert.Empty(await OrdersAsync(source));
    }

    [Fact]
    public async Task FileWithAMarkOfItsEncodingAndAFileWithNothingInItAreRead()
    {
        var source = await CreateOrdersAsync();
        File.WriteAllText(PathOf("orders_01.csv"), Header + "1,caf\u00e9,10.5,2026-01-02\n", new UTF8Encoding(true));
        File.WriteAllText(PathOf("orders_02.csv"), Header + "2,\u6771\u4eac,20,2026-01-03\n", Encoding.Unicode);
        File.WriteAllText(PathOf("orders_03.csv"), "");

        var load = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);

        Assert.Null(load.Error);
        Assert.Equal((3, 2L), (load.FilesLoaded, load.RowsAdded));
        Assert.Equal(
            new[] { Order(1, "caf\u00e9", 10.5m, "orders_01.csv"), Order(2, "\u6771\u4eac", 20m, "orders_02.csv") },
            await OrdersAsync(source));
    }

    [Fact]
    public async Task LoadFromADirectoryThatCannotBeReadFailsAndIsRecorded()
    {
        var source = await CreateOrdersAsync();
        Directory.Delete(Path.Combine(_allowed.FullName, "exports"));

        var failed = await Files.LoadAsync(source.Id, DatasetLoadType.Reload);

        Assert.Equal((1, DatasetLoadStatus.Failed), (failed.Number, failed.Status));
        Assert.NotNull(failed.Error);
        Assert.Equal(failed, Assert.Single(await Files.GetLoadsAsync(source.Id)));
    }

    [Fact]
    public async Task LoadFromADirectoryTheDeploymentNoLongerAllowsFails()
    {
        var source = await CreateOrdersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");

        var failed = await new FileSourceController(Controller, new AllowedDirectories([_allowed.FullName + "-other"]))
            .LoadAsync(source.Id, DatasetLoadType.Incremental);

        Assert.Equal(DatasetLoadStatus.Failed, failed.Status);
        Assert.Contains("is not one this deployment lets be read", failed.Error);
        Assert.Empty(await OrdersAsync(source));

        // Nor is a directory that has become one of the host's own folders, limit or no limit.
        var kept = await new FileSourceController(Controller, new AllowedDirectories(hostFolders: [_allowed.FullName]))
            .LoadAsync(source.Id, DatasetLoadType.Incremental);

        Assert.Equal(DatasetLoadStatus.Failed, kept.Status);
        Assert.Contains("one of the host's own folders", kept.Error);
        Assert.Empty(await OrdersAsync(source));
    }

    // Dropping

    [Fact]
    public async Task DroppedSourceOfFilesTakesItsTableAndWhatWasRecordedOfItsLoadsAlongAndLeavesTheFiles()
    {
        var source = await CreateOrdersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        var table = source.IngestTableOf(source.Id);

        await Files.DropAsync(source.Id);

        Assert.Null(await Sources.GetAsync(source.Id));
        Assert.Null(await Sources.GetDatasetAsync(source.Id, source.Id));
        Assert.Null(await Files.GetAsync(source.Id));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(table, SqlObjectKind.Table)));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.Schema)));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.IngestSchema)));
        Assert.Empty(await Files.GetLoadsAsync(source.Id));
        Assert.True(File.Exists(PathOf("orders_01.csv")));
        Assert.Null(Assert.Single(await Files.ListFilesAsync(source.DirectoryConnectionId!, "exports")).SourceId);

        // The files can be read by a source of the same ID again, which starts with nothing.
        await Files.CreateAsync(source, Orders(source));
        Assert.Equal(DatasetFileState.New, Assert.Single(await Files.GetFilesAsync(source.Id)).State);
        Assert.Empty(await OrdersAsync(source));
    }

    [Fact]
    public async Task SourceOfFilesIsNotDroppedWhileAViewReadsItsTable()
    {
        var source = await CreateOrdersAsync();
        var reader = new SqlObjectName(Unique("reports"), "big_orders");
        await Controller.ExecuteAsync(new CreateSchemaCommand(reader.Schema));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = reader,
            Definition = $"SELECT order_id FROM {Controller.Dialect.Quote(new SqlObjectName(source.Schema, source.Id))}",
        }));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Files.DropAsync(source.Id));

        Assert.Equal(
            $"Dataset '{source.Id}' of data source '{source.Id}' cannot be removed because view " +
            $"{reader.Schema}.{reader.Name} reads it.",
            refusal.Message);
        Assert.NotNull(await Files.GetAsync(source.Id));
    }
}
