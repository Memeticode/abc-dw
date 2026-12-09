using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// A transformation: a SELECT statement, written in the database engine's own SQL, whose
/// result is kept as a table of the warehouse. That table is what other transformations and
/// everything downstream read.
/// </summary>
/// <remarks>
/// <para>
/// This is the definition as an engineer writes it, and the only one that is written.
/// <see cref="DataTransformationInternalDefinition"/> is the six SQL objects that are made
/// from it, and what a refresh did to its table is recorded apart from both.
/// </para>
/// <para>
/// <see cref="DataTransformationController"/> registers and removes transformations. What is
/// registered is kept in the <c>transformation_registry</c> schema.
/// </para>
/// </remarks>
public sealed class DataTransformation
{
    /// <summary>
    /// The longest transformation ID allowed. PostgreSQL limits object names to 63 characters,
    /// and the longest generated name adds the 12-character prefix <c>fn_validate_</c>.
    /// </summary>
    public const int MaxIdLength = 51;

    /// <summary>The longest <see cref="Name"/> allowed, in characters.</summary>
    public const int MaxNameLength = 200;

    /// <summary>The longest <see cref="Description"/> allowed, in characters.</summary>
    public const int MaxDescriptionLength = 2000;

    /// <summary>
    /// A stable ID, from which the names of the transformation's SQL objects are made. It must
    /// be at most <see cref="MaxIdLength"/> characters, start with a lower-case letter or
    /// underscore, and contain only lower-case ASCII letters, digits, and underscores. It
    /// cannot start with <c>fn_validate_</c>, which starts the name of every validation function.
    /// </summary>
    /// <remarks>
    /// It has no capitals, so that it names the same objects on an engine that tells capitals
    /// apart and on one that does not.
    /// </remarks>
    public required string Id { get; init; }

    /// <summary>What the transformation is called where it is shown to people, when that is not its ID.</summary>
    public string? Name { get; init; }

    /// <summary>What the transformation is for, in a few sentences.</summary>
    public string? Description { get; init; }

    /// <summary>The name to show for the transformation: its <see cref="Name"/>, or its ID when it has none.</summary>
    public string Label => Name ?? Id;

    /// <summary>
    /// One SELECT statement that returns the rows the transformation's table is to hold. It
    /// may read the datasets of data sources, references, and the tables of other
    /// transformations, and nothing else.
    /// </summary>
    public required string InputSql { get; init; }

    /// <summary>
    /// The columns of the transformation's table, in table order: the columns
    /// <see cref="InputSql"/> returns, under the same names and in the same order, each with
    /// the kind of value it returns.
    /// </summary>
    /// <remarks>
    /// How long text can be, how many digits a decimal number has, and whether a column must
    /// have a value are the engineer's to say: the database does not always know them from
    /// the SQL. A column that does not allow null is one every row must have a value in. A
    /// column cannot be an identity column, because its values come from the input.
    /// </remarks>
    public required IReadOnlyList<SqlColumn> Columns { get; init; }

    /// <summary>
    /// The columns that together tell one row from another, in key order. At least one is
    /// needed. They are the key of the transformation's table, and what a load matches the
    /// rows of the input with the rows of the table on.
    /// </summary>
    /// <remarks>
    /// Every row must have a value in each of them, whatever <see cref="SqlColumn.IsNullable"/>
    /// says. An ID column cannot hold JSON, and one that holds text holds at most
    /// <see cref="SqlColumnRules.MaxIndexedLength"/> characters: when it is given no max
    /// length, that is the one it gets.
    /// </remarks>
    public required IReadOnlyList<SqlColumnName> IdColumns { get; init; }

    /// <summary>How the rows of the input are applied to the transformation's table.</summary>
    public DataTransformationLoadStrategy LoadStrategy { get; init; } = DataTransformationLoadStrategy.KeyedUpsert;

    /// <summary>
    /// Which registered version of the definition this is: 1 when the transformation was
    /// registered, and one more each time what produces its rows was changed, which is the
    /// SQL, the columns, the ID columns, or the load strategy. 0 for a definition that has not
    /// been registered.
    /// </summary>
    public int Revision { get; init; }

    /// <summary>Checks that an ID can name a transformation.</summary>
    /// <exception cref="ArgumentException">The ID breaks a rule listed on <see cref="Id"/>.</exception>
    public static void CheckId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength || !Regex.IsMatch(id, DataSource.IdPattern))
        {
            throw new ArgumentException(
                $"The transformation ID '{id}' must be 1 to {MaxIdLength} characters, start with a lower-case " +
                "letter or underscore, and contain only lower-case ASCII letters, digits, and underscores.");
        }

        // Not every engine lets a table and a function of one schema have the same name.
        if (id.StartsWith(DataTransformationInternalDefinition.ValidateFunctionPrefix, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"The transformation ID '{id}' cannot start with " +
                $"'{DataTransformationInternalDefinition.ValidateFunctionPrefix}', which starts the name of the " +
                "validation function of every transformation.");
        }
    }

    /// <summary>Checks that the definition can be registered, as far as it can be told without the database.</summary>
    /// <exception cref="ArgumentException">
    /// The ID is not valid, the name or the description is too long, there is no SQL, there
    /// are no columns, a column has a name the model cannot use, is listed twice, or is an
    /// identity column, there is no ID column, an ID column is listed twice, is not a column,
    /// or holds JSON, or a column breaks a rule of <see cref="SqlColumnRules"/>. Column names
    /// that differ only in their capitals count as the same, because not every engine tells
    /// them apart.
    /// </exception>
    public void Check()
    {
        CheckId(Id);
        var label = $"Transformation '{Id}'";

        if (Name is { Length: > MaxNameLength })
        {
            throw new ArgumentException(
                $"The name of transformation '{Id}' has {Name.Length} characters. The most allowed is {MaxNameLength}.");
        }

        if (Description is { Length: > MaxDescriptionLength })
        {
            throw new ArgumentException(
                $"The description of transformation '{Id}' has {Description.Length} characters. " +
                $"The most allowed is {MaxDescriptionLength}.");
        }

        if (string.IsNullOrWhiteSpace(InputSql))
        {
            throw new ArgumentException($"{label} has no input SQL.");
        }

        if (Columns.Count == 0)
        {
            throw new ArgumentException($"{label} has no columns.");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in Columns)
        {
            var name = column.Name.Name;
            if (string.IsNullOrEmpty(name) || name.Length > SqlIdentifier.MaxLength || !Regex.IsMatch(name, SqlIdentifier.Pattern))
            {
                throw new ArgumentException(
                    $"{label} cannot have a column named '{name}'. A column name is 1 to {SqlIdentifier.MaxLength} " +
                    "characters, starts with a letter or underscore, and contains only ASCII letters, digits, and " +
                    "underscores.");
            }

            if (!names.Add(name))
            {
                throw new ArgumentException($"{label} lists column '{name}' more than once.");
            }

            if (column.IsIdentity)
            {
                throw new ArgumentException(
                    $"Column '{name}' of transformation '{Id}' cannot be an identity column. Its values come from the input.");
            }
        }

        if (IdColumns.Count == 0)
        {
            throw new ArgumentException($"{label} needs at least one ID column, to tell its rows apart.");
        }

        var ids = new HashSet<SqlColumnName>();
        foreach (var id in IdColumns)
        {
            var column = Columns.FirstOrDefault(each => each.Name == id)
                ?? throw new ArgumentException($"{label} has no column named '{id.Name}' to use as an ID column.");
            if (!ids.Add(id))
            {
                throw new ArgumentException($"{label} lists ID column '{id.Name}' more than once.");
            }

            if (column.DataKind is SqlDataKind.JSON)
            {
                throw new ArgumentException(
                    $"Column '{id.Name}' of transformation '{Id}' cannot be an ID column because it holds JSON values.");
            }
        }

        // The rules of the table itself: the sizes its columns can have.
        SqlColumnRules.Check(new SqlTable
        {
            Name = DataTransformationInternalDefinition.OutputTableOf(Id),
            Columns = Columns,
            KeyColumns = IdColumns,
        });

        if (!Enum.IsDefined(LoadStrategy))
        {
            throw new ArgumentException($"{label} has a load strategy that does not exist.");
        }
    }
}

/// <summary>The ways the rows of a transformation's input are applied to its table.</summary>
public enum DataTransformationLoadStrategy
{
    /// <summary>
    /// A row of the input is added when the table has no row with its ID, and replaces the row
    /// with its ID when it has one. A row of the table whose ID the input no longer returns
    /// stays, so the table is not always exactly what the input returns now.
    /// </summary>
    KeyedUpsert,
}

/// <summary>What the database says about a SELECT statement that is to be a transformation's input.</summary>
/// <param name="Columns">
/// The columns the statement returns, in order, each with the kind of value it holds, its size
/// where the database knows it, and whether it allows null where the database can tell. They
/// are what the columns of a transformation with this input start from.
/// </param>
/// <param name="Dependencies">What the statement reads, in name order.</param>
public sealed record DataTransformationInspection(
    IReadOnlyList<SqlColumn> Columns, IReadOnlyList<DataTransformationDependency> Dependencies);

/// <summary>One revision of a transformation: what produced its rows from when it was made until the next.</summary>
/// <param name="Revision">Its number. The first is 1, and each change to the SQL or the columns makes the next.</param>
/// <param name="InputSql">The SELECT statement of the revision.</param>
/// <param name="CreatedAt">When it was made: when the transformation was registered, or changed to it.</param>
/// <param name="CreatedBy">Who made it, when that was known.</param>
/// <param name="Comment">Why, in the words of whoever made it, when any were given.</param>
/// <param name="Columns">
/// The columns the revision gave the table, in order, or null for a revision that was recorded
/// before the columns of each revision were kept.
/// </param>
/// <param name="IdColumns">The columns that tell one row from another, in order. Empty when <paramref name="Columns"/> is null.</param>
/// <remarks>
/// A change to the name or the description of a transformation makes no revision, and is not
/// kept anywhere once it is changed again.
/// </remarks>
public sealed record DataTransformationRevision(
    int Revision,
    string InputSql,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    string? Comment,
    IReadOnlyList<SqlColumn>? Columns,
    IReadOnlyList<SqlColumnName> IdColumns);

/// <summary>Something the input of a transformation may read, with the columns it has.</summary>
/// <param name="Dependency">What it is and the relation an input names to read it.</param>
/// <param name="Columns">Its columns, in order.</param>
public sealed record DataTransformationReadable(DataTransformationDependency Dependency, IReadOnlyList<SqlColumn> Columns);

/// <summary>A registered transformation as it is listed: what it is called, without its SQL and its columns.</summary>
/// <param name="Id">The transformation's ID.</param>
/// <param name="Name">What it is called where it is shown to people, when that is not its ID.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Revision">Which registered version of its definition is the current one.</param>
public sealed record DataTransformationSummary(string Id, string? Name, string? Description, int Revision)
{
    /// <summary>The name to show for the transformation: its <see cref="Name"/>, or its ID when it has none.</summary>
    public string Label => Name ?? Id;
}
