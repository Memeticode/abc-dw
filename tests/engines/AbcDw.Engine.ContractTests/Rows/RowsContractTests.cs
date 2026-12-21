using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Engine.ContractTests;

/// <summary>Reading, filtering, sorting, and paging rows with <see cref="GetRowsQuery"/>.</summary>
public abstract class RowsContractTests(SqlEngineFixture engine) : SqlContractTests(engine)
{
    /// <summary>
    /// Creates an orders table with five rows. Order 4 has no customer and order 5 has no amount.
    /// </summary>
    private async Task<SqlObjectName> CreateOrdersAsync()
    {
        var name = new SqlObjectName("warehouse", Unique("orders"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns =
            [
                new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64, IsNullable = false },
                new SqlColumn { Name = new("customer"), DataKind = SqlDataKind.String },
                new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal },
                new SqlColumn { Name = new("ordered_on"), DataKind = SqlDataKind.Date },
                new SqlColumn { Name = new("is_paid"), DataKind = SqlDataKind.Boolean },
            ],
            KeyColumns = [new("order_id")],
        }));
        await Engine.InsertRowsAsync(
            name,
            ["order_id", "customer", "amount", "ordered_on", "is_paid"],
            [1L, "Ada Lovelace", 10.50m, new DateOnly(2026, 1, 5), true],
            [2L, "Grace Hopper", 20.00m, new DateOnly(2026, 1, 6), false],
            [3L, "ada byron", 30.00m, new DateOnly(2026, 1, 7), true],
            [4L, null, 40.00m, new DateOnly(2026, 1, 8), false],
            [5L, "100%_done", null, new DateOnly(2026, 1, 9), true]);
        return name;
    }

    private async Task<long[]> OrderIdsAsync(GetRowsQuery query)
    {
        var result = await Controller.QueryAsync(query with { Columns = [new("order_id")] });
        return result.Rows.Select(row => (long)row[0]!).ToArray();
    }

    private static SqlFilter Filter(string column, SqlFilterOperator op, object? value = null) =>
        new(new SqlColumnName(column), op, value);

    // Reading

    [Fact]
    public async Task ReturnsEveryColumnAndRowInKeyOrderWithTheTotal()
    {
        var orders = await CreateOrdersAsync();

        var result = await Controller.QueryAsync(new GetRowsQuery(orders, limit: 100));

        Assert.Equal(
            new[] { "order_id", "customer", "amount", "ordered_on", "is_paid" },
            result.Columns.Select(column => column.Name.Name).ToArray());
        Assert.Equal(
            new[]
            {
                SqlDataKind.Int64, SqlDataKind.String, SqlDataKind.Decimal, SqlDataKind.Date, SqlDataKind.Boolean,
            },
            result.Columns.Select(column => column.DataKind).ToArray());
        Assert.Equal(5, result.TotalRowCount);
        Assert.Equal(5, result.Rows.Count);
        Assert.Equal(
            new object?[] { 1L, "Ada Lovelace", 10.50m, new DateOnly(2026, 1, 5), true },
            result.Rows[0].ToArray());
        Assert.Equal(new object?[] { 4L, null, 40.00m, new DateOnly(2026, 1, 8), false }, result.Rows[3].ToArray());
    }

    [Fact]
    public async Task ReturnsOnlyTheRequestedColumnsInTheRequestedOrder()
    {
        var orders = await CreateOrdersAsync();

        var result = await Controller.QueryAsync(new GetRowsQuery(orders, limit: 1)
        {
            Columns = [new("amount"), new("order_id")],
        });

        Assert.Equal(new[] { "amount", "order_id" }, result.Columns.Select(column => column.Name.Name).ToArray());
        Assert.Equal(new object?[] { 10.50m, 1L }, result.Rows[0].ToArray());
    }

    [Fact]
    public async Task ReadsRowsFromAView()
    {
        var orders = await CreateOrdersAsync();
        var view = new SqlObjectName("transform", Unique("v_large"));
        await Controller.ExecuteAsync(new CreateOrReplaceViewCommand(new SqlView
        {
            Name = view,
            Definition = $"SELECT order_id, customer FROM {orders.Schema}.{orders.Name} WHERE amount > 15",
        }));

        var result = await Controller.QueryAsync(new GetRowsQuery(view, limit: 100)
        {
            Sorts = [new SqlSort(new("order_id"), Descending: true)],
        });

        Assert.Equal(3, result.TotalRowCount);
        Assert.Equal(new object?[] { 4L, 3L, 2L }, result.Rows.Select(row => row[0]).ToArray());
    }

    [Fact]
    public async Task EveryDataKindReadsBackAsItsDocumentedType()
    {
        var name = new SqlObjectName("warehouse", Unique("all_kinds"));
        var kinds = Kinds;
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = name,
            Columns = kinds.Select(kind => new SqlColumn { Name = new($"c_{kind}"), DataKind = kind }).ToArray(),
        }));
        var values = new Dictionary<SqlDataKind, object>
        {
            [SqlDataKind.Boolean] = true,
            [SqlDataKind.Int16] = (short)16,
            [SqlDataKind.Int32] = 32,
            [SqlDataKind.Int64] = 64L,
            [SqlDataKind.Float32] = 1.5f,
            [SqlDataKind.Float64] = 2.5d,
            [SqlDataKind.Decimal] = 12.34m,
            [SqlDataKind.String] = "text",
            [SqlDataKind.Uuid] = Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff"),
            [SqlDataKind.Binary] = new byte[] { 1, 2 },
            [SqlDataKind.Date] = new DateOnly(2026, 3, 4),
            [SqlDataKind.Time] = new TimeOnly(13, 45, 10),
            [SqlDataKind.DateTime] = new DateTime(2026, 3, 4, 13, 45, 10),
            [SqlDataKind.DateTimeOffset] = new DateTimeOffset(2026, 3, 4, 13, 45, 10, TimeSpan.FromHours(2)),
            [SqlDataKind.JSON] = "[1, 2]",
            [SqlDataKind.Geography] = "POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))",
            [SqlDataKind.Geometry] = "POINT Z (155000 463000 12.5)",
        };
        await Engine.InsertRowsAsync(
            name,
            kinds.Select(kind => $"c_{kind}").ToArray(),
            kinds.Select(kind => (object?)values[kind]).ToArray());

        var result = await Controller.QueryAsync(new GetRowsQuery(name, limit: 1));

        Assert.Equal(kinds, DataKinds(result.Columns));
        var row = result.Rows.Single();
        foreach (var (kind, index) in kinds.Select((kind, index) => (kind, index)))
        {
            // Each value comes back as exactly the type it went in as, apart from the two below.
            if (kind is not (SqlDataKind.DateTime or SqlDataKind.DateTimeOffset or SqlDataKind.JSON))
            {
                Assert.Equal(values[kind], row[index]);
                Assert.IsType(values[kind].GetType(), row[index]);
            }
        }

        // An engine may store JSON without its original spacing, so compare the documents.
        var json = Assert.IsType<string>(row[Array.IndexOf(kinds, SqlDataKind.JSON)]);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("[1, 2]"), JsonNode.Parse(json)), json);

        var dateTime = Assert.IsType<DateTime>(row[Array.IndexOf(kinds, SqlDataKind.DateTime)]);
        Assert.Equal(new DateTime(2026, 3, 4, 13, 45, 10), dateTime);
        Assert.Equal(DateTimeKind.Unspecified, dateTime.Kind);

        // An instant is returned in UTC, whatever offset it was written with.
        var instant = Assert.IsType<DateTimeOffset>(row[Array.IndexOf(kinds, SqlDataKind.DateTimeOffset)]);
        Assert.Equal(new DateTimeOffset(2026, 3, 4, 11, 45, 10, TimeSpan.Zero), instant);
        Assert.Equal(TimeSpan.Zero, instant.Offset);
    }

    [Fact]
    public async Task TableWithAnUnsupportedColumnCanBeReadByLeavingThatColumnOut()
    {
        var name = new SqlObjectName("warehouse", Unique("shapes"));
        await Engine.CreateTableWithUnsupportedColumnAsync(name);

        var result = await Controller.QueryAsync(new GetRowsQuery(name, limit: 10) { Columns = [new("id")] });

        Assert.Equal(new object?[] { 7L }, result.Rows.Single().ToArray());
        await Assert.ThrowsAsync<NotSupportedException>(
            () => Controller.QueryAsync(new GetRowsQuery(name, limit: 10)));
    }

    // Filtering

    [Fact]
    public async Task EqualMatchesOnlyRowsWithThatValue()
    {
        var orders = await CreateOrdersAsync();

        var ids = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Filters = [Filter("customer", SqlFilterOperator.Equal, "Grace Hopper")],
        });

        Assert.Equal(new[] { 2L }, ids);
    }

    [Fact]
    public async Task EqualOnTextIsCaseSensitive()
    {
        var orders = await CreateOrdersAsync();

        var ids = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Filters = [Filter("customer", SqlFilterOperator.Equal, "grace hopper")],
        });
        var others = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Filters = [Filter("customer", SqlFilterOperator.NotEqual, "grace hopper")],
        });

        Assert.Empty(ids);
        Assert.Equal(new[] { 1L, 2L, 3L, 4L, 5L }, others);
    }

    [Fact]
    public async Task NotEqualAlsoMatchesRowsWhereTheColumnIsNull()
    {
        var orders = await CreateOrdersAsync();

        var ids = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Filters = [Filter("customer", SqlFilterOperator.NotEqual, "Grace Hopper")],
        });

        Assert.Equal(new[] { 1L, 3L, 4L, 5L }, ids);
    }

    [Theory]
    [InlineData(SqlFilterOperator.LessThan, new[] { 1L })]
    [InlineData(SqlFilterOperator.LessThanOrEqual, new[] { 1L, 2L })]
    [InlineData(SqlFilterOperator.GreaterThan, new[] { 3L, 4L })]
    [InlineData(SqlFilterOperator.GreaterThanOrEqual, new[] { 2L, 3L, 4L })]
    public async Task RangeOperatorsCompareAgainstTheValue(SqlFilterOperator op, long[] expected)
    {
        var orders = await CreateOrdersAsync();

        // An int is accepted for a decimal column. Order 5 has no amount, so it never matches.
        var ids = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Filters = [Filter("amount", op, 20)],
        });

        Assert.Equal(expected, ids);
    }

    [Fact]
    public async Task DateAndBooleanColumnsCanBeFiltered()
    {
        var orders = await CreateOrdersAsync();

        var ids = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Filters =
            [
                Filter("ordered_on", SqlFilterOperator.GreaterThanOrEqual, new DateOnly(2026, 1, 7)),
                Filter("is_paid", SqlFilterOperator.Equal, true),
            ],
        });

        Assert.Equal(new[] { 3L, 5L }, ids);
    }

    [Fact]
    public async Task ContainsAndStartsWithIgnoreCase()
    {
        var orders = await CreateOrdersAsync();

        var containing = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Filters = [Filter("customer", SqlFilterOperator.Contains, "LOVE")],
        });
        var starting = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Filters = [Filter("customer", SqlFilterOperator.StartsWith, "ADA")],
        });

        Assert.Equal(new[] { 1L }, containing);
        Assert.Equal(new[] { 1L, 3L }, starting);
    }

    [Theory]
    [InlineData("%")]
    [InlineData("_")]
    [InlineData("0%_d")]
    public async Task ContainsTreatsWildcardCharactersAsOrdinaryText(string text)
    {
        var orders = await CreateOrdersAsync();

        var ids = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Filters = [Filter("customer", SqlFilterOperator.Contains, text)],
        });

        Assert.Equal(new[] { 5L }, ids);
    }

    [Fact]
    public async Task NullChecksMatchOnMissingValues()
    {
        var orders = await CreateOrdersAsync();

        var missing = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Filters = [Filter("customer", SqlFilterOperator.IsNull)],
        });
        var present = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Filters = [Filter("customer", SqlFilterOperator.IsNotNull)],
        });

        Assert.Equal(new[] { 4L }, missing);
        Assert.Equal(new[] { 1L, 2L, 3L, 5L }, present);
    }

    [Fact]
    public async Task ARowMustMeetEveryFilter()
    {
        var orders = await CreateOrdersAsync();

        var ids = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Filters =
            [
                Filter("customer", SqlFilterOperator.StartsWith, "ada"),
                Filter("amount", SqlFilterOperator.GreaterThan, 15m),
            ],
        });

        Assert.Equal(new[] { 3L }, ids);
    }

    [Fact]
    public async Task FilterValueIsNeverRunAsSql()
    {
        var orders = await CreateOrdersAsync();

        var result = await Controller.QueryAsync(new GetRowsQuery(orders, limit: 100)
        {
            Filters =
            [
                Filter("customer", SqlFilterOperator.Equal, $"x'; DROP TABLE {orders.Schema}.{orders.Name}; --"),
            ],
        });

        Assert.Empty(result.Rows);
        Assert.True(await Controller.QueryAsync(new ObjectExistsQuery(orders, SqlObjectKind.Table)));
    }

    // Sorting

    [Fact]
    public async Task SortsDescending()
    {
        var orders = await CreateOrdersAsync();

        var ids = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Sorts = [new SqlSort(new("order_id"), Descending: true)],
        });

        Assert.Equal(new[] { 5L, 4L, 3L, 2L, 1L }, ids);
    }

    [Fact]
    public async Task NullSortsAsTheSmallestValue()
    {
        var orders = await CreateOrdersAsync();

        var ascending = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Sorts = [new SqlSort(new("amount"))],
        });
        var descending = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Sorts = [new SqlSort(new("amount"), Descending: true)],
        });

        Assert.Equal(new[] { 5L, 1L, 2L, 3L, 4L }, ascending);
        Assert.Equal(new[] { 4L, 3L, 2L, 1L, 5L }, descending);
    }

    [Fact]
    public async Task LaterSortsBreakTiesInEarlierOnes()
    {
        var orders = await CreateOrdersAsync();

        var ids = await OrderIdsAsync(new GetRowsQuery(orders, limit: 100)
        {
            Sorts = [new SqlSort(new("is_paid")), new SqlSort(new("order_id"), Descending: true)],
        });

        Assert.Equal(new[] { 4L, 2L, 5L, 3L, 1L }, ids);
    }

    // Paging

    [Fact]
    public async Task PagesThroughRowsAndReportsTheTotalOnEveryPage()
    {
        var orders = await CreateOrdersAsync();

        var first = await Controller.QueryAsync(new GetRowsQuery(orders, limit: 2));
        var second = await Controller.QueryAsync(new GetRowsQuery(orders, limit: 2, offset: 2));
        var third = await Controller.QueryAsync(new GetRowsQuery(orders, limit: 2, offset: 4));

        Assert.Equal(new object?[] { 1L, 2L }, first.Rows.Select(row => row[0]).ToArray());
        Assert.Equal(new object?[] { 3L, 4L }, second.Rows.Select(row => row[0]).ToArray());
        Assert.Equal(new object?[] { 5L }, third.Rows.Select(row => row[0]).ToArray());
        Assert.All(new[] { first, second, third }, page => Assert.Equal(5, page.TotalRowCount));
    }

    [Fact]
    public async Task TotalCountsFilteredRowsNotThePage()
    {
        var orders = await CreateOrdersAsync();

        var result = await Controller.QueryAsync(new GetRowsQuery(orders, limit: 1)
        {
            Filters = [Filter("is_paid", SqlFilterOperator.Equal, true)],
        });

        Assert.Single(result.Rows);
        Assert.Equal(3, result.TotalRowCount);
    }

    [Fact]
    public async Task OffsetPastTheEndReturnsNoRowsButStillTheTotal()
    {
        var orders = await CreateOrdersAsync();

        var result = await Controller.QueryAsync(new GetRowsQuery(orders, limit: 10, offset: 50));

        Assert.Empty(result.Rows);
        Assert.Equal(5, result.TotalRowCount);
    }

    // Invalid queries

    [Fact]
    public async Task MissingSourceIsRejected()
    {
        var missing = new SqlObjectName("warehouse", Unique("missing"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetRowsQuery(missing, limit: 10)));
    }

    [Fact]
    public async Task UnknownColumnsAreRejectedWhereverTheyAppear()
    {
        var orders = await CreateOrdersAsync();
        var unknown = new SqlColumnName("no_such_column");

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.QueryAsync(new GetRowsQuery(orders, limit: 10) { Columns = [unknown] }));
        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.QueryAsync(new GetRowsQuery(orders, limit: 10)
            {
                Filters = [new SqlFilter(unknown, SqlFilterOperator.IsNull)],
            }));
        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.QueryAsync(new GetRowsQuery(orders, limit: 10) { Sorts = [new SqlSort(unknown)] }));
    }

    [Fact]
    public async Task FilterValueOfTheWrongTypeIsRejected()
    {
        var orders = await CreateOrdersAsync();

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.QueryAsync(new GetRowsQuery(orders, limit: 10)
            {
                Filters = [Filter("amount", SqlFilterOperator.Equal, "twenty")],
            }));
        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.QueryAsync(new GetRowsQuery(orders, limit: 10)
            {
                Filters = [Filter("customer", SqlFilterOperator.Equal, null)],
            }));
    }

    [Fact]
    public async Task OperatorThatDoesNotFitTheColumnIsRejected()
    {
        var orders = await CreateOrdersAsync();

        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.QueryAsync(new GetRowsQuery(orders, limit: 10)
            {
                Filters = [Filter("amount", SqlFilterOperator.Contains, "2")],
            }));
        await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.QueryAsync(new GetRowsQuery(orders, limit: 10)
            {
                Filters = [Filter("is_paid", SqlFilterOperator.GreaterThan, true)],
            }));
    }
}
