using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>
/// The size a column of a table can be given: a max length for text, and a precision and
/// scale for decimal numbers.
/// </summary>
public abstract class ColumnSizeContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    private static SqlColumn Text(string name, int? maxLength = null, bool isNullable = true) =>
        new() { Name = new(name), DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    private static SqlColumn Number(string name, int? precision = null, int? scale = null) =>
        new() { Name = new(name), DataKind = SqlDataKind.Decimal, Precision = precision, Scale = scale };

    private static SqlColumn Id(string name) => new() { Name = new(name), DataKind = SqlDataKind.Int64, IsNullable = false };

    private static SqlObjectName NewName(string prefix) => new("warehouse", Unique(prefix));

    private static SqlForeignKey ForeignKey(string column, SqlObjectName referencedTable, string referencedColumn) => new()
    {
        Name = Unique("fk"),
        Columns = [new(column)],
        ReferencedTable = referencedTable,
        ReferencedColumns = [new(referencedColumn)],
    };

    /// <summary>The size of a column: its max length, its precision, and its scale, each null when it has none.</summary>
    private static (int? MaxLength, int? Precision, int? Scale) Size(
        int? maxLength = null, int? precision = null, int? scale = null) => (maxLength, precision, scale);

    private static readonly (int? MaxLength, int? Precision, int? Scale) DefaultDecimal =
        Size(precision: SqlColumnRules.DefaultPrecision, scale: SqlColumnRules.DefaultScale);

    private Task<bool> ExistsAsync(SqlObjectName table) =>
        Controller.QueryAsync(new ObjectExistsQuery(table, SqlObjectKind.Table));

    /// <summary>The size of each column of a table as it is in the database, by column name.</summary>
    private async Task<Dictionary<string, (int? MaxLength, int? Precision, int? Scale)>> SizesAsync(SqlObjectName table)
    {
        var read = await Controller.QueryAsync(new GetTableQuery(table));
        Assert.NotNull(read);
        return read.Columns.ToDictionary(
            column => column.Name.Name, column => (column.MaxLength, column.Precision, column.Scale));
    }

    /// <summary>Creates a countries table keyed on a text <c>code</c> of at most three characters.</summary>
    private async Task<SqlObjectName> CreateCountriesAsync()
    {
        var countries = NewName("countries");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = countries,
            Columns = [Text("code", 3), Text("name")],
            KeyColumns = [new("code")],
        }));
        return countries;
    }

    [Fact]
    public async Task SizesReadBackAsGivenAndADecimalWithoutOneGetsTheDefault()
    {
        var products = NewName("products");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = products,
            Columns =
            [
                Text("sku", 12), Text("name"), Text("note", SqlColumnRules.LongestMaxLength),
                Number("price", 10, 2), Number("rate"), Number("weight", 38, 0), Number("share", 5, 5),
                new SqlColumn { Name = new("stock"), DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [new("sku")],
        }));

        var sizes = await SizesAsync(products);

        Assert.Equal(Size(maxLength: 12), sizes["sku"]);
        Assert.Equal(Size(), sizes["name"]);
        Assert.Equal(Size(maxLength: 4000), sizes["note"]);
        Assert.Equal(Size(precision: 10, scale: 2), sizes["price"]);
        Assert.Equal(DefaultDecimal, sizes["rate"]);
        Assert.Equal(Size(precision: 38, scale: 0), sizes["weight"]);
        Assert.Equal(Size(precision: 5, scale: 5), sizes["share"]);
        Assert.Equal(Size(), sizes["stock"]);
    }

    [Fact]
    public async Task TextColumnOfAKeyAnIndexOrAForeignKeyThatHasNoMaxLengthIsCreatedWithOne()
    {
        var countries = NewName("countries");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = countries,
            Columns = [Text("code", 3), Text("name"), Text("note")],
            KeyColumns = [new("code")],
            Indexes = [new SqlIndex { Name = Unique("ux"), KeyColumns = [new SqlSort(new("name"))], IsUnique = true }],
        }));
        var cities = NewName("cities");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = cities,
            Columns = [Text("city"), Text("country"), Text("country_name"), Text("region"), Text("mayor")],
            KeyColumns = [new("city")],
            Indexes =
            [
                new SqlIndex
                {
                    Name = Unique("ix"),
                    KeyColumns = [new SqlSort(new("region"))],
                    IncludedColumns = [new("mayor")],
                },
            ],
            ForeignKeys = [ForeignKey("country", countries, "code"), ForeignKey("country_name", countries, "name")],
        }));

        var country = await SizesAsync(countries);
        var city = await SizesAsync(cities);

        // The most that can be indexed, unless the column says less.
        Assert.Equal(3, country["code"].MaxLength);
        Assert.Equal(SqlColumnRules.MaxIndexedLength, country["name"].MaxLength);
        Assert.Null(country["note"].MaxLength);
        Assert.Equal(SqlColumnRules.MaxIndexedLength, city["city"].MaxLength);
        Assert.Equal(SqlColumnRules.MaxIndexedLength, city["region"].MaxLength);

        // A column of a foreign key takes the size of the column it refers to.
        Assert.Equal(3, city["country"].MaxLength);
        Assert.Equal(SqlColumnRules.MaxIndexedLength, city["country_name"].MaxLength);

        // A column that an index only carries along is not part of its key.
        Assert.Null(city["mayor"].MaxLength);
    }

    [Fact]
    public async Task ValueThatDoesNotFitIsRefusedByEveryRowCommandAndOneThatFitsIsKept()
    {
        var products = NewName("products");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = products,
            Columns = [Text("sku", 4), Text("name", 10), Number("price", 6, 2), Number("rate")],
            KeyColumns = [new("sku")],
        }));
        SqlColumnName[] columns = [new("sku"), new("name"), new("price"), new("rate")];
        Task InsertAsync(params object?[] row) => Controller.ExecuteAsync(new InsertRowsCommand(products, columns, [row]));

        await InsertAsync("ABCD", "Ærø 用户 ok", 1234.50m, 0.1234567891m);

        // Text is measured in characters; a number in digits on each side of its decimal point.
        var tooLong = await Assert.ThrowsAsync<ArgumentException>(() => InsertAsync("ABCDE", null, null, null));
        Assert.Contains("'sku'", tooLong.Message);
        Assert.Contains("5 characters", tooLong.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => InsertAsync("B", "eleven char", null, null));
        var tooLarge = await Assert.ThrowsAsync<ArgumentException>(() => InsertAsync("C", null, 12345.00m, null));
        Assert.Contains("'price'", tooLarge.Message);
        var tooFine = await Assert.ThrowsAsync<ArgumentException>(() => InsertAsync("D", null, 1.005m, null));
        Assert.Contains("3 decimal places", tooFine.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => InsertAsync("E", null, null, 0.12345678901m));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new UpsertRowsCommand(products, columns, [["ABCD", "far too long a name", 1m, 1m]])));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new UpdateRowsCommand(products, [new SqlColumnValue(new("price"), 1.999m)]) { AllRows = true }));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new UpdateRowsCommand(products, [new SqlColumnValue(new("sku"), "TOOLONG")]) { AllRows = true }));

        // Zeros that carry no value do not count, and a filter can compare with anything.
        await Controller.ExecuteAsync(
            new UpdateRowsCommand(products, [new SqlColumnValue(new("price"), 9999.9900m)]) { AllRows = true });
        var found = await Controller.QueryAsync(new GetRowsQuery(products, 10)
        {
            Filters =
            [
                new SqlFilter(new("sku"), SqlFilterOperator.NotEqual, "LONGER THAN FOUR"),
                new SqlFilter(new("price"), SqlFilterOperator.GreaterThan, 0.00001m),
            ],
        });

        var row = Assert.Single(found.Rows);
        Assert.Equal(new object?[] { "ABCD", "Ærø 用户 ok", 9999.99m, 0.1234567891m }, row.ToArray());
    }

    [Fact]
    public async Task TextKeyWithNoMaxLengthHoldsWhatCanBeIndexedAndNoMore()
    {
        var notes = NewName("notes");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = notes,
            Columns = [Text("title"), Text("body")],
            KeyColumns = [new("title")],
        }));
        var longest = new string('x', SqlColumnRules.MaxIndexedLength);

        await Engine.InsertRowsAsync(notes, ["title", "body"], [longest, new string('y', 5000)]);
        var error = await Assert.ThrowsAsync<ArgumentException>(
            () => Engine.InsertRowsAsync(notes, ["title", "body"], [longest + "x", "short"]));

        Assert.Contains("451 characters", error.Message);
        Assert.Equal(new object?[] { longest }, Assert.Single(await RowsAsync(notes, "title")));
    }

    [Fact]
    public async Task AddedColumnHasTheSizeItAsksFor()
    {
        var products = NewName("products");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable { Name = products, Columns = [Id("id")] }));

        await Controller.ExecuteAsync(new AlterTableCommand(products)
        {
            AddColumns = [Text("code", 10), Text("note"), Number("amount", 12, 4), Number("rate")],
        });
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new AlterTableCommand(products)
        {
            AddColumns = [new SqlColumn { Name = new("stock"), DataKind = SqlDataKind.Int32, MaxLength = 10 }],
        }));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new AlterTableCommand(products)
        {
            AddColumns = [Number("share", 5, 6)],
        }));

        var sizes = await SizesAsync(products);
        Assert.Equal(new[] { "id", "code", "note", "amount", "rate" }, sizes.Keys.ToArray());
        Assert.Equal(Size(maxLength: 10), sizes["code"]);
        Assert.Equal(Size(), sizes["note"]);
        Assert.Equal(Size(precision: 12, scale: 4), sizes["amount"]);
        Assert.Equal(DefaultDecimal, sizes["rate"]);
        await Assert.ThrowsAsync<ArgumentException>(
            () => Engine.InsertRowsAsync(products, ["id", "code"], [1L, "eleven char"]));
    }

    public static TheoryData<string> InvalidSizes => new()
    {
        "max length on a number", "max length of zero", "max length too long", "precision without scale",
        "scale without precision", "precision too large", "precision of zero", "scale over precision",
        "negative scale", "precision on text", "key text too long", "index key text too long",
    };

    [Theory]
    [MemberData(nameof(InvalidSizes))]
    public async Task SizeThatBreaksARuleIsRejectedBeforeAnythingIsCreated(string what)
    {
        var name = NewName("invalid");
        var column = what switch
        {
            "max length on a number" => new SqlColumn { Name = new("c"), DataKind = SqlDataKind.Int32, MaxLength = 10 },
            "max length of zero" => Text("c", 0),
            "max length too long" => Text("c", SqlColumnRules.LongestMaxLength + 1),
            "precision without scale" => Number("c", 10),
            "scale without precision" => Number("c", null, 2),
            "precision too large" => Number("c", SqlColumnRules.MaxPrecision + 1, 0),
            "precision of zero" => Number("c", 0, 0),
            "scale over precision" => Number("c", 4, 5),
            "negative scale" => Number("c", 4, -1),
            "precision on text" => new SqlColumn { Name = new("c"), DataKind = SqlDataKind.String, Precision = 4, Scale = 0 },
            _ => Text("c", SqlColumnRules.MaxIndexedLength + 1),
        };
        var table = new SqlTable
        {
            Name = name,
            Columns = [column],
            KeyColumns = what == "key text too long" ? [new("c")] : [],
            Indexes = what == "index key text too long"
                ? [new SqlIndex { Name = Unique("ix"), KeyColumns = [new SqlSort(new("c"))] }]
                : [],
        };

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new CreateTableCommand(table)));

        Assert.False(await ExistsAsync(name));
    }

    [Fact]
    public async Task TextTooLongToIndexCannotBeIndexedLaterEither()
    {
        var notes = NewName("notes");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = notes,
            Columns = [Id("id"), Text("body", SqlColumnRules.MaxIndexedLength + 1), Text("title", SqlColumnRules.MaxIndexedLength)],
        }));
        var index = new SqlIndex { Name = Unique("ix"), KeyColumns = [new SqlSort(new("body"))] };

        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(new CreateIndexCommand(notes, index)));
        await Controller.ExecuteAsync(new CreateIndexCommand(notes, new SqlIndex
        {
            Name = Unique("ix"),
            KeyColumns = [new SqlSort(new("title"))],
            // A column that is only carried along can be any length.
            IncludedColumns = [new("body")],
        }));

        Assert.Null(await Controller.QueryAsync(new GetIndexQuery(notes, index.Name)));
        Assert.Equal(SqlColumnRules.MaxIndexedLength + 1, (await SizesAsync(notes))["body"].MaxLength);
    }

    [Fact]
    public async Task ForeignKeyColumnMustBeTheSameSizeAsTheColumnItRefersTo()
    {
        var countries = await CreateCountriesAsync();
        var prices = NewName("prices");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = prices,
            Columns = [Number("amount", 10, 2), Number("plain")],
            KeyColumns = [new("amount")],
            Indexes = [new SqlIndex { Name = Unique("ux"), KeyColumns = [new SqlSort(new("plain"))], IsUnique = true }],
        }));
        SqlTable Referring(SqlObjectName name, SqlColumn column, SqlObjectName referenced, string referencedColumn) => new()
        {
            Name = name,
            Columns = [Id("id"), column],
            ForeignKeys = [ForeignKey(column.Name.Name, referenced, referencedColumn)],
        };
        var refused = NewName("refused");

        // Created with the table.
        var text = await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new CreateTableCommand(Referring(refused, Text("country", 5), countries, "code"))));
        Assert.Contains("5 characters", text.Message);
        Assert.Contains("at most 3", text.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new CreateTableCommand(Referring(refused, Text("country", 100), countries, "name"))));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new CreateTableCommand(Referring(refused, Number("amount", 12, 2), prices, "amount"))));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new CreateTableCommand(Referring(refused, Number("amount", 10, 3), prices, "amount"))));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new CreateTableCommand(Referring(refused, Number("amount"), prices, "amount"))));
        Assert.False(await ExistsAsync(refused));

        // The same sizes are accepted, given outright or left to the default.
        await Controller.ExecuteAsync(new CreateTableCommand(Referring(NewName("a"), Text("country", 3), countries, "code")));
        await Controller.ExecuteAsync(new CreateTableCommand(Referring(NewName("b"), Number("amount", 10, 2), prices, "amount")));
        await Controller.ExecuteAsync(new CreateTableCommand(Referring(NewName("c"), Number("plain"), prices, "plain")));
        await Controller.ExecuteAsync(new CreateTableCommand(
            Referring(NewName("d"), Number("plain", SqlColumnRules.DefaultPrecision, SqlColumnRules.DefaultScale), prices, "plain")));

        // Added to a table that is there already.
        var existing = NewName("existing");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = existing,
            Columns = [Id("id"), Text("wide", 5), Text("exact", 3), Number("amount", 12, 2)],
        }));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new CreateForeignKeyCommand(existing, ForeignKey("wide", countries, "code"))));
        await Assert.ThrowsAsync<ArgumentException>(() => Controller.ExecuteAsync(
            new CreateForeignKeyCommand(existing, ForeignKey("amount", prices, "amount"))));
        var kept = ForeignKey("exact", countries, "code");
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(existing, kept));

        var read = await Controller.QueryAsync(new GetTableQuery(existing));
        Assert.Equal(kept.Name, Assert.Single(read!.ForeignKeys).Name);
    }

    [Fact]
    public async Task ForeignKeyCanBeAddedLaterToATextColumnWithNoMaxLength()
    {
        var countries = await CreateCountriesAsync();
        await Engine.InsertRowsAsync(countries, ["code", "name"], ["NO", "Norway"]);
        var cities = NewName("cities");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = cities,
            Columns = [Id("id"), Text("country")],
            KeyColumns = [new("id")],
        }));
        await Engine.InsertRowsAsync(cities, ["id", "country"], [1L, "NO"], [2L, null]);

        var foreignKey = ForeignKey("country", countries, "code");
        await Controller.ExecuteAsync(new CreateForeignKeyCommand(cities, foreignKey));

        // The rows that were there are kept, and the column still takes a code that exists.
        Assert.NotNull(await Controller.QueryAsync(new GetForeignKeyQuery(cities, foreignKey.Name)));
        await Engine.InsertRowsAsync(cities, ["id", "country"], [3L, "NO"]);
        Assert.Equal(
            new object?[][] { new object?[] { 1L, "NO" }, new object?[] { 2L, null }, new object?[] { 3L, "NO" } },
            await RowsAsync(cities, "id", "country"));
    }

    [Fact]
    public async Task ViewDoesNotReportTheSizesOfTheColumnsItReads()
    {
        var products = NewName("products");
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = products,
            Columns = [Text("sku", 12), Number("price", 10, 2)],
            KeyColumns = [new("sku")],
        }));
        await Engine.InsertRowsAsync(products, ["sku", "price"], ["A", 1.50m]);
        var view = new SqlObjectName("transform", Unique("v_products"));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT sku, price FROM {products.Schema}.{products.Name}",
        }));

        var read = await Controller.QueryAsync(new GetRowsQuery(view, 10));
        var described = await Controller.QueryAsync(new GetViewQuery(view));
        var fromTable = await Controller.QueryAsync(new GetRowsQuery(products, 10));

        Assert.All(
            [.. read.Columns, .. described!.Columns],
            column => Assert.Equal(Size(), (column.MaxLength, column.Precision, column.Scale)));
        // Read from the table itself, the columns say what they hold.
        Assert.Equal(12, fromTable.Columns[0].MaxLength);
        Assert.Equal(10, fromTable.Columns[1].Precision);
        Assert.Equal(2, fromTable.Columns[1].Scale);
        Assert.Equal(new object?[] { "A", 1.5m }, Assert.Single(read.Rows).ToArray());
    }
}
