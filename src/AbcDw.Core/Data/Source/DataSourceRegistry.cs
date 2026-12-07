namespace AbcDw;

/// <summary>
/// The tables that record the data sources, their datasets, and the columns of each dataset,
/// in the <see cref="Schema"/> schema, and how a row of each is written and read.
/// </summary>
/// <remarks>
/// The tables are AbcDw's own. They are created when the database is set up, as
/// <see cref="AbcDwDatabase"/> describes, and never on the way to registering something.
/// </remarks>
internal static class DataSourceRegistry
{
    public const string Schema = "data_source_registry";

    public static readonly SqlObjectName Sources = new(Schema, "data_source");
    public static readonly SqlObjectName Datasets = new(Schema, "dataset");
    public static readonly SqlObjectName DatasetColumns = new(Schema, "dataset_column");

    private static readonly SqlColumnName Id = new("id");
    private static readonly SqlColumnName Type = new("type");
    private static readonly SqlColumnName CreatedAt = new("created_at");
    private static readonly SqlColumnName CreatedBy = new("created_by");
    private static readonly SqlColumnName SourceId = new("source_id");
    private static readonly SqlColumnName BackingSchema = new("backing_schema");
    private static readonly SqlColumnName BackingName = new("backing_name");
    private static readonly SqlColumnName DatasetId = new("dataset_id");
    private static readonly SqlColumnName Name = new("name");
    private static readonly SqlColumnName Position = new("position");
    private static readonly SqlColumnName BackingColumn = new("backing_column");
    private static readonly SqlColumnName DataKind = new("data_kind");
    private static readonly SqlColumnName IsNullable = new("is_nullable");
    private static readonly SqlColumnName MaxLength = new("max_length");
    private static readonly SqlColumnName Precision = new("precision");
    private static readonly SqlColumnName Scale = new("scale");

    /// <summary>The tables, each after the ones its foreign keys refer to.</summary>
    public static IReadOnlyList<SqlTable> Tables { get; } =
    [
        new SqlTable
        {
            Name = Sources,
            Columns =
            [
                Text(Id, DataSource.MaxIdLength),
                Text(Type, 40),
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [Id],
        },
        new SqlTable
        {
            Name = Datasets,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                Text(Id, SourceDataset.MaxIdLength),
                Text(BackingSchema, SqlIdentifier.MaxLength),
                Text(BackingName, SqlIdentifier.MaxLength),
                new SqlColumn { Name = CreatedAt, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
                Text(CreatedBy, SqlContext.MaxUserLength, isNullable: true),
            ],
            KeyColumns = [SourceId, Id],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_dataset_data_source",
                    Columns = [SourceId],
                    ReferencedTable = Sources,
                    ReferencedColumns = [Id],
                },
            ],
        },
        new SqlTable
        {
            Name = DatasetColumns,
            Columns =
            [
                Text(SourceId, DataSource.MaxIdLength),
                Text(DatasetId, SourceDataset.MaxIdLength),
                Text(Name, SqlIdentifier.MaxLength),
                new SqlColumn { Name = Position, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(BackingColumn, SqlIdentifier.MaxLength),
                Text(DataKind, 40),
                new SqlColumn { Name = IsNullable, DataKind = SqlDataKind.Boolean, IsNullable = false },
                new SqlColumn { Name = MaxLength, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = Precision, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = Scale, DataKind = SqlDataKind.Int32 },
            ],
            KeyColumns = [SourceId, DatasetId, Name],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_dataset_column_dataset",
                    Columns = [SourceId, DatasetId],
                    ReferencedTable = Datasets,
                    ReferencedColumns = [SourceId, Id],
                },
            ],
        },
    ];

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    // Writing rows

    /// <summary>The command that records a data source.</summary>
    public static InsertRowsCommand Insert(DataSource source, SqlContext? context) => new(
        Sources,
        [Id, Type, CreatedAt, CreatedBy],
        [[source.Id, source.Type.ToString(), DateTimeOffset.UtcNow, context?.User]]);

    /// <summary>The commands that record a dataset and its columns, the dataset first.</summary>
    public static IEnumerable<ISqlCommand> Insert(SourceDataset dataset, SqlContext? context)
    {
        yield return new InsertRowsCommand(
            Datasets,
            [SourceId, Id, BackingSchema, BackingName, CreatedAt, CreatedBy],
            [[
                dataset.SourceId,
                dataset.Id,
                dataset.BackingRelation.Schema,
                dataset.BackingRelation.Name,
                DateTimeOffset.UtcNow,
                context?.User,
            ]]);

        var rows = dataset.Columns
            .Select((column, position) => (IReadOnlyList<object?>)
            [
                dataset.SourceId,
                dataset.Id,
                column.Column.Name.Name,
                position,
                column.BackingColumn.Name,
                column.Column.DataKind.ToString(),
                column.Column.IsNullable,
                column.Column.MaxLength,
                column.Column.Precision,
                column.Column.Scale,
            ])
            .ToArray();

        // One command takes a limited number of rows, and a relation can have more columns than that.
        foreach (var chunk in rows.Chunk(InsertRowsCommand.MaxRows))
        {
            yield return new InsertRowsCommand(
                DatasetColumns,
                [SourceId, DatasetId, Name, Position, BackingColumn, DataKind, IsNullable, MaxLength, Precision, Scale],
                chunk);
        }
    }

    /// <summary>The command that removes the record of a data source.</summary>
    public static DeleteRowsCommand DeleteSource(string id) => new(Sources)
    {
        Filters = [Is(Id, id)],
        ExpectedRowCount = 1,
    };

    /// <summary>The commands that remove the record of a dataset, its columns first.</summary>
    public static IEnumerable<ISqlCommand> DeleteDataset(string sourceId, string id)
    {
        yield return new DeleteRowsCommand(DatasetColumns) { Filters = [Is(SourceId, sourceId), Is(DatasetId, id)] };
        yield return new DeleteRowsCommand(Datasets)
        {
            Filters = [Is(SourceId, sourceId), Is(Id, id)],
            ExpectedRowCount = 1,
        };
    }

    // Reading rows

    /// <summary>The filter that finds one data source.</summary>
    public static SqlFilter[] SourceIs(string id) => [Is(Id, id)];

    /// <summary>The filter that finds the datasets, or the dataset columns, of one data source.</summary>
    public static SqlFilter[] OfSource(string sourceId) => [Is(SourceId, sourceId)];

    /// <summary>The filter that finds one dataset.</summary>
    public static SqlFilter[] DatasetIs(string sourceId, string id) => [Is(SourceId, sourceId), Is(Id, id)];

    /// <summary>The filter that finds the columns of one dataset.</summary>
    public static SqlFilter[] ColumnsOf(string sourceId, string datasetId) => [Is(SourceId, sourceId), Is(DatasetId, datasetId)];

    /// <summary>The order the columns of a dataset are read in: dataset by dataset, in the order they were registered.</summary>
    public static SqlSort[] ColumnOrder { get; } = [new(SourceId), new(DatasetId), new(Position)];

    public static DataSource ToSource(Row row) => new()
    {
        Id = row.Text(Id),
        Type = Enum.Parse<DataSourceType>(row.Text(Type)),
    };

    /// <summary>The dataset a row of the dataset table records, with the columns that belong to it.</summary>
    public static SourceDataset ToDataset(Row row, IEnumerable<Row> columns) => new()
    {
        SourceId = row.Text(SourceId),
        Id = row.Text(Id),
        BackingRelation = new SqlObjectName(row.Text(BackingSchema), row.Text(BackingName)),
        Columns = columns.Select(ToColumn).ToArray(),
    };

    /// <summary>The source and dataset a row of the dataset table records.</summary>
    public static (string SourceId, string DatasetId) KeyOf(Row dataset) => (dataset.Text(SourceId), dataset.Text(Id));

    /// <summary>The source and dataset a row of the dataset column table belongs to.</summary>
    public static (string SourceId, string DatasetId) DatasetOf(Row column) => (column.Text(SourceId), column.Text(DatasetId));

    private static SourceDatasetColumn ToColumn(Row row) => new(
        new SqlColumn
        {
            Name = new SqlColumnName(row.Text(Name)),
            DataKind = Enum.Parse<SqlDataKind>(row.Text(DataKind)),
            IsNullable = (bool)row[IsNullable]!,
            MaxLength = (int?)row[MaxLength],
            Precision = (int?)row[Precision],
            Scale = (int?)row[Scale],
        },
        new SqlColumnName(row.Text(BackingColumn)));

    private static SqlFilter Is(SqlColumnName column, string value) => new(column, SqlFilterOperator.Equal, value);

    /// <summary>One row of a registry table, read by column name.</summary>
    public sealed class Row(IReadOnlyList<SqlColumn> columns, IReadOnlyList<object?> values)
    {
        public object? this[SqlColumnName column]
        {
            get
            {
                for (var i = 0; i < columns.Count; i++)
                {
                    if (columns[i].Name == column)
                    {
                        return values[i];
                    }
                }

                throw new InvalidOperationException($"The registry has no column named '{column.Name}'.");
            }
        }

        public string Text(SqlColumnName column) => (string)this[column]!;
    }
}
