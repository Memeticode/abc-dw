using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.Postgres.Tests;

/// <summary>
/// What PostgreSQL has beyond tables and views that rows can be read from, and how names that
/// the model cannot use are dealt with.
/// </summary>
public sealed class PostgresEngineRelationTests(PostgresFixture postgres)
{
    private ISqlDbController Controller => postgres.Controller;

    private async Task<string> CreateSchemaAsync()
    {
        var schema = SqlEngineFixture.Unique("relations");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        return schema;
    }

    private async Task<SqlRelation[]> RelationsOfAsync(string schema) =>
        (await Controller.QueryAsync(new GetRelationsQuery())).Where(relation => relation.Name.Schema == schema).ToArray();

    [Fact]
    public async Task MaterializedViewsForeignTablesAndPartitionedTablesAreListedByTheirKind()
    {
        var schema = await CreateSchemaAsync();
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".orders (order_id bigint, region text) PARTITION BY LIST (region);
            CREATE TABLE "{schema}".orders_north PARTITION OF "{schema}".orders FOR VALUES IN ('north');
            CREATE MATERIALIZED VIEW "{schema}".order_totals AS SELECT region, count(*) AS orders FROM "{schema}".orders GROUP BY region;
            CREATE EXTENSION IF NOT EXISTS file_fdw;
            CREATE SERVER "{schema}_files" FOREIGN DATA WRAPPER file_fdw;
            CREATE FOREIGN TABLE "{schema}".imported (line text) SERVER "{schema}_files" OPTIONS (program 'echo hello');
            """);

        var relations = await RelationsOfAsync(schema);

        // A partition is read through the table it is part of, so it is not listed on its own.
        Assert.Equal(
            [
                new SqlRelation(new(schema, "imported"), SqlRelationKind.ForeignTable),
                new SqlRelation(new(schema, "order_totals"), SqlRelationKind.MaterializedView),
                new SqlRelation(new(schema, "orders"), SqlRelationKind.Table),
            ],
            relations);
    }

    [Fact]
    public async Task ColumnsOfAMaterializedViewAndOfAForeignTableAreRead()
    {
        var schema = await CreateSchemaAsync();
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".orders (order_id bigint, region text);
            CREATE MATERIALIZED VIEW "{schema}".order_totals AS SELECT region, count(*) AS orders FROM "{schema}".orders GROUP BY region;
            CREATE EXTENSION IF NOT EXISTS file_fdw;
            CREATE SERVER "{schema}_files" FOREIGN DATA WRAPPER file_fdw;
            CREATE FOREIGN TABLE "{schema}".imported (line text, amount numeric) SERVER "{schema}_files" OPTIONS (program 'echo hello');
            """);

        var stored = await Controller.QueryAsync(new GetRelationColumnsQuery(new(schema, "order_totals")));
        var foreign = await Controller.QueryAsync(new GetRelationColumnsQuery(new(schema, "imported")));

        Assert.Equal(["region:String", "orders:Int64"], stored!.Select(column => $"{column.Name}:{column.Column!.DataKind}"));
        Assert.Equal(["line:String", "amount:Decimal"], foreign!.Select(column => $"{column.Name}:{column.Column!.DataKind}"));
    }

    [Fact]
    public async Task ARelationWhoseNameTheModelCannotUseIsLeftOut()
    {
        var schema = await CreateSchemaAsync();
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}"."Order Details" (id bigint);
            CREATE TABLE "{schema}".orders (id bigint);
            CREATE SCHEMA "{schema} two";
            CREATE TABLE "{schema} two".orders (id bigint);
            """);

        var relations = await Controller.QueryAsync(new GetRelationsQuery());

        Assert.Equal([new SqlRelation(new(schema, "orders"), SqlRelationKind.Table)], await RelationsOfAsync(schema));
        Assert.DoesNotContain(relations, relation => relation.Name.Schema.Contains(' ') || relation.Name.Name.Contains(' '));
    }

    [Fact]
    public async Task AColumnWhoseNameTheModelCannotUseIsReportedAndTheOthersAreStillRead()
    {
        var schema = await CreateSchemaAsync();
        await postgres.ExecuteAsync($"""CREATE TABLE "{schema}".orders (id bigint, "Unit Price" numeric, "Total" numeric)""");

        var columns = await Controller.QueryAsync(new GetRelationColumnsQuery(new(schema, "orders")));

        Assert.NotNull(columns);
        Assert.Equal(["id", "Unit Price", "Total"], columns.Select(column => column.Name));
        Assert.Null(columns[0].Unusable);
        Assert.Null(columns[1].Column);
        Assert.Equal("Its name has characters that a column name cannot have here.", columns[1].Unusable);

        // A name in capitals is one the model can use: it is quoted wherever it is written.
        Assert.Equal(SqlDataKind.Decimal, columns[2].Column!.DataKind);
    }

    [Fact]
    public async Task APartitionedTableIsReadByTheViewsThatNameIt()
    {
        var schema = await CreateSchemaAsync();
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".orders (order_id bigint, region text) PARTITION BY LIST (region);
            CREATE MATERIALIZED VIEW "{schema}".order_totals AS SELECT region, count(*) AS orders FROM "{schema}".orders GROUP BY region;
            CREATE VIEW "{schema}".order_ids AS SELECT order_id FROM "{schema}".orders;
            """);

        var readers = await Controller.QueryAsync(new GetReadingViewsQuery(new(schema, "orders")));

        // A materialized view reads what it was made from, like any view.
        Assert.Equal([new SqlObjectName(schema, "order_ids"), new SqlObjectName(schema, "order_totals")], readers);
    }

    // Constraints and indexes, as PostgreSQL has them beyond what the model can make

    [Fact]
    public async Task ConstraintsOfEveryKindAreReadWithWhatPostgreSqlWritesOfThem()
    {
        var schema = await CreateSchemaAsync();
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".customers (
                customer_id integer,
                email varchar(200),
                country char(2) NOT NULL,
                CONSTRAINT customers_pkey PRIMARY KEY (customer_id),
                CONSTRAINT customers_email_key UNIQUE (email),
                CONSTRAINT customers_country_check CHECK (country = upper(country)));
            CREATE TABLE "{schema}".orders (
                order_id bigint,
                line smallint,
                customer_id integer NOT NULL,
                status varchar(20) NOT NULL,
                during tsrange,
                CONSTRAINT orders_pkey PRIMARY KEY (order_id, line),
                CONSTRAINT orders_customer_fkey FOREIGN KEY (customer_id) REFERENCES "{schema}".customers
                    ON UPDATE RESTRICT ON DELETE CASCADE DEFERRABLE INITIALLY DEFERRED,
                CONSTRAINT orders_status_check CHECK (status IN ('open', 'shipped')),
                CONSTRAINT orders_no_overlap EXCLUDE USING gist (during WITH &&));
            ALTER TABLE "{schema}".orders ADD CONSTRAINT orders_customer_check CHECK (customer_id > 0) NOT VALID;
            """);

        var ofCustomers = await Controller.QueryAsync(new GetRelationConstraintsQuery(new(schema, "customers")));
        var ofOrders = await Controller.QueryAsync(new GetRelationConstraintsQuery(new(schema, "orders")));

        // That a column must have a value is told with the column, and is no constraint here.
        Assert.Equal(
            [
                "customers_country_check | Check | country | - | CHECK (country::text = upper(country::text)) | validated",
                "customers_email_key | Unique | email | - | UNIQUE (email) | validated",
                "customers_pkey | PrimaryKey | customer_id | - | PRIMARY KEY (customer_id) | validated",
            ],
            ofCustomers!.Select(RelationText.Of));
        Assert.Equal(
            [
                "orders_customer_check | Check | customer_id | - | CHECK (customer_id > 0) NOT VALID | not validated",
                $"orders_customer_fkey | ForeignKey | customer_id | {schema}.customers (customer_id) | FOREIGN KEY " +
                $"(customer_id) REFERENCES {schema}.customers(customer_id) ON UPDATE RESTRICT ON DELETE CASCADE " +
                "DEFERRABLE INITIALLY DEFERRED | validated",
                "orders_no_overlap | Exclusion | during | - | EXCLUDE USING gist (during WITH &&) | validated",
                "orders_pkey | PrimaryKey | order_id, line | - | PRIMARY KEY (order_id, line) | validated",
                "orders_status_check | Check | status | - | CHECK (status::text = ANY (ARRAY['open'::character varying, " +
                "'shipped'::character varying]::text[])) | validated",
            ],
            ofOrders!.Select(RelationText.Of));
    }

    [Fact]
    public async Task IndexesOfEveryKindAreReadAndOneThatIsNotKeptUpIsLeftOut()
    {
        var schema = await CreateSchemaAsync();
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".customers (
                customer_id integer CONSTRAINT customers_pkey PRIMARY KEY,
                name text NOT NULL,
                email text,
                country text,
                created_at timestamptz,
                tags jsonb);
            CREATE INDEX ix_by_country ON "{schema}".customers (country, created_at DESC) INCLUDE (name);
            CREATE INDEX ix_lower_email ON "{schema}".customers (lower(email), customer_id);
            CREATE INDEX ix_with_email ON "{schema}".customers (created_at) WHERE email IS NOT NULL;
            CREATE INDEX ix_tags ON "{schema}".customers USING gin (tags);
            CREATE UNIQUE INDEX ux_email ON "{schema}".customers (email);
            CREATE INDEX ix_broken ON "{schema}".customers (name);
            UPDATE pg_index SET indisvalid = false WHERE indexrelid = '"{schema}".ix_broken'::regclass;
            """);

        var indexes = await Controller.QueryAsync(new GetRelationIndexesQuery(new(schema, "customers")));

        Assert.Equal(
            [
                "customers_pkey | btree | unique | customer_id | - | - | customers_pkey",
                "ix_by_country | btree | not unique | country, created_at DESC | name | - | -",
                "ix_lower_email | btree | not unique | lower(email), customer_id | - | - | -",
                "ix_tags | gin | not unique | tags | - | - | -",
                "ix_with_email | btree | not unique | created_at | - | email IS NOT NULL | -",
                "ux_email | btree | unique | email | - | - | -",
            ],
            indexes!.Select(RelationText.Of));
    }

    [Fact]
    public async Task AMaterializedViewHasItsIndexesAndNoConstraints()
    {
        var schema = await CreateSchemaAsync();
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".orders (order_id bigint, region text);
            CREATE MATERIALIZED VIEW "{schema}".order_totals AS SELECT region, count(*) AS orders FROM "{schema}".orders GROUP BY region;
            CREATE UNIQUE INDEX ux_totals ON "{schema}".order_totals (region);
            """);
        var totals = new SqlObjectName(schema, "order_totals");

        var constraints = await Controller.QueryAsync(new GetRelationConstraintsQuery(totals));
        var indexes = await Controller.QueryAsync(new GetRelationIndexesQuery(totals));

        Assert.Empty(constraints!);
        Assert.Equal(["ux_totals | btree | unique | region | - | - | -"], indexes!.Select(RelationText.Of));
    }

    [Fact]
    public async Task AForeignKeyToAPartitionedTableIsOneConstraintAndNotOneForEachPartition()
    {
        var schema = await CreateSchemaAsync();
        await postgres.ExecuteAsync(
            $"""
            CREATE TABLE "{schema}".regions (region text PRIMARY KEY) PARTITION BY LIST (region);
            CREATE TABLE "{schema}".regions_north PARTITION OF "{schema}".regions FOR VALUES IN ('north');
            CREATE TABLE "{schema}".regions_south PARTITION OF "{schema}".regions FOR VALUES IN ('south');
            CREATE TABLE "{schema}".orders (order_id bigint PRIMARY KEY, region text REFERENCES "{schema}".regions);
            """);

        var constraints = await Controller.QueryAsync(new GetRelationConstraintsQuery(new(schema, "orders")));
        var ofRegions = await Controller.QueryAsync(new GetRelationConstraintsQuery(new(schema, "regions")));

        // PostgreSQL keeps a copy of the foreign key for each partition it refers to.
        Assert.Equal(["orders_pkey", "orders_region_fkey"], constraints!.Select(constraint => constraint.Name));
        Assert.Equal(
            new SqlObjectName(schema, "regions"),
            constraints!.Single(constraint => constraint.Kind == SqlRelationConstraintKind.ForeignKey).ReferencedRelation);
        Assert.Equal(SqlRelationConstraintKind.PrimaryKey, Assert.Single(ofRegions!).Kind);
    }
}
