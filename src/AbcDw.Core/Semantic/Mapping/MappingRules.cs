using System.Text.RegularExpressions;

namespace AbcDw.Semantic;

/// <summary>What every mapping of the semantic layer to a dataset is held to, whatever it maps.</summary>
internal static class MappingRules
{
    /// <summary>Whether a name can be the name of a schema, a table or view, or a column.</summary>
    public static bool IsIdentifier(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= SqlIdentifier.MaxLength && Regex.IsMatch(name, SqlIdentifier.Pattern);

    /// <summary>
    /// Checks that a dataset is named as one can be, and is none of the tables AbcDw keeps of
    /// itself: what is mapped is read by everyone the semantic layer is shown to, and the
    /// registries hold what is not for them, such as who may sign in.
    /// </summary>
    public static void CheckDataset(string label, SqlObjectName dataset)
    {
        if (!IsIdentifier(dataset.Schema) || !IsIdentifier(dataset.Name))
        {
            throw new ArgumentException($"{label} names a dataset, '{dataset.Schema}.{dataset.Name}', whose name cannot be one.");
        }

        if (AbcDwDatabase.OwnSchemas.Any(own =>
                own.Group is not AbcDwSchemaGroup.Warehouse && string.Equals(own.Name, dataset.Schema, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException(
                $"{label} names {NameOf(dataset)}, which is in a schema AbcDw keeps for itself. Only data of the warehouse and of its sources is mapped.");
        }
    }

    /// <summary>A dataset as a message names it.</summary>
    public static string NameOf(SqlObjectName dataset) => $"dataset '{dataset.Schema}.{dataset.Name}'";

    /// <summary>Whether a column of a data kind can hold values of a kind of the semantic layer. An integer is a number too.</summary>
    public static bool CanHold(SqlDataKind column, ValueKind kind) => kind switch
    {
        ValueKind.Text => column is SqlDataKind.String,
        ValueKind.Integer => column is SqlDataKind.Int16 or SqlDataKind.Int32 or SqlDataKind.Int64,
        ValueKind.Number => column is SqlDataKind.Int16 or SqlDataKind.Int32 or SqlDataKind.Int64
            or SqlDataKind.Decimal or SqlDataKind.Float32 or SqlDataKind.Float64,
        ValueKind.Boolean => column is SqlDataKind.Boolean,
        ValueKind.Date => column is SqlDataKind.Date,
        ValueKind.DateTime => column is SqlDataKind.DateTime,
        ValueKind.JSON => column is SqlDataKind.JSON,
        _ => false,
    };

    /// <summary>The columns of a dataset as the database has it.</summary>
    /// <exception cref="ArgumentException">The database has no such table or view.</exception>
    public static async Task<IReadOnlyList<SqlRelationColumn>> ColumnsOfAsync(
        string label, SqlObjectName dataset, ISqlDbController sql, SqlContext? context, CancellationToken cancellationToken) =>
        await sql.QueryAsync(new GetRelationColumnsQuery(dataset), context, cancellationToken)
            ?? throw new ArgumentException($"{label} names {NameOf(dataset)}, which the database does not have.");

    /// <summary>Checks that a dataset has a column, that the model can use it, and that it can hold what a field is.</summary>
    public static void CheckFits(
        string label, SqlObjectName dataset, IReadOnlyList<SqlRelationColumn> columns, string field, SqlColumnName name, ValueKind kind)
    {
        var column = columns.FirstOrDefault(each => each.Name == name.Name)
            ?? throw new ArgumentException(
                $"{label} reads field '{field}' from column '{name.Name}', which {NameOf(dataset)} does not have.");
        if (column.Column is null)
        {
            throw new ArgumentException(
                $"{label} reads field '{field}' from column '{name.Name}' of {NameOf(dataset)}, which cannot be used. {column.Unusable}");
        }

        if (!CanHold(column.Column.DataKind, kind))
        {
            throw new ArgumentException(
                $"{label} reads field '{field}', which is {kind}, from column '{name.Name}' of {NameOf(dataset)}, which holds " +
                $"{column.Column.DataKind} values.");
        }
    }

    /// <summary>The kind of the one value that tells the entities of a population apart, or null when more than one field does, or an entity.</summary>
    public static ValueKind? KeyKindOf(Population population) =>
        population.KeyFields.Count == 1
            ? population.EntityAttributeFields.FirstOrDefault(each => each.Id == population.KeyFields[0])?.Kind
            : null;
}
