#nullable enable

namespace AbcDw;

/// <summary>
/// The shape of a reference's audit table, which records every change to the reference's rows.
/// </summary>
/// <remarks>
/// <para>
/// Each change to a row adds one row to the audit table. It starts with the five columns named
/// here, followed by a copy of every column of the reference, holding the row as it was after
/// the change, or as it was just before it was removed.
/// </para>
/// <para>
/// The changes are numbered in the order they were made, so the audit table can be read as a
/// stream: a reader that remembers the last <see cref="EventIdColumn"/> it saw asks for the
/// changes after it. The numbers go up but can have gaps, and a change made by a long-running
/// batch can be committed after a change with a larger number.
/// </para>
/// <para>
/// The audit table always has the same columns as the reference: a column added to or dropped
/// from the reference is added to or dropped from the audit table, along with what it held.
/// A column that is renamed, or given another kind or size, is changed in the audit table too.
/// Its copy of a column always allows null, whatever the reference's column does.
/// </para>
/// <para>
/// A recorded change can hold a value that a column could not hold after it is given another
/// kind or size, even when no row of the reference does any more. Such a change to a column is
/// refused unless the caller accepts the loss, and then the value is cleared: the recorded
/// change stays, with null for that column. So a null in the audit table means that the row
/// held no value, or that the value was cleared this way.
/// </para>
/// </remarks>
public static class ReferenceDataAudit
{
    /// <summary>What the names of the audit table's own columns start with. No reference column can.</summary>
    public const string ColumnPrefix = "__audit_";

    /// <summary>
    /// The number of the change, filled in by the database. A later change has a larger
    /// number. It is the audit table's key.
    /// </summary>
    public static readonly SqlColumnName EventIdColumn = new("__audit_event_id");

    /// <summary>
    /// The kind of change: <see cref="Created"/>, <see cref="Updated"/>, <see cref="Deleted"/>,
    /// or <see cref="Undeleted"/>.
    /// </summary>
    public static readonly SqlColumnName EventColumn = new("__audit_event");

    /// <summary>When the change was made.</summary>
    public static readonly SqlColumnName EventAtColumn = new("__audit_event_at");

    /// <summary>
    /// Who made the change: the <see cref="SqlContext.User"/> given with the command that made
    /// it. Null when the command was given none.
    /// </summary>
    public static readonly SqlColumnName EventByColumn = new("__audit_event_by");

    /// <summary>
    /// Why the change was made: the <see cref="SqlContext.Comment"/> given with the command
    /// that made it. Null when the command was given none.
    /// </summary>
    public static readonly SqlColumnName EventCommentColumn = new("__audit_event_comment");

    /// <summary>A row was added whose key the reference never held before.</summary>
    public const string Created = "created";

    /// <summary>A row was changed. A row whose key was changed counts as removed and added.</summary>
    public const string Updated = "updated";

    /// <summary>A row was removed.</summary>
    public const string Deleted = "deleted";

    /// <summary>A row was added whose key the reference held before.</summary>
    public const string Undeleted = "undeleted";

    /// <summary>The audit table's own columns, in table order.</summary>
    internal static IReadOnlyList<SqlColumn> Columns { get; } =
    [
        new SqlColumn { Name = EventIdColumn, DataKind = SqlDataKind.Int64, IsNullable = false, IsIdentity = true },
        new SqlColumn { Name = EventColumn, DataKind = SqlDataKind.String, IsNullable = false },
        new SqlColumn { Name = EventAtColumn, DataKind = SqlDataKind.DateTimeOffset, IsNullable = false },
        new SqlColumn { Name = EventByColumn, DataKind = SqlDataKind.String },
        new SqlColumn { Name = EventCommentColumn, DataKind = SqlDataKind.String },
    ];
}
