#nullable enable

using System.Text.RegularExpressions;

namespace AbcDw;

/// <summary>
/// A table of reference data: rows that are maintained by hand and that transformations refer
/// to with foreign keys.
/// </summary>
/// <remarks>
/// <para>
/// A reference is three kinds of SQL object that are managed as one, all in the
/// <see cref="Schema"/> schema: the table itself, an audit table that records every change to
/// its rows (see <see cref="ReferenceDataAudit"/>), and the triggers that write to the audit table.
/// The table can be given indexes, foreign keys to other references, and checks, which are its
/// own and not the audit table's.
/// </para>
/// <para>
/// The rows of the table are added, changed, and removed with the ordinary row commands, such
/// as <see cref="UpsertRowsCommand"/>, aimed at <see cref="Table"/>.
/// <see cref="ReferenceDataController"/> creates, changes, and drops the reference itself.
/// </para>
/// </remarks>
public sealed class ReferenceData
{
    /// <summary>The schema that holds every reference's table, audit table, and triggers.</summary>
    public const string Schema = "reference";

    /// <summary>
    /// The longest reference ID allowed. PostgreSQL limits object names to 63 characters, and
    /// the longest name made from the ID adds 22: <c>__audit_insert</c> for the trigger and
    /// <c>__insert</c>, which PostgreSQL's engine adds to it.
    /// </summary>
    public const int MaxIdLength = 40;

    private const string AuditSuffix = "__audit";

    private const string IndexMark = "__ix_";

    private const string ForeignKeyMark = "__fk_";

    private const string CheckMark = "__ck_";

    /// <summary>
    /// A stable ID that is also the name of the reference's table. It must be at most
    /// <see cref="MaxIdLength"/> characters, start with a lower-case letter or underscore,
    /// contain only lower-case ASCII letters, digits, and underscores, and have no two
    /// underscores in a row.
    /// </summary>
    /// <remarks>
    /// It has no capitals, like the ID of a data source or of a transformation, so that it names
    /// the same table on an engine that tells capitals apart and on one that does not, and so
    /// that SQL can name the table without quoting it.
    /// </remarks>
    public required string Id { get; init; }

    /// <summary>
    /// The table's columns in table order. A column name cannot start with
    /// <see cref="ReferenceDataAudit.ColumnPrefix"/>.
    /// </summary>
    /// <remarks>
    /// A column can be an identity column, which the database fills in from a seed and by an
    /// increment, and can be given a max length or a precision and scale, as
    /// <see cref="SqlColumn"/> describes. The audit table's copy of a column has the same size.
    /// </remarks>
    public required IReadOnlyList<SqlColumn> Columns { get; init; }

    /// <summary>
    /// The columns that uniquely identify a row, in key order. At least one is needed. The key
    /// can be an identity column, so that each new row gets a number of its own.
    /// </summary>
    public required IReadOnlyList<SqlColumnName> KeyColumns { get; init; }

    /// <summary>
    /// What the reference holds and what it is for, in a few sentences of plain text, or null
    /// when it has not been described. It keeps to <see cref="DescriptionRules"/>: at most
    /// <see cref="DescriptionRules.MaxLength"/> characters, and not empty or only spaces, since a
    /// description that says nothing is left out.
    /// </summary>
    /// <remarks>
    /// It is kept in the database as the comment of the reference's table, where other tools
    /// find it too, and every entry of the record of the reference's definition keeps what it
    /// was from then on. A reference can be created with one, and
    /// <see cref="ReferenceDataController.SetDescriptionAsync"/> gives one that exists another.
    /// </remarks>
    public string? Description { get; init; }

    /// <summary>
    /// The indexes of the reference's table beyond the one that keeps its key, as the
    /// database has them: the ones it was given, in the order they were given in, and then
    /// any that were made by other means, in the order of their names.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A reference is created without any. <see cref="ReferenceDataController.AddIndexAsync"/>
    /// adds one to a reference that exists, and <see cref="ReferenceDataController.DropIndexAsync"/>
    /// drops one. The name of an index is given to it there, from the reference's ID and a
    /// number, and tells nothing of the index: what tells one index from another is what it
    /// is ordered by.
    /// </para>
    /// <para>
    /// A column that an index is ordered by holds no JSON and no binary values, and, when it
    /// holds text, has a max length of at most <see cref="SqlColumnRules.MaxIndexedLength"/>.
    /// </para>
    /// </remarks>
    public IReadOnlyList<SqlIndex> Indexes { get; init; } = [];

    /// <summary>
    /// The foreign keys of the reference's table, as the database has them: the ones it was
    /// given, in the order they were given in, and then any that were made by other means, in
    /// the order of their names.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A reference is created without any. <see cref="ReferenceDataController.AddForeignKeyAsync"/>
    /// adds one to a reference that exists, and <see cref="ReferenceDataController.DropForeignKeyAsync"/>
    /// drops one. One that is added there refers to the key of another reference, all of it,
    /// and keeps a row that others refer to from being removed. Its name is given to it there,
    /// from the reference's ID and a number, and tells nothing of it: what tells one foreign
    /// key from another is which columns refer to which reference.
    /// </para>
    /// <para>
    /// A column of a foreign key holds the same kind of value as the key column it refers to,
    /// in the same size. A row that holds null in such a column refers to nothing.
    /// </para>
    /// </remarks>
    public IReadOnlyList<SqlForeignKey> ForeignKeys { get; init; } = [];

    /// <summary>
    /// The checks of the reference's table, as the database has them, each with the condition
    /// it was given: the ones it was given, in the order they were given in, and then any that
    /// were made by other means, in the order of their names.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A reference is created without any. <see cref="ReferenceDataController.AddCheckAsync"/>
    /// adds one to a reference that exists, and <see cref="ReferenceDataController.DropCheckAsync"/>
    /// drops one. Its name is given to it there, from the reference's ID and a number, and
    /// tells nothing of it: what tells one check from another is its condition.
    /// </para>
    /// <para>
    /// A row that holds null in a column a check reads meets it. A column a check reads cannot
    /// be dropped, nor change its kind or size, until the check is dropped. It can be renamed,
    /// and the check goes on reading it under its new name.
    /// </para>
    /// </remarks>
    public IReadOnlyList<ReferenceDataCheck> Checks { get; init; } = [];

    /// <summary>The table that holds the rows.</summary>
    public SqlObjectName Table => TableOf(Id);

    /// <summary>The table that records every change to the rows.</summary>
    public SqlObjectName AuditTable => AuditTableOf(Id);

    /// <summary>The table of the reference with the given ID.</summary>
    public static SqlObjectName TableOf(string id) => new(Schema, id);

    /// <summary>The audit table of the reference with the given ID.</summary>
    public static SqlObjectName AuditTableOf(string id) => new(Schema, id + AuditSuffix);

    /// <summary>The index of the audit table that finds the changes to one row.</summary>
    internal static string AuditIndexOf(string id) => $"ix_{id}{AuditSuffix}";

    /// <summary>
    /// The name of the index of the reference's table that has the given number. A reference
    /// ID has no two underscores in a row, so the name is no other reference's table, audit
    /// table, index, or trigger, and at its longest it is a name PostgreSQL keeps in full.
    /// </summary>
    internal static string IndexNameOf(string id, int number) => $"{id}{IndexMark}{number}";

    /// <summary>
    /// The number in the name of an index that <see cref="IndexNameOf"/> named for the
    /// reference, or null when the name was not made there.
    /// </summary>
    internal static int? IndexNumberOf(string id, string index) => NumberOf(id + IndexMark, index);

    /// <summary>
    /// The name of the foreign key of the reference's table that has the given number. Like
    /// the name of an index, it is no other name made from an ID, and PostgreSQL keeps it in full.
    /// </summary>
    internal static string ForeignKeyNameOf(string id, int number) => $"{id}{ForeignKeyMark}{number}";

    /// <summary>
    /// The number in the name of a foreign key that <see cref="ForeignKeyNameOf"/> named for
    /// the reference, or null when the name was not made there.
    /// </summary>
    internal static int? ForeignKeyNumberOf(string id, string foreignKey) => NumberOf(id + ForeignKeyMark, foreignKey);

    /// <summary>
    /// The name of the check of the reference's table that has the given number. Like the name
    /// of an index, it is no other name made from an ID, and PostgreSQL keeps it in full.
    /// </summary>
    internal static string CheckNameOf(string id, int number) => $"{id}{CheckMark}{number}";

    /// <summary>
    /// The number in the name of a check that <see cref="CheckNameOf"/> named for the
    /// reference, or null when the name was not made there.
    /// </summary>
    internal static int? CheckNumberOf(string id, string check) => NumberOf(id + CheckMark, check);

    /// <summary>The number that follows a start in a name, or null when the name is not that start and a number.</summary>
    private static int? NumberOf(string start, string name) =>
        name.StartsWith(start, StringComparison.Ordinal)
        && name[start.Length..] is { Length: > 0 and <= 9 } digits
        && digits.All(char.IsAsciiDigit)
            ? int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture)
            : null;

    /// <summary>The trigger that records one kind of change to the rows.</summary>
    internal static SqlObjectName AuditTriggerOf(string id, SqlTriggerEvents change) =>
        new(Schema, $"{id}{AuditSuffix}_{change.ToString().ToLowerInvariant()}");

    /// <summary>Whether a table in the reference schema is an audit table.</summary>
    internal static bool IsAuditTable(SqlObjectName table) => table.Name.EndsWith(AuditSuffix, StringComparison.Ordinal);

    /// <summary>
    /// The ID of the reference a table in the reference schema belongs to: the table's own
    /// name, or, for an audit table, the name it was made from.
    /// </summary>
    internal static string IdOf(SqlObjectName table) =>
        IsAuditTable(table) ? table.Name[..^AuditSuffix.Length] : table.Name;

    /// <summary>
    /// The ID of the reference that a table is the table of, or null when it is not one: a
    /// table of another schema, or the audit table of a reference.
    /// </summary>
    public static string? ReferenceOf(SqlObjectName table) =>
        table.Schema == Schema && !IsAuditTable(table) ? table.Name : null;

    /// <summary>
    /// A refusal of rows of the reference said in its own words: for a check it was given
    /// through AbcDw, what the check asks, in place of the check's SQL. Any other refusal is
    /// returned as it is.
    /// </summary>
    /// <param name="refused">The refusal, as the database's rules for the reference's table said it.</param>
    public SqlConstraintException InWords(SqlConstraintException refused)
    {
        ArgumentNullException.ThrowIfNull(refused);
        if (refused.Kind is not SqlConstraintKind.BrokenCheck
            || Checks.FirstOrDefault(check => check.Check.Name == refused.ConstraintName) is not { Condition: not null } check
            || !refused.Message.Contains(check.Check.Definition, StringComparison.Ordinal))
        {
            return refused;
        }

        return new SqlConstraintException(
            refused.Kind,
            refused.Table,
            refused.ConstraintName,
            refused.OtherTable,
            refused.Message.Replace(check.Check.Definition, $"that {check.Describe(Columns)}", StringComparison.Ordinal),
            refused.InnerException ?? refused);
    }

    /// <summary>Checks that an ID can name a reference.</summary>
    /// <exception cref="ArgumentException">The ID breaks a rule listed on <see cref="Id"/>.</exception>
    public static void CheckId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength || !Regex.IsMatch(id, DataSource.IdPattern))
        {
            throw new ArgumentException(
                $"The reference ID '{id}' must be 1 to {MaxIdLength} characters, start with a lower-case letter " +
                "or underscore, and contain only lower-case ASCII letters, digits, and underscores.");
        }

        if (id.Contains("__", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"The reference ID '{id}' cannot have two underscores in a row, which mark the names " +
                "made from an ID.");
        }
    }

    /// <summary>Checks that the reference can be created.</summary>
    /// <exception cref="ArgumentException">
    /// The ID is not valid, the description breaks a rule of <see cref="DescriptionRules"/>,
    /// there are no columns, a column is listed twice or has a name kept for the audit table,
    /// there is no key, a key column is listed twice or is not a column, a column breaks a rule
    /// of <see cref="SqlColumnRules"/>, or the reference is given indexes, foreign keys, or checks.
    /// </exception>
    public void Check()
    {
        CheckId(Id);
        DescriptionRules.Check($"reference '{Id}'", Description);
        var label = $"Reference '{Id}'";

        if (Indexes.Count > 0)
        {
            throw new ArgumentException($"{label} is created without indexes. They are added to it once it exists.");
        }

        if (ForeignKeys.Count > 0)
        {
            throw new ArgumentException(
                $"{label} is created without foreign keys. They are added to it once it exists.");
        }

        if (Checks.Count > 0)
        {
            throw new ArgumentException($"{label} is created without checks. They are added to it once it exists.");
        }

        if (Columns.Count == 0)
        {
            throw new ArgumentException($"{label} has no columns.");
        }

        var names = new HashSet<SqlColumnName>();
        foreach (var column in Columns)
        {
            if (!names.Add(column.Name))
            {
                throw new ArgumentException($"{label} lists column '{column.Name.Name}' more than once.");
            }

            if ((column.Name.Name ?? "").StartsWith(ReferenceDataAudit.ColumnPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"{label} cannot have a column named '{column.Name.Name}': names that start with " +
                    $"'{ReferenceDataAudit.ColumnPrefix}' are kept for the audit table.");
            }
        }

        if (KeyColumns.Count == 0)
        {
            throw new ArgumentException($"{label} needs a key, so that the changes to a row can be told apart.");
        }

        var keys = new HashSet<SqlColumnName>();
        foreach (var key in KeyColumns)
        {
            if (!names.Contains(key))
            {
                throw new ArgumentException($"{label} has no column named '{key.Name}' to use in its key.");
            }

            if (!keys.Add(key))
            {
                throw new ArgumentException($"{label} lists key column '{key.Name}' more than once.");
            }
        }

        // The rules of the table itself: what an identity column and the sizes of columns can be.
        SqlColumnRules.Check(new SqlTable { Name = Table, Columns = Columns, KeyColumns = KeyColumns });
    }
}

/// <summary>A reference as it is listed: its ID, and what it was described as.</summary>
/// <param name="Id">The reference's ID.</param>
/// <param name="Description">What the reference holds and what it is for, or null when it has not been described.</param>
public sealed record ReferenceDataSummary(string Id, string? Description);
