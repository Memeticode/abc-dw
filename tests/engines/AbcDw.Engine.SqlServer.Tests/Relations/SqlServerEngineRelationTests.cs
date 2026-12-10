using AbcDw.Engine.ContractTests;
using Xunit;

namespace AbcDw.Engine.SqlServer.Tests;

/// <summary>
/// What SQL Server has beyond tables and views that rows can be read from, and how names that
/// the model cannot use are dealt with.
/// </summary>
public sealed class SqlServerEngineRelationTests(SqlServerFixture sqlServer)
{
    private ISqlDbController Controller => sqlServer.Controller;

    private async Task<string> CreateSchemaAsync()
    {
        var schema = SqlEngineFixture.Unique("relations");
        await Controller.ExecuteAsync(new CreateSchemaCommand(schema));
        return schema;
    }

    private async Task<SqlRelation[]> RelationsOfAsync(string schema) =>
        (await Controller.QueryAsync(new GetRelationsQuery())).Where(relation => relation.Name.Schema == schema).ToArray();

    [Fact]
    public async Task ASynonymIsListedAndItsColumnsAreThoseOfWhatItNames()
    {
        var schema = await CreateSchemaAsync();
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{schema}].[orders] (order_id bigint NOT NULL, customer nvarchar(40), amount decimal(12, 2));
            CREATE SYNONYM [{schema}].[erp_orders] FOR [{schema}].[orders];
            """);

        var relations = await RelationsOfAsync(schema);
        var columns = await Controller.QueryAsync(new GetRelationColumnsQuery(new(schema, "erp_orders")));

        Assert.Equal(
            [
                new SqlRelation(new(schema, "erp_orders"), SqlRelationKind.Synonym),
                new SqlRelation(new(schema, "orders"), SqlRelationKind.Table),
            ],
            relations);
        Assert.Equal(
            ["order_id:Int64:False", "customer:String:True", "amount:Decimal:True"],
            columns!.Select(column => $"{column.Name}:{column.Column!.DataKind}:{column.Column.IsNullable}"));
    }

    [Fact]
    public async Task RowsCanBeReadThroughASynonym()
    {
        var schema = await CreateSchemaAsync();
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{schema}].[orders] (order_id bigint NOT NULL, customer nvarchar(40));
            INSERT INTO [{schema}].[orders] VALUES (1, N'acme'), (2, N'globex');
            CREATE SYNONYM [{schema}].[erp_orders] FOR [{schema}].[orders];
            """);

        var rows = await Controller.QueryAsync(new GetRowsQuery(new(schema, "erp_orders"), 10)
        {
            Sorts = [new SqlSort(new("order_id"))],
        });

        Assert.Equal(2, rows.TotalRowCount);
        Assert.Equal(["acme", "globex"], rows.Rows.Select(row => row[1]));
    }

    [Fact]
    public async Task ASynonymForSomethingThatIsGoneSaysSoWhenItsColumnsAreAsked()
    {
        var schema = await CreateSchemaAsync();
        await sqlServer.ExecuteAsync($"CREATE SYNONYM [{schema}].[lost] FOR [{schema}].[never_there];");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Controller.QueryAsync(new GetRelationColumnsQuery(new(schema, "lost"))));

        Assert.StartsWith($"Synonym {schema}.lost cannot be read:", failure.Message);
    }

    [Fact]
    public async Task AViewThatReadsASynonymIsAReaderOfTheSynonym()
    {
        var schema = await CreateSchemaAsync();
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{schema}].[orders] (order_id bigint NOT NULL);
            CREATE SYNONYM [{schema}].[erp_orders] FOR [{schema}].[orders];
            """);
        await sqlServer.ExecuteAsync($"CREATE VIEW [{schema}].[v_orders] AS SELECT order_id FROM [{schema}].[erp_orders];");

        Assert.Equal(
            [new SqlObjectName(schema, "v_orders")],
            await Controller.QueryAsync(new GetReadingViewsQuery(new(schema, "erp_orders"))));
        Assert.Empty(await Controller.QueryAsync(new GetReadingViewsQuery(new(schema, "orders"))));
    }

    [Fact]
    public async Task ARelationWhoseNameTheModelCannotUseIsLeftOut()
    {
        var schema = await CreateSchemaAsync();
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{schema}].[Order Details] (id bigint);
            CREATE TABLE [{schema}].[orders] (id bigint);
            """);

        Assert.Equal([new SqlRelation(new(schema, "orders"), SqlRelationKind.Table)], await RelationsOfAsync(schema));
    }

    [Fact]
    public async Task AColumnWhoseNameTheModelCannotUseIsReportedAndTheOthersAreStillRead()
    {
        var schema = await CreateSchemaAsync();
        await sqlServer.ExecuteAsync($"CREATE TABLE [{schema}].[orders] (id bigint, [Unit Price] money, [Total] money);");

        var columns = await Controller.QueryAsync(new GetRelationColumnsQuery(new(schema, "orders")));

        Assert.NotNull(columns);
        Assert.Equal(["id", "Unit Price", "Total"], columns.Select(column => column.Name));
        Assert.Null(columns[0].Unusable);
        Assert.Null(columns[1].Column);
        Assert.Equal("Its name has characters that a column name cannot have here.", columns[1].Unusable);
        Assert.Equal(SqlDataKind.Decimal, columns[2].Column!.DataKind);
    }

    // Constraints and indexes, as SQL Server has them beyond what the model can make

    [Fact]
    public async Task ConstraintsOfEveryKindAreReadAndWrittenTheWayTheyWouldBeDeclared()
    {
        var schema = await CreateSchemaAsync();
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{schema}].[customers] (
                customer_id int NOT NULL CONSTRAINT pk_customers PRIMARY KEY,
                name nvarchar(100) NOT NULL,
                email nvarchar(200) NULL,
                country char(2) NOT NULL,
                CONSTRAINT uq_customers_email UNIQUE (email),
                CONSTRAINT ck_customers_country CHECK (country = upper(country)),
                CONSTRAINT ck_customers_name CHECK (len(name) > 1 AND name <> email));
            CREATE TABLE [{schema}].[orders] (
                order_id bigint NOT NULL,
                line smallint NOT NULL,
                customer_id int NOT NULL,
                status varchar(20) NOT NULL CONSTRAINT ck_orders_status CHECK (status IN ('open', 'shipped')),
                amount decimal(12, 2) NULL,
                CONSTRAINT pk_orders PRIMARY KEY NONCLUSTERED (order_id, line DESC),
                CONSTRAINT fk_orders_customer FOREIGN KEY (customer_id) REFERENCES [{schema}].[customers] (customer_id)
                    ON DELETE CASCADE ON UPDATE CASCADE);
            ALTER TABLE [{schema}].[orders] NOCHECK CONSTRAINT ck_orders_status;
            ALTER TABLE [{schema}].[orders] WITH NOCHECK ADD CONSTRAINT ck_orders_amount CHECK (amount >= 0);
            """);

        var ofCustomers = await Controller.QueryAsync(new GetRelationConstraintsQuery(new(schema, "customers")));
        var ofOrders = await Controller.QueryAsync(new GetRelationConstraintsQuery(new(schema, "orders")));

        // The condition of a check is as SQL Server keeps it, and its columns are the ones it names.
        Assert.Equal(
            [
                "ck_customers_country | Check | country | - | CHECK ([country]=upper([country])) | validated",
                "ck_customers_name | Check | name, email | - | CHECK (len([name])>(1) AND [name]<>[email]) | validated",
                "pk_customers | PrimaryKey | customer_id | - | PRIMARY KEY CLUSTERED ([customer_id]) | validated",
                "uq_customers_email | Unique | email | - | UNIQUE NONCLUSTERED ([email]) | validated",
            ],
            ofCustomers!.Select(RelationText.Of));

        // A check that is switched off, and one that was added without the rows being checked,
        // are constraints that the database does not vouch for.
        Assert.Equal(
            [
                "ck_orders_amount | Check | amount | - | CHECK ([amount]>=(0)) | not validated",
                "ck_orders_status | Check | status | - | CHECK ([status]='shipped' OR [status]='open') | not validated",
                $"fk_orders_customer | ForeignKey | customer_id | {schema}.customers (customer_id) | FOREIGN KEY " +
                $"([customer_id]) REFERENCES [{schema}].[customers] ([customer_id]) ON DELETE CASCADE ON UPDATE CASCADE " +
                "| validated",
                "pk_orders | PrimaryKey | order_id, line | - | PRIMARY KEY NONCLUSTERED ([order_id], [line] DESC) | validated",
            ],
            ofOrders!.Select(RelationText.Of));
    }

    [Fact]
    public async Task IndexesOfEveryKindAreReadAndOneThatIsSwitchedOffIsLeftOut()
    {
        var schema = await CreateSchemaAsync();
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{schema}].[orders] (
                order_id bigint NOT NULL CONSTRAINT pk_orders PRIMARY KEY NONCLUSTERED,
                customer_id int NOT NULL,
                status varchar(20) NOT NULL,
                ordered_on date NULL,
                amount decimal(12, 2) NULL);
            CREATE CLUSTERED INDEX cx_orders ON [{schema}].[orders] (customer_id);
            CREATE INDEX ix_orders_by_day ON [{schema}].[orders] (ordered_on DESC, customer_id) INCLUDE (amount);
            CREATE UNIQUE INDEX ux_orders_open ON [{schema}].[orders] (order_id) WHERE status = 'open';
            CREATE INDEX ix_orders_off ON [{schema}].[orders] (status);
            ALTER INDEX ix_orders_off ON [{schema}].[orders] DISABLE;
            CREATE TABLE [{schema}].[facts] (id int NOT NULL, amount decimal(12, 2) NULL, INDEX ccs_facts CLUSTERED COLUMNSTORE);
            CREATE TABLE [{schema}].[heap] (id int NOT NULL);
            """);

        var ofOrders = await Controller.QueryAsync(new GetRelationIndexesQuery(new(schema, "orders")));
        var ofFacts = await Controller.QueryAsync(new GetRelationIndexesQuery(new(schema, "facts")));
        var ofHeap = await Controller.QueryAsync(new GetRelationIndexesQuery(new(schema, "heap")));

        Assert.Equal(
            [
                "cx_orders | clustered | not unique | customer_id | - | - | -",
                "ix_orders_by_day | nonclustered | not unique | ordered_on DESC, customer_id | amount | - | -",
                "pk_orders | nonclustered | unique | order_id | - | - | pk_orders",
                "ux_orders_open | nonclustered | unique | order_id | - | ([status]='open') | -",
            ],
            ofOrders!.Select(RelationText.Of));

        // A columnstore index is ordered by nothing, so what it holds is told as kept in it.
        Assert.Equal(
            ["ccs_facts | clustered columnstore | not unique | - | id, amount | - | -"], ofFacts!.Select(RelationText.Of));

        // A table without an index is kept as a heap, which is the table itself and no index.
        Assert.Empty(ofHeap!);
    }

    [Fact]
    public async Task ASynonymHasNoConstraintsOrIndexesOfItsOwnAndAViewHasTheIndexesItWasGiven()
    {
        var schema = await CreateSchemaAsync();
        await sqlServer.ExecuteAsync(
            $"""
            CREATE TABLE [{schema}].[orders] (order_id bigint NOT NULL CONSTRAINT pk_orders PRIMARY KEY, customer_id int NOT NULL);
            CREATE SYNONYM [{schema}].[erp_orders] FOR [{schema}].[orders];
            """);
        await sqlServer.ExecuteAsync($"CREATE VIEW [{schema}].[v_orders] AS SELECT order_id FROM [{schema}].[orders];");
        await sqlServer.ExecuteAsync(
            $"CREATE VIEW [{schema}].[v_bound] WITH SCHEMABINDING AS SELECT order_id, customer_id FROM [{schema}].[orders];");
        await sqlServer.ExecuteAsync($"CREATE UNIQUE CLUSTERED INDEX cx_bound ON [{schema}].[v_bound] (order_id);");

        var synonym = new SqlObjectName(schema, "erp_orders");
        var view = new SqlObjectName(schema, "v_orders");
        var bound = new SqlObjectName(schema, "v_bound");

        // What a synonym names can be on another server, so nothing is read of it through the synonym.
        Assert.Empty((await Controller.QueryAsync(new GetRelationConstraintsQuery(synonym)))!);
        Assert.Empty((await Controller.QueryAsync(new GetRelationIndexesQuery(synonym)))!);
        Assert.Empty((await Controller.QueryAsync(new GetRelationConstraintsQuery(view)))!);
        Assert.Empty((await Controller.QueryAsync(new GetRelationIndexesQuery(view)))!);
        Assert.Empty((await Controller.QueryAsync(new GetRelationConstraintsQuery(bound)))!);
        Assert.Equal(
            ["cx_bound | clustered | unique | order_id | - | - | -"],
            (await Controller.QueryAsync(new GetRelationIndexesQuery(bound)))!.Select(RelationText.Of));
    }
}
