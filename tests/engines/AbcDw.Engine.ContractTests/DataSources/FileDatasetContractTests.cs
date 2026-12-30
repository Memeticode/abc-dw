using System.Text;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Datasets of files: registering the files of a directory as a dataset, which is a record, a
/// table, and a view, and loading the rows of the files into it, incrementally and whole.
/// </summary>
public abstract class FileDatasetContractTests(SqlEngineFixture engine) : SqlContractTests(engine), IDisposable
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

    private FileDatasetController Files => new(Controller, Allowed);

    /// <summary>A data source that is the directory <c>exports</c> of a connection to the allowed directory.</summary>
    private async Task<DataSource> CreateSourceAsync()
    {
        var connection = new DirectoryConnection { Id = Unique("share"), Path = _allowed.FullName };
        await new DirectoryConnectionController(Controller, Allowed).CreateAsync(connection);
        var source = new DataSource { Id = Unique("exports"), DirectoryConnectionId = connection.Id, Directory = "exports" };
        await Sources.CreateAsync(source);
        _allowed.CreateSubdirectory("exports");
        return source;
    }

    private string PathOf(string file) => Path.Combine(_allowed.FullName, "exports", file);

    /// <summary>Writes a file of the source's directory, as written at a moment that differs for each minute given.</summary>
    private void Write(string file, string text, int minute = 0)
    {
        File.WriteAllText(PathOf(file), text, new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(PathOf(file), new DateTime(2026, 12, 1, 6, minute, 0, DateTimeKind.Utc));
    }

    private static FileDatasetColumn Column(string name, SqlDataKind kind, string header, bool isNullable = true) =>
        new(new SqlColumn { Name = new(name), DataKind = kind, IsNullable = isNullable }, Header: header);

    private static FileDataset Orders(
        DataSource source,
        string id = "orders",
        string pattern = "orders_*.csv",
        char delimiter = ',',
        char? quote = '"',
        string? description = null) => new()
    {
        SourceId = source.Id,
        Id = id,
        Pattern = pattern,
        Delimiter = delimiter,
        Quote = quote,
        Description = description,
        Columns =
        [
            Column("order_id", SqlDataKind.Int64, "Order ID", isNullable: false),
            Column("customer", SqlDataKind.String, "Customer"),
            Column("amount", SqlDataKind.Decimal, "Amount"),
            Column("ordered_on", SqlDataKind.Date, "Ordered On"),
        ],
    };

    private async Task<DataSource> RegisterOrdersAsync()
    {
        var source = await CreateSourceAsync();
        await Files.RegisterAsync(Orders(source));
        return source;
    }

    /// <summary>The rows of the orders, each as its ID, customer, amount, and file, in order of the IDs.</summary>
    private async Task<object?[][]> OrdersAsync(DataSource source) =>
        (await RowsAsync(new SqlObjectName(source.Schema, "orders"), "order_id", "customer", "amount", "_source_file"))
        .OrderBy(row => (long)row[0]!)
        .ToArray();

    private static object?[] Order(long id, string customer, decimal amount, string file) => [id, customer, amount, file];

    // Registering

    [Fact]
    public async Task RegisteredFilesAreADatasetWithTheirColumnsAndTwoOfItsOwnAndNoRowIsCopied()
    {
        var source = await CreateSourceAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");

        await Files.RegisterAsync(Orders(source, description: "The orders finance exports each night."));

        var dataset = (await Sources.GetDatasetAsync(source.Id, "orders"))!;
        Assert.Equal(new SqlObjectName($"ingest_{source.Id}", "orders"), dataset.BackingRelation);
        Assert.Equal(
            new[] { "order_id", "customer", "amount", "ordered_on", "_source_file", "_loaded_at" }, ColumnNames(dataset.Columns));
        Assert.Equal(
            new[]
            {
                SqlDataKind.Int64, SqlDataKind.String, SqlDataKind.Decimal, SqlDataKind.Date, SqlDataKind.String,
                SqlDataKind.DateTimeOffset,
            },
            DataKinds(dataset.Columns));
        Assert.Equal("The orders finance exports each night.", dataset.Description);
        Assert.Equal(0, (await Sources.GetRowsAsync(dataset, 10)).TotalRowCount);
        Assert.Empty(await Sources.GetProblemsAsync(dataset));
        Assert.Null(await Sources.GetReadRefusalAsync(dataset));

        var file = Assert.Single(await Files.GetFilesAsync(source.Id, "orders"));
        Assert.Equal(("orders_01.csv", DatasetFileState.New, (long?)null), (file.Name, file.State, file.Rows));
        Assert.Empty(await Files.GetLoadsAsync(source.Id, "orders"));
    }

    [Fact]
    public async Task RegisteredDatasetOfFilesIsReadBackAsItWasGiven()
    {
        var source = await CreateSourceAsync();
        var given = Orders(source, delimiter: ';', quote: '\'', description: "Orders.");

        await Files.RegisterAsync(given);

        var read = (await Files.GetAsync(source.Id, "orders"))!;
        Assert.Equal(
            (given.Pattern, given.Delimiter, given.Quote, given.HasHeader, given.Description),
            (read.Pattern, read.Delimiter, read.Quote, read.HasHeader, read.Description));
        Assert.Equal(
            given.Columns.Select(column => (column.Column.Name.Name, column.Column.DataKind, column.Header, column.Position)),
            read.Columns.Select(column => (column.Column.Name.Name, column.Column.DataKind, column.Header, column.Position)));
        Assert.False(read.Columns[0].Column.IsNullable);
    }

    [Fact]
    public async Task DatasetThatIsNotOfFilesIsNoDatasetOfFiles()
    {
        var source = await CreateSourceAsync();

        Assert.Null(await Files.GetAsync(source.Id, "orders"));
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental));
        Assert.Equal($"Dataset 'orders' of data source '{source.Id}' is not registered as a dataset of files.", refusal.Message);
    }

    [Fact]
    public async Task FilesAreRegisteredOnlyUnderADirectoryAndATableOnlyUnderADatabase()
    {
        var directory = await CreateSourceAsync();
        var database = new DataSource { Id = Unique("erp") };
        await Sources.CreateAsync(database);

        var files = await Assert.ThrowsAsync<InvalidOperationException>(() => Files.RegisterAsync(Orders(database)));
        var table = await Assert.ThrowsAsync<InvalidOperationException>(() => Sources.RegisterAsync(
            directory.Id, "orders", new SqlObjectName("warehouse", "orders"), [new("order_id")]));

        Assert.Equal(
            $"Data source '{database.Id}' is not a directory, so it has no files and no datasets of files.", files.Message);
        Assert.StartsWith($"Data source '{directory.Id}' is a directory, whose datasets are files.", table.Message);
        Assert.Empty(await Sources.GetRegistrableRelationsAsync(directory));
    }

    [Fact]
    public async Task FileIsADatasetsOnce()
    {
        var source = await RegisterOrdersAsync();
        Write("orders_01.csv", Header);

        var again = await Assert.ThrowsAsync<InvalidOperationException>(() => Files.RegisterAsync(Orders(source)));
        var samePattern = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Files.RegisterAsync(Orders(source, id: "other", pattern: "ORDERS_*.csv")));
        var sameFile = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Files.RegisterAsync(Orders(source, id: "other", pattern: "*.csv")));

        Assert.Equal($"Dataset 'orders' of data source '{source.Id}' is already registered.", again.Message);
        Assert.Equal(
            $"The files ORDERS_*.csv of data source '{source.Id}' are already registered as dataset 'orders'.",
            samePattern.Message);
        Assert.Equal(
            $"Dataset 'other' of data source '{source.Id}' cannot be registered because its pattern takes the file " +
            "orders_01.csv, which is a file of dataset 'orders'.",
            sameFile.Message);
    }

    [Fact]
    public async Task FileThatLacksAColumnOfTheDatasetKeepsItFromBeingRegistered()
    {
        var source = await CreateSourceAsync();
        Write("orders_01.csv", "Order ID,Customer\n1,acme\n");

        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => Files.RegisterAsync(Orders(source)));

        Assert.Equal(
            "File orders_01.csv has no column named 'Amount'. Its first line names: Order ID, Customer.", refusal.Message);
        Assert.Null(await Sources.GetDatasetAsync(source.Id, "orders"));
    }

    [Fact]
    public async Task FilesOfTheDirectoryAreListedWithTheDatasetThatTakesEach()
    {
        var source = await RegisterOrdersAsync();
        Write("orders_01.csv", Header);
        Write("returns.csv", "a,b\n");

        var files = await Files.ListFilesAsync(source.Id);

        Assert.Equal(
            new (string, string?)[] { ("orders_01.csv", "orders"), ("returns.csv", null) },
            files.Select(file => (file.Name, file.DatasetId)).ToArray());
        Assert.Equal(Header.Length, files[0].Size);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero), files[0].ModifiedAt);
    }

    [Fact]
    public async Task StartOfAFileIsShownWithWhatEachColumnCouldBeAndNothingIsKept()
    {
        var source = await CreateSourceAsync();
        Write("stock.txt", "Code;Item Name;In Stock;Price;Counted At;Code\n0042;'Bolt; M8';true;1.50;2026-03-31T13:45:00;a\n0043;Nut;false;;;b\n");

        var whole = (await Files.PreviewAsync(source.Id, "stock.txt", quote: '\''))!;
        var first = (await Files.PreviewAsync(source.Id, "stock.txt", delimiter: ';', quote: '\'', limit: 1))!;
        var unnamed = (await Files.PreviewAsync(source.Id, "stock.txt", quote: '\'', hasHeader: false))!;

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
        Assert.Null(await Files.PreviewAsync(source.Id, "missing.txt"));
        Assert.Null(await Files.PreviewAsync(source.Id, "../stock.txt"));
        await Assert.ThrowsAsync<ArgumentException>(() => Files.PreviewAsync(source.Id, "stock.txt", limit: 0));
        Assert.Null(await Sources.GetDatasetAsync(source.Id, "stock"));
    }

    [Fact]
    public async Task TableBehindADatasetOfFilesIsReadAsTheRelationOfAnyDatasetIsAndNothingElseOfItsSourceIs()
    {
        var source = await RegisterOrdersAsync();
        var dataset = (await Sources.GetDatasetAsync(source.Id, "orders"))!;

        var columns = (await Sources.GetRelationColumnsAsync(source, dataset.BackingRelation))!;

        Assert.Equal(ColumnNames(dataset.Columns), columns.Select(column => column.Name).ToArray());
        Assert.Empty((await Sources.GetRelationConstraintsAsync(source, dataset.BackingRelation))!);
        Assert.Empty((await Sources.GetRelationIndexesAsync(source, dataset.BackingRelation))!);
        Assert.True((await Files.GetStateAsync(source.Id)).Reached);
        await Assert.ThrowsAsync<ArgumentException>(
            () => Sources.GetRelationColumnsAsync(source, new SqlObjectName("data_source_registry", "dataset")));
    }

    [Fact]
    public async Task SourceWhoseDirectoryCannotBeReadSaysSoAndItsDatasetStillListsTheFilesItsLoadsCopied()
    {
        var source = await RegisterOrdersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);
        File.Delete(PathOf("orders_01.csv"));
        Directory.Delete(Path.Combine(_allowed.FullName, "exports"));

        var state = await Files.GetStateAsync(source.Id);
        var copied = await Files.GetCopiedFilesAsync(source.Id, "orders");

        Assert.False(state.Reached);
        Assert.NotNull(state.Error);
        Assert.Equal(("orders_01.csv", DatasetFileState.Loaded, (long?)1), (copied[0].Name, copied[0].State, copied[0].Rows));
        await Assert.ThrowsAnyAsync<IOException>(() => Files.GetFilesAsync(source.Id, "orders"));
    }

    // Loading

    [Fact]
    public async Task IncrementalLoadsCopyNewFilesAndReplaceChangedOnesAndAReloadLeavesWhatTheDirectoryHolds()
    {
        var source = await RegisterOrdersAsync();

        // Monday: one file arrives.
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n2,globex,20,2026-01-03\n");
        var monday = await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);
        Assert.Equal(
            (1, DatasetLoadStatus.Succeeded, 1, 0, 2L, 0L),
            (monday.Number, monday.Status, monday.FilesLoaded, monday.FilesRemoved, monday.RowsAdded, monday.RowsRemoved));

        // Tuesday: another arrives, and only that one is read.
        Write("orders_02.csv", Header + "3,initech,30,2026-01-04\n", minute: 1);
        var tuesday = await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);
        Assert.Equal((2, 1, 1L, 0L), (tuesday.Number, tuesday.FilesLoaded, tuesday.RowsAdded, tuesday.RowsRemoved));

        // Wednesday: the second is written again, and its rows give way to what it holds now.
        Write("orders_02.csv", Header + "3,initech,35,2026-01-04\n4,hooli,40,2026-01-05\n", minute: 2);
        Assert.Equal(
            new[] { DatasetFileState.Loaded, DatasetFileState.Changed },
            (await Files.GetFilesAsync(source.Id, "orders")).Select(file => file.State).ToArray());
        var wednesday = await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);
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
        var thursday = await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);
        Assert.Equal((0, 0, 0L, 0L), (thursday.FilesLoaded, thursday.FilesRemoved, thursday.RowsAdded, thursday.RowsRemoved));
        Assert.Equal(4, (await OrdersAsync(source)).Length);
        var files = await Files.GetFilesAsync(source.Id, "orders");
        Assert.Equal(
            new[]
            {
                ("orders_01.csv", DatasetFileState.Gone, (long?)2, (int?)1),
                ("orders_02.csv", DatasetFileState.Loaded, (long?)2, (int?)3),
            },
            files.Select(file => (file.Name, file.State, file.Rows, file.Load)).ToArray());

        // A reload leaves the dataset holding what the directory holds, and nothing else.
        var reload = await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Reload);
        Assert.Equal(
            (5, DatasetLoadType.Reload, 1, 1, 2L, 4L),
            (reload.Number, reload.Type, reload.FilesLoaded, reload.FilesRemoved, reload.RowsAdded, reload.RowsRemoved));
        Assert.Equal(
            new[] { Order(3, "initech", 35m, "orders_02.csv"), Order(4, "hooli", 40m, "orders_02.csv") },
            await OrdersAsync(source));
        Assert.Equal(
            new[] { 5, 4, 3, 2, 1 },
            (await Files.GetLoadsAsync(source.Id, "orders")).Select(load => load.Number).ToArray());
    }

    [Fact]
    public async Task RowsSayWhichFileTheyCameFromAndWhenTheirLoadStarted()
    {
        var source = await RegisterOrdersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        var first = await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental, new SqlContext { User = "ana" });
        Write("orders_02.csv", Header + "2,globex,20,2026-01-03\n", minute: 1);
        var second = await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);

        var rows = (await RowsAsync(new SqlObjectName(source.Schema, "orders"), "order_id", "_source_file", "_loaded_at"))
            .OrderBy(row => (long)row[0]!)
            .ToArray();

        Assert.Equal(new object?[] { 1L, "orders_01.csv", first.StartedAt }, rows[0]);
        Assert.Equal(new object?[] { 2L, "orders_02.csv", second.StartedAt }, rows[1]);
        Assert.True(second.StartedAt >= first.StartedAt);
        Assert.Equal("ana", (await Files.GetLoadsAsync(source.Id, "orders"))[1].StartedBy);
        var copied = (await Files.GetFilesAsync(source.Id, "orders"))[0];
        Assert.Equal(((long?)1, (DateTimeOffset?)first.StartedAt, (int?)1), (copied.Rows, copied.LoadedAt, copied.Load));
    }

    [Fact]
    public async Task ValuesAreReadAsTheyAreWrittenAndACellWithNothingInItHoldsNoValue()
    {
        var source = await CreateSourceAsync();
        await Files.RegisterAsync(new FileDataset
        {
            SourceId = source.Id,
            Id = "events",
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

        var load = await Files.LoadAsync(source.Id, "events", DatasetLoadType.Incremental);

        Assert.Null(load.Error);
        var rows = (await RowsAsync(new SqlObjectName(source.Schema, "events"), "id", "note", "seen_at", "is_open", "price"))
            .OrderBy(row => (int)row[0]!)
            .ToArray();
        Assert.Equal(new object?[] { 1, "said \"hello\", then\nleft", new DateTime(2026, 3, 31, 13, 45, 0), true, -12.5m }, rows[0]);
        Assert.Equal(new object?[] { 2, null, null, null, null }, rows[1]);
        Assert.Equal(new object?[] { 3, "", new DateTime(2026, 3, 31), false, 7m }, rows[2]);
    }

    [Fact]
    public async Task ColumnIsFoundByItsNameInTheFirstLineWhereverItStandsAndOtherColumnsArePassedOver()
    {
        var source = await RegisterOrdersAsync();
        Write("orders_01.csv", "Region;Amount;Ordered On;Customer;Order ID\nnorth;10.5;2026-01-02;acme;1\n".Replace(';', ','));

        var load = await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);

        Assert.Null(load.Error);
        Assert.Equal(new[] { Order(1, "acme", 10.5m, "orders_01.csv") }, await OrdersAsync(source));
    }

    [Fact]
    public async Task FilesThatDoNotNameTheirColumnsAreReadByPlace()
    {
        var source = await CreateSourceAsync();
        await Files.RegisterAsync(new FileDataset
        {
            SourceId = source.Id,
            Id = "orders",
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

        var load = await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);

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
        var source = await RegisterOrdersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);
        Write("orders_02.csv", text, minute: 1);
        Write("orders_03.csv", Header + "9,umbrella,90,2026-01-09\n", minute: 1);

        var failed = await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);

        Assert.Equal(
            (2, DatasetLoadStatus.Failed, 0, 0L, 0L),
            (failed.Number, failed.Status, failed.FilesLoaded, failed.RowsAdded, failed.RowsRemoved));
        Assert.StartsWith(reason, failed.Error);
        Assert.Equal(new[] { Order(1, "acme", 10.5m, "orders_01.csv") }, await OrdersAsync(source));
        Assert.Equal(
            new[] { DatasetFileState.Loaded, DatasetFileState.New, DatasetFileState.New },
            (await Files.GetFilesAsync(source.Id, "orders")).Select(file => file.State).ToArray());
        Assert.Equal(failed, (await Files.GetLoadsAsync(source.Id, "orders"))[0]);

        // Once the file is put right, the next load copies it and the file that waited behind it.
        Write("orders_02.csv", Header + "3,initech,30,2026-01-04\n", minute: 2);
        var next = await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);
        Assert.Equal((3, DatasetLoadStatus.Succeeded, 2, 2L), (next.Number, next.Status, next.FilesLoaded, next.RowsAdded));
        Assert.Equal(3, (await OrdersAsync(source)).Length);
    }

    [Fact]
    public async Task FileThatIsNotTextInUtf8IsRefused()
    {
        var source = await RegisterOrdersAsync();
        File.WriteAllBytes(PathOf("orders_01.csv"), Encoding.Latin1.GetBytes(Header + "1,caf\u00e9,10.5,2026-01-02\n"));

        var failed = await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);

        Assert.Equal(DatasetLoadStatus.Failed, failed.Status);
        Assert.Equal("File orders_01.csv is not written in UTF-8, which is how the text of a file is read.", failed.Error);
        Assert.Empty(await OrdersAsync(source));
    }

    [Fact]
    public async Task FileWithAMarkOfItsEncodingAndAFileWithNothingInItAreRead()
    {
        var source = await RegisterOrdersAsync();
        File.WriteAllText(PathOf("orders_01.csv"), Header + "1,caf\u00e9,10.5,2026-01-02\n", new UTF8Encoding(true));
        File.WriteAllText(PathOf("orders_02.csv"), Header + "2,\u6771\u4eac,20,2026-01-03\n", Encoding.Unicode);
        File.WriteAllText(PathOf("orders_03.csv"), "");

        var load = await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);

        Assert.Null(load.Error);
        Assert.Equal((3, 2L), (load.FilesLoaded, load.RowsAdded));
        Assert.Equal(
            new[] { Order(1, "caf\u00e9", 10.5m, "orders_01.csv"), Order(2, "\u6771\u4eac", 20m, "orders_02.csv") },
            await OrdersAsync(source));
    }

    [Fact]
    public async Task LoadFromADirectoryThatCannotBeReadFailsAndIsRecorded()
    {
        var source = await RegisterOrdersAsync();
        Directory.Delete(Path.Combine(_allowed.FullName, "exports"));

        var failed = await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Reload);

        Assert.Equal((1, DatasetLoadStatus.Failed), (failed.Number, failed.Status));
        Assert.NotNull(failed.Error);
        Assert.Equal(failed, Assert.Single(await Files.GetLoadsAsync(source.Id, "orders")));
    }

    [Fact]
    public async Task LoadFromADirectoryTheDeploymentNoLongerAllowsFails()
    {
        var source = await RegisterOrdersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");

        var failed = await new FileDatasetController(Controller, new AllowedDirectories([_allowed.FullName + "-other"]))
            .LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);

        Assert.Equal(DatasetLoadStatus.Failed, failed.Status);
        Assert.Contains("is not one this deployment lets be read", failed.Error);
        Assert.Empty(await OrdersAsync(source));

        // Nor is a directory that has become one of the host's own folders, limit or no limit.
        var kept = await new FileDatasetController(Controller, new AllowedDirectories(hostFolders: [_allowed.FullName]))
            .LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);

        Assert.Equal(DatasetLoadStatus.Failed, kept.Status);
        Assert.Contains("one of the host's own folders", kept.Error);
        Assert.Empty(await OrdersAsync(source));
    }

    // Removing

    [Fact]
    public async Task RemovedDatasetOfFilesTakesItsTableAndWhatWasRecordedOfItsLoadsAlongAndLeavesTheFiles()
    {
        var source = await RegisterOrdersAsync();
        Write("orders_01.csv", Header + "1,acme,10.5,2026-01-02\n");
        await Files.LoadAsync(source.Id, "orders", DatasetLoadType.Incremental);
        var table = source.IngestTableOf("orders");

        await Sources.RemoveAsync(source.Id, "orders");

        Assert.Null(await Sources.GetDatasetAsync(source.Id, "orders"));
        Assert.Null(await Files.GetAsync(source.Id, "orders"));
        Assert.False(await Controller.QueryAsync(new ObjectExistsQuery(table, SqlObjectKind.Table)));
        Assert.Empty(await Files.GetLoadsAsync(source.Id, "orders"));
        Assert.True(File.Exists(PathOf("orders_01.csv")));
        Assert.Null(Assert.Single(await Files.ListFilesAsync(source.Id)).DatasetId);

        // The files can be registered again, and the source dropped once it has no dataset.
        await Files.RegisterAsync(Orders(source));
        await Sources.RemoveAsync(source.Id, "orders");
        await Sources.DropAsync(source.Id);
        Assert.Null(await Sources.GetAsync(source.Id));
        Assert.False(await Controller.QueryAsync(new SchemaExistsQuery(source.IngestSchema)));
    }
}
