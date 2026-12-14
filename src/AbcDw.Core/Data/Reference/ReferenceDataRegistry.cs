using System.Text.Json;

namespace AbcDw;

/// <summary>
/// The tables that record what was done to the definitions of the references, in the
/// <see cref="Schema"/> schema: an entry for each change, and the columns and the description
/// the reference had after it, and the condition of each check a reference was given. And how
/// a row of each is written and read.
/// </summary>
/// <remarks>
/// <para>
/// A reference itself is its table, as <see cref="ReferenceData"/> describes, and is read
/// from the database as it is. What is recorded here is how it came to be so.
/// </para>
/// <para>
/// The tables are AbcDw's own. They are created when the database is set up, as
/// <see cref="AbcDwDatabase"/> describes, and never on the way to changing a reference.
/// </para>
/// </remarks>
internal static class ReferenceDataRegistry
{
    public const string Schema = "reference_registry";

    public static readonly SqlObjectName Changes = new(Schema, "reference_change");
    public static readonly SqlObjectName ChangeColumns = new(Schema, "reference_change_column");
    public static readonly SqlObjectName ChangeDescriptions = new(Schema, "reference_change_description");
    public static readonly SqlObjectName Checks = new(Schema, "reference_check");

    private static readonly SqlColumnName ReferenceId = new("reference_id");
    private static readonly SqlColumnName Sequence = new("sequence");
    private static readonly SqlColumnName Kind = new("kind");
    private static readonly SqlColumnName Detail = new("detail");
    private static readonly SqlColumnName ChangedAt = new("changed_at");
    private static readonly SqlColumnName ChangedBy = new("changed_by");
    private static readonly SqlColumnName Comment = new("comment");
    private static readonly SqlColumnName Position = new("position");
    private static readonly SqlColumnName Name = new("name");
    private static readonly SqlColumnName PreviousName = new("previous_name");
    private static readonly SqlColumnName DataKind = new("data_kind");
    private static readonly SqlColumnName IsNullable = new("is_nullable");
    private static readonly SqlColumnName IsIdentity = new("is_identity");
    private static readonly SqlColumnName KeyPosition = new("key_position");
    private static readonly SqlColumnName MaxLength = new("max_length");
    private static readonly SqlColumnName Precision = new("precision");
    private static readonly SqlColumnName Scale = new("scale");
    private static readonly SqlColumnName ColumnComment = new("column_comment");
    private static readonly SqlColumnName CheckKind = new("check_kind");
    private static readonly SqlColumnName ColumnName = new("column_name");
    private static readonly SqlColumnName Comparison = new("comparison");
    private static readonly SqlColumnName CheckValues = new("check_values");
    private static readonly SqlColumnName Length = new("length");
    private static readonly SqlColumnName OtherColumn = new("other_column");
    private static readonly SqlColumnName Description = new("description");

    private static readonly SqlColumnName[] ChangeColumnNames =
        [ReferenceId, Sequence, Kind, Detail, ChangedAt, ChangedBy, Comment];

    private static readonly SqlColumnName[] DescriptionColumnNames = [ReferenceId, Sequence, Description];

    private static readonly SqlColumnName[] ColumnColumnNames =
    [
        ReferenceId, Sequence, Position, Name, PreviousName, DataKind, IsNullable, IsIdentity, KeyPosition,
        MaxLength, Precision, Scale, ColumnComment,
    ];

    private static readonly SqlColumnName[] CheckColumnNames =
        [ReferenceId, Name, CheckKind, ColumnName, Comparison, CheckValues, Length, OtherColumn];

    /// <summary>The tables, each after the ones its foreign keys refer to.</summary>
    public static IReadOnlyList<SqlTable> Tables { get; } =
    [
        // What was done to a reference, an entry for each time: what it was, by whom, when,
        // and why. A reference has no row of its own to refer to: it is its table.
        new SqlTable
        {
            Name = Changes,
            Columns =
            [
                Text(ReferenceId, ReferenceData.MaxIdLength),
                new SqlColumn { Name = Sequence, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Kind, 40),
                new SqlColumn { Name = Detail, DataKind = SqlDataKind.String },
                new SqlColumn { Name = ChangedAt, DataKind = SqlDataKind.DateTimeOffset },
                Text(ChangedBy, SqlContext.MaxUserLength, isNullable: true),
                Text(Comment, SqlContext.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [ReferenceId, Sequence],
        },

        // The columns the reference had after each entry, in table order, each with the name
        // it had in the entry before.
        new SqlTable
        {
            Name = ChangeColumns,
            Columns =
            [
                Text(ReferenceId, ReferenceData.MaxIdLength),
                new SqlColumn { Name = Sequence, DataKind = SqlDataKind.Int32, IsNullable = false },
                new SqlColumn { Name = Position, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Name, SqlIdentifier.MaxLength),
                Text(PreviousName, SqlIdentifier.MaxLength, isNullable: true),
                Text(DataKind, 40),
                new SqlColumn { Name = IsNullable, DataKind = SqlDataKind.Boolean, IsNullable = false },
                new SqlColumn { Name = IsIdentity, DataKind = SqlDataKind.Boolean, IsNullable = false },
                new SqlColumn { Name = KeyPosition, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = MaxLength, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = Precision, DataKind = SqlDataKind.Int32 },
                new SqlColumn { Name = Scale, DataKind = SqlDataKind.Int32 },
                Text(ColumnComment, SqlColumnRules.MaxCommentLength, isNullable: true),
            ],
            KeyColumns = [ReferenceId, Sequence, Position],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_reference_change_column_reference_change",
                    Columns = [ReferenceId, Sequence],
                    ReferencedTable = Changes,
                    ReferencedColumns = [ReferenceId, Sequence],
                },
            ],
        },

        // What the reference was described as after each entry. An entry after which it had
        // no description has no row here.
        new SqlTable
        {
            Name = ChangeDescriptions,
            Columns =
            [
                Text(ReferenceId, ReferenceData.MaxIdLength),
                new SqlColumn { Name = Sequence, DataKind = SqlDataKind.Int32, IsNullable = false },
                Text(Description, DescriptionRules.MaxLength),
            ],
            KeyColumns = [ReferenceId, Sequence],
            ForeignKeys =
            [
                new SqlForeignKey
                {
                    Name = "fk_reference_change_description_reference_change",
                    Columns = [ReferenceId, Sequence],
                    ReferencedTable = Changes,
                    ReferencedColumns = [ReferenceId, Sequence],
                },
            ],
        },

        // The condition each check of a reference was given, by the check's name. The check
        // itself is part of the reference's table: this is what it asks, in the form it was
        // asked in, so that it can be told in words and written again for a renamed column.
        new SqlTable
        {
            Name = Checks,
            Columns =
            [
                Text(ReferenceId, ReferenceData.MaxIdLength),
                Text(Name, SqlIdentifier.MaxLength),
                Text(CheckKind, 40),
                Text(ColumnName, SqlIdentifier.MaxLength),
                Text(Comparison, 40, isNullable: true),
                new SqlColumn { Name = CheckValues, DataKind = SqlDataKind.JSON },
                new SqlColumn { Name = Length, DataKind = SqlDataKind.Int32 },
                Text(OtherColumn, SqlIdentifier.MaxLength, isNullable: true),
            ],
            KeyColumns = [ReferenceId, Name],
        },
    ];

    private static SqlColumn Text(SqlColumnName name, int maxLength, bool isNullable = false) =>
        new() { Name = name, DataKind = SqlDataKind.String, MaxLength = maxLength, IsNullable = isNullable };

    // Writing rows

    /// <summary>
    /// The commands that add an entry to the record of a reference's definition, with its
    /// columns and its description. The first fails when the reference has an entry of that
    /// sequence already, which is what keeps two changes that are made at the same moment from
    /// both being recorded as the next.
    /// </summary>
    public static IEnumerable<ISqlCommand> Record(ReferenceDataChange change)
    {
        yield return new InsertRowsCommand(
            Changes,
            ChangeColumnNames,
            [[
                change.ReferenceId,
                change.Sequence,
                change.Kind.ToString(),
                change.Detail,
                change.ChangedAt,
                change.ChangedBy,
                change.Comment,
            ]]);

        var columns = change.Columns
            .Select((column, position) => (IReadOnlyList<object?>)
            [
                change.ReferenceId,
                change.Sequence,
                position,
                column.Column.Name.Name,
                column.PreviousName?.Name,
                column.Column.DataKind.ToString(),
                column.Column.IsNullable,
                column.Column.IsIdentity,
                column.KeyPosition,
                column.Column.MaxLength,
                column.Column.Precision,
                column.Column.Scale,
                column.Column.Comment,
            ])
            .ToArray();

        // One command takes a limited number of rows, and a reference can have more columns than that.
        foreach (var chunk in columns.Chunk(InsertRowsCommand.MaxRows))
        {
            yield return new InsertRowsCommand(ChangeColumns, ColumnColumnNames, chunk);
        }

        if (change.Description is not null)
        {
            yield return new InsertRowsCommand(
                ChangeDescriptions, DescriptionColumnNames, [[change.ReferenceId, change.Sequence, change.Description]]);
        }
    }

    /// <summary>
    /// The commands that remove the record of a reference's definition, the columns and the
    /// descriptions before the entries, and the conditions of its checks.
    /// </summary>
    public static IEnumerable<ISqlCommand> Delete(string id)
    {
        yield return new DeleteRowsCommand(ChangeColumns) { Filters = OfReference(id) };
        yield return new DeleteRowsCommand(ChangeDescriptions) { Filters = OfReference(id) };
        yield return new DeleteRowsCommand(Changes) { Filters = OfReference(id) };
        yield return new DeleteRowsCommand(Checks) { Filters = OfReference(id) };
    }

    /// <summary>The command that records the condition a check of a reference was given.</summary>
    public static ISqlCommand RecordCheck(string id, string check, SqlCheckCondition condition) =>
        new InsertRowsCommand(
            Checks,
            CheckColumnNames,
            [[
                id,
                check,
                condition.Kind.ToString(),
                condition.Column.Name,
                condition.Comparison?.ToString(),
                JsonSerializer.Serialize(condition.Values),
                condition.Length,
                condition.OtherColumn?.Name,
            ]]);

    /// <summary>The command that removes the condition of a check of a reference.</summary>
    public static ISqlCommand DeleteCheck(string id, string check) =>
        new DeleteRowsCommand(Checks) { Filters = [.. OfReference(id), new(Name, SqlFilterOperator.Equal, check)] };

    // Reading rows

    /// <summary>Checks that the database has the registry's tables, which setting it up creates.</summary>
    /// <exception cref="DatabaseNotSetUpException">One of the tables is missing.</exception>
    public static Task RequireAsync(ISqlDbController sql, SqlContext? context, CancellationToken cancellationToken) =>
        AbcDwDatabase.RequireTablesAsync(sql, Tables.Select(table => table.Name), context, cancellationToken);

    /// <summary>The filter that finds the entries of one reference, or their columns.</summary>
    public static SqlFilter[] OfReference(string id) => [new(ReferenceId, SqlFilterOperator.Equal, id)];

    /// <summary>The order the entries of a reference are listed in: the latest first.</summary>
    public static SqlSort[] LatestChangeFirst { get; } = [new(Sequence, Descending: true)];

    /// <summary>The order the columns of the entries of a reference are read in: by entry, then as the table had them.</summary>
    public static SqlSort[] ColumnOrder { get; } = [new(Sequence), new(Position)];

    /// <summary>The one column of the change table that tells which entries a reference has, without what they hold.</summary>
    public static SqlColumnName[] SequenceColumns { get; } = [Sequence];

    /// <summary>Which entry of its reference a row of any of the three tables of entries belongs to.</summary>
    public static int SequenceOf(RegistryRow row) => (int)row[Sequence]!;

    /// <summary>The description a row of the description table records.</summary>
    public static string DescriptionOf(RegistryRow row) => row.Text(Description);

    /// <summary>
    /// The entry a row of the change table records, with the columns that the rows of the
    /// column table give it, and the description that a row of the description table gives it,
    /// or none when it has no such row.
    /// </summary>
    public static ReferenceDataChange ToChange(RegistryRow row, IEnumerable<RegistryRow> columns, string? description) => new(
        row.Text(ReferenceId),
        SequenceOf(row),
        Enum.Parse<ReferenceDataChangeKind>(row.Text(Kind)),
        (string?)row[Detail],
        columns.Select(ToColumn).ToArray(),
        description,
        (DateTimeOffset?)row[ChangedAt],
        (string?)row[ChangedBy],
        (string?)row[Comment]);

    /// <summary>The name of the check a row of the check table is about.</summary>
    public static string CheckNameOf(RegistryRow row) => row.Text(Name);

    /// <summary>The condition a row of the check table records.</summary>
    public static SqlCheckCondition ToCondition(RegistryRow row) => new()
    {
        Kind = Enum.Parse<SqlCheckKind>(row.Text(CheckKind)),
        Column = new SqlColumnName(row.Text(ColumnName)),
        Comparison = row[Comparison] is string comparison ? Enum.Parse<SqlComparison>(comparison) : null,
        Values = row[CheckValues] is string values ? JsonSerializer.Deserialize<string[]>(values) ?? [] : [],
        Length = (int?)row[Length],
        OtherColumn = row[OtherColumn] is string other ? new SqlColumnName(other) : null,
    };

    private static ReferenceDataChangeColumn ToColumn(RegistryRow row) => new(
        new SqlColumn
        {
            Name = new SqlColumnName(row.Text(Name)),
            DataKind = Enum.Parse<SqlDataKind>(row.Text(DataKind)),
            IsNullable = (bool)row[IsNullable]!,
            IsIdentity = (bool)row[IsIdentity]!,
            MaxLength = (int?)row[MaxLength],
            Precision = (int?)row[Precision],
            Scale = (int?)row[Scale],
            Comment = (string?)row[ColumnComment],
        },
        row[PreviousName] is string previous ? new SqlColumnName(previous) : null,
        (int?)row[KeyPosition]);
}
