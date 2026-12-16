using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// Reading what is at the other end of a link: copying a link to another database of its
/// server, listing the other database's relations and their columns, and linked tables.
/// </summary>
/// <remarks>
/// The "other server" is the container's own server, reached at its address in the
/// container's network, where a connection is asked for a password.
/// </remarks>
public sealed class PostgresLinkedTableTests(PostgresFixture postgres) : IAsyncLifetime
{
    private (string Name, string Password) _reader;
    private string _remote = "";

    private ISqlDbController Controller => postgres.Controller;

    public async ValueTask InitializeAsync()
    {
        _reader = await postgres.CreateLoginAsync();
        _remote = await postgres.CreateDatabaseWithItemsAsync(_reader.Name);
        await Controller.ExecuteAsync(new EnableLinkKindCommand(SqlLinkKind.Postgres));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static readonly SqlObjectName Items = new("public", "items");

    private SqlLink LinkTo(string database) => new()
    {
        Name = SqlEngineFixture.Unique("link"),
        Kind = SqlLinkKind.Postgres,
        Server = postgres.ServerAddress,
        Port = PostgresFixture.ServerPort,
        Database = database,
        User = _reader.Name,
    };

    /// <summary>Makes a link to the remote database, and returns its name.</summary>
    private async Task<string> CreateLinkAsync(string? database = null)
    {
        var link = LinkTo(database ?? _remote);
        await Controller.ExecuteAsync(new CreateLinkCommand(link, new SqlSecret(_reader.Password)));
        return link.Name;
    }

    /// <summary>Creates an empty schema in this database for linked tables, and returns its name.</summary>
    private async Task<string> CreateSchemaAsync()
    {
        var schema = SqlEngineFixture.Unique("linked");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        return schema;
    }

    private static SqlColumnName[] Columns(params string[] names) => names.Select(name => new SqlColumnName(name)).ToArray();

    // Copying a link

    [Fact]
    public async Task ACopiedLinkGoesToAnotherDatabaseWithTheSameLoginAndReaches()
    {
        var origin = await CreateLinkAsync(postgres.DatabaseName);
        var copy = SqlEngineFixture.Unique("link");

        await Controller.ExecuteAsync(new CopyLinkCommand(origin, copy, _remote));

        var read = await Controller.QueryAsync(new GetLinkQuery(copy));
        Assert.Equal(LinkTo(_remote) with { Name = copy }, read);
        var test = await Controller.QueryAsync(new TestLinkQuery(copy));
        Assert.True(test.Reached, test.Error);

        // The link it was copied from is as it was.
        Assert.Equal(postgres.DatabaseName, (await Controller.QueryAsync(new GetLinkQuery(origin)))!.Database);
    }

    [Fact]
    public async Task CopyingOntoALinkThatExistsBringsItInStepAndKeepsItsDatabase()
    {
        var origin = await CreateLinkAsync(postgres.DatabaseName);
        var copy = SqlEngineFixture.Unique("link");
        await Controller.ExecuteAsync(new CopyLinkCommand(origin, copy, _remote));

        // The link it follows gets another login, with a password of its own.
        var other = await postgres.CreateLoginAsync();
        await postgres.ExecuteAsync($"GRANT SELECT ON public.items TO \"{other.Name}\"", _remote);
        await Controller.ExecuteAsync(new AlterLinkCommand(
            LinkTo(postgres.DatabaseName) with { Name = origin, User = other.Name }, new SqlSecret(other.Password)));

        // Until it is copied again, the copy still signs in as the first login.
        Assert.Equal(_reader.Name, (await Controller.QueryAsync(new GetLinkQuery(copy)))!.User);

        await Controller.ExecuteAsync(new CopyLinkCommand(origin, copy, _remote));

        var read = await Controller.QueryAsync(new GetLinkQuery(copy));
        Assert.Equal(other.Name, read!.User);
        Assert.Equal(_remote, read.Database);

        // The first login is taken away, so only the new password gets in.
        await postgres.ExecuteAsync($"ALTER ROLE \"{_reader.Name}\" NOLOGIN");
        var test = await Controller.QueryAsync(new TestLinkQuery(copy));
        Assert.True(test.Reached, test.Error);
    }

    [Fact]
    public async Task ThePasswordOfACopiedLinkIsInNoStatementAndNotInTheLog()
    {
        var origin = await CreateLinkAsync(postgres.DatabaseName);
        var copy = SqlEngineFixture.Unique("link");

        var preview = await Controller.QueryAsync(
            new PreviewBatchQuery([new CopyLinkCommand(origin, copy, _remote)]));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        var step = Assert.Single(preview.Steps);
        Assert.Equal(
            $"Make link {copy} go to database {_remote} on the server of link {origin}, with the same login and password",
            step.Description);
        Assert.NotEmpty(step.Statements);
        Assert.All(step.Statements, statement => Assert.DoesNotContain(_reader.Password, statement));
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(copy)));

        await Controller.ExecuteAsync(new CopyLinkCommand(origin, copy, _remote));
        Assert.DoesNotContain(_reader.Password, await postgres.ReadServerLogAsync());
    }

    [Fact]
    public async Task ALoginThatIsNotASuperuserCopiesALinkItMade()
    {
        var owner = await postgres.CreateLoginAsync();
        await postgres.ExecuteAsync($"GRANT USAGE ON FOREIGN DATA WRAPPER postgres_fdw TO \"{owner.Name}\"");
        var limited = postgres.ControllerFor(owner);
        await using var disposal = limited as IAsyncDisposable;
        var origin = LinkTo(postgres.DatabaseName);
        var copy = SqlEngineFixture.Unique("link");
        await limited.ExecuteAsync(new CreateLinkCommand(origin, new SqlSecret(_reader.Password)));

        await limited.ExecuteAsync(new CopyLinkCommand(origin.Name, copy, _remote));

        var test = await limited.QueryAsync(new TestLinkQuery(copy));
        Assert.True(test.Reached, test.Error);
    }

    [Fact]
    public async Task CopyingALinkThatDoesNotExistIsRefused()
    {
        var missing = SqlEngineFixture.Unique("link");
        var copy = SqlEngineFixture.Unique("link");

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CopyLinkCommand(missing, copy, _remote)));

        Assert.Equal($"Link {missing} does not exist.", refusal.Message);
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(copy)));
    }

    // What the other database holds

    [Fact]
    public async Task TheRelationsOfTheOtherDatabaseAreListedWithoutItsSystemSchemas()
    {
        await postgres.ExecuteAsync(
            """
            CREATE SCHEMA sales;
            CREATE TABLE sales.orders (id bigint PRIMARY KEY);
            CREATE VIEW sales.open_orders AS SELECT id FROM sales.orders;
            CREATE MATERIALIZED VIEW sales.totals AS SELECT count(*) AS orders FROM sales.orders;
            CREATE TABLE sales."Price List" (sku text);
            CREATE TABLE sales.secret (id integer);
            """,
            _remote);
        var link = await CreateLinkAsync();

        var relations = await Controller.QueryAsync(new GetLinkRelationsQuery(link));

        // A relation is listed whether or not the login may read it. One whose name no command
        // could write is not.
        Assert.Equal(
            [
                "public.items:Table",
                "sales.open_orders:View",
                "sales.orders:Table",
                "sales.secret:Table",
                "sales.totals:MaterializedView",
            ],
            relations.Select(relation => $"{relation.Name.Schema}.{relation.Name.Name}:{relation.Kind}"));
    }

    [Fact]
    public async Task TheRelationsListedAreThoseOfTheOtherDatabaseAndNotOfThisOne()
    {
        var here = new SqlObjectName(await CreateSchemaAsync(), "only_here");
        await postgres.ExecuteAsync($"CREATE TABLE \"{here.Schema}\".only_here (id integer)");
        var link = await CreateLinkAsync();

        var relations = await Controller.QueryAsync(new GetLinkRelationsQuery(link));

        Assert.DoesNotContain(relations, relation => relation.Name == here);
        Assert.Contains(relations, relation => relation.Name == Items);
    }

    [Fact]
    public async Task TheColumnsOfARelationThereAreReadWithTheirKindsAndSizes()
    {
        await postgres.ExecuteAsync(
            """
            CREATE TYPE mood AS ENUM ('fine', 'poor');
            CREATE TABLE public.readings (
                id bigint NOT NULL,
                code varchar(12) NOT NULL,
                amount numeric(12, 2),
                loose numeric,
                taken_at timestamptz,
                place point,
                feeling mood,
                "Unit Price" numeric(8, 2));
            CREATE VIEW public.reading_codes AS SELECT code, amount FROM public.readings;
            """,
            _remote);
        var link = await CreateLinkAsync();

        var columns = await Controller.QueryAsync(
            new GetLinkRelationColumnsQuery(link, new SqlObjectName("public", "readings")));

        static string Describe(SqlRelationColumn column) => column.Column is { } usable
            ? $"{column.Name}:{column.TypeName}:{usable.DataKind}:{(usable.IsNullable ? "null" : "not null")}" +
              $":{usable.MaxLength}:{usable.Precision}:{usable.Scale}"
            : $"{column.Name}:{column.TypeName}:{column.Unusable}";
        Assert.Equal(
            [
                "id:int8:Int64:not null:::",
                "code:varchar:String:not null:12::",
                "amount:numeric:Decimal:null::12:2",
                "loose:numeric:Decimal:null:::",
                "taken_at:timestamptz:DateTimeOffset:null:::",
                "place:point:No data kind represents its type, point.",
                "feeling:public.mood:No data kind represents its type, public.mood.",
                "Unit Price:numeric:Its name has characters that a column name cannot have here.",
            ],
            columns!.Select(Describe));

        // As in this database, the size of a view's column is not reported.
        var ofView = await Controller.QueryAsync(
            new GetLinkRelationColumnsQuery(link, new SqlObjectName("public", "reading_codes")));
        Assert.Equal(["code:varchar:String:null:::", "amount:numeric:Decimal:null:::"], ofView!.Select(Describe));
    }

    [Fact]
    public async Task ATypeDefinedThereIsNotTakenForOneOfTheSameNameHere()
    {
        // A type of this name comes with PostgreSQL. The one the column has is the other database's own.
        await postgres.ExecuteAsync(
            """
            CREATE SCHEMA odd;
            CREATE DOMAIN odd.int4 AS text;
            CREATE TABLE public.oddities (id integer, value odd.int4);
            """,
            _remote);
        var link = await CreateLinkAsync();

        var columns = await Controller.QueryAsync(
            new GetLinkRelationColumnsQuery(link, new SqlObjectName("public", "oddities")));

        Assert.Equal(SqlDataKind.Int32, columns![0].Column!.DataKind);
        Assert.Null(columns[1].Column);
        Assert.Equal("No data kind represents its type, odd.int4.", columns[1].Unusable);
    }

    [Fact]
    public async Task ARelationThatIsNotThereHasNoColumns()
    {
        var link = await CreateLinkAsync();

        Assert.Null(await Controller.QueryAsync(
            new GetLinkRelationColumnsQuery(link, new SqlObjectName("public", "nothing"))));
    }

    [Fact]
    public async Task AskingThroughALinkThatDoesNotExistIsRefused()
    {
        var missing = SqlEngineFixture.Unique("link");

        var relations = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationsQuery(missing)));
        var columns = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationColumnsQuery(missing, Items)));

        Assert.Equal($"Link {missing} does not exist.", relations.Message);
        Assert.Equal($"Link {missing} does not exist.", columns.Message);
    }

    [Fact]
    public async Task ADatabaseThatCannotBeReachedSaysWhy()
    {
        var nowhere = SqlEngineFixture.Unique("nowhere");
        var link = await CreateLinkAsync(nowhere);
        var reason =
            $"Database {nowhere} on {postgres.ServerAddress} could not be read. Connection to server at " +
            $"\"{postgres.ServerAddress}\", port 5432 failed: FATAL: database \"{nowhere}\" does not exist.";

        var relations = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationsQuery(link)));
        var columns = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationColumnsQuery(link, Items)));
        var table = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateLinkedTableCommand(
                new SqlObjectName("public", SqlEngineFixture.Unique("t")), link, Items, Columns("id"))));
        var constraints = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationConstraintsQuery(link, Items)));
        var indexes = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationIndexesQuery(link, Items)));
        var keys = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetLinkRelationKeysQuery(link, [Items])));

        Assert.Equal(reason, relations.Message);
        Assert.Equal(reason, columns.Message);
        Assert.Equal(reason, table.Message);

        // Asked in its own words, the other server gives the same reason.
        Assert.Equal(reason, constraints.Message);
        Assert.Equal(reason, indexes.Message);
        Assert.Equal(reason, keys.Message);
    }

    // The constraints and indexes of what is there

    private static readonly SqlObjectName Customers = new("sales", "customers");
    private static readonly SqlObjectName Orders = new("sales", "orders");

    /// <summary>
    /// Gives the other database a schema <c>sales</c> with customers, orders that refer to
    /// them, rules that only a condition can tell, indexes of more than one kind, and a view.
    /// The login of the links may read them and nothing more.
    /// </summary>
    private Task CreateSalesAtTheOtherEndAsync() => postgres.ExecuteAsync(
        $"""
        CREATE SCHEMA sales;
        CREATE TABLE sales.customers (
            customer_id integer PRIMARY KEY,
            email text,
            country char(2) NOT NULL,
            CONSTRAINT customers_country_check CHECK (country = upper(country)));
        CREATE TABLE sales.orders (
            order_id bigint PRIMARY KEY,
            customer_id integer NOT NULL REFERENCES sales.customers ON DELETE CASCADE,
            status text NOT NULL,
            ordered_on date,
            CONSTRAINT orders_status_check CHECK (status IN ('open', 'shipped')));
        CREATE INDEX ix_customers_email ON sales.customers (lower(email));
        CREATE INDEX ix_orders_open ON sales.orders (ordered_on DESC, customer_id) INCLUDE (status) WHERE status = 'open';
        CREATE VIEW sales.open_orders AS SELECT order_id FROM sales.orders WHERE status = 'open';
        GRANT USAGE ON SCHEMA sales TO "{_reader.Name}";
        GRANT SELECT ON ALL TABLES IN SCHEMA sales TO "{_reader.Name}";
        """,
        _remote);

    [Fact]
    public async Task ConstraintsAtTheOtherEndAreReadAsTheOtherDatabaseWritesThem()
    {
        await CreateSalesAtTheOtherEndAsync();
        var link = await CreateLinkAsync();

        var ofCustomers = await Controller.QueryAsync(new GetLinkRelationConstraintsQuery(link, Customers));
        var ofOrders = await Controller.QueryAsync(new GetLinkRelationConstraintsQuery(link, Orders));

        // The condition of a check is among them, which only the other database can put into words.
        Assert.Equal(
            [
                "customers_country_check | Check | country | - | CHECK (country::text = upper(country::text)) | validated",
                "customers_pkey | PrimaryKey | customer_id | - | PRIMARY KEY (customer_id) | validated",
            ],
            ofCustomers!.Select(RelationText.Of));
        Assert.Equal(
            [
                "orders_customer_id_fkey | ForeignKey | customer_id | sales.customers (customer_id) | FOREIGN KEY " +
                "(customer_id) REFERENCES sales.customers(customer_id) ON DELETE CASCADE | validated",
                "orders_pkey | PrimaryKey | order_id | - | PRIMARY KEY (order_id) | validated",
                "orders_status_check | Check | status | - | CHECK (status = ANY (ARRAY['open'::text, 'shipped'::text])) " +
                "| validated",
            ],
            ofOrders!.Select(RelationText.Of));

        // They are what a controller that is connected to that database reads of it there.
        await using var there = postgres.ControllerFor(_reader, _remote);
        Assert.Equal(
            (await there.QueryAsync(new GetRelationConstraintsQuery(Orders)))!.Select(RelationText.Of),
            ofOrders!.Select(RelationText.Of));
    }

    [Fact]
    public async Task KeysOfSeveralRelationsAtTheOtherEndAreReadInOneQuestion()
    {
        await CreateSalesAtTheOtherEndAsync();
        var link = await CreateLinkAsync();
        var view = new SqlObjectName("sales", "open_orders");

        var keys = await Controller.QueryAsync(
            new GetLinkRelationKeysQuery(link, [Orders, view, new SqlObjectName("sales", "missing"), Customers]));

        // The keys, and only those: the checks are left out, and the view has none.
        Assert.Equal([Customers, Orders], keys.Select(relation => relation.Relation));
        Assert.Equal(
            ["customers_pkey | PrimaryKey | customer_id | - | PRIMARY KEY (customer_id) | validated"],
            keys[0].Keys.Select(RelationText.Of));
        Assert.Equal(
            [
                "orders_customer_id_fkey | ForeignKey | customer_id | sales.customers (customer_id) | FOREIGN KEY " +
                "(customer_id) REFERENCES sales.customers(customer_id) ON DELETE CASCADE | validated",
                "orders_pkey | PrimaryKey | order_id | - | PRIMARY KEY (order_id) | validated",
            ],
            keys[1].Keys.Select(RelationText.Of));
    }

    [Fact]
    public async Task IndexesAtTheOtherEndAreReadAsTheOtherDatabaseWritesThem()
    {
        await CreateSalesAtTheOtherEndAsync();
        var link = await CreateLinkAsync();

        var ofCustomers = await Controller.QueryAsync(new GetLinkRelationIndexesQuery(link, Customers));
        var ofOrders = await Controller.QueryAsync(new GetLinkRelationIndexesQuery(link, Orders));

        Assert.Equal(
            [
                "customers_pkey | btree | unique | customer_id | - | - | customers_pkey",
                "ix_customers_email | btree | not unique | lower(email) | - | - | -",
            ],
            ofCustomers!.Select(RelationText.Of));
        Assert.Equal(
            [
                "ix_orders_open | btree | not unique | ordered_on DESC, customer_id | status | status = 'open'::text | -",
                "orders_pkey | btree | unique | order_id | - | - | orders_pkey",
            ],
            ofOrders!.Select(RelationText.Of));

        await using var there = postgres.ControllerFor(_reader, _remote);
        Assert.Equal(
            (await there.QueryAsync(new GetRelationIndexesQuery(Orders)))!.Select(RelationText.Of),
            ofOrders!.Select(RelationText.Of));
    }

    [Fact]
    public async Task ALinkedTableHasNoneOfTheConstraintsAndIndexesOfWhatItStandsFor()
    {
        await CreateSalesAtTheOtherEndAsync();
        var link = await CreateLinkAsync();
        var table = new SqlObjectName(await CreateSchemaAsync(), "orders");
        await Controller.ExecuteAsync(new CreateLinkedTableCommand(table, link, Orders, Columns("order_id", "status")));

        // That is why they are asked of the other database, and not read here.
        Assert.Empty((await Controller.QueryAsync(new GetRelationConstraintsQuery(table)))!);
        Assert.Empty((await Controller.QueryAsync(new GetRelationIndexesQuery(table)))!);
        Assert.Equal(3, (await Controller.QueryAsync(new GetLinkRelationConstraintsQuery(link, Orders)))!.Count);
    }

    [Fact]
    public async Task AViewAtTheOtherEndHasNoneAndARelationThatIsNotThereHasNothingToRead()
    {
        await CreateSalesAtTheOtherEndAsync();
        var link = await CreateLinkAsync();
        var view = new SqlObjectName("sales", "open_orders");
        var missing = new SqlObjectName("sales", "nothing");

        Assert.Empty((await Controller.QueryAsync(new GetLinkRelationConstraintsQuery(link, view)))!);
        Assert.Empty((await Controller.QueryAsync(new GetLinkRelationIndexesQuery(link, view)))!);
        Assert.Null(await Controller.QueryAsync(new GetLinkRelationConstraintsQuery(link, missing)));
        Assert.Null(await Controller.QueryAsync(new GetLinkRelationIndexesQuery(link, missing)));

        // A table of that name in this database is not what is asked about.
        Assert.Null(await Controller.QueryAsync(
            new GetLinkRelationConstraintsQuery(link, new SqlObjectName("data_source_registry", "dataset"))));
    }

    [Fact]
    public async Task TheOtherDatabaseIsAskedInsideABatchWhichGoesOnAndKeepsNothingOfTheQuestion()
    {
        await CreateSalesAtTheOtherEndAsync();
        var link = await CreateLinkAsync();
        var schema = SqlEngineFixture.Unique("after");

        await using (var batch = await Controller.BeginBatchAsync())
        {
            var constraints = await batch.QueryAsync(new GetLinkRelationConstraintsQuery(link, Orders));
            var indexes = await batch.QueryAsync(new GetLinkRelationIndexesQuery(link, Orders));
            await batch.ExecuteAsync(new CreateSchemaCommand(schema));
            await batch.CommitAsync();

            Assert.Equal(3, constraints!.Count);
            Assert.Equal(2, indexes!.Count);
        }

        // What the batch made after asking is kept. What an answer was kept in while it was
        // read is not: it was undone with the question.
        Assert.True(await Controller.QueryAsync(new SchemaExistsQuery(schema)));
        Assert.Equal("0", await postgres.ScalarAsync("SELECT count(*) FROM pg_class WHERE relname = 'abcdw_answer'"));
    }

    // Linked tables

    [Fact]
    public async Task ALinkedTableReadsTheRowsOfTheRelationThere()
    {
        var link = await CreateLinkAsync();
        var table = new SqlObjectName(await CreateSchemaAsync(), "remote_items");

        await Controller.ExecuteAsync(new CreateLinkedTableCommand(table, link, Items, Columns("id", "label")));

        Assert.Equal("1:one,2:two", await postgres.ScalarAsync(
            $"SELECT string_agg(id || ':' || label, ',' ORDER BY id) FROM \"{table.Schema}\".remote_items"));
        Assert.Contains(
            new SqlRelation(table, SqlRelationKind.ForeignTable), await Controller.QueryAsync(new GetRelationsQuery()));

        // No rows are kept here: what changes there is read here.
        await postgres.ExecuteAsync("INSERT INTO public.items VALUES (3, 'three')", _remote);
        Assert.Equal("3", await postgres.ScalarAsync($"SELECT count(*) FROM \"{table.Schema}\".remote_items"));
    }

    [Fact]
    public async Task ALinkedTableHasTheChosenColumnsWithTheTypesTheyHaveThere()
    {
        await postgres.ExecuteAsync(
            """
            CREATE TABLE public.readings (
                id bigint NOT NULL, code varchar(12), amount numeric(12, 2), loose numeric, skipped text, taken_at timestamptz);
            INSERT INTO public.readings VALUES (1, 'a', 1.25, 1234567890.123456789, 'x', '2026-01-02 03:04:05+00');
            """,
            _remote);
        await postgres.ExecuteAsync($"GRANT SELECT ON public.readings TO \"{_reader.Name}\"", _remote);
        var link = await CreateLinkAsync();
        var table = new SqlObjectName(await CreateSchemaAsync(), "readings");

        // The columns are given in an order of their own, and one is left out.
        await Controller.ExecuteAsync(new CreateLinkedTableCommand(
            table, link, new SqlObjectName("public", "readings"), Columns("loose", "id", "code", "amount", "taken_at")));

        Assert.Equal(
            "loose numeric, id bigint, code character varying(12), amount numeric(12,2), taken_at timestamp with time zone",
            await postgres.ScalarAsync(
                $"""
                SELECT string_agg(attname || ' ' || format_type(atttypid, atttypmod), ', ' ORDER BY attnum)
                FROM pg_attribute WHERE attrelid = '"{table.Schema}".readings'::regclass AND attnum > 0
                """));

        // A number with no stated size arrives whole.
        Assert.Equal("1234567890.123456789", await postgres.ScalarAsync($"SELECT loose FROM \"{table.Schema}\".readings"));
    }

    [Fact]
    public async Task ALinkedTableHoldsWhatItReadsToTheTypesItWasMadeWith()
    {
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE public.counts (name text, amount integer);
            INSERT INTO public.counts VALUES ('a', 7);
            GRANT SELECT ON public.counts TO "{_reader.Name}";
            """,
            _remote);
        var link = await CreateLinkAsync();
        var table = new SqlObjectName(await CreateSchemaAsync(), "counts");
        await Controller.ExecuteAsync(new CreateLinkedTableCommand(
            table, link, new SqlObjectName("public", "counts"), Columns("name", "amount")));
        Assert.Equal("7", await postgres.ScalarAsync($"SELECT amount FROM \"{table.Schema}\".counts"));

        // The column there comes to hold something that is not a whole number.
        await postgres.ExecuteAsync(
            "ALTER TABLE public.counts ALTER COLUMN amount TYPE text; UPDATE public.counts SET amount = 'seven'",
            _remote);

        var failure = await Assert.ThrowsAnyAsync<Exception>(
            () => postgres.ScalarAsync($"SELECT amount FROM \"{table.Schema}\".counts"));
        Assert.Contains("invalid input syntax for type integer", failure.Message);
    }

    [Fact]
    public async Task ARelationTheLoginMayNotReadIsRefusedAndNothingIsLeft()
    {
        await postgres.ExecuteAsync("CREATE TABLE public.salaries (id integer)", _remote);
        var link = await CreateLinkAsync();
        var table = new SqlObjectName(await CreateSchemaAsync(), "salaries");

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateLinkedTableCommand(
                table, link, new SqlObjectName("public", "salaries"), Columns("id"))));

        Assert.Equal(
            $"public.salaries in database {_remote} on {postgres.ServerAddress} cannot be read as {_reader.Name}. " +
            "Permission denied for table salaries.",
            refusal.Message);
        Assert.Null(await Controller.QueryAsync(new GetRelationColumnsQuery(table)));
    }

    [Fact]
    public async Task ALinkedTableIsNotMadeForWhatIsNotThereOrCannotBeRead()
    {
        await postgres.ExecuteAsync("ALTER TABLE public.items ADD COLUMN place point", _remote);
        var link = await CreateLinkAsync();
        var schema = await CreateSchemaAsync();
        var there = $"in database {_remote} on {postgres.ServerAddress}";

        async Task<string> RefusalAsync(SqlObjectName relation, params string[] columns) =>
            (await Assert.ThrowsAsync<InvalidOperationException>(
                () => Controller.ExecuteAsync(new CreateLinkedTableCommand(
                    new SqlObjectName(schema, "refused"), link, relation, Columns(columns))))).Message;

        Assert.Equal(
            $"There is no table or view public.nothing {there}.",
            await RefusalAsync(new SqlObjectName("public", "nothing"), "id"));
        Assert.Equal($"public.items {there} has no column named 'colour'.", await RefusalAsync(Items, "id", "colour"));
        Assert.Equal(
            $"Column 'place' of public.items {there} cannot be read here. No data kind represents its type, point.",
            await RefusalAsync(Items, "id", "place"));
        Assert.Null(await Controller.QueryAsync(new GetRelationColumnsQuery(new SqlObjectName(schema, "refused"))));

        var missing = SqlEngineFixture.Unique("link");
        var noLink = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateLinkedTableCommand(
                new SqlObjectName(schema, "refused"), missing, Items, Columns("id"))));
        Assert.Equal($"Link {missing} does not exist.", noLink.Message);
    }

    [Fact]
    public async Task ALinkedTableIsNotMadeUnderANameThatIsTaken()
    {
        var link = await CreateLinkAsync();
        var table = new SqlObjectName(await CreateSchemaAsync(), "taken");
        await postgres.ExecuteAsync($"CREATE TABLE \"{table.Schema}\".taken (id integer)");

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new CreateLinkedTableCommand(table, link, Items, Columns("id"))));

        Assert.Equal($"{table.Schema}.taken already exists.", refusal.Message);
    }

    [Fact]
    public async Task ALinkedTableNeedsColumnsEachOnceAndNamesThatCanBeWritten()
    {
        var link = await CreateLinkAsync();
        var table = new SqlObjectName(await CreateSchemaAsync(), "items");

        var none = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateLinkedTableCommand(table, link, Items, [])));
        var twice = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateLinkedTableCommand(table, link, Items, Columns("id", "id"))));
        var quote = await Assert.ThrowsAsync<ArgumentException>(
            () => Controller.ExecuteAsync(new CreateLinkedTableCommand(
                table, link, new SqlObjectName("public", "it'ems"), Columns("id"))));

        Assert.Equal($"Linked table {table.Schema}.items has no columns.", none.Message);
        Assert.Equal($"Linked table {table.Schema}.items lists a column more than once.", twice.Message);
        Assert.StartsWith("The name 'it'ems' must be 1 to 128 characters", quote.Message);
    }

    [Fact]
    public async Task ALinkedTableIsDroppedAndTheRelationThereIsLeftAsItIs()
    {
        var link = await CreateLinkAsync();
        var table = new SqlObjectName(await CreateSchemaAsync(), "items");
        await Controller.ExecuteAsync(new CreateLinkedTableCommand(table, link, Items, Columns("id")));

        await Controller.ExecuteAsync(new DropLinkedTableCommand(table));

        Assert.Null(await Controller.QueryAsync(new GetRelationColumnsQuery(table)));
        Assert.Equal("2", await postgres.ScalarAsync("SELECT count(*) FROM public.items", _remote));

        // Dropping what is not there, even in a schema that is not there, does nothing.
        await Controller.ExecuteAsync(new DropLinkedTableCommand(table));
        await Controller.ExecuteAsync(new DropLinkedTableCommand(new SqlObjectName(SqlEngineFixture.Unique("gone"), "items")));
    }

    [Fact]
    public async Task ALinkThatALinkedTableReadsThroughIsNotDropped()
    {
        var link = await CreateLinkAsync();
        var table = new SqlObjectName(await CreateSchemaAsync(), "items");
        await Controller.ExecuteAsync(new CreateLinkedTableCommand(table, link, Items, Columns("id")));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.ExecuteAsync(new DropLinkCommand(link)));

        Assert.Equal($"Link {link} cannot be dropped because something still reads through it.", refusal.Message);
        await Controller.ExecuteAsync(new DropLinkedTableCommand(table));
        await Controller.ExecuteAsync(new DropLinkCommand(link));
        Assert.Null(await Controller.QueryAsync(new GetLinkQuery(link)));
    }

    [Fact]
    public async Task MakingALinkedTableCanBePreviewedAndMakesNothing()
    {
        var link = await CreateLinkAsync();
        var table = new SqlObjectName(await CreateSchemaAsync(), "items");

        var preview = await Controller.QueryAsync(
            new PreviewBatchQuery([new CreateLinkedTableCommand(table, link, Items, Columns("id", "label"))]));

        Assert.True(preview.WouldSucceed, preview.Failure?.Reason);
        var step = Assert.Single(preview.Steps);
        Assert.Equal(
            $"Create linked table {table.Schema}.items, which reads public.items through link {link}, with columns id, label",
            step.Description);
        Assert.StartsWith(
            $"CREATE FOREIGN TABLE \"{table.Schema}\".\"items\" (\"id\" integer, \"label\" text)",
            Assert.Single(step.Statements));
        Assert.Null(await Controller.QueryAsync(new GetRelationColumnsQuery(table)));
    }
}
