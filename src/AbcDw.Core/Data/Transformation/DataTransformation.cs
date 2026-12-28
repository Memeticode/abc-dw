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
/// <see cref="DataTransformationInternalDefinition"/> is the SQL objects that are made
/// from it, and what a refresh did to its table is recorded apart from both. The checks a
/// person writes on its rows are its validations, each a <see cref="DataValidation"/>.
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
    /// and this leaves 12 for what a generated name adds to the ID: the longest prefix,
    /// <c>v_increment_</c>, has 12, and what the view of a validation adds after it has 7.
    /// </summary>
    public const int MaxIdLength = 51;

    /// <summary>The longest <see cref="Name"/> allowed, in characters.</summary>
    public const int MaxNameLength = 200;

    /// <summary>The longest <see cref="Description"/> allowed, in characters.</summary>
    public const int MaxDescriptionLength = 2000;

    /// <summary>
    /// A stable ID, from which the names of the transformation's SQL objects are made. It must
    /// be at most <see cref="MaxIdLength"/> characters, start with a lower-case letter or
    /// underscore, and contain only lower-case ASCII letters, digits, and underscores.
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
    /// The tags the transformation is marked with, each a <see cref="DataTransformationTag"/>
    /// by its number, or null when that is not said. A transformation that is read says them,
    /// in order of their numbers. One that is registered without saying has none, and one that
    /// is changed without saying keeps the ones it has.
    /// </summary>
    /// <remarks>
    /// Its tags are no part of what produces its rows: giving it one or taking one away makes
    /// no revision, as a change to its name or its description makes none.
    /// </remarks>
    public IReadOnlyList<int>? TagIds { get; init; }

    /// <summary>
    /// One SELECT statement that returns the rows the transformation's table is to hold. It
    /// may read the datasets of data sources, references, and the tables of other
    /// transformations, and nothing else.
    /// </summary>
    /// <remarks>
    /// The SQL of a transformation that can be refreshed incrementally also holds the tags of
    /// its <see cref="IncrementalFragments"/>, which are no SQL: what the database is given is
    /// <see cref="FullSql"/> or <see cref="IncrementalSql"/>.
    /// </remarks>
    public required string InputSql { get; init; }

    /// <summary>
    /// The pieces of SQL that stand where the tags of <see cref="InputSql"/> are when the
    /// transformation is refreshed incrementally, one for each tag. None for a transformation
    /// that is not refreshed incrementally, whose SQL has no tags.
    /// </summary>
    public IReadOnlyList<DataTransformationIncrementalFragment> IncrementalFragments { get; init; } = [];

    /// <summary>Whether the transformation can be refreshed incrementally: it has <see cref="IncrementalFragments"/>.</summary>
    public bool IsIncremental => IncrementalFragments.Count > 0;

    /// <summary>
    /// The full query: <see cref="InputSql"/> with every tag left out. It returns every row the
    /// table is to hold, and is the SELECT statement of the transformation's input view. For a
    /// transformation without tags it is its SQL.
    /// </summary>
    public string FullSql => DataTransformationIncrementalFragment.FullSqlOf(InputSql);

    /// <summary>
    /// The incremental query: <see cref="InputSql"/> with each tag replaced by its piece. It
    /// returns the rows that are to be added to the table or changed in it, going by what the
    /// table holds, and no row is deleted for not being among them. Null for a transformation
    /// that is not refreshed incrementally.
    /// </summary>
    /// <remarks>
    /// It may read the transformation's own table, which the full query may not, and returns
    /// the columns the full query returns.
    /// </remarks>
    public string? IncrementalSql => IsIncremental
        ? DataTransformationIncrementalFragment.IncrementalSqlOf(InputSql, IncrementalFragments)
        : null;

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
    /// The merge key: the columns that together tell one row from another, in key order. At
    /// least one is needed. They are what a load matches the rows of the input with the rows
    /// of the table on, and the key of the transformation's table.
    /// </summary>
    /// <remarks>
    /// Every row must have a value in each of them, whatever <see cref="SqlColumn.IsNullable"/>
    /// says. A merge key column cannot hold JSON, and one that holds text holds at most
    /// <see cref="SqlColumnRules.MaxIndexedLength"/> characters: when it is given no max
    /// length, that is the one it gets.
    /// </remarks>
    public required IReadOnlyList<SqlColumnName> MergeKeyColumns { get; init; }

    /// <summary>
    /// The name of the identity key, for a transformation that has one, or null for one that
    /// has none: a column the table has beside the ones <see cref="InputSql"/> returns, which
    /// the database fills with a number of its own for each row, from 1, and which is the
    /// table's primary key in place of the merge key.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is a surrogate key: a number that stands for the row, which other tables can keep to
    /// refer to it. A row keeps its number for as long as the input returns its merge key,
    /// because a load changes such a row where it is. A row that leaves the input is deleted,
    /// and gets another number when it comes back. The numbers are not without gaps.
    /// </para>
    /// <para>
    /// The input does not return the column and a load never writes it. The merge key is what
    /// a load matches rows on all the same, and stays unique. The name is one the model can
    /// write and that no column of the input has. A transformation can be given an identity
    /// key when it is registered or later, and keeps it, under the name it was given.
    /// </para>
    /// </remarks>
    public SqlColumnName? IdentityColumn { get; init; }

    /// <summary>
    /// The columns of the transformation's table as its rows are read: the identity key first,
    /// when it has one, and then <see cref="Columns"/>.
    /// </summary>
    public IReadOnlyList<SqlColumn> TableColumns => IdentityColumn is { } identity
        ? [new SqlColumn { Name = identity, DataKind = SqlDataKind.Int64, IsNullable = false, IsIdentity = true }, .. Columns]
        : Columns;

    /// <summary>The name an identity key is given unless another is chosen: the transformation's ID and <c>_id</c>.</summary>
    public static SqlColumnName DefaultIdentityColumnOf(string id) => new($"{id}_id");

    /// <summary>How the rows of the input are applied to the transformation's table.</summary>
    public DataTransformationLoadStrategy LoadStrategy { get; init; } = DataTransformationLoadStrategy.KeyedMerge;

    /// <summary>
    /// Which registered version of the definition this is: 1 when the transformation was
    /// registered, and one more each time what produces its rows was changed, which is the
    /// SQL, the incremental SQL, the columns, the merge key columns, or the load strategy, and
    /// when it was given an identity key. 0 for a definition that has not been registered.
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
    }

    /// <summary>Checks that the tags a transformation is to be marked with are each named once.</summary>
    /// <exception cref="ArgumentException">A tag is listed twice.</exception>
    public static void CheckTagIds(string id, IReadOnlyList<int> tagIds)
    {
        ArgumentNullException.ThrowIfNull(tagIds);
        if (tagIds.GroupBy(tag => tag).FirstOrDefault(group => group.Count() > 1) is { } twice)
        {
            throw new ArgumentException($"Transformation '{id}' lists the tag with the number {twice.Key} more than once.");
        }
    }

    /// <summary>Checks that the definition can be registered, as far as it can be told without the database.</summary>
    /// <exception cref="ArgumentException">
    /// The ID is not valid, the name or the description is too long, a tag is listed twice,
    /// there is no SQL, the tags
    /// of the SQL and the incremental SQL do not go together, as
    /// <see cref="DataTransformationIncrementalFragment.Check"/> tells, there
    /// are no columns, a column has a name the model cannot use, is listed twice, or is an
    /// identity column, there is no merge key column, a merge key column is listed twice, is not a column,
    /// or holds JSON, a column breaks a rule of <see cref="SqlColumnRules"/>, or the identity
    /// key has a name the model cannot use or the name of a column. Column names that differ
    /// only in their capitals count as the same, because not every engine tells them apart.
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

        CheckTagIds(Id, TagIds ?? []);
        if (string.IsNullOrWhiteSpace(InputSql))
        {
            throw new ArgumentException($"{label} has no input SQL.");
        }

        DataTransformationIncrementalFragment.Check(Id, InputSql, IncrementalFragments);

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

        if (MergeKeyColumns.Count == 0)
        {
            throw new ArgumentException($"{label} needs at least one merge key column, to tell its rows apart.");
        }

        var ids = new HashSet<SqlColumnName>();
        foreach (var id in MergeKeyColumns)
        {
            var column = Columns.FirstOrDefault(each => each.Name == id)
                ?? throw new ArgumentException($"{label} has no column named '{id.Name}' to use as a merge key column.");
            if (!ids.Add(id))
            {
                throw new ArgumentException($"{label} lists merge key column '{id.Name}' more than once.");
            }

            if (column.DataKind is SqlDataKind.JSON || SqlShapeText.IsShape(column.DataKind))
            {
                throw new ArgumentException(
                    $"Column '{id.Name}' of transformation '{Id}' cannot be a merge key column because it holds " +
                    $"{column.DataKind} values.");
            }
        }

        if (IdentityColumn is { } identity)
        {
            var name = identity.Name;
            if (string.IsNullOrEmpty(name) || name.Length > SqlIdentifier.MaxLength || !Regex.IsMatch(name, SqlIdentifier.Pattern))
            {
                throw new ArgumentException(
                    $"{label} cannot have an identity key named '{name}'. A column name is 1 to {SqlIdentifier.MaxLength} " +
                    "characters, starts with a letter or underscore, and contains only ASCII letters, digits, and " +
                    "underscores.");
            }

            if (names.Contains(name))
            {
                throw new ArgumentException(
                    $"The identity key of transformation '{Id}' cannot be named '{name}', because its SQL returns a " +
                    "column of that name. Give the identity key another name.");
            }
        }

        // The rules of the table itself: the sizes its columns can have.
        SqlColumnRules.Check(new SqlTable
        {
            Name = DataTransformationInternalDefinition.OutputTableOf(Id),
            Columns = Columns,
            KeyColumns = MergeKeyColumns,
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
    /// A row of the input is added when the table has no row with its merge key, and replaces
    /// the row with its merge key when it has one and differs from it. A row of the table whose
    /// merge key the input no longer returns is deleted. So after a load the table holds
    /// exactly what the input returned, and a row that stays keeps its place in the table from
    /// one load to the next.
    /// </summary>
    KeyedMerge,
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
/// <param name="InputSql">The SELECT statement of the revision, with the tags of its incremental SQL when it had any.</param>
/// <param name="CreatedAt">When it was made: when the transformation was registered, or changed to it.</param>
/// <param name="CreatedBy">Who made it, when that was known.</param>
/// <param name="Comment">Why, in the words of whoever made it, when any were given.</param>
/// <param name="Columns">
/// The columns the revision gave the table, in order, or null for a revision that was recorded
/// before the columns of each revision were kept.
/// </param>
/// <param name="MergeKeyColumns">The merge key: the columns that tell one row from another, in order. Empty when <paramref name="Columns"/> is null.</param>
/// <param name="IdentityColumn">The name of the identity key the table had from this revision on, or null when it had none.</param>
/// <remarks>
/// A change to the name or the description of a transformation makes no revision. It is kept
/// as a <see cref="DataTransformationChange"/>, as a change that makes one is.
/// </remarks>
public sealed record DataTransformationRevision(
    int Revision,
    string InputSql,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    string? Comment,
    IReadOnlyList<SqlColumn>? Columns,
    IReadOnlyList<SqlColumnName> MergeKeyColumns,
    SqlColumnName? IdentityColumn = null)
{
    /// <summary>
    /// The pieces of SQL that stood where the tags of <see cref="InputSql"/> are when the
    /// revision was refreshed incrementally. None for a revision that was not.
    /// </summary>
    public IReadOnlyList<DataTransformationIncrementalFragment> IncrementalFragments { get; init; } = [];
}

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
