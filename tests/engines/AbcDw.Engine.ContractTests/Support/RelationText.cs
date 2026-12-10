namespace AbcDw.Engine.ContractTests;

/// <summary>
/// Writes a constraint or an index on one line, so that a test compares everything that was
/// read of it at once, and a failure shows what differs.
/// </summary>
public static class RelationText
{
    /// <summary>The name, the kind, the columns, what a foreign key refers to, the definition, and whether it is validated.</summary>
    public static string Of(SqlRelationConstraint constraint) => string.Join(
        " | ",
        constraint.Name,
        constraint.Kind,
        string.Join(", ", constraint.Columns),
        constraint.ReferencedRelation is { } referenced
            ? $"{referenced.Schema}.{referenced.Name} ({string.Join(", ", constraint.ReferencedColumns)})"
            : "-",
        constraint.Definition,
        constraint.IsValidated ? "validated" : "not validated");

    /// <summary>The name, the method, whether it is unique, what it is ordered by, what else it holds, its filter, and the constraint it enforces.</summary>
    public static string Of(SqlRelationIndex index) => string.Join(
        " | ",
        index.Name,
        index.Method,
        index.IsUnique ? "unique" : "not unique",
        index.KeyColumns.Count > 0
            ? string.Join(", ", index.KeyColumns.Select(column => column.Expression + (column.IsDescending ? " DESC" : "")))
            : "-",
        index.IncludedColumns.Count > 0 ? string.Join(", ", index.IncludedColumns) : "-",
        index.Filter ?? "-",
        index.Constraint ?? "-");
}
