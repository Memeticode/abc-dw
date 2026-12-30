namespace AbcDw;

/// <summary>Describes commands in plain words, for showing to a person before or after they run.</summary>
public static class SqlCommandDescriptions
{
    /// <summary>Returns a short description of what the command does.</summary>
    public static string Describe(ISqlCommand command) => command switch
    {
        CreateSchemaCommand c => $"Create schema {c.Schema} if it does not exist",
        DropSchemaCommand c => $"Drop schema {c.Schema} if it exists",
        CreateTableCommand c =>
            $"Create table {Name(c.Table.Name)} with columns {Columns(c.Table.Columns)}{Extras(c.Table)}",
        AlterTableCommand c => $"Alter table {Name(c.Table)}: {Changes(c)}",
        AddIdentityKeyCommand c =>
            $"Add identity column {c.Column.Name.Name} to table {Name(c.Table)} and make it the key in place of " +
            $"{string.Join(", ", c.UniqueColumns.Select(column => column.Name))}, which " +
            $"{(c.UniqueColumns.Count == 1 ? "stays" : "stay")} unique",
        SetTableCommentCommand { Comment: { } comment } c =>
            $"Give table {Name(c.Table)} the comment \"{Shortened(comment)}\"",
        SetTableCommentCommand c => $"Take the comment of table {Name(c.Table)} away",
        // An index is told by what it is ordered by. Its name is for the database: where an
        // index is named by AbcDw, nobody who reads this has seen the name.
        CreateIndexCommand c =>
            $"Create {(c.Index.IsUnique ? "a unique" : "an")} index on table {Name(c.Table)}, ordered by " +
            OrderedBy(c.Index),
        DropIndexCommand c => $"Drop an index from table {Name(c.Table)} if it exists",
        // A unique constraint is told by what it keeps unique, for the same reason.
        CreateUniqueConstraintCommand c =>
            $"Keep {string.Join(", ", c.Columns.Select(column => column.Name))} unique in table {Name(c.Table)}",
        DropUniqueConstraintCommand c => $"Drop a unique constraint from table {Name(c.Table)} if it exists",
        // A foreign key is told by what refers to what, for the same reason.
        CreateForeignKeyCommand c =>
            $"Create a foreign key from {Between(c.Table, c.ForeignKey)}" +
            (c.ForeignKey.OnDelete is SqlForeignKeyAction.Cascade ? ", which deletes rows with the rows they refer to" : ""),
        DropForeignKeyCommand c => $"Drop a foreign key from table {Name(c.Table)} if it exists",
        // A check is told by what it asks, for the same reason.
        CreateCheckCommand c => $"Create a check on table {Name(c.Table)} that {SqlCheckRules.Describe(c.Condition)}",
        DropCheckCommand c => $"Drop a check from table {Name(c.Table)} if it exists",
        InsertRowsCommand c => $"Insert {Rows(c.Rows.Count)} into table {Name(c.Table)}",
        BulkInsertRowsCommand c => $"Insert the rows that arrive into table {Name(c.Table)}",
        UpsertRowsCommand c => $"Insert or update {Rows(c.Rows.Count)} in table {Name(c.Table)}, matched on its key",
        UpdateRowsCommand c =>
            $"Update {string.Join(", ", c.Values.Select(value => value.Column.Name))} in " +
            $"{Target(c.Filters)} of table {Name(c.Table)}",
        DeleteRowsCommand c => $"Delete {Target(c.Filters)} of table {Name(c.Table)}",
        DeleteRowsByKeyCommand c =>
            $"Delete the rows of table {Name(c.Table)} whose key is one of the " +
            $"{(c.Keys.Count == 1 ? "1 key" : $"{c.Keys.Count} keys")} given",
        CreateOrReplaceViewCommand c => $"Create or replace view {Name(c.View.Name)}",
        CreateOrReplaceProcedureCommand c => $"Create or replace procedure {Name(c.Procedure.Name)}",
        CreateOrReplaceFunctionCommand c => $"Create or replace function {Name(c.Function.Name)}",
        CreateOrReplaceTriggerCommand c =>
            $"Create or replace trigger {Name(c.Trigger.Name)}, which runs after each " +
            $"{Events(c.Trigger.Events)} on table {Name(c.Trigger.Table)}",
        DropObjectCommand c => $"Drop {c.Kind.ToString().ToLowerInvariant()} {Name(c.Name)} if it exists",
        ExecuteProcedureCommand c => $"Run procedure {Name(c.Procedure)}",
        CreateRoleCommand c => $"Create role {c.Role} if it does not exist",
        GrantRoleCommand c => c.Member is null
            ? $"Give role {c.Role} to the login AbcDw connects with"
            : $"Give role {c.Role} to role {c.Member}",
        GrantSchemaCommand c => c.Access switch
        {
            SqlSchemaAccess.Read => $"Let role {c.Role} read what schema {c.Schema} holds",
            SqlSchemaAccess.Load => $"Let role {c.Role} change the rows of the tables in schema {c.Schema}",
            _ => $"Let role {c.Role} own objects in schema {c.Schema}",
        },
        CreateRunAsRoutineCommand c =>
            $"Create or replace routine {Name(c.RunAs.Routine)}, through which SQL is run as role {c.RunAs.Role}",
        ShareLockCommand c => $"Share lock {c.Name} until the batch ends",
        EnableLinkKindCommand c => $"Install what a link to {SqlLinkRules.Describe(c.Kind)} needs",
        EnableShapesCommand => "Install what columns of shapes need",
        EnableSnapshotReadsCommand => "Make each statement see the data as it was at one moment, once the rest has been done",
        CreateLinkCommand c => $"Create link {c.Link.Name} to {Target(c.Link)}",
        AlterLinkCommand c =>
            $"Change link {c.Link.Name} to go to {Target(c.Link)}, " +
            (c.Password is null ? "keeping its password" : "with a new password"),
        DropLinkCommand c => $"Drop link {c.Name} if it exists",
        CopyLinkCommand c =>
            $"Make link {c.Name} go to database {c.Database} on the server of link {c.From}, with the same login " +
            "and password",
        CreateLinkedTableCommand c =>
            $"Create linked table {Name(c.Name)}, which reads {Name(c.Relation)} through link {c.Link}, with columns " +
            string.Join(", ", c.Columns.Select(column => column.Name)),
        DropLinkedTableCommand c => $"Drop linked table {Name(c.Name)} if it exists",
        BatchCommand c => $"Run {c.Flatten().Count} commands as one unit",
        null => throw new ArgumentNullException(nameof(command)),
        _ => command.GetType().Name,
    };

    private static string Name(SqlObjectName name) => $"{name.Schema}.{name.Name}";

    /// <summary>
    /// What an index is ordered by, as it is written in descriptions and messages: its key
    /// columns in order, each marked when it runs from the largest value to the smallest.
    /// </summary>
    public static string OrderedBy(SqlIndex index) => string.Join(
        ", ", index.KeyColumns.Select(key => key.Descending ? $"{key.Column.Name} descending" : key.Column.Name));

    /// <summary>
    /// What a foreign key of a table runs between, as it is written in descriptions and
    /// messages: its columns and their table, then the columns they refer to and theirs.
    /// </summary>
    public static string Between(SqlObjectName table, SqlForeignKey foreignKey) =>
        $"{string.Join(", ", foreignKey.Columns.Select(column => column.Name))} of table {Name(table)} to " +
        $"{string.Join(", ", foreignKey.ReferencedColumns.Select(column => column.Name))} of table " +
        Name(foreignKey.ReferencedTable);

    private static string Rows(int count) => count == 1 ? "1 row" : $"{count} rows";

    /// <summary>Where a link goes and the login it signs in with. A password is never part of a description.</summary>
    private static string Target(SqlLink link) =>
        $"{SqlLinkRules.Describe(link.Kind)} at {link.Server}:{link.Port}, database {link.Database}, as {link.User}, " +
        SqlLinkRules.Describe(link.Encryption);

    private static string Target(IReadOnlyList<SqlFilter> filters) => filters.Count == 0
        ? "every row"
        : $"the rows filtered on {string.Join(", ", filters.Select(filter => filter.Column.Name).Distinct())}";

    private static string Events(SqlTriggerEvents events) => string.Join(
        ", ", SqlTriggerRules.Split(events).Select(single => single.ToString().ToLowerInvariant()));

    private static string Columns(IEnumerable<SqlColumn> columns) =>
        string.Join(", ", columns.Select(column => column.Name.Name));

    /// <summary>
    /// The indexes and foreign keys of a table, and its comment cut short when it is long, or
    /// nothing when it has none of them.
    /// </summary>
    private static string Extras(SqlTable table)
    {
        var indexes = table.Indexes.Count > 0
            ? $" and indexes {string.Join(", ", table.Indexes.Select(index => index.Name))}"
            : "";
        var foreignKeys = table.ForeignKeys.Count > 0
            ? $" and foreign keys {string.Join(", ", table.ForeignKeys.Select(foreignKey => foreignKey.Name))}"
            : "";
        var comment = table.Comment is { } text ? $", with the comment \"{Shortened(text)}\"" : "";
        return indexes + foreignKeys + comment;
    }

    /// <summary>
    /// A change to a column, as what the column becomes: its new name when it gets one, its
    /// kind and size, whether it stops allowing null, and its comment when it has one, cut
    /// short when it is long.
    /// </summary>
    private static string Change(SqlColumnChange change) =>
        $"change {change.Column.Name} to " +
        (change.To.Name != change.Column ? $"{change.To.Name.Name} " : "") +
        SqlColumnRules.KindAndSize(change.To) +
        (change.To.IsNullable || change.To.IsIdentity ? "" : ", not null") +
        (change.To.Comment is { } comment ? $", with the comment \"{Shortened(comment)}\"" : "") +
        (change.ClearConflictingValues ? ", clearing the values that do not fit" : "");

    /// <summary>Text of at most 60 characters: longer text is cut short, never inside a character that takes two.</summary>
    private static string Shortened(string text)
    {
        if (text.Length <= 60)
        {
            return text;
        }

        var end = char.IsHighSurrogate(text[56]) ? 56 : 57;
        return $"{text[..end]}...";
    }

    private static string Changes(AlterTableCommand command)
    {
        var parts = new List<string>();
        if (command.AddColumns.Count > 0)
        {
            parts.Add($"add {Columns(command.AddColumns)}");
        }

        if (command.DropColumns.Count > 0)
        {
            parts.Add($"drop {string.Join(", ", command.DropColumns.Select(column => column.Name))}");
        }

        parts.AddRange(command.ChangeColumns.Select(Change));

        return parts.Count > 0 ? string.Join("; ", parts) : "no changes";
    }
}
