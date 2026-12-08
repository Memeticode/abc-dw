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

    /// <summary>
    /// A stable ID that is also the name of the reference's table. It must be at most
    /// <see cref="MaxIdLength"/> characters, start with a letter or underscore, contain only
    /// ASCII letters, digits, and underscores, and have no two underscores in a row.
    /// </summary>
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

    /// <summary>Checks that an ID can name a reference.</summary>
    /// <exception cref="ArgumentException">The ID breaks a rule listed on <see cref="Id"/>.</exception>
    public static void CheckId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength || !Regex.IsMatch(id, SqlIdentifier.Pattern))
        {
            throw new ArgumentException(
                $"The reference ID '{id}' must be 1 to {MaxIdLength} characters, start with a letter or " +
                "underscore, and contain only ASCII letters, digits, and underscores.");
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
    /// The ID is not valid, there are no columns, a column is listed twice or has a name kept
    /// for the audit table, there is no key, a key column is listed twice or is not a column,
    /// or a column breaks a rule of <see cref="SqlColumnRules"/>.
    /// </exception>
    public void Check()
    {
        CheckId(Id);
        var label = $"Reference '{Id}'";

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
