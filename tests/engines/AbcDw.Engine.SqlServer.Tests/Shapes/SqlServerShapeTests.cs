using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>
/// Shapes on SQL Server: the kinds Geography and Geometry, which it holds in its own types of
/// those names, read and sent as text, and the rule that an area on the earth is the smaller
/// side of its ring.
/// </summary>
/// <remarks>
/// A refresh is one at a time in a database, so the test that runs one has a database of its own.
/// </remarks>
public sealed class SqlServerShapeTests(SqlServerFixture sqlServer)
{
    private ISqlDbController Controller => sqlServer.Controller;

    private static readonly SqlColumnName[] Columns = [new("id"), new("spot"), new("area")];

    /// <summary>A table with a key, a shape on the earth, and a flat shape, and no rows.</summary>
    private static async Task<SqlObjectName> CreateShapesAsync(ISqlDbController database)
    {
        var table = new SqlObjectName("warehouse", SqlEngineFixture.Unique("shapes"));
        await database.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = table,
            Columns =
            [
                new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = new("spot"), DataKind = SqlDataKind.Geography },
                new SqlColumn { Name = new("area"), DataKind = SqlDataKind.Geometry },
            ],
            KeyColumns = [new("id")],
        }));
        return table;
    }

    private static async Task<object?[][]> RowsAsync(ISqlDbController database, SqlObjectName relation, params string[] columns)
    {
        var rows = await database.QueryAsync(new GetRowsQuery(relation, 100)
        {
            Columns = columns.Select(column => new SqlColumnName(column)).ToArray(),
            Sorts = [new SqlSort(new("id"))],
        });
        return rows.Rows.Select(row => row.ToArray()).ToArray();
    }

    [Fact]
    public async Task AShapeIsKeptAndReadBackAsItIsWrittenWhateverWayItWasGiven()
    {
        var table = await CreateShapesAsync(Controller);

        await Controller.ExecuteAsync(new InsertRowsCommand(
            table,
            Columns,
            [
                [1, "point(4.47917 51.9225)", "SRID=28992;POINT(155000 463000)"],
                [2, "POLYGON((4 51,5 51,5 52,4 52,4 51))", "COMPOUNDCURVE(CIRCULARSTRING(0 0,1 1,2 0),(2 0,3 0))"],
                [3, "SRID=4269;LINESTRING (0 0, 1 1 )", "POINT EMPTY"],
                [4, "GEOMETRYCOLLECTION (POINT (1 2 3), LINESTRING (0 0 0, 1 1 1))", "POINT M (1 2 3)"],
                [5, "CIRCULARSTRING (4 51, 4.5 51.5, 5 51)", "LINESTRING ZM (0 0 1 2, 3 4 5 6)"],
                [6, null, null],

                // An area with a hole, both of whose rings run the other way round than they are written.
                [7, "POLYGON ((0 0, 0 10, 10 10, 10 0, 0 0), (4 4, 6 4, 6 6, 4 6, 4 4))", null],
            ]));
        await Controller.ExecuteAsync(new UpdateRowsCommand(table, [new SqlColumnValue(new("spot"), "POINT (-0.12 51.51)")])
        {
            Filters = [new SqlFilter(new("id"), SqlFilterOperator.Equal, 6)],
        });

        // SQL Server holds an arc on the earth, which PostgreSQL does not.
        Assert.Equal(
            new object?[][]
            {
                [1, "POINT (4.47917 51.9225)", "SRID=28992;POINT (155000 463000)"],
                [2, "POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))", "COMPOUNDCURVE (CIRCULARSTRING (0 0, 1 1, 2 0), (2 0, 3 0))"],
                [3, "SRID=4269;LINESTRING (0 0, 1 1)", "POINT EMPTY"],
                [4, "GEOMETRYCOLLECTION Z (POINT Z (1 2 3), LINESTRING Z (0 0 0, 1 1 1))", "POINT M (1 2 3)"],
                [5, "CIRCULARSTRING (4 51, 4.5 51.5, 5 51)", "LINESTRING ZM (0 0 1 2, 3 4 5 6)"],
                [6, "POINT (-0.12 51.51)", null],
                [7, "POLYGON ((0 0, 10 0, 10 10, 0 10, 0 0), (4 4, 4 6, 6 6, 6 4, 4 4))", null],
            },
            await RowsAsync(Controller, table, "id", "spot", "area"));
        Assert.Equal(
            ["1178801"],
            await sqlServer.ReadAsync(
                $"SELECT CAST(ROUND(spot.STArea() / 1e6, 0) AS bigint) FROM {Controller.Dialect.Quote(table)} WHERE id = 7"));
        Assert.Equal(
            ["geography", "geometry"],
            (await Controller.QueryAsync(new GetRelationColumnsQuery(table)))!.Skip(1).Select(column => column.TypeName));

        // What is not a shape, is not on the earth, or is a form SQL Server lacks is refused, and why.
        async Task<string> RefusalAsync(object? spot, object? area) => (await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new InsertRowsCommand(table, Columns, [[9, spot, area]])))).Message;
        Assert.StartsWith(
            "'4.47917, 51.9225' is not a valid value for column 'spot', which holds Geography values, written like " +
            "POINT (4.47917 51.9225).",
            await RefusalAsync("4.47917, 51.9225", null));
        Assert.Contains("The point 51.9225 104.47917 is not on the earth.", await RefusalAsync("POINT (51.9225 104.47917)", null));
        const string held =
            "The forms it has are POINT, LINESTRING, POLYGON, MULTIPOINT, MULTILINESTRING, MULTIPOLYGON, " +
            "GEOMETRYCOLLECTION, CIRCULARSTRING, COMPOUNDCURVE, CURVEPOLYGON. A PostgreSQL database holds the others as well.";
        Assert.Equal(
            $"SQL Server cannot hold a shape of the form TIN or TRIANGLE. {held}",
            await RefusalAsync(null, "GEOMETRYCOLLECTION (TIN (((0 0, 0 1, 1 0, 0 0))), TRIANGLE ((0 0, 0 9, 9 0, 0 0)))"));
        Assert.Equal(
            $"SQL Server cannot hold a shape of the form MULTICURVE. {held}",
            await RefusalAsync(null, "MULTICURVE ((0 0, 5 5), CIRCULARSTRING (4 0, 4 4, 8 4))"));
        Assert.Equal(7, (await RowsAsync(Controller, table, "id")).Length);
    }

    [Fact]
    public async Task AnAreaOnTheEarthIsTheSmallerSideOfItsRingWhicheverWayRoundTheRingIsWritten()
    {
        var table = await CreateShapesAsync(Controller);
        var name = Controller.Dialect.Quote(table);

        // The same four corners, written both ways round, are the same area once they are kept.
        await Controller.ExecuteAsync(new InsertRowsCommand(
            table,
            Columns,
            [
                [1, "POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))", null],
                [2, "POLYGON ((4 51, 4 52, 5 52, 5 51, 4 51))", null],
            ]));
        Assert.Equal(
            ["1:7726:1", "2:7726:1"],
            await sqlServer.ReadAsync(
                $"""
                SELECT CONCAT(a.id, ':', CAST(ROUND(a.spot.STArea() / 1e6, 0) AS int), ':', a.spot.STEquals(b.spot))
                FROM {name} a CROSS JOIN {name} b WHERE b.id = 1 ORDER BY a.id
                """));
        Assert.All(await RowsAsync(Controller, table, "spot"), row => Assert.StartsWith("POLYGON ((", (string)row[0]!));

        // One that something else put there as the larger side is refused when it is read, and the rest of its table is not.
        await sqlServer.ExecuteAsync(
            $"INSERT INTO {name} (id, spot) VALUES (3, geography::STGeomFromText('POLYGON((4 51, 4 52, 5 52, 5 51, 4 51))', 4326))");
        var refusal = await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => RowsAsync(Controller, table, "id", "spot"));
        Assert.Equal(
            "A shape of column spot covers more than half the earth. An area on the earth is the smaller side of its ring " +
            "here, whichever way round the ring is written.",
            refusal.Message);
        Assert.Equal(3, (await RowsAsync(Controller, table, "id")).Length);
    }

    [Fact]
    public async Task AColumnOfSqlServersOwnTypesForShapesIsReadAsAShapeAndOneOfAnotherTypeMadeInDotNetIsNot()
    {
        var table = new SqlObjectName("warehouse", SqlEngineFixture.Unique("places"));
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{table.Schema}].[{table.Name}] (id int, spot geography, floor_plan geometry, branch hierarchyid);
            INSERT INTO [{table.Schema}].[{table.Name}] VALUES
                (1, geography::Point(51.9225, 4.47917, 4326), geometry::STGeomFromText('POINT (1 2 NULL 4)', 28992), '/1/'),
                (2, geography::STGeomFromText('POINT (4.4 51.9 12.5)', 4269), geometry::STGeomFromText('POINT EMPTY', 0), NULL);
            """);

        var columns = (await Controller.QueryAsync(new GetRelationColumnsQuery(table)))!;

        Assert.Equal(
            ["id:int:Int32:", "spot:geography:Geography:", "floor_plan:geometry:Geometry:", "branch:hierarchyid::No data kind represents its type, hierarchyid."],
            columns.Select(column => $"{column.Name}:{column.TypeName}:{column.Column?.DataKind}:{column.Unusable}"));
        Assert.All(columns, column => Assert.Null(column.Readings));
        Assert.Equal(
            new object?[][]
            {
                [1, "POINT (4.47917 51.9225)", "SRID=28992;POINT M (1 2 4)"],
                [2, "SRID=4269;POINT Z (4.4 51.9 12.5)", "POINT EMPTY"],
            },
            await RowsAsync(Controller, table, "id", "spot", "floor_plan"));

        // A query that returns shapes says their kinds.
        var from = Controller.Dialect.Quote(table);
        var described = await Controller.QueryAsync(new GetQueryColumnsQuery(
            $"SELECT id, spot, floor_plan, spot.STBuffer(10) AS near FROM {from}"));
        Assert.Equal(
            ["id:Int32", "spot:Geography", "floor_plan:Geometry", "near:Geography"],
            described.Select(column => $"{column.Name.Name}:{column.DataKind}"));
    }

    [Fact]
    public async Task ADatasetAndATransformationKeepShapesAndLoadThemAgainOnlyWhenTheyChange()
    {
        var database = await sqlServer.CreateSetUpDatabaseAsync();
        var schema = SqlEngineFixture.Unique("landed");
        await database.ExecuteAsync(new CreateSchemaCommand(schema));
        var places = new SqlObjectName(schema, "places");
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{schema}].[places] (id int PRIMARY KEY, spot geography, floor_plan geometry);
            INSERT INTO [{schema}].[places] VALUES
                (1, geography::Point(51.9225, 4.47917, 4326), geometry::STGeomFromText('LINESTRING (0 0, 3 4)', 28992)),
                (2, NULL, geometry::STGeomFromText('CIRCULARSTRING (0 0, 1 1, 2 0)', 0));
            """,
            database.Connection.Database);
        var sources = new DataSourceController(database);
        var databases = new DatabaseSourceController(database);
        var source = new DataSource { Id = SqlEngineFixture.Unique("erp") };
        await databases.CreateAsync(source);

        await databases.RegisterAsync(source.Id, "places", places, [new("id"), new("spot"), new("floor_plan")]);

        var dataset = (await sources.GetDatasetAsync(source.Id, "places"))!;
        Assert.Equal(
            [SqlDataKind.Int32, SqlDataKind.Geography, SqlDataKind.Geometry], dataset.Columns.Select(column => column.DataKind));
        Assert.Equal(
            new object?[][]
            {
                [1, "POINT (4.47917 51.9225)", "SRID=28992;LINESTRING (0 0, 3 4)"],
                [2, null, "CIRCULARSTRING (0 0, 1 1, 2 0)"],
            },
            (await sources.GetRowsAsync(dataset, 10)).Rows.Select(row => row.ToArray()).ToArray());
        Assert.Empty(await sources.GetProblemsAsync(dataset));

        var kept = new DataTransformation
        {
            Id = SqlEngineFixture.Unique("places"),
            InputSql = $"SELECT id, spot, floor_plan FROM {source.Schema}.places",
            Columns =
            [
                new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = new("spot"), DataKind = SqlDataKind.Geography },
                new SqlColumn { Name = new("floor_plan"), DataKind = SqlDataKind.Geometry },
            ],
            MergeKeyColumns = [new("id")],
        };
        await new DataTransformationController(database).RegisterAsync(kept);
        var refreshes = new DataRefreshController(database);

        var first = await refreshes.RefreshAsync(kept.Id);
        var again = await refreshes.RefreshAsync(kept.Id);
        await sqlServer.ExecuteAsync(
            $"UPDATE [{schema}].[places] SET spot = geography::Point(52.52, 13.4, 4326) WHERE id = 2", database.Connection.Database);
        var changed = await refreshes.RefreshAsync(kept.Id);

        Assert.All(new[] { first, again, changed }, run => Assert.Null(run.Executions[0].Reason));
        Assert.All(new[] { first, again, changed }, run => Assert.Equal(DataRefreshStatus.Succeeded, run.Status));
        (long?, long?, long?) Counts(DataRefreshRun run) =>
            (run.Executions[0].RowsRead, run.Executions[0].RowsAdded, run.Executions[0].RowsChanged);
        Assert.Equal((2L, 2L, 0L), Counts(first));
        Assert.Equal((2L, 0L, 0L), Counts(again));
        Assert.Equal((2L, 0L, 1L), Counts(changed));
        Assert.Equal(
            new object?[][]
            {
                [1, "POINT (4.47917 51.9225)", "SRID=28992;LINESTRING (0 0, 3 4)"],
                [2, "POINT (13.4 52.52)", "CIRCULARSTRING (0 0, 1 1, 2 0)"],
            },
            await RowsAsync(database, DataTransformationInternalDefinition.OutputTableOf(kept.Id), "id", "spot", "floor_plan"));
    }
}
