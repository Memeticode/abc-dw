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
        var unchecked_ = await Assert.ThrowsAsync<InvalidOperationException>(() => Files.CheckAsync(database.Id));
        Assert.Equal(refusal.Message, unchecked_.Message);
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
    public async Task FileThatIsRefusedIsRejectedWithTheReasonAndTheOtherFilesAreCopied(
        string scenario, string text, string reason)
    {
        _ = scenario;
        var source = await CreateOrdersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Write("orders_02.csv", text, minute: 1);
        Write("orders_03.csv", Header + "9,umbrella,90,2026-01-09\n", minute: 1);

        var load = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);

        // The file behind the one that is rejected is copied, and nothing of the rejected one is.
        Assert.Equal(
            (2, DatasetLoadStatus.Incomplete, 1, 1L, 0L, null),
            (load.Number, load.Status, load.FilesLoaded, load.RowsAdded, load.RowsRemoved, load.Error));
        var rejected = Assert.Single(load.Rejected);
        Assert.Equal("orders_02.csv", rejected.Name);
        Assert.StartsWith(reason, rejected.Reason);
        Assert.Equal(
            new[] { Order(1, "acme", 10.5m, "orders_01.csv"), Order(9, "umbrella", 90m, "orders_03.csv") }, await OrdersAsync(source));

        // The file is still new, and says which load rejected it and why. The load is read back as it was recorded.
        var files = await Files.GetFilesAsync(source.Id);
        Assert.Equal(
            new[] { DatasetFileState.Loaded, DatasetFileState.New, DatasetFileState.Loaded }, files.Select(file => file.State).ToArray());
        Assert.Equal(new DatasetFileRejection(2, rejected.Reason), files[1].Rejection);
        Assert.Null(files[0].Rejection);
        Assert.Null(files[2].Rejection);
        var recorded = (await Files.GetLoadsAsync(source.Id))[0];
        Assert.Equal((2, DatasetLoadStatus.Incomplete, 1), (recorded.Number, recorded.Status, recorded.FilesLoaded));
        Assert.Equal(load.Rejected, recorded.Rejected);

        // Left as it is, the next load tries it again and rejects it again, and copies nothing.
        var again = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal((3, DatasetLoadStatus.Incomplete, 0, 0L), (again.Number, again.Status, again.FilesLoaded, again.RowsAdded));
        Assert.Equal(3, (await Files.GetFilesAsync(source.Id))[1].Rejection!.Load);

        // Once the file is put right it is a file like any other, and the next load copies it.
        Write("orders_02.csv", Header + "3,initech,30,2026-01-04\n", minute: 2);
        Assert.Null((await Files.GetFilesAsync(source.Id))[1].Rejection);
        var next = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal((4, DatasetLoadStatus.Succeeded, 1, 1L), (next.Number, next.Status, next.FilesLoaded, next.RowsAdded));
        Assert.Empty(next.Rejected);
        Assert.Equal(3, (await OrdersAsync(source)).Length);
        Assert.All(await Files.GetFilesAsync(source.Id), file => Assert.Null(file.Rejection));
    }

    [Fact]
    public async Task EveryFileThatIsRefusedIsRejectedInOneLoadAndTheOthersAreCopied()
    {
        var source = await CreateOrdersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        Write("orders_02.csv", Header + "2,globex,twenty,2026-01-03\n");
        Write("orders_03.csv", Header + "3,initech,30,2026-01-04\n");
        Write("orders_04.csv", "Order ID,Customer,Ordered On\n4,hooli,2026-01-05\n");
        Write("orders_05.csv", Header + "5,umbrella\n");
        Write("orders_06.csv", Header + "6,stark,60,2026-01-06\n");

        var load = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);

        Assert.Equal((1, DatasetLoadStatus.Incomplete, 3, 3L), (load.Number, load.Status, load.FilesLoaded, load.RowsAdded));
        Assert.Equal(new[] { "orders_02.csv", "orders_04.csv", "orders_05.csv" }, load.Rejected.Select(file => file.Name).ToArray());
        Assert.StartsWith("Line 2 of file orders_02.csv was refused. Column 'Amount': ", load.Rejected[0].Reason);
        Assert.Equal(
            "File orders_04.csv has no column named 'Amount'. Its first line names: Order ID, Customer, Ordered On.", load.Rejected[1].Reason);
        Assert.Equal(
            "Line 2 of file orders_05.csv was refused. It has 2 cells, and the first line of the file names 4 columns.",
            load.Rejected[2].Reason);
        Assert.Equal(new[] { 1L, 3L, 6L }, (await OrdersAsync(source)).Select(row => (long)row[0]!).ToArray());
        Assert.Equal(
            new int?[] { null, 1, null, 1, 1, null },
            (await Files.GetFilesAsync(source.Id)).Select(file => file.Rejection?.Load).ToArray());
    }

    [Fact]
    public async Task RejectedFileChangesNothingOfWhatTheSourceHeldOfItUnderAnIncrementalLoadAndUnderAReload()
    {
        var source = await CreateOrdersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        Write("orders_02.csv", Header + "2,globex,20,2026-01-03\n");
        Write("orders_03.csv", Header + "3,initech,30,2026-01-04\n");
        await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);

        // One file is written again with a row that cannot be read, one with another row, and one is deleted.
        Write("orders_01.csv", Header + "1,acme,ten,2026-01-02\n", minute: 1);
        Write("orders_02.csv", Header + "20,globex,200,2026-01-03\n", minute: 1);
        File.Delete(PathOf("orders_03.csv"));

        // An incremental load replaces the rows of the file that reads, and leaves those of the one that does not.
        var incremental = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal(
            (DatasetLoadStatus.Incomplete, 1, 1L, 1L),
            (incremental.Status, incremental.FilesLoaded, incremental.RowsAdded, incremental.RowsRemoved));
        Assert.Equal("orders_01.csv", Assert.Single(incremental.Rejected).Name);
        Assert.Equal(
            new[]
            {
                Order(1, "acme", 10.5m, "orders_01.csv"), Order(3, "initech", 30m, "orders_03.csv"),
                Order(20, "globex", 200m, "orders_02.csv"),
            },
            await OrdersAsync(source));
        var files = await Files.GetFilesAsync(source.Id);
        Assert.Equal(
            new[] { DatasetFileState.Changed, DatasetFileState.Loaded, DatasetFileState.Gone }, files.Select(file => file.State).ToArray());
        Assert.Equal(2, files[0].Rejection!.Load);

        // A reload takes the rows of the file that is gone and copies the files that read again. What the source
        // held of the rejected file stays, so a file that cannot be read takes no rows away.
        var reload = await Files.LoadAsync(source.Id, DatasetLoadType.Reload);
        Assert.Equal(
            (DatasetLoadStatus.Incomplete, 1, 1, 1L, 2L),
            (reload.Status, reload.FilesLoaded, reload.FilesRemoved, reload.RowsAdded, reload.RowsRemoved));
        Assert.Equal("orders_01.csv", Assert.Single(reload.Rejected).Name);
        Assert.Equal(
            new[] { Order(1, "acme", 10.5m, "orders_01.csv"), Order(20, "globex", 200m, "orders_02.csv") }, await OrdersAsync(source));
        files = await Files.GetFilesAsync(source.Id);
        Assert.Equal(new[] { DatasetFileState.Changed, DatasetFileState.Loaded }, files.Select(file => file.State).ToArray());
        Assert.Equal((3, 1), (files[0].Rejection!.Load, files[0].Load));

        // Put right, the file is copied in place of what the source held of it.
        Write("orders_01.csv", Header + "1,acme,10,2026-01-02\n", minute: 2);
        var next = await Files.LoadAsync(source.Id, DatasetLoadType.Reload);
        Assert.Equal((DatasetLoadStatus.Succeeded, 2, 2L, 2L), (next.Status, next.FilesLoaded, next.RowsAdded, next.RowsRemoved));
        Assert.Equal(
            new[] { Order(1, "acme", 10m, "orders_01.csv"), Order(20, "globex", 200m, "orders_02.csv") }, await OrdersAsync(source));
    }

    [Fact]
    public async Task DatabaseThatWasSetUpBeforeRejectedFilesWereKeptReadsItsSourcesAndLoadsOnceItIsSetUpAgain()
    {
        var own = await Engine.CreateSetUpDatabaseAsync();
        try
        {
            foreach (var later in new[] { "dataset_rejected_file", "dataset_archived_file", "file_dataset_folder" })
            {
                await own.ExecuteAsync(new DropObjectCommand(new SqlObjectName("data_source_registry", later), SqlObjectKind.Table));
            }

            var files = new FileSourceController(own, Allowed);
            var connection = new DirectoryConnection { Id = Unique("share"), Path = _allowed.FullName };
            await new DirectoryConnectionController(own, Allowed).CreateAsync(connection);
            _allowed.CreateSubdirectory("exports");
            var source = new DataSource { Id = Unique("orders"), DirectoryConnectionId = connection.Id, Directory = "exports" };
            await files.CreateAsync(source, Orders(source));
            Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");

            // What only reads goes on as before, and knows of no rejected file.
            Assert.Null(Assert.Single(await files.GetFilesAsync(source.Id)).Rejection);
            Assert.Empty(await files.GetLoadsAsync(source.Id));
            Assert.Equal(0, Assert.Single(await files.CheckAsync(source.Id)).ProblemCount);

            // A load would have nowhere to record a file it rejects, so it asks for the set-up and does nothing.
            // So does giving the source a folder, which there is nowhere to keep.
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => files.LoadAsync(source.Id, DatasetLoadType.Incremental));
            Assert.Empty(await files.GetLoadsAsync(source.Id));
            _allowed.CreateSubdirectory("archive");
            await Assert.ThrowsAsync<DatabaseNotSetUpException>(() => files.SetFoldersAsync(source.Id, new FileSourceFolders("archive")));
            Assert.Equal(FileSourceFolders.None, (await files.GetAsync(source.Id))!.Folders);

            await new AbcDwDatabase(own).SetUpAsync();
            var load = await files.LoadAsync(source.Id, DatasetLoadType.Incremental);
            Assert.Equal((1, DatasetLoadStatus.Succeeded, 1), (load.Number, load.Status, load.FilesLoaded));

            // A source is dropped there all the same.
            await files.DropAsync(source.Id);
            Assert.Null(await files.GetAsync(source.Id));
        }
        finally
        {
            if (own is IAsyncDisposable disposable)
            {
                await disposable.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task FileThatIsNotTextInUtf8IsRefused()
    {
        var source = await CreateOrdersAsync();
        File.WriteAllBytes(PathOf("orders_01.csv"), Encoding.Latin1.GetBytes(Header + "1,caf\u00e9,10.5,2026-01-02\n"));

        var load = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);

        Assert.Equal((DatasetLoadStatus.Incomplete, 0), (load.Status, load.FilesLoaded));
        Assert.Equal(
            "File orders_01.csv is not written in UTF-8, which is how the text of a file is read.", Assert.Single(load.Rejected).Reason);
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

    // Folders

    /// <summary>The names of the files a directory of the allowed one holds, in order.</summary>
    private string[] In(string directory) =>
        Directory.GetFiles(Path.Combine(_allowed.FullName, directory)).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

    /// <summary>A source of the orders that is yet to be made, with an archive folder and a rejected folder, which are made here.</summary>
    private async Task<DataSource> CreateOrdersWithFoldersAsync()
    {
        var source = await NewSourceAsync();
        _allowed.CreateSubdirectory("archive");
        _allowed.CreateSubdirectory("rejected");
        await Files.CreateAsync(source, WithFolders(source, new FileSourceFolders("archive", "rejected")));
        return source;
    }

    private static FileSource WithFolders(DataSource source, FileSourceFolders folders)
    {
        var orders = Orders(source);
        return new FileSource
        {
            SourceId = orders.SourceId, Pattern = orders.Pattern, Delimiter = orders.Delimiter, Quote = orders.Quote,
            Columns = orders.Columns, Folders = folders,
        };
    }

    private static string Moment(DatasetLoad load) => load.StartedAt.UtcDateTime.ToString("yyyyMMdd-HHmmss");

    [Fact]
    public async Task FilesOfASourceWithFoldersAreMovedOnceALoadCopiedOrRejectedThemUnderNamesThatSayWhen()
    {
        var source = await CreateOrdersWithFoldersAsync();
        Assert.Equal(new FileSourceFolders("archive", "rejected"), (await Files.GetAsync(source.Id))!.Folders);
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        Write("orders_02.csv", Header + "2,globex,twenty,2026-01-03\n");

        var load = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);

        // Neither file is left where it arrived: the one that was copied is in the archive folder and the one
        // that was rejected in the rejected folder, each named with what became of it and when the load started.
        Assert.Equal((DatasetLoadStatus.Incomplete, 1, null), (load.Status, load.FilesLoaded, load.Error));
        Assert.Empty(In("exports"));
        Assert.Equal(new[] { $"orders_01.archived.{Moment(load)}.csv" }, In("archive"));
        var moved = $"orders_02.rejected.{Moment(load)}.csv";
        Assert.Equal(new[] { moved, $"{moved}.problems.txt" }, In("rejected"));

        // Beside the rejected file is a note that says which load rejected it and what is wrong with it.
        var note = File.ReadAllLines(Path.Combine(_allowed.FullName, "rejected", $"{moved}.problems.txt"));
        Assert.Equal(
            $"orders_02.csv was rejected by load 1 of data source {source.Id}, which started at " +
            $"{load.StartedAt.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC.",
            note[0]);
        Assert.Equal("Nothing of it was copied: the source holds of it what it held before.", note[1]);
        Assert.Equal($"It was moved here as {moved}.", note[2]);
        Assert.Equal(("", "1 thing is wrong with it:", ""), (note[3], note[4], note[5]));
        Assert.StartsWith("Line 2: Column 'Amount': ", note[6]);
        Assert.Equal(
            $"Put right, the file goes back to directory exports of connection '{source.DirectoryConnectionId}', under a name " +
            "that orders_*.csv takes, and the next load copies it.",
            note[^1]);
        Assert.Equal(9, note.Length);

        // The rows say the file they came from by the name it arrived under, and the file says where it is now.
        Assert.Equal(new[] { Order(1, "acme", 10.5m, "orders_01.csv") }, await OrdersAsync(source));
        var file = Assert.Single(await Files.GetFilesAsync(source.Id));
        Assert.Equal(
            ("orders_01.csv", DatasetFileState.Loaded, $"archive/orders_01.archived.{Moment(load)}.csv", 1),
            (file.Name, file.State, file.ArchivedAs, file.Load));
        Assert.Equal("orders_02.csv", Assert.Single((await Files.GetLoadsAsync(source.Id))[0].Rejected).Name);

        // A file of a name that was copied before is that file written again: its rows take the place of the
        // earlier ones, and it is archived beside the earlier copy, which stays.
        Write("orders_01.csv", Header + "1,acme,11,2026-01-02\n10,acme,100,2026-01-02\n", minute: 1);
        Assert.Equal(DatasetFileState.Changed, Assert.Single(await Files.GetFilesAsync(source.Id)).State);
        var again = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal((DatasetLoadStatus.Succeeded, 1, 2L, 1L), (again.Status, again.FilesLoaded, again.RowsAdded, again.RowsRemoved));
        Assert.Equal(new[] { 1L, 10L }, (await OrdersAsync(source)).Select(row => (long)row[0]!).ToArray());
        Assert.Empty(In("exports"));
        var archived = In("archive");
        Assert.Equal(2, archived.Length);
        file = Assert.Single(await Files.GetFilesAsync(source.Id));
        Assert.Equal((DatasetFileState.Loaded, 2, 2L), (file.State, file.Load, file.Rows));
        Assert.Contains(file.ArchivedAs!["archive/".Length..], archived);
        Assert.Contains("1,acme,11,", File.ReadAllText(Path.Combine(_allowed.FullName, "archive", file.ArchivedAs["archive/".Length..])));
    }

    [Fact]
    public async Task ReloadReadsTheFilesInTheArchiveFolderAndThoseThatArrivedAndTakesTheRowsOfAFileThatIsInNeither()
    {
        var source = await CreateOrdersWithFoldersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        Write("orders_02.csv", Header + "2,globex,20,2026-01-03\n");
        await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Write("orders_03.csv", Header + "3,initech,30,2026-01-04\n", minute: 1);
        var before = await Files.GetFilesAsync(source.Id);
        Assert.Equal(
            new[] { DatasetFileState.Loaded, DatasetFileState.Loaded, DatasetFileState.New }, before.Select(file => file.State).ToArray());

        // A check of what a reload would copy reads the archived files where they are.
        Assert.Equal(new[] { 1L, 1L, 1L }, (await Files.CheckAsync(source.Id, DatasetLoadType.Reload)).Select(check => check.Rows).ToArray());
        Assert.Equal("orders_03.csv", Assert.Single(await Files.CheckAsync(source.Id)).File.Name);

        var reload = await Files.LoadAsync(source.Id, DatasetLoadType.Reload);

        // The two archived files are read where they are and stay there under the names they have, and the
        // file that arrived is copied and archived.
        Assert.Equal(
            (DatasetLoadStatus.Succeeded, 3, 3L, 2L, null),
            (reload.Status, reload.FilesLoaded, reload.RowsAdded, reload.RowsRemoved, reload.Error));
        Assert.Equal(new[] { 1L, 2L, 3L }, (await OrdersAsync(source)).Select(row => (long)row[0]!).ToArray());
        Assert.Empty(In("exports"));
        Assert.Equal(3, In("archive").Length);
        var files = await Files.GetFilesAsync(source.Id);
        Assert.Equal(new[] { before[0].ArchivedAs, before[1].ArchivedAs }, files.Take(2).Select(file => file.ArchivedAs).ToArray());
        Assert.All(files, file => Assert.Equal((DatasetFileState.Loaded, 2), (file.State, file.Load)));

        // A file that is taken out of the archive folder is gone, and a reload takes its rows.
        File.Delete(Path.Combine(_allowed.FullName, "archive", files[1].ArchivedAs!["archive/".Length..]));
        Assert.Equal(DatasetFileState.Gone, (await Files.GetFilesAsync(source.Id))[1].State);
        var next = await Files.LoadAsync(source.Id, DatasetLoadType.Reload);
        Assert.Equal((2, 1, 2L, 3L), (next.FilesLoaded, next.FilesRemoved, next.RowsAdded, next.RowsRemoved));
        Assert.Equal(new[] { 1L, 3L }, (await OrdersAsync(source)).Select(row => (long)row[0]!).ToArray());
        Assert.Equal(new[] { "orders_01.csv", "orders_03.csv" }, (await Files.GetFilesAsync(source.Id)).Select(file => file.Name).ToArray());
    }

    [Fact]
    public async Task FileThatWasJustWrittenIsLeftForTheNextLoadByASourceThatMovesItsFiles()
    {
        var source = await CreateOrdersWithFoldersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        File.WriteAllText(PathOf("orders_02.csv"), Header + "2,globex,20,2026-01-03\n");

        // The file that was written a moment ago may still be being written: it is neither checked nor copied nor moved.
        Assert.Equal(
            new[] { DatasetFileState.New, DatasetFileState.Arriving }, (await Files.GetFilesAsync(source.Id)).Select(file => file.State).ToArray());
        Assert.Equal("orders_01.csv", Assert.Single(await Files.CheckAsync(source.Id, DatasetLoadType.Reload)).File.Name);
        var load = await Files.LoadAsync(source.Id, DatasetLoadType.Reload);
        Assert.Equal((DatasetLoadStatus.Succeeded, 1, 1L), (load.Status, load.FilesLoaded, load.RowsAdded));
        Assert.Equal(new[] { "orders_02.csv" }, In("exports"));

        // Once it has lain for the time a source waits, it is a file like any other.
        File.SetLastWriteTimeUtc(PathOf("orders_02.csv"), DateTime.UtcNow - FileSource.SettleTime - TimeSpan.FromSeconds(5));
        Assert.Equal(DatasetFileState.New, (await Files.GetFilesAsync(source.Id))[1].State);
        var next = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal((1, 1L), (next.FilesLoaded, next.RowsAdded));
        Assert.Empty(In("exports"));

        // A file that was copied and is written again a moment ago keeps its rows, under a reload too.
        File.WriteAllText(PathOf("orders_01.csv"), Header + "1,acme,11,2026-01-02\n");
        var arriving = (await Files.GetFilesAsync(source.Id))[0];
        Assert.Equal((DatasetFileState.Arriving, 1L), (arriving.State, arriving.Rows));
        var reload = await Files.LoadAsync(source.Id, DatasetLoadType.Reload);
        Assert.Equal((DatasetLoadStatus.Succeeded, 1, 1L, 1L), (reload.Status, reload.FilesLoaded, reload.RowsAdded, reload.RowsRemoved));
        Assert.Equal(
            new[] { Order(1, "acme", 10.5m, "orders_01.csv"), Order(2, "globex", 20m, "orders_02.csv") }, await OrdersAsync(source));
        Assert.Equal(new[] { "orders_01.csv" }, In("exports"));
    }

    [Fact]
    public async Task SourceIsGivenFoldersLaterAndTheFilesItCopiedBeforeAreMovedByItsNextLoad()
    {
        var source = await CreateOrdersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal(FileSourceFolders.None, (await Files.GetAsync(source.Id))!.Folders);
        _allowed.CreateSubdirectory("archive");

        // What giving it a folder would do is said first, and does nothing.
        var plan = await Files.PlanSetFoldersAsync(source.Id, new FileSourceFolders("archive"));
        Assert.Equal(2, plan.Commands.Count);
        Assert.Equal(FileSourceFolders.None, (await Files.GetAsync(source.Id))!.Folders);

        await Files.SetFoldersAsync(source.Id, new FileSourceFolders("archive"));
        Assert.Equal(new FileSourceFolders("archive"), (await Files.GetAsync(source.Id))!.Folders);
        Assert.Null(Assert.Single(await Files.GetFilesAsync(source.Id)).ArchivedAs);

        // The next load finds nothing to copy, and moves the file an earlier load copied.
        var load = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal((DatasetLoadStatus.Succeeded, 0, null), (load.Status, load.FilesLoaded, load.Error));
        Assert.Empty(In("exports"));
        Assert.Equal(new[] { $"orders_01.archived.{Moment(load)}.csv" }, In("archive"));
        var file = Assert.Single(await Files.GetFilesAsync(source.Id));
        Assert.Equal((DatasetFileState.Loaded, $"archive/orders_01.archived.{Moment(load)}.csv", 1), (file.State, file.ArchivedAs, file.Load));

        // Without a folder again, a file that was moved stays where it is and is still read from there, and a
        // file that arrives stays where it arrived.
        await Files.SetFoldersAsync(source.Id, FileSourceFolders.None);
        Write("orders_02.csv", Header + "2,globex,20,2026-01-03\n", minute: 1);
        var reload = await Files.LoadAsync(source.Id, DatasetLoadType.Reload);
        Assert.Equal((2, 2L), (reload.FilesLoaded, reload.RowsAdded));
        Assert.Equal(new[] { "orders_02.csv" }, In("exports"));
        Assert.Single(In("archive"));
    }

    [Fact]
    public async Task FolderIsADirectoryThatIsThereAndThatNoSourceReadsAndNoSourceReadsAFolder()
    {
        var source = await CreateOrdersAsync();
        _allowed.CreateSubdirectory("archive");
        var other = new DataSource { Id = Unique("returns"), DirectoryConnectionId = source.DirectoryConnectionId, Directory = "returns" };
        _allowed.CreateSubdirectory("returns");
        await Files.CreateAsync(other, Orders(other, pattern: "returns_*.csv"));

        // A folder is another directory than the one the files arrive in, and the two are not one.
        await Assert.ThrowsAsync<ArgumentException>(() => Files.SetFoldersAsync(source.Id, new FileSourceFolders("exports")));
        await Assert.ThrowsAsync<ArgumentException>(() => Files.SetFoldersAsync(source.Id, new FileSourceFolders("archive", "archive")));

        // It is there already: AbcDw makes no directory.
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Files.SetFoldersAsync(source.Id, new FileSourceFolders("archive", "rejected")));
        Assert.Equal(
            $"The rejected folder rejected of connection '{source.DirectoryConnectionId}' is not there, as the host sees it. " +
            "It is made first, by whoever keeps the directory: AbcDw makes no directory.",
            missing.Message);

        // It is not a directory a source reads, whose files what is moved there would become.
        var read = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Files.SetFoldersAsync(source.Id, new FileSourceFolders("returns")));
        Assert.Equal(
            $"The archive folder returns of connection '{source.DirectoryConnectionId}' is where data source '{other.Id}' " +
            "reads its files from. A file that is moved there would be read as one of its files.",
            read.Message);
        Assert.Equal(FileSourceFolders.None, (await Files.GetAsync(source.Id))!.Folders);

        // And no source is made to read a directory that is a folder of another.
        await Files.SetFoldersAsync(source.Id, new FileSourceFolders("archive"));
        var third = new DataSource { Id = Unique("archived"), DirectoryConnectionId = source.DirectoryConnectionId, Directory = "archive" };
        var taken = await Assert.ThrowsAsync<InvalidOperationException>(() => Files.CreateAsync(third, Orders(third)));
        Assert.Equal(
            $"Data source '{third.Id}' cannot read directory archive of connection '{source.DirectoryConnectionId}': data source " +
            $"'{source.Id}' moves its files there, and a file that was moved there would be read as a file of this one.",
            taken.Message);
        Assert.Null(await Sources.GetAsync(third.Id));

        // A source that is made with a folder is held to the same.
        var fourth = new DataSource { Id = Unique("stock"), DirectoryConnectionId = source.DirectoryConnectionId, Directory = "returns" };
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Files.CreateAsync(fourth, WithFolders(fourth, new FileSourceFolders(Rejected: "exports")) ));
        Assert.Null(await Sources.GetAsync(fourth.Id));
    }

    [Fact]
    public async Task LoadSaysSoWhenAFileCannotBeMovedAndTheFileIsMovedByALaterLoad()
    {
        var source = await CreateOrdersWithFoldersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        Directory.Delete(Path.Combine(_allowed.FullName, "archive"));

        // The rows are copied and kept. That the file could not be moved is said with the load, which did not fail.
        var load = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal((DatasetLoadStatus.Succeeded, 1, 1L), (load.Status, load.FilesLoaded, load.RowsAdded));
        Assert.Equal(
            $"The archive folder archive of connection '{source.DirectoryConnectionId}' is not there, so no file was moved to it.",
            load.Error);
        Assert.Equal(load.Error, (await Files.GetLoadsAsync(source.Id))[0].Error);
        Assert.Equal(new[] { "orders_01.csv" }, In("exports"));
        var file = Assert.Single(await Files.GetFilesAsync(source.Id));
        Assert.Equal((DatasetFileState.Loaded, null), (file.State, file.ArchivedAs));

        // Once the folder is there again, the next load moves the file, and copies nothing.
        _allowed.CreateSubdirectory("archive");
        var next = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal((DatasetLoadStatus.Succeeded, 0, null), (next.Status, next.FilesLoaded, next.Error));
        Assert.Empty(In("exports"));
        Assert.Equal($"archive/orders_01.archived.{Moment(next)}.csv", Assert.Single(await Files.GetFilesAsync(source.Id)).ArchivedAs);
        Assert.Single(await OrdersAsync(source));
    }

    [Fact]
    public async Task NoteBesideARejectedFileTellsEverythingThatIsWrongWithItAndIsWrittenOnlyInTheRejectedFolder()
    {
        var source = await CreateOrdersWithFoldersAsync();
        var bad = string.Concat(Enumerable.Range(1, 250).Select(at => $"{at},acme,a lot,04/01/2026\n"));
        Write("orders_01.csv", Header + bad);
        Write("orders_02.csv", "Order ID,Customer,Ordered On\n2,globex,2026-01-03\n");
        Write("orders_03.csv", Header + "3,initech,30,2026-01-04\n4,hooli\n");

        var load = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);

        Assert.Equal((DatasetLoadStatus.Incomplete, 0, 3, null), (load.Status, load.FilesLoaded, load.Rejected.Count, load.Error));
        string[] NoteOf(string name) => File.ReadAllLines(
            Path.Combine(_allowed.FullName, "rejected", FileSource.NoteName(FileSource.MovedName(name, "rejected", load.StartedAt))));
        Assert.Equal(6, In("rejected").Length);

        // Of a file with many things wrong, the first are told and all are counted: two for each of its rows.
        var many = NoteOf("orders_01.csv");
        Assert.Equal($"500 things are wrong with it. The first {FileCheck.MaxProblemsKept}:", many[4]);
        Assert.StartsWith("Line 2: Column 'Amount': ", many[6]);
        Assert.StartsWith("Line 2: Column 'Ordered On': ", many[7]);
        Assert.Equal($"And {500 - FileCheck.MaxProblemsKept} more after these.", many[6 + FileCheck.MaxProblemsKept]);

        // What is wrong with a file as a whole has no line.
        var whole = NoteOf("orders_02.csv");
        Assert.Equal("1 thing is wrong with it:", whole[4]);
        Assert.Equal("File orders_02.csv has no column named 'Amount'. Its first line names: Order ID, Customer, Ordered On.", whole[6]);

        // The rows that read well are not told of: only what is wrong.
        var one = NoteOf("orders_03.csv");
        Assert.Equal("Line 3: It has 2 cells, and the first line of the file names 4 columns.", one[6]);
        Assert.Equal("", one[7]);

        // A source without a rejected folder writes no note: a rejected file stays where it arrived, with nothing beside it.
        await Files.SetFoldersAsync(source.Id, new FileSourceFolders("archive"));
        Write("orders_04.csv", Header + "4,hooli,forty,2026-01-05\n", minute: 1);
        var next = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal("orders_04.csv", Assert.Single(next.Rejected).Name);
        Assert.Equal(new[] { "orders_04.csv" }, In("exports"));
        Assert.Equal(6, In("rejected").Length);
        Assert.Empty(In("archive"));
    }

    [Fact]
    public async Task DroppedSourceWithFoldersLeavesTheFilesItMovedWhereTheyAre()
    {
        var source = await CreateOrdersWithFoldersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        Write("orders_02.csv", Header + "2,globex,twenty,2026-01-03\n");
        await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);

        await Files.DropAsync(source.Id);

        Assert.Null(await Files.GetAsync(source.Id));
        Assert.Single(In("archive"));
        Assert.Equal(2, In("rejected").Length);

        // A source of the same ID that is made again knows nothing of them, and has no folder.
        await Files.CreateAsync(source, Orders(source));
        Assert.Equal(FileSourceFolders.None, (await Files.GetAsync(source.Id))!.Folders);
        Assert.Empty(await Files.GetFilesAsync(source.Id));
    }

    // Environment variables in a directory

    private EnvironmentVariableController Variables => new(Controller);

    private static EnvironmentVariable Text(string name, string value) =>
        new() { Name = name, Kind = EnvironmentVariableKind.Text, Value = value };

    /// <summary>Writes a file of a directory of the allowed one, as written a while ago.</summary>
    private void WriteIn(string directory, string file, string text)
    {
        var path = Path.Combine(_allowed.FullName, directory, file);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 1, 6, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task DirectoryOfASourceNamesAnEnvironmentVariableAndFollowsItsValue()
    {
        var stage = Unique("stage");
        await Variables.SetAsync(Text(stage, "dev"));
        var connection = new DirectoryConnection { Id = Unique("share"), Path = _allowed.FullName };
        await new DirectoryConnectionController(Controller, Allowed).CreateAsync(connection);
        foreach (var directory in new[] { "exports/dev", "exports/prod", "archive/dev", "archive/prod" })
        {
            _allowed.CreateSubdirectory(directory);
        }

        WriteIn("exports/dev", "orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        WriteIn("exports/prod", "orders_02.csv", Header + "2,globex,20,2026-01-03\n");
        var source = new DataSource
        {
            Id = Unique("orders"), DirectoryConnectionId = connection.Id, Directory = $"exports/{{env:{stage}}}",
        };
        await Files.CreateAsync(source, WithFolders(source, new FileSourceFolders($"archive/{{env:{stage}}}")));

        // The source keeps its directory as it was written, and reads the one it comes to with the variable's value.
        Assert.Equal($"exports/{{env:{stage}}}", (await Sources.GetAsync(source.Id))!.Directory);
        Assert.Equal(new FileSourcePlaces("exports/dev", "archive/dev", null), await Files.GetPlacesAsync(source.Id));
        Assert.Equal("orders_01.csv", Assert.Single(await Files.GetFilesAsync(source.Id)).Name);
        var load = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal((DatasetLoadStatus.Succeeded, 1, null), (load.Status, load.FilesLoaded, load.Error));
        Assert.Equal(new[] { $"orders_01.archived.{Moment(load)}.csv" }, In("archive/dev"));

        // The variable says that the source names it, and is not removed while it does.
        var use = Assert.Single((await Variables.GetUsesAsync())[stage]);
        Assert.Equal((source.Id, null), (use.DataSourceId, use.TransformationId));
        var kept = await Assert.ThrowsAsync<InvalidOperationException>(() => Variables.RemoveAsync(stage));
        Assert.Equal(
            $"Environment variable '{stage}' is named by a directory of data source '{source.Id}'. It can be removed once " +
            "nothing names it.",
            kept.Message);

        // It is not given a value that a directory cannot have there, which would lead out of the connection's directory.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Variables.SetAsync(Text(stage, "../elsewhere")));
        Assert.StartsWith(
            $"Environment variable '{stage}' is named by the directory 'exports/{{env:{stage}}}' of data source '{source.Id}', " +
            "which the value '../elsewhere' cannot be a part of.",
            refused.Message);
        Assert.Equal("dev", (await Variables.GetAsync(stage))!.Variable!.Value);

        // Given another value, the source reads the other directory from then on, and moves what it copies to the
        // other folder. The file it copied before is still told of where it was moved to.
        await Variables.SetAsync(Text(stage, "prod"));
        Assert.Equal(new FileSourcePlaces("exports/prod", "archive/prod", null), await Files.GetPlacesAsync(source.Id));
        var files = await Files.GetFilesAsync(source.Id);
        Assert.Equal(new[] { "orders_01.csv", "orders_02.csv" }, files.Select(file => file.Name).ToArray());
        Assert.Equal(new[] { DatasetFileState.Loaded, DatasetFileState.New }, files.Select(file => file.State).ToArray());
        Assert.StartsWith("archive/dev/orders_01.archived.", files[0].ArchivedAs);
        var next = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal((DatasetLoadStatus.Succeeded, 1, 1L), (next.Status, next.FilesLoaded, next.RowsAdded));
        Assert.Equal(new[] { $"orders_02.archived.{Moment(next)}.csv" }, In("archive/prod"));
        Assert.Equal(new[] { 1L, 2L }, (await OrdersAsync(source)).Select(row => (long)row[0]!).ToArray());

        // A file is read by one source, whichever way each writes the directory.
        var same = new DataSource { Id = Unique("again"), DirectoryConnectionId = connection.Id, Directory = "exports/prod" };
        var taken = await Assert.ThrowsAsync<InvalidOperationException>(() => Files.CreateAsync(same, Orders(same)));
        Assert.Equal(
            $"The files orders_*.csv of directory exports/prod of connection '{connection.Id}' are already read by data source " +
            $"'{source.Id}'.",
            taken.Message);

        // A folder that comes to the directory the files arrive in is refused, though the two are written differently.
        var folder = await Assert.ThrowsAsync<ArgumentException>(
            () => Files.SetFoldersAsync(source.Id, new FileSourceFolders("exports/prod")));
        Assert.StartsWith("The archive folder is the directory the files arrive in.", folder.Message);

        // Once the source is dropped, nothing names the variable and it is removed.
        await Files.DropAsync(source.Id);
        Assert.Empty((await Variables.GetUsesAsync())[stage]);
        await Variables.RemoveAsync(stage);
    }

    [Fact]
    public async Task DirectoryThatNamesAVariableThereIsNoneOfOrCannotBeReadAsATagKeepsASourceFromBeingMade()
    {
        var source = await NewSourceAsync();
        var missing = Unique("nowhere");
        var unnamed = new DataSource
        {
            Id = source.Id, DirectoryConnectionId = source.DirectoryConnectionId, Directory = $"exports/{{env:{missing}}}",
        };

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Files.CreateAsync(unnamed, Orders(unnamed)));
        Assert.Equal(
            $"The directory 'exports/{{env:{missing}}}' cannot be read as it is written now. The directory names the environment " +
            $"variable '{missing}', and there is no variable of that name. Variables are set under Environment on the " +
            "Administration page.",
            refusal.Message);

        var unread = new DataSource { Id = source.Id, DirectoryConnectionId = source.DirectoryConnectionId, Directory = "exports/{env stage}" };
        await Assert.ThrowsAsync<ArgumentException>(() => Files.CreateAsync(unread, Orders(unread)));
        Assert.Null(await Sources.GetAsync(source.Id));
    }

    // Checking

    [Fact]
    public async Task CheckReadsEachFileALoadWouldCopyAndTellsEverythingThatIsWrongWithItAndLoadsNothing()
    {
        var source = await CreateOrdersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Write("orders_02.csv", Header + "2,globex,20,2026-01-03\n3,initech,30,2026-01-04\n", minute: 1);
        Write(
            "orders_03.csv",
            Header + "4,hooli,forty,05/01/2026\n5,umbrella\n\n6,stark,60,2026-01-06\n,wayne,70,2026-01-07\n",
            minute: 1);
        Write("orders_04.csv", "Order ID,Customer,Ordered On\n7,oscorp,2026-01-08\n", minute: 1);
        File.WriteAllBytes(PathOf("orders_05.csv"), Encoding.Latin1.GetBytes(Header + "8,caf\u00e9,10.5,2026-01-02\n"));

        var checks = await Files.CheckAsync(source.Id);

        // The file that was copied and has not changed is no part of the next load, so it is not read.
        Assert.Equal(
            new[] { "orders_02.csv", "orders_03.csv", "orders_04.csv", "orders_05.csv" }, checks.Select(check => check.File.Name).ToArray());
        Assert.All(checks, check => Assert.Equal(DatasetFileState.New, check.File.State));
        Assert.Equal(new[] { (2L, 0L), (1L, 4L), (0L, 1L), (0L, 1L) }, checks.Select(check => (check.Rows, check.ProblemCount)).ToArray());
        Assert.Empty(checks[0].Problems);

        // Every row is read, past those that have something wrong with them, and a row says each thing that is wrong with it.
        Assert.Equal(new int?[] { 2, 2, 3, 6 }, checks[1].Problems.Select(problem => problem.Line).ToArray());
        Assert.StartsWith("Column 'Amount': ", checks[1].Problems[0].Message);
        Assert.StartsWith("Column 'Ordered On': ", checks[1].Problems[1].Message);
        Assert.Equal("It has 2 cells, and the first line of the file names 4 columns.", checks[1].Problems[2].Message);
        Assert.Equal("Column 'Order ID': Column 'order_id' does not allow null.", checks[1].Problems[3].Message);

        // What is wrong with a file as a whole has no line, and nothing more is read of the file.
        Assert.Equal(
            new FileProblem(null, "File orders_04.csv has no column named 'Amount'. Its first line names: Order ID, Customer, Ordered On."),
            Assert.Single(checks[2].Problems));
        Assert.Equal(
            new FileProblem(null, "File orders_05.csv is not written in UTF-8, which is how the text of a file is read."),
            Assert.Single(checks[3].Problems));

        // Nothing was copied, and no load was recorded.
        Assert.Equal(new[] { Order(1, "acme", 10.5m, "orders_01.csv") }, await OrdersAsync(source));
        Assert.Single(await Files.GetLoadsAsync(source.Id));
        Assert.Equal(
            new[] { DatasetFileState.Loaded, DatasetFileState.New, DatasetFileState.New, DatasetFileState.New, DatasetFileState.New },
            (await Files.GetFilesAsync(source.Id)).Select(file => file.State).ToArray());

        // A check of what a reload would copy reads the file that was copied as well.
        var all = await Files.CheckAsync(source.Id, DatasetLoadType.Reload);
        Assert.Equal(5, all.Count);
        Assert.Equal(("orders_01.csv", DatasetFileState.Loaded, 1L, 0L), (all[0].File.Name, all[0].File.State, all[0].Rows, all[0].ProblemCount));

        // A load copies the file the check found nothing wrong with, and rejects each of the others for what the
        // check told first of it.
        var load = await Files.LoadAsync(source.Id, DatasetLoadType.Incremental);
        Assert.Equal((DatasetLoadStatus.Incomplete, 1, 2L), (load.Status, load.FilesLoaded, load.RowsAdded));
        Assert.Equal(new[] { "orders_03.csv", "orders_04.csv", "orders_05.csv" }, load.Rejected.Select(file => file.Name).ToArray());
        Assert.StartsWith("Line 2 of file orders_03.csv was refused. Column 'Amount': ", load.Rejected[0].Reason);
        Assert.Equal(checks[2].Problems[0].Message, load.Rejected[1].Reason);
        Assert.Equal(checks[3].Problems[0].Message, load.Rejected[2].Reason);
    }

    [Theory]
    [MemberData(nameof(RefusedFiles))]
    public async Task CheckTellsFirstWhatALoadIsRefusedFor(string scenario, string text, string reason)
    {
        _ = scenario;
        var source = await CreateOrdersAsync();
        Write("orders_02.csv", text);

        var check = Assert.Single(await Files.CheckAsync(source.Id));

        Assert.True(check.ProblemCount > 0);
        var first = check.Problems[0];
        Assert.StartsWith(
            reason, first.Line is { } line ? $"Line {line} of file orders_02.csv was refused. {first.Message}" : first.Message);
    }

    [Fact]
    public async Task OfAFileWithManyProblemsTheFirstAreKeptAndAllAreCounted()
    {
        var source = await CreateOrdersAsync();
        var bad = string.Concat(Enumerable.Range(1, 250).Select(at => $"{at},acme,a lot,2026-01-02\n"));
        Write("orders_01.csv", Header + bad + "251,globex,20,2026-01-03\n252,initech,30,2026-01-04\n");

        var check = Assert.Single(await Files.CheckAsync(source.Id));

        Assert.Equal((2L, 250L, FileCheck.MaxProblemsKept), (check.Rows, check.ProblemCount, check.Problems.Count));
        Assert.Equal((2, FileCheck.MaxProblemsKept + 1), (check.Problems[0].Line, check.Problems[^1].Line));
    }

    [Fact]
    public async Task FilesThatDoNotNameTheirColumnsAreCheckedByPlace()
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
                new(new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64 }, Position: 1),
                new(new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal }, Position: 3),
            ],
        });
        Write("orders.txt", "1\tacme\t10.5\n2\tglobex\n3\tinitech\tthirty\n");

        var check = Assert.Single(await Files.CheckAsync(source.Id));

        Assert.Equal((1L, 2L), (check.Rows, check.ProblemCount));
        Assert.Equal(new FileProblem(2, "It has 2 cells, and the dataset reads column 3 of each row."), check.Problems[0]);
        Assert.Equal(3, check.Problems[1].Line);
        Assert.StartsWith("Column 3: ", check.Problems[1].Message);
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
        Write("orders_02.csv", Header + "2,globex,twenty,2026-01-03\n");
        Assert.Single((await Files.LoadAsync(source.Id, DatasetLoadType.Incremental)).Rejected);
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
        Assert.All(await Files.ListFilesAsync(source.DirectoryConnectionId!, "exports"), file => Assert.Null(file.SourceId));

        // The files can be read by a source of the same ID again, which starts with nothing: no file of it is
        // loaded, and none is rejected.
        await Files.CreateAsync(source, Orders(source));
        Assert.All(
            await Files.GetFilesAsync(source.Id), file => Assert.Equal((DatasetFileState.New, null), (file.State, file.Rejection)));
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
