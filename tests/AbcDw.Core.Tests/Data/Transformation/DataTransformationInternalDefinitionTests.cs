using AbcDw;
using Xunit;

namespace AbcDw.Core.Tests.Data.Transformation;

/// <summary>
/// The SQL objects that are worked out from a transformation's definition: five, and two more
/// for a transformation that can be refreshed incrementally.
/// </summary>
public sealed class DataTransformationInternalDefinitionTests
{
    /// <summary>
    /// A dialect that quotes with double quotes and writes a column as its kind and size, so
    /// that what is asked of a dialect shows in what is written.
    /// </summary>
    private sealed class PlainDialect : ISqlDialect
    {
        public string Quote(string identifier) => $"\"{identifier}\"";

        public string Quote(SqlObjectName name) => $"{Quote(name.Schema)}.{Quote(name.Name)}";

        public string Quote(SqlColumnName name) => Quote(name.Name);

        public string ReadAs(SqlColumn column, SqlColumnReading? reading = null) => Quote(column.Name);

        public string Literal(object value) => value is string text ? $"'{text}'" : $"<{value}>";

        public string ColumnSql(SqlColumn column, bool isKey, bool isIndexed) =>
            $"{Quote(column.Name)} {SqlColumnRules.KindAndSize(column)}" +
            (column.IsNullable ? "" : " NOT NULL") + (isKey ? " KEY" : "") + (isIndexed ? " INDEXED" : "");

        public string LoadSql(SqlObjectName from, SqlTable into) =>
            $"LOAD {Quote(into.Name)} ({string.Join(", ", into.Columns.Select(column => column.Name.Name))}) " +
            $"FROM {Quote(from)} BY {string.Join(", ", into.KeyColumns.Select(key => key.Name))};";

        public string UpsertSql(SqlObjectName from, SqlTable into) =>
            $"UPSERT {Quote(into.Name)} ({string.Join(", ", into.Columns.Select(column => column.Name.Name))}) " +
            $"FROM {Quote(from)} BY {string.Join(", ", into.KeyColumns.Select(key => key.Name))};";

        public bool IsSystemSchema(string schema) => false;

        public bool IsSameObject(SqlObjectName one, SqlObjectName other) => one == other;

        public bool RunsAsRoles => false;

        public string CurrentTimestamp => "NOW";

        public string ContextUser => "USER";

        public string ContextComment => "COMMENT";
    }

    private static DataTransformationInternalDefinition ObjectsOf(DataTransformation transformation) =>
        new(transformation, new PlainDialect(), EnvironmentValues.None);

    private static DataTransformation SalesOrders(string id = "sales_orders") => new()
    {
        Id = id,
        InputSql = "  SELECT order_id, region, amount, note FROM source_erp.orders\n",
        Columns =
        [
            new SqlColumn { Name = new("order_id"), DataKind = SqlDataKind.Int64 },
            new SqlColumn { Name = new("region"), DataKind = SqlDataKind.String },
            new SqlColumn { Name = new("amount"), DataKind = SqlDataKind.Decimal, Precision = 12, Scale = 2, IsNullable = false },
            new SqlColumn { Name = new("note"), DataKind = SqlDataKind.String },
        ],
        MergeKeyColumns = [new("order_id"), new("region")],
    };

    [Fact]
    public void EveryObjectIsNamedAfterTheId()
    {
        var objects = ObjectsOf(SalesOrders());

        Assert.Equal(new SqlObjectName("transform", "v_input_sales_orders"), objects.InputView.Name);
        Assert.Equal(new SqlObjectName("transform", "up_create_sales_orders"), objects.CreateProcedure.Name);
        Assert.Equal(new SqlObjectName("transform", "up_load_sales_orders"), objects.LoadProcedure.Name);
        Assert.Equal(new SqlObjectName("transform", "up_delete_sales_orders"), objects.DeleteProcedure.Name);
        Assert.Equal(new SqlObjectName("warehouse", "sales_orders"), objects.OutputTable.Name);
    }

    [Fact]
    public void TheNamesFollowFromTheIdAlone()
    {
        var objects = ObjectsOf(SalesOrders());

        Assert.Equal(objects.InputView.Name, DataTransformationInternalDefinition.InputViewOf("sales_orders"));
        Assert.Equal(objects.CreateProcedure.Name, DataTransformationInternalDefinition.CreateProcedureOf("sales_orders"));
        Assert.Equal(objects.LoadProcedure.Name, DataTransformationInternalDefinition.LoadProcedureOf("sales_orders"));
        Assert.Equal(objects.DeleteProcedure.Name, DataTransformationInternalDefinition.DeleteProcedureOf("sales_orders"));
        Assert.Equal(objects.OutputTable.Name, DataTransformationInternalDefinition.OutputTableOf("sales_orders"));
    }

    [Fact]
    public void LongestGeneratedObjectNameFitsThePostgresLimit()
    {
        var objects = ObjectsOf(SalesOrders(new string('a', DataTransformation.MaxIdLength)));

        SqlObjectName[] names =
        [
            objects.InputView.Name, objects.CreateProcedure.Name, objects.LoadProcedure.Name,
            objects.DeleteProcedure.Name, objects.OutputTable.Name,
        ];

        Assert.All(names, name => Assert.True(name.Name.Length <= 63, $"{name.Name} is too long."));
        Assert.Equal(61, names.Max(name => name.Name.Length));
    }

    [Fact]
    public void TheObjectsAreInTheSchemasThatAreSetUpForThem()
    {
        var schemas = AbcDwDatabase.OwnSchemas.Select(schema => schema.Name).ToArray();

        Assert.Contains(DataTransformationInternalDefinition.InputSchema, schemas);
        Assert.Contains(DataTransformationInternalDefinition.OutputSchema, schemas);
    }

    // The table

    [Fact]
    public void TheTableHasTheColumnsOfTheDefinitionAndItsIdColumnsAsItsKey()
    {
        var table = ObjectsOf(SalesOrders()).OutputTable;

        Assert.Equal(["order_id", "region", "amount", "note"], table.Columns.Select(column => column.Name.Name));
        Assert.Equal(["order_id", "region"], table.KeyColumns.Select(key => key.Name));
        Assert.Empty(table.Indexes);
        Assert.Empty(table.ForeignKeys);
        SqlColumnRules.Check(table);
    }

    [Fact]
    public void AnIdColumnAlwaysHasAValueWhateverTheDefinitionSays()
    {
        var table = ObjectsOf(SalesOrders()).OutputTable;

        Assert.Equal([false, false, false, true], table.Columns.Select(column => column.IsNullable));
    }

    [Fact]
    public void ATextIdColumnWithNoMaxLengthGetsTheOneAKeyCanHave()
    {
        var table = ObjectsOf(SalesOrders()).OutputTable;

        Assert.Equal(
            [null, SqlColumnRules.MaxIndexedLength, null, null], table.Columns.Select(column => column.MaxLength));
        Assert.Equal((12, 2), (table.Columns[2].Precision, table.Columns[2].Scale));
    }

    // The view and the routines

    [Fact]
    public void TheViewIsTheSqlOfTheDefinitionWithoutTheSpaceAroundIt()
    {
        var view = ObjectsOf(SalesOrders()).InputView;

        Assert.Equal("SELECT order_id, region, amount, note FROM source_erp.orders", view.Definition);
    }

    [Fact]
    public void TheCreateProcedureCreatesTheTableWithItsKey()
    {
        var procedure = ObjectsOf(SalesOrders()).CreateProcedure;

        Assert.Empty(procedure.Parameters);
        Assert.Equal(
            "CREATE TABLE \"warehouse\".\"sales_orders\" (" +
            "\"order_id\" Int64 NOT NULL KEY INDEXED, " +
            "\"region\" String(450) NOT NULL KEY INDEXED, " +
            "\"amount\" Decimal(12, 2) NOT NULL, " +
            "\"note\" String, " +
            "PRIMARY KEY (\"order_id\", \"region\"));",
            procedure.Definition);
    }

    [Fact]
    public void TheLoadProcedureIsWhatTheDialectWritesForTheViewAndTheTable()
    {
        var procedure = ObjectsOf(SalesOrders()).LoadProcedure;

        Assert.Empty(procedure.Parameters);
        Assert.Equal(
            "LOAD \"warehouse\".\"sales_orders\" (order_id, region, amount, note) " +
            "FROM \"transform\".\"v_input_sales_orders\" BY order_id, region;",
            procedure.Definition);
    }

    // The identity key

    private static DataTransformation KeyedSalesOrders()
    {
        var plain = SalesOrders();
        return new DataTransformation
        {
            Id = plain.Id,
            InputSql = plain.InputSql,
            Columns = plain.Columns,
            MergeKeyColumns = plain.MergeKeyColumns,
            IdentityColumn = new SqlColumnName("sales_order_key"),
        };
    }

    [Fact]
    public void WithAnIdentityKeyTheTableHasItFirstAsItsKeyAndTheColumnsOfTheDefinitionAreAsTheyWere()
    {
        var objects = ObjectsOf(KeyedSalesOrders());
        var plain = ObjectsOf(SalesOrders());

        Assert.Equal(["sales_order_key", "order_id", "region", "amount", "note"], objects.OutputTable.Columns.Select(column => column.Name.Name));
        Assert.Equal(["sales_order_key"], objects.OutputTable.KeyColumns.Select(key => key.Name));
        var key = objects.IdentityColumn!;
        Assert.Equal((SqlDataKind.Int64, true, false), (key.DataKind, key.IsIdentity, key.IsNullable));
        SqlColumnRules.Check(objects.OutputTable);

        // What is recorded, and what a load writes, are the columns the SQL returns, matched on the merge key.
        Assert.Equal(["order_id", "region", "amount", "note"], objects.Columns.Select(column => column.Name.Name));
        Assert.Equal([false, false, false, true], objects.Columns.Select(column => column.IsNullable));
        Assert.Equal(["order_id", "region"], objects.MergeKeyColumns.Select(column => column.Name));
        Assert.Equal(plain.Columns.Select(column => column.MaxLength), objects.Columns.Select(column => column.MaxLength));
        Assert.Null(plain.IdentityColumn);
        Assert.Same(plain.Columns, plain.OutputTable.Columns);
    }

    [Fact]
    public void WithAnIdentityKeyTheCreateProcedureMakesItThePrimaryKeyAndKeepsTheMergeKeyUnique()
    {
        var procedure = ObjectsOf(KeyedSalesOrders()).CreateProcedure;

        Assert.Equal(
            "CREATE TABLE \"warehouse\".\"sales_orders\" (" +
            "\"sales_order_key\" Int64 NOT NULL KEY INDEXED, " +
            "\"order_id\" Int64 NOT NULL KEY INDEXED, " +
            "\"region\" String(450) NOT NULL KEY INDEXED, " +
            "\"amount\" Decimal(12, 2) NOT NULL, " +
            "\"note\" String, " +
            "PRIMARY KEY (\"sales_order_key\"), UNIQUE (\"order_id\", \"region\"));",
            procedure.Definition);
    }

    [Fact]
    public void TheLoadProcedureIsTheSameWithAnIdentityKeyWhichItNeverWrites()
    {
        Assert.Equal(ObjectsOf(SalesOrders()).LoadProcedure.Definition, ObjectsOf(KeyedSalesOrders()).LoadProcedure.Definition);
        Assert.DoesNotContain("sales_order_key", ObjectsOf(KeyedSalesOrders()).LoadProcedure.Definition);
    }

    [Fact]
    public void TheDeleteProcedureDropsTheTable()
    {
        var procedure = ObjectsOf(SalesOrders()).DeleteProcedure;

        Assert.Empty(procedure.Parameters);
        Assert.Equal("DROP TABLE IF EXISTS \"warehouse\".\"sales_orders\";", procedure.Definition);
    }

    // The incremental query

    private static DataTransformation IncrementalSalesOrders(string id = "sales_orders")
    {
        var plain = SalesOrders(id);
        return new DataTransformation
        {
            Id = plain.Id,
            InputSql = "  SELECT order_id, region, amount, note FROM source_erp.orders WHERE amount > 0 {incremental}\n",
            IncrementalFragments = [new("", " AND order_id > (SELECT max(order_id) FROM warehouse.sales_orders) ")],
            Columns = plain.Columns,
            MergeKeyColumns = plain.MergeKeyColumns,
        };
    }

    [Fact]
    public void ATransformationWithoutIncrementalSqlHasNoObjectsForIt()
    {
        var objects = ObjectsOf(SalesOrders());

        Assert.Null(objects.IncrementalView);
        Assert.Null(objects.UpsertProcedure);
    }

    [Fact]
    public void WithIncrementalSqlTheInputViewIsTheFullQueryAndASecondViewIsTheIncrementalQuery()
    {
        var objects = ObjectsOf(IncrementalSalesOrders());

        Assert.Equal(new SqlObjectName("transform", "v_input_sales_orders"), objects.InputView.Name);
        Assert.Equal(
            "SELECT order_id, region, amount, note FROM source_erp.orders WHERE amount > 0", objects.InputView.Definition);
        Assert.Equal(new SqlObjectName("transform", "v_increment_sales_orders"), objects.IncrementalView!.Name);
        Assert.Equal(
            "SELECT order_id, region, amount, note FROM source_erp.orders WHERE amount > 0 \n" +
            "AND order_id > (SELECT max(order_id) FROM warehouse.sales_orders)",
            objects.IncrementalView.Definition);
        Assert.Equal(objects.InputView.Owner, objects.IncrementalView.Owner);
        Assert.Equal(objects.IncrementalView.Name, DataTransformationInternalDefinition.IncrementalViewOf("sales_orders"));
    }

    [Fact]
    public void WithIncrementalSqlASecondProcedureAddsAndChangesRowsFromTheIncrementalView()
    {
        var objects = ObjectsOf(IncrementalSalesOrders());
        var procedure = objects.UpsertProcedure!;

        Assert.Equal(new SqlObjectName("transform", "up_upsert_sales_orders"), procedure.Name);
        Assert.Equal(procedure.Name, DataTransformationInternalDefinition.UpsertProcedureOf("sales_orders"));
        Assert.Empty(procedure.Parameters);
        Assert.Equal(objects.LoadProcedure.RunsAs, procedure.RunsAs);
        Assert.Equal(
            "UPSERT \"warehouse\".\"sales_orders\" (order_id, region, amount, note) " +
            "FROM \"transform\".\"v_increment_sales_orders\" BY order_id, region;",
            procedure.Definition);

        // The other objects are what they are without incremental SQL.
        var plain = ObjectsOf(SalesOrders());
        Assert.Equal(plain.LoadProcedure.Definition, objects.LoadProcedure.Definition);
        Assert.Equal(plain.CreateProcedure.Definition, objects.CreateProcedure.Definition);
        Assert.Equal(plain.DeleteProcedure.Definition, objects.DeleteProcedure.Definition);
    }

    [Fact]
    public void TheNamesOfTheTwoObjectsOfAnIncrementalQueryFitThePostgresLimitToo()
    {
        var objects = ObjectsOf(IncrementalSalesOrders(new string('a', DataTransformation.MaxIdLength)));

        Assert.Equal(63, objects.IncrementalView!.Name.Name.Length);
        Assert.Equal(61, objects.UpsertProcedure!.Name.Name.Length);
    }
}
