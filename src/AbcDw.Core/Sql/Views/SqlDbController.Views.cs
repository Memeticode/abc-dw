namespace AbcDw;

// Creating and reading views, and describing queries.
public abstract partial class SqlDbController
{
    /// <summary>
    /// Creates the view, or replaces its definition when it already exists, also when its
    /// columns have changed. A definition that holds more than one statement is refused, and
    /// none of it is run.
    /// </summary>
    protected abstract Task CreateOrReplaceViewAsync(SqlView view, CancellationToken cancellationToken);

    /// <summary>Reads a view, or null when it does not exist.</summary>
    protected abstract Task<SqlView?> GetViewAsync(SqlObjectName name, CancellationToken cancellationToken);

    /// <summary>
    /// The tables, views, and functions a view names in this database, in any order, whether
    /// or not each is still there.
    /// </summary>
    /// <exception cref="NotSupportedException">
    /// The view names something the database cannot tell the place of: something outside this
    /// database, or something named without its schema.
    /// </exception>
    protected abstract Task<List<SqlObjectName>> GetViewDependenciesAsync(
        SqlObjectName view, CancellationToken cancellationToken);

    /// <summary>
    /// The views that read a relation directly, in any order. Empty when none does, and when
    /// there is no such relation.
    /// </summary>
    protected abstract Task<List<SqlObjectName>> GetReadingViewsAsync(
        SqlObjectName relation, CancellationToken cancellationToken);

    /// <summary>
    /// The columns of a relation that each view reading it directly reads, in any order and
    /// possibly more than once. A view that no longer works reads none.
    /// </summary>
    protected abstract Task<List<SqlViewColumnRead>> GetViewColumnReadsAsync(
        SqlObjectName relation, CancellationToken cancellationToken);

    /// <summary>
    /// The columns a SELECT statement returns, as the database describes them, in order,
    /// without running the statement. A column's size is given where the database knows it,
    /// and whether it allows null where the database can tell; where it cannot, the column
    /// is said to allow null.
    /// </summary>
    /// <exception cref="InvalidOperationException">The statement is not valid, or is more than one statement.</exception>
    protected abstract Task<List<SqlCatalogColumn>> DescribeQueryAsync(string sql, CancellationToken cancellationToken);

    private async Task<IReadOnlyList<SqlColumn>> GetQueryColumnsAsync(string sql, CancellationToken cancellationToken)
    {
        var described = await DescribeQueryAsync(sql, cancellationToken);
        if (described.Count == 0)
        {
            throw new InvalidOperationException("The query is not valid: it returns no columns.");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var columns = new List<SqlColumn>();
        foreach (var column in described)
        {
            if (string.IsNullOrEmpty(column.Name))
            {
                throw new InvalidOperationException(
                    "The query is not valid: every column needs a name. Give computed columns an alias.");
            }

            if (!CanBeNamed(column.Name))
            {
                throw new InvalidOperationException(
                    $"The query is not valid: the column name '{column.Name}' cannot be used. A name starts with a " +
                    "letter or underscore and has only ASCII letters, digits, and underscores. Give the column an alias.");
            }

            // Not every engine tells names apart by their capitals.
            if (!names.Add(column.Name))
            {
                throw new InvalidOperationException(
                    $"The query is not valid: it returns more than one column named '{column.Name}'.");
            }

            columns.Add(ToQueryColumn(column));
        }

        return columns;
    }

    /// <summary>
    /// A column of a query as the model describes it. A size the model cannot hold, such as
    /// text of more than <see cref="SqlColumnRules.LongestMaxLength"/> characters, is left out,
    /// as it is for a column with no size.
    /// </summary>
    private SqlColumn ToQueryColumn(SqlCatalogColumn column)
    {
        var kind = DataKindOf(column.TypeName, $"Query column '{column.Name}'");
        var hasLength = kind is SqlDataKind.String
            && column.MaxLength is >= 1 and <= SqlColumnRules.LongestMaxLength;
        var hasPrecision = kind is SqlDataKind.Decimal
            && column.Precision is >= 1 and <= SqlColumnRules.MaxPrecision
            && column.Scale is { } scale && scale >= 0 && scale <= column.Precision;
        return new SqlColumn
        {
            Name = new SqlColumnName(column.Name),
            DataKind = kind,
            IsNullable = column.IsNullable,
            MaxLength = hasLength ? column.MaxLength : null,
            Precision = hasPrecision ? column.Precision : null,
            Scale = hasPrecision ? column.Scale : null,
        };
    }
}
