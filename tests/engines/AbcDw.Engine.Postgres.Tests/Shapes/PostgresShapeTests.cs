using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// Shapes on PostgreSQL: the kinds Geography and Geometry, which it holds with the extension
/// PostGIS, wherever that is installed, and the shapes PostgreSQL has by itself, which are
/// read as flat shapes.
/// </summary>
/// <remarks>
/// A refresh is one at a time in a database, so the tests that run one have databases of
/// their own, each with PostGIS installed where the test wants it.
/// </remarks>
public sealed class PostgresShapeTests(PostgresFixture postgres)
{
    private ISqlDbController Controller => postgres.Controller;

    /// <summary>
    /// A database of its own that is set up, with PostGIS installed in the schema named, in the
    /// schema PostgreSQL picks when none is, or not at all. A schema that is made for it is
    /// opened to every role, as the one PostgreSQL picks is from the start: what runs as a role
    /// of AbcDw's uses the types that are in it.
    /// </summary>
    private async Task<ISqlDbController> CreateDatabaseAsync(bool withPostGis, string? schema = null)
    {
        var database = await postgres.CreateSetUpDatabaseAsync();
        if (withPostGis)
        {
            await postgres.ExecuteAsync(
                schema is null
                    ? "CREATE EXTENSION postgis"
                    : $"CREATE SCHEMA {schema}; CREATE EXTENSION postgis SCHEMA {schema}; GRANT USAGE ON SCHEMA {schema} TO PUBLIC",
                database.Connection.Database);
        }

        return database;
    }

    /// <summary>
    /// A table <c>places</c> in a schema of its own, with a column of each type that is read as
    /// a shape and one that is not, and two rows.
    /// </summary>
    private async Task<SqlObjectName> CreatePlacesAsync(ISqlDbController database, string postGis = "public")
    {
        var schema = SqlEngineFixture.Unique("landed");
        await database.ExecuteAsync(new CreateSchemaCommand(schema));
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".places (
                id integer PRIMARY KEY, spot {postGis}.geography(Point, 4326), area {postGis}.geometry,
                here point, way path, plot polygon, frame box);
            INSERT INTO "{schema}".places VALUES
                (1, 'POINT(4.47917 51.9225)', 'SRID=28992;POLYGON((0 0,10 0,10 10,0 0))',
                 point(-122.33, 47.61), '[(0,0),(3,4)]', '((0,0),(4,0),(4,4))', '((0,0),(1,1))'),
                (2, NULL, 'CIRCULARSTRING Z (0 0 1,1 1 1,2 0 1)', NULL, NULL, NULL, NULL);
            """,
            database.Connection.Database);
        return new SqlObjectName(schema, "places");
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
    public async Task ColumnsOfTheTypesOfPostGisAndOfPostgreSqlsOwnShapesAreReadAsShapes()
    {
        var places = await CreatePlacesAsync(Controller);

        var columns = (await Controller.QueryAsync(new GetRelationColumnsQuery(places)))!;

        Assert.Equal(
            [
                "id:int4:Int32", "spot:geography:Geography", "area:geometry:Geometry", "here:point:Geometry",
                "way:path:Geometry", "plot:polygon:Geometry", "frame:box:",
            ],
            columns.Select(column => $"{column.Name}:{column.TypeName}:{column.Column?.DataKind}"));
        Assert.Equal("No data kind represents its type, box.", columns[6].Unusable);

        // Each is read as a shape is written, whatever it is kept as.
        Assert.Equal(
            new object?[][]
            {
                [
                    1, "POINT (4.47917 51.9225)", "SRID=28992;POLYGON ((0 0, 10 0, 10 10, 0 0))", "POINT (-122.33 47.61)",
                    "LINESTRING (0 0, 3 4)", "POLYGON ((0 0, 4 0, 4 4, 0 0))",
                ],
                [2, null, "CIRCULARSTRING Z (0 0 1, 1 1 1, 2 0 1)", null, null, null],
            },
            await RowsAsync(Controller, places, "id", "spot", "area", "here", "way", "plot"));
    }

    [Fact]
    public async Task AShapeIsKeptAndReadBackAsItIsWrittenWhateverWayItWasGiven()
    {
        var table = new SqlObjectName("warehouse", SqlEngineFixture.Unique("shapes"));
        await Controller.ExecuteAsync(new CreateTableCommand(new SqlTable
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
        SqlColumnName[] columns = [new("id"), new("spot"), new("area")];

        await Controller.ExecuteAsync(new InsertRowsCommand(
            table,
            columns,
            [
                [1, "point(4.47917 51.9225)", "SRID=28992;POINT(155000 463000)"],
                [2, "POLYGON((4 51,5 51,5 52,4 52,4 51))", "MULTICURVE((0 0,5 5),CIRCULARSTRING(4 0,4 4,8 4))"],
                [3, "SRID=4269;LINESTRING (0 0, 1 1 )", "POINT EMPTY"],
                [4, "GEOMETRYCOLLECTION (POINT (1 2 3), LINESTRING (0 0 0, 1 1 1))", "POINT M (1 2 3)"],
                [5, null, null],

                // An area with a hole, both of whose rings run the other way round than they are written.
                [6, "POLYGON ((0 0, 0 10, 10 10, 10 0, 0 0), (4 4, 6 4, 6 6, 4 6, 4 4))", null],
            ]));
        await Controller.ExecuteAsync(new UpdateRowsCommand(table, [new SqlColumnValue(new("spot"), "POINT (-0.12 51.51)")])
        {
            Filters = [new SqlFilter(new("id"), SqlFilterOperator.Equal, 5)],
        });

        Assert.Equal(
            new object?[][]
            {
                [1, "POINT (4.47917 51.9225)", "SRID=28992;POINT (155000 463000)"],
                [2, "POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))", "MULTICURVE ((0 0, 5 5), CIRCULARSTRING (4 0, 4 4, 8 4))"],
                [3, "SRID=4269;LINESTRING (0 0, 1 1)", "POINT EMPTY"],
                [4, "GEOMETRYCOLLECTION Z (POINT Z (1 2 3), LINESTRING Z (0 0 0, 1 1 1))", "POINT M (1 2 3)"],
                [5, "POINT (-0.12 51.51)", null],
                [6, "POLYGON ((0 0, 10 0, 10 10, 0 10, 0 0), (4 4, 4 6, 6 6, 6 4, 4 4))", null],
            },
            await RowsAsync(Controller, table, "id", "spot", "area"));

        // What is not a shape, is not on the earth, or is more than PostgreSQL holds on the earth is refused, and why.
        async Task<string> RefusalAsync(object spot) => (await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new InsertRowsCommand(table, columns, [[9, spot, null]])))).Message;
        Assert.StartsWith(
            "'4.47917, 51.9225' is not a valid value for column 'spot', which holds Geography values, written like " +
            "POINT (4.47917 51.9225).",
            await RefusalAsync("4.47917, 51.9225"));
        Assert.Contains("The point 51.9225 104.47917 is not on the earth.", await RefusalAsync("POINT (51.9225 104.47917)"));
        Assert.Equal(
            "PostgreSQL cannot hold a shape on the earth that has an arc in it, such as a CIRCULARSTRING. Only a flat " +
            "shape, a Geometry value, can have one here.",
            await RefusalAsync("CIRCULARSTRING (4 51, 4.5 51.5, 5 51)"));
        Assert.Equal(6, (await RowsAsync(Controller, table, "id")).Length);
    }

    [Fact]
    public async Task AQueryThatReturnsShapesSaysTheirKinds()
    {
        var places = await CreatePlacesAsync(Controller);
        var from = Controller.Dialect.Quote(places);

        var columns = await Controller.QueryAsync(new GetQueryColumnsQuery(
            $"SELECT id, spot, area, here::geometry AS here, ST_Centroid(area)::geography AS middle FROM {from}"));

        Assert.Equal(
            ["id:Int32", "spot:Geography", "area:Geometry", "here:Geometry", "middle:Geography"],
            columns.Select(column => $"{column.Name.Name}:{column.DataKind}"));

        // One of PostgreSQL's own shapes is a shape once the query says it is one of PostGIS.
        var own = await Assert.ThrowsAsync<NotSupportedException>(
            () => Controller.QueryAsync(new GetQueryColumnsQuery($"SELECT here FROM {from}")));
        Assert.Contains("'point'", own.Message);
    }

    [Fact]
    public async Task WhatPostGisBroughtWithItIsNotListedAmongTheRelations()
    {
        var places = await CreatePlacesAsync(Controller);

        var relations = await Controller.QueryAsync(new GetRelationsQuery());

        Assert.Contains(relations, relation => relation.Name == places);
        Assert.DoesNotContain(
            relations, relation => relation.Name.Name is "spatial_ref_sys" or "geometry_columns" or "geography_columns");
        Assert.Equal(
            "3",
            await postgres.ScalarAsync(
                "SELECT count(*) FROM pg_class WHERE relname IN ('spatial_ref_sys', 'geometry_columns', 'geography_columns')"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("gis")]
    public async Task ADatasetAndATransformationKeepShapesWhereverPostGisIsInstalled(string? schema)
    {
        var database = await CreateDatabaseAsync(withPostGis: true, schema);
        var postGis = schema ?? "public";
        var places = await CreatePlacesAsync(database, postGis);
        var sources = new DataSourceController(database);
        var databases = new DatabaseSourceController(database);
        var source = new DataSource { Id = SqlEngineFixture.Unique("erp") };
        await databases.CreateAsync(source);

        await databases.RegisterAsync(source.Id, "places", places, [new("id"), new("spot"), new("area"), new("here")]);

        // The view hands each column over as the type PostGIS has for its kind, also the one
        // the table keeps as a point of PostgreSQL's own.
        var dataset = (await sources.GetDatasetAsync(source.Id, "places"))!;
        Assert.Equal(
            [SqlDataKind.Int32, SqlDataKind.Geography, SqlDataKind.Geometry, SqlDataKind.Geometry],
            dataset.Columns.Select(column => column.DataKind));
        Assert.Equal(
            ["integer", $"{postGis}.geography", $"{postGis}.geometry", $"{postGis}.geometry"],
            await postgres.ReadAsync(
                $"""
                SELECT CASE WHEN t.typnamespace = 'pg_catalog'::regnamespace THEN '' ELSE t.typnamespace::regnamespace::text || '.' END
                       || CASE t.typname WHEN 'int4' THEN 'integer' ELSE t.typname END
                FROM pg_attribute a JOIN pg_type t ON t.oid = a.atttypid
                WHERE a.attrelid = '{source.Schema}.places'::regclass AND a.attnum > 0 ORDER BY a.attnum
                """,
                database.Connection.Database));
        var read = await sources.GetRowsAsync(dataset, 10);
        Assert.Equal(
            new object?[][]
            {
                [1, "POINT (4.47917 51.9225)", "SRID=28992;POLYGON ((0 0, 10 0, 10 10, 0 0))", "POINT (-122.33 47.61)"],
                [2, null, "CIRCULARSTRING Z (0 0 1, 1 1 1, 2 0 1)", null],
            },
            read.Rows.Select(row => row.ToArray()).ToArray());
        Assert.Empty(await sources.GetProblemsAsync(dataset));

        // A transformation's table is loaded by a procedure that runs as a role, which finds
        // nothing of PostGIS by its name alone.
        var kept = new DataTransformation
        {
            Id = SqlEngineFixture.Unique("places"),
            InputSql = $"SELECT id, spot, here FROM {source.Schema}.places",
            Columns =
            [
                new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = new("spot"), DataKind = SqlDataKind.Geography },
                new SqlColumn { Name = new("here"), DataKind = SqlDataKind.Geometry },
            ],
            MergeKeyColumns = [new("id")],
        };
        await new DataTransformationController(database).RegisterAsync(kept);
        var refreshes = new DataRefreshController(database);

        var first = await refreshes.RefreshAsync(kept.Id);
        var again = await refreshes.RefreshAsync(kept.Id);
        await postgres.ExecuteAsync(
            $"""UPDATE "{places.Schema}".places SET here = point(13.4, 52.52) WHERE id = 2""", database.Connection.Database);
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
                [1, "POINT (4.47917 51.9225)", "POINT (-122.33 47.61)"],
                [2, null, "POINT (13.4 52.52)"],
            },
            await RowsAsync(database, DataTransformationInternalDefinition.OutputTableOf(kept.Id), "id", "spot", "here"));
    }

    // A shape PostgreSQL keeps by itself, read as a place on the earth

    private static readonly Dictionary<SqlColumnName, SqlColumnReading> None = [];

    [Fact]
    public async Task APointIsReadAsAPlaceOnTheEarthEitherWayRoundWhenItIsRegisteredSo()
    {
        var schema = SqlEngineFixture.Unique("landed");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".stores (id integer PRIMARY KEY, lon_lat point, lat_lon point, plot polygon, area geometry);
            INSERT INTO "{schema}".stores VALUES
                (1, point(4.47917, 51.9225), point(51.9225, 4.47917), '((4,51),(5,51),(5,52))', 'POINT(1 2)'),
                (2, NULL, NULL, NULL, NULL);
            """);
        var stores = new SqlObjectName(schema, "stores");
        var sources = new DataSourceController(Controller);
        var databases = new DatabaseSourceController(Controller);
        var source = new DataSource { Id = SqlEngineFixture.Unique("erp") };
        await databases.CreateAsync(source);

        // The table says which of its columns can be read another way: the shapes PostgreSQL
        // keeps by itself, and not the one PostGIS keeps, which says what it is.
        var columns = (await databases.GetRelationColumnsAsync(source, stores))!;
        SqlColumnReading[] both = [SqlColumnReading.OnTheEarth, SqlColumnReading.OnTheEarthLatitudeFirst];
        Assert.Equal(
            [null, both, both, both, null], columns.Select(column => column.Readings?.ToArray()));

        await databases.RegisterAsync(
            source.Id,
            "stores",
            stores,
            [new("id"), new("lon_lat"), new("lat_lon"), new("plot"), new("area")],
            readings: new Dictionary<SqlColumnName, SqlColumnReading>
            {
                [new("lon_lat")] = SqlColumnReading.OnTheEarth,
                [new("lat_lon")] = SqlColumnReading.OnTheEarthLatitudeFirst,
            });

        // The two that were said to be places are shapes on the earth, at the same place, and
        // the one that was not is the flat shape it is. What was said is kept with the dataset.
        var dataset = (await sources.GetDatasetAsync(source.Id, "stores"))!;
        Assert.Equal(
            [SqlDataKind.Int32, SqlDataKind.Geography, SqlDataKind.Geography, SqlDataKind.Geometry, SqlDataKind.Geometry],
            dataset.Columns.Select(column => column.DataKind));
        Assert.Equal(
            ["lat_lon:OnTheEarthLatitudeFirst", "lon_lat:OnTheEarth"],
            dataset.Readings.Select(reading => $"{reading.Key.Name}:{reading.Value}").Order());
        Assert.Equal(
            new object?[][]
            {
                [1, "POINT (4.47917 51.9225)", "POINT (4.47917 51.9225)", "POLYGON ((4 51, 5 51, 5 52, 4 51))", "POINT (1 2)"],
                [2, null, null, null, null],
            },
            (await sources.GetRowsAsync(dataset, 10)).Rows.Select(row => row.ToArray()).ToArray());
        Assert.Empty(await sources.GetProblemsAsync(dataset));
        Assert.Equal(
            ["geography", "geography", "geometry", "geometry"],
            await postgres.ReadAsync(
                $"""
                SELECT t.typname FROM pg_attribute a JOIN pg_type t ON t.oid = a.atttypid
                WHERE a.attrelid = '{source.Schema}.stores'::regclass AND a.attnum > 1 ORDER BY a.attnum
                """));

        // A point that is not on the earth when it is read so is refused, and not moved onto it.
        await postgres.ExecuteAsync($"""UPDATE "{schema}".stores SET lon_lat = point(51.9225, 104.47917) WHERE id = 2""");
        var off = await Assert.ThrowsAsync<InvalidOperationException>(() => sources.GetRowsAsync(dataset, 10));
        Assert.EndsWith(
            "The shape POINT(51.9225 104.47917) of column 'lon_lat' is not on the earth when its points are read as " +
            "longitude then latitude.",
            off.Message);

        // The column that is kept as a point no longer being one is said.
        await postgres.ExecuteAsync(
            $"""
            UPDATE "{schema}".stores SET lon_lat = NULL WHERE id = 2;
            DROP VIEW {source.Schema}.stores;
            ALTER TABLE "{schema}".stores ALTER COLUMN lat_lon TYPE text USING lat_lon::text;
            """);
        Assert.Contains(
            $"Column 'lat_lon' of {schema}.stores can no longer be read as a place on the earth, latitude first. It now " +
            "holds String values.",
            await sources.GetProblemsAsync(dataset));
    }

    [Fact]
    public async Task AColumnIsReadAnotherWayOnlyWhereItOffersThatWay()
    {
        var places = await CreatePlacesAsync(Controller);
        var sources = new DataSourceController(Controller);
        var databases = new DatabaseSourceController(Controller);
        var source = new DataSource { Id = SqlEngineFixture.Unique("erp") };
        await databases.CreateAsync(source);
        Task RegisterAsync(string[] columns, string read, SqlColumnReading reading) => databases.RegisterAsync(
            source.Id,
            "places",
            places,
            columns.Select(column => new SqlColumnName(column)).ToArray(),
            readings: new Dictionary<SqlColumnName, SqlColumnReading> { [new(read)] = reading });

        var asItIs = await Assert.ThrowsAsync<ArgumentException>(
            () => RegisterAsync(["id", "area"], "area", SqlColumnReading.OnTheEarth));
        Assert.Equal(
            $"Column 'area' of {places.Schema}.places cannot be read as a place on the earth, longitude first. It is read as " +
            "what it is and in no other way.",
            asItIs.Message);
        var notAColumn = await Assert.ThrowsAsync<ArgumentException>(
            () => RegisterAsync(["id"], "here", SqlColumnReading.OnTheEarthLatitudeFirst));
        Assert.Equal(
            $"Dataset 'places' of data source '{source.Id}' says how to read column 'here', which is not one of its columns.",
            notAColumn.Message);
        Assert.Null(await sources.GetDatasetAsync(source.Id, "places"));
    }

    // Another PostgreSQL server

    [Fact]
    public async Task TheShapesOfAnotherPostgreSqlServerAreReadAndRegisteredAsThoseOfThisOneAre()
    {
        var database = await CreateDatabaseAsync(withPostGis: true);
        var reader = await postgres.CreateLoginAsync();
        var remote = await postgres.CreateDatabaseWithItemsAsync(reader.Name);
        await postgres.ExecuteAsync(
            """
            CREATE EXTENSION postgis;
            ALTER TABLE public.items ADD COLUMN here point, ADD COLUMN spot geography, ADD COLUMN area geometry, ADD COLUMN frame box;
            UPDATE public.items SET here = point(51.9225, 4.47917), spot = 'POINT(4.47917 51.9225)',
                                    area = 'SRID=28992;CIRCULARSTRING Z (0 0 1,1 1 1,2 0 1)' WHERE id = 1;
            """,
            remote);
        await database.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.Postgres));
        var connection = new DataConnection
        {
            Id = SqlEngineFixture.Unique("pg"),
            Server = postgres.ServerAddress,
            Port = PostgresFixture.ServerPort,
            Database = postgres.DatabaseName,
            Login = reader.Name,
        };
        await new DataConnectionController(database).CreateAsync(connection, new SqlSecret(reader.Password));
        var source = new DataSource { Id = SqlEngineFixture.Unique("src"), ConnectionId = connection.Id, Database = remote };
        var sources = new DataSourceController(database);
        var databases = new DatabaseSourceController(database);
        await databases.CreateAsync(source);
        var items = new SqlObjectName("public", "items");

        var columns = (await databases.GetRelationColumnsAsync(source, items))!;
        Assert.Equal(
            [
                "id:int4:Int32:", "label:text:String:", "here:point:Geometry:OnTheEarth,OnTheEarthLatitudeFirst",
                "spot:public.geography:Geography:", "area:public.geometry:Geometry:", "frame:box::",
            ],
            columns.Select(column =>
                $"{column.Name}:{column.TypeName}:{column.Column?.DataKind}:{string.Join(",", column.Readings ?? [])}"));

        // A page of the table as it is there, before it is registered.
        var page = (await databases.GetRelationRowsAsync(source, items, 10))!;
        Assert.Equal(
            new object?[][]
            {
                [1, "one", "POINT (51.9225 4.47917)", "POINT (4.47917 51.9225)", "SRID=28992;CIRCULARSTRING Z (0 0 1, 1 1 1, 2 0 1)"],
                [2, "two", null, null, null],
            },
            page.Rows.Select(row => row.ToArray()).ToArray());

        await databases.RegisterAsync(
            source.Id,
            "items",
            items,
            [new("id"), new("here"), new("spot"), new("area")],
            readings: new Dictionary<SqlColumnName, SqlColumnReading> { [new("here")] = SqlColumnReading.OnTheEarthLatitudeFirst });

        var dataset = (await sources.GetDatasetAsync(source.Id, "items"))!;
        Assert.Equal(
            [SqlDataKind.Int32, SqlDataKind.Geography, SqlDataKind.Geography, SqlDataKind.Geometry],
            dataset.Columns.Select(column => column.DataKind));
        Assert.Equal(
            new object?[][]
            {
                [1, "POINT (4.47917 51.9225)", "POINT (4.47917 51.9225)", "SRID=28992;CIRCULARSTRING Z (0 0 1, 1 1 1, 2 0 1)"],
                [2, null, null, null],
            },
            (await sources.GetRowsAsync(dataset, 10)).Rows.Select(row => row.ToArray()).ToArray());
        Assert.Empty(await sources.GetProblemsAsync(dataset));

        // A database without PostGIS says what it lacks of the same table.
        var plain = await CreateDatabaseAsync(withPostGis: false);
        await plain.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.Postgres));
        await new DataConnectionController(plain).CreateAsync(connection, new SqlSecret(reader.Password));
        var thereDatabases = new DatabaseSourceController(plain);
        await thereDatabases.CreateAsync(source);
        var unread = (await thereDatabases.GetRelationColumnsAsync(source, items))!;
        Assert.Equal(
            [
                null,
                null,
                "Its type, point, is a shape, and this database cannot hold shapes: the extension PostGIS is not installed in it.",
                "Its type, public.geography, is a shape, and this database cannot hold shapes: the extension PostGIS is not installed in it.",
                "Its type, public.geometry, is a shape, and this database cannot hold shapes: the extension PostGIS is not installed in it.",
                "No data kind represents its type, box.",
            ],
            unread.Select(column => column.Unusable));
    }

    // Whether a database holds shapes

    [Fact]
    public async Task ADatabaseWithoutPostGisIsGivenItByALoginThatMayAndSaysWhatAnAdministratorCanDoOtherwise()
    {
        var database = await CreateDatabaseAsync(withPostGis: false);
        var login = await postgres.CreateLoginAsync();
        await using var limited = postgres.ControllerFor(login, database.Connection.Database);

        // A login that may not install an extension is told the statement that does.
        var refused = await limited.QueryAsync(new GetShapeSupportQuery());
        Assert.Equal(SqlLinkAvailability.NotAvailable, refused.Availability);
        Assert.Equal(
            $"The extension PostGIS is not installed in this database, and the login {login.Name} may not install it. " +
            "An administrator of the database can, with: CREATE EXTENSION postgis",
            refused.Reason);
        var cannot = await Assert.ThrowsAsync<InvalidOperationException>(() => limited.ExecuteAsync(new EnableShapesCommand()));
        Assert.Equal($"Shapes cannot be enabled here. {refused.Reason}", cannot.Message);

        // One that may installs it, and the database holds shapes from then on.
        Assert.Equal(
            new SqlShapeSupport(SqlLinkAvailability.CanBeEnabled, "The extension PostGIS is not installed in this database."),
            await database.QueryAsync(new GetShapeSupportQuery()));
        var preview = await database.QueryAsync(new PreviewBatchQuery([new EnableShapesCommand()]));
        Assert.Equal(["Install what columns of shapes need"], preview.Steps.Select(step => step.Description));
        Assert.Equal(SqlLinkAvailability.CanBeEnabled, (await database.QueryAsync(new GetShapeSupportQuery())).Availability);

        await database.ExecuteAsync(new EnableShapesCommand());

        Assert.Equal(new SqlShapeSupport(SqlLinkAvailability.Available, null), await database.QueryAsync(new GetShapeSupportQuery()));
        Assert.Equal(SqlLinkAvailability.Available, (await limited.QueryAsync(new GetShapeSupportQuery())).Availability);
        await database.ExecuteAsync(new CreateTableCommand(new SqlTable
        {
            Name = new SqlObjectName("warehouse", "shapes"),
            Columns = [new SqlColumn { Name = new("area"), DataKind = SqlDataKind.Geometry }],
        }));
    }

    [Fact]
    public async Task PostGisInASchemaThatNotEveryRoleMayUseIsSaidWithTheStatementThatOpensIt()
    {
        var database = await CreateDatabaseAsync(withPostGis: false);
        await postgres.ExecuteAsync("CREATE SCHEMA gis; CREATE EXTENSION postgis SCHEMA gis", database.Connection.Database);

        var closed = await database.QueryAsync(new GetShapeSupportQuery());

        Assert.Equal(
            new SqlShapeSupport(
                SqlLinkAvailability.NotAvailable,
                "The extension PostGIS is installed in the schema gis, which not every role may use, and a transformation " +
                "is loaded as a role of AbcDw's. An administrator of the database can open it with: GRANT USAGE ON " +
                "SCHEMA gis TO PUBLIC"),
            closed);

        await postgres.ExecuteAsync("GRANT USAGE ON SCHEMA gis TO PUBLIC", database.Connection.Database);

        Assert.Equal(SqlLinkAvailability.Available, (await database.QueryAsync(new GetShapeSupportQuery())).Availability);
    }

    [Fact]
    public async Task ALoadThatMeetsAShapeItCannotReadSaysWhyInPlainWords()
    {
        var database = await CreateDatabaseAsync(withPostGis: true);
        var schema = SqlEngineFixture.Unique("landed");
        await database.ExecuteAsync(new CreateSchemaCommand(schema));
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".stores (id integer PRIMARY KEY, here point);
            INSERT INTO "{schema}".stores VALUES (1, point(4.47917, 51.9225)), (2, point(51.9225, 104.47917));
            """,
            database.Connection.Database);
        var databases = new DatabaseSourceController(database);
        var source = new DataSource { Id = SqlEngineFixture.Unique("erp") };
        await databases.CreateAsync(source);
        await databases.RegisterAsync(
            source.Id,
            "stores",
            new SqlObjectName(schema, "stores"),
            [new("id"), new("here")],
            readings: new Dictionary<SqlColumnName, SqlColumnReading> { [new("here")] = SqlColumnReading.OnTheEarth });
        var kept = new DataTransformation
        {
            Id = SqlEngineFixture.Unique("stores"),
            InputSql = $"SELECT id, here FROM {source.Schema}.stores",
            Columns =
            [
                new SqlColumn { Name = new("id"), DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = new("here"), DataKind = SqlDataKind.Geography },
            ],
            MergeKeyColumns = [new("id")],
        };
        await new DataTransformationController(database).RegisterAsync(kept);

        var run = await new DataRefreshController(database).RefreshAsync(kept.Id);

        Assert.Equal(DataRefreshStatus.Failed, run.Status);
        Assert.Equal(
            "Its input was refused. The shape POINT(51.9225 104.47917) of column 'here' is not on the earth when its " +
            "points are read as longitude then latitude.",
            run.Executions[0].Reason);
    }

    [Fact]
    public async Task ADatabaseWithoutPostGisSaysSoWhereAShapeIsAskedOfIt()
    {
        var database = await CreateDatabaseAsync(withPostGis: false);
        var schema = SqlEngineFixture.Unique("landed");
        await database.ExecuteAsync(new CreateSchemaCommand(schema));
        await postgres.ExecuteAsync(
            $"""CREATE TABLE "{schema}".places (id integer, here point, frame box)""", database.Connection.Database);

        var columns = (await database.QueryAsync(new GetRelationColumnsQuery(new SqlObjectName(schema, "places"))))!;

        Assert.Equal(
            [
                "id::Int32",
                "here:Its type, point, is a shape, and this database cannot hold shapes: the extension PostGIS is not " +
                "installed in it.:",
                "frame:No data kind represents its type, box.:",
            ],
            columns.Select(column => $"{column.Name}:{column.Unusable}:{column.Column?.DataKind}"));

        var refusal = await Assert.ThrowsAsync<NotSupportedException>(
            () => database.ExecuteAsync(new CreateTableCommand(new SqlTable
            {
                Name = new SqlObjectName("warehouse", "shapes"),
                Columns = [new SqlColumn { Name = new("area"), DataKind = SqlDataKind.Geometry }],
            })));
        Assert.Equal(
            "This database cannot hold shapes: the extension PostGIS is not installed in it. An administrator of the " +
            "database can install it with: CREATE EXTENSION postgis",
            refusal.Message);
    }
}
