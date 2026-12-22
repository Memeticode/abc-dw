using System.Text.Json.Nodes;

namespace AbcDw.Server;

/// <summary>
/// The agent's tools for reference data: every endpoint under <c>/references</c>, each under a
/// name, with what it does and what it takes.
/// </summary>
/// <remarks>
/// <para>
/// The words here are what the agent reads to choose a tool and to call it rightly, so they
/// say what an answer holds and how a filter, a sort, a key, a column, and a check are
/// written, as <see cref="ReferenceEndpoints"/> reads them.
/// </para>
/// <para>
/// A tool that changes something takes what the endpoint's request takes, but for why the
/// change is made: that is for the person who confirms the change to say, not the agent.
/// </para>
/// </remarks>
internal static class ReferenceAgentTools
{
    private const string AreaName = "reference_data";

    /// <summary>The most rows one call reads.</summary>
    private const int MaxRows = 100;

    public static AgentToolArea Area { get; } = new(
        AreaName,
        "Reference data: the references of the deployment, which are small tables that people edit by hand, each with " +
        "its definition (columns, key, indexes, foreign keys, checks), its rows, and the history of both. In SQL, a " +
        $"reference is the table of its ID in the schema {ReferenceData.Schema}, such as {ReferenceData.Schema}.countries.");

    private const string RowSetNote =
        "The answer has 'columns' (each with its name and data kind), 'rows' (each a list of values in the order of " +
        "the columns), and 'totalRowCount', which counts every row that matches, not only those of this page.";

    private const string ValuesNote =
        "A value is written as JSON of its kind: text as a string, a number as a number, true or false, a date as " +
        "\"2026-03-31\", a date and time as \"2026-03-31T13:45:00\", and null for no value.";

    private const string NamesNote =
        "The index, foreign key, or check gets its name from AbcDw. The reference's definition, which reference_get " +
        "reads, reports that name afterwards, and it is what the index, foreign key, or check is dropped by.";

    // What the tools take, piece by piece.

    private static JsonObject Text(string description) => new() { ["type"] = "string", ["description"] = description };

    private static JsonObject Flag(string description) => new() { ["type"] = "boolean", ["description"] = description };

    private static JsonObject Whole(string description, int? least = null, int? most = null)
    {
        var number = new JsonObject { ["type"] = "integer", ["description"] = description };
        if (least is not null)
        {
            number["minimum"] = least;
        }

        if (most is not null)
        {
            number["maximum"] = most;
        }

        return number;
    }

    private static JsonObject OneOf(string description, IEnumerable<string> values) => new()
    {
        ["type"] = "string",
        ["enum"] = new JsonArray(values.Select(value => (JsonNode?)value).ToArray()),
        ["description"] = description,
    };

    private static JsonObject ListOf(JsonObject items, string description) =>
        new() { ["type"] = "array", ["items"] = items, ["description"] = description };

    private static JsonObject Texts(string description) => ListOf(new JsonObject { ["type"] = "string" }, description);

    private static JsonObject Thing(string? description, (string Name, JsonObject Schema)[] properties, params string[] required)
    {
        var thing = new JsonObject { ["type"] = "object" };
        if (description is not null)
        {
            thing["description"] = description;
        }

        thing["properties"] = new JsonObject(properties.Select(property => KeyValuePair.Create(property.Name, (JsonNode?)property.Schema)));
        if (required.Length > 0)
        {
            thing["required"] = new JsonArray(required.Select(name => (JsonNode?)name).ToArray());
        }

        thing["additionalProperties"] = false;
        return thing;
    }

    /// <summary>An object whose properties are whatever columns the reference has.</summary>
    private static JsonObject ByColumn(string description) => new() { ["type"] = "object", ["description"] = description };

    private static string Takes((string Name, JsonObject Schema)[] properties, params string[] required) =>
        Thing(null, properties, required).ToJsonString();

    private static (string, JsonObject) Id => ("id", Text("The ID of the reference, as reference_list gives it."));

    private static (string, JsonObject) Limit => ("limit", Whole("How many to read at most. 50 when left out.", 1, MaxRows));

    private static (string, JsonObject) Offset => ("offset", Whole("How many to skip, to read a later page. 0 when left out.", 0));

    private static JsonObject Column() => Thing(
        "A column of a reference.",
        [
            ("name", Text("The column's name: lower-case letters, digits, and underscores, after a letter.")),
            ("dataKind", OneOf("The kind of value the column holds.", Enum.GetNames<SqlDataKind>())),
            ("isNullable", Flag("Whether a row may hold no value in the column. Left out, it may. A key column may not.")),
            ("maxLength", Whole("The most characters a String column holds. Left out, text of any length. A key column of text has one.")),
            ("precision", Whole("How many digits a Decimal column holds in all. Given with scale, or not at all.")),
            ("scale", Whole("How many of a Decimal column's digits are after the decimal point.")),
            ("comment", Text("What the column holds, in a few words, kept with the column. In a change, leaving it out takes the comment away.")),
        ],
        "name",
        "dataKind");

    private static JsonObject IndexColumns() => ListOf(
        Thing(
            null,
            [("name", Text("The column's name.")), ("isDescending", Flag("Whether the index runs from the largest value to the smallest in this column."))],
            "name"),
        "The columns the index is ordered by, most significant first.");

    private static JsonObject Condition() => Thing(
        "What a check asks of every row. A row that holds no value in a column the check reads meets it.",
        [
            ("kind", OneOf(
                "What is asked of the column: Compare it to a value, that it is Between two values, that it is OneOf some values, " +
                "that its text is NotBlank, that its text has a MinLength, that its text matches a pattern (Like), or that it " +
                "compares to another column (CompareColumns).",
                Enum.GetNames<SqlCheckKind>())),
            ("column", Text("The column the check is about.")),
            ("comparison", OneOf("How the column compares, for Compare and CompareColumns.", Enum.GetNames<SqlComparison>())),
            ("values", Texts(
                "The values, each written as text: one for Compare, the smallest and the largest for Between, one or more for " +
                "OneOf, and the pattern for Like, in which % stands for any text and _ for any one character.")),
            ("length", Whole("The fewest characters the text has, for MinLength.")),
            ("otherColumn", Text("The column to compare to, for CompareColumns.")),
        ],
        "kind",
        "column");

    private static AgentToolBinding Reads(string name, string route, string summary, string takes) =>
        new(name, AreaName, "GET", route, summary, takes);

    /// <summary>A tool whose endpoint says what the change would do before it is made, and keeps why it was made.</summary>
    private static AgentToolBinding Changes(string name, string method, string route, string summary, string takes) =>
        new(name, AreaName, method, route, summary, takes)
        {
            Preview = AgentToolPreview.Plan,
            CommentIn = method == "DELETE" ? AgentToolComment.Query : AgentToolComment.Body,
        };

    /// <summary>A tool that changes rows: its endpoint makes the change or refuses it, and has no preview.</summary>
    private static AgentToolBinding ChangesRows(string name, string method, string route, string summary, string takes) =>
        new(name, AreaName, method, route, summary, takes) { CommentIn = AgentToolComment.Body, Details = ValuesNote };

    public static IReadOnlyList<AgentToolBinding> Tools { get; } =
    [
        // Reading

        Reads("reference_list", "/references", "Lists the references there are, each with its ID and its description.", Takes([])),

        Reads(
            "reference_get",
            "/references/{id}",
            "Reads the definition of one reference: its description, its columns with their data kinds and comments, its key, and its indexes, foreign keys, and checks.",
            Takes([Id], "id")),

        Reads(
            "reference_rows",
            "/references/{id}/rows",
            "Reads a page of the rows of one reference, sorted and filtered as asked, and counts the rows that match.",
            Takes(
                [
                    Id, Limit, Offset,
                    ("sort", Text("Column names separated by commas, each with a leading - to sort from largest to smallest, such as label,-rank.")),
                    ("filter", Texts(
                        "Conditions every row is to meet, each written column:operator:value, such as label:Contains:nor, or " +
                        "column:operator for IsNull and IsNotNull.")),
                ],
                "id")) with
        {
            MaxLimit = MaxRows,
            Details =
                "The operators of a filter are Equal, NotEqual, LessThan, LessThanOrEqual, GreaterThan, GreaterThanOrEqual, " +
                "Contains, StartsWith, IsNull, and IsNotNull. A value is written as it is shown: a date as 2026-03-31, a " +
                "number with a point before its decimals. To count rows, read with limit 1 and look at totalRowCount. " +
                RowSetNote,
        },

        Reads(
            "reference_row_history",
            "/references/{id}/rows/history",
            "Reads the changes that were made to one row of a reference, the newest first: what the row held after each, who made it, and when.",
            Takes(
                [
                    Id,
                    ("key", Texts("The key of the row: one entry for each key column of the reference, written column:value, such as code:NO.")),
                    Limit, Offset,
                ],
                "id",
                "key")) with
        {
            MaxLimit = MaxRows,
            Details = "The key columns of a reference are in its definition, which reference_get reads. " + RowSetNote,
        },

        Reads(
            "reference_changes",
            "/references/{id}/changes",
            "Reads the changes that were made to any row of a reference, the newest first: which row, what it held after, who made the change, and when.",
            Takes([Id, Limit, Offset], "id")) with
        {
            MaxLimit = MaxRows,
            Details = RowSetNote,
        },

        Reads(
            "reference_definition_changes",
            "/references/{id}/definition-changes",
            "Reads what was done to the definition of a reference, the latest first: that it was created, and each time its columns, indexes, foreign keys, checks, or description changed, with who did it, when, and why.",
            Takes([Id], "id")),

        // Changing the definition

        Changes(
            "reference_create",
            "POST",
            "/references",
            "Creates a reference: a table with the columns and the key given, and with the description, indexes, foreign keys, and checks given, all of it or nothing.",
            Takes(
                [
                    ("id", Text("The ID of the new reference, which is also the name of its table and cannot be changed later: up to 40 lower-case letters, digits, and single underscores, after a letter.")),
                    ("description", Text("What the reference holds and what it is for, in plain text. At most 2,000 characters.")),
                    ("columns", ListOf(Column(), "The columns, in order.")),
                    ("keyColumns", Texts("The names of the columns that are the key, by which a row is found. A reference has a key, and keeps it.")),
                    ("indexes", ListOf(
                        Thing(null, [("columns", IndexColumns()), ("isUnique", Flag("Whether no two rows may hold the same values in those columns."))], "columns"),
                        "Indexes to give the reference from the start.")),
                    ("foreignKeys", ListOf(
                        Thing(
                            null,
                            [
                                ("columns", Texts("The columns of this reference that refer to the other one: one for each column of its key.")),
                                ("referencedReference", Text("The ID of the reference referred to.")),
                            ],
                            "columns",
                            "referencedReference"),
                        "Foreign keys to give the reference from the start, each to the key of another reference.")),
                    ("checks", ListOf(Thing(null, [("condition", Condition())], "condition"), "Checks to give the reference from the start.")),
                ],
                "id",
                "columns",
                "keyColumns")),

        Changes(
            "reference_drop",
            "DELETE",
            "/references/{id}",
            "Drops a reference: its table with every row, the history of its rows, and the history of its definition. It cannot be undone.",
            Takes([Id], "id")) with
        {
            CommentIn = AgentToolComment.None,
        },

        Changes(
            "reference_set_description",
            "PUT",
            "/references/{id}/description",
            "Gives a reference another description, or takes its description away.",
            Takes([Id, ("description", Text("What the reference holds and what it is for, in plain text, at most 2,000 characters. Left out or empty, the reference has none."))], "id")),

        Changes(
            "reference_change_columns",
            "POST",
            "/references/{id}/columns",
            "Adds columns to a reference, drops columns from it, and changes columns: their name, kind, size, whether they allow no value, and their comment.",
            Takes(
                [
                    Id,
                    ("add", ListOf(Column(), "Columns to add, after the existing ones.")),
                    ("drop", Texts("The names of the columns to drop. Their values are gone, also from the history.")),
                    ("change", ListOf(
                        Thing(
                            null,
                            [("column", Text("The name the column has now.")), ("to", Column())],
                            "column",
                            "to"),
                        "Columns to change. Each is given whole as it is to be: another name renames it, and what is left out means what it means for a new column.")),
                    ("loseHistory", Flag("True to make a change that the rows allow and the history does not: the values in the history that the changed column could not hold are then cleared. Without it such a change is refused. Set it only when the person has said that losing them is acceptable.")),
                ],
                "id")) with
        {
            Details = "Read the reference with reference_get first: a column is changed from what it is, and a key column is not dropped.",
        },

        Changes(
            "reference_add_index",
            "POST",
            "/references/{id}/indexes",
            "Gives a reference an index, ordered by the columns given, unique or not.",
            Takes([Id, ("columns", IndexColumns()), ("isUnique", Flag("Whether no two rows may hold the same values in those columns. Left out, they may."))], "id", "columns")) with
        {
            Details = NamesNote,
        },

        Changes(
            "reference_drop_index",
            "DELETE",
            "/references/{id}/indexes/{index}",
            "Takes an index of a reference away.",
            Takes([Id, ("index", Text("The name of the index, as the reference's definition reports it."))], "id", "index")),

        Changes(
            "reference_add_foreign_key",
            "POST",
            "/references/{id}/foreign-keys",
            "Gives a reference a foreign key: columns of its own that refer to the key of another reference, so that a row can only hold what the other reference has.",
            Takes(
                [
                    Id,
                    ("columns", Texts("The columns of this reference that are to refer to the other one: one for each column of its key.")),
                    ("referencedReference", Text("The ID of the reference to refer to.")),
                    ("referencedColumns", Texts("The key column of the other reference that each of the columns refers to, in the same order. Left out, they are its key columns in key order.")),
                ],
                "id",
                "columns",
                "referencedReference")) with
        {
            Details = "It is refused while rows of the reference hold what the other reference does not have. " + NamesNote,
        },

        Changes(
            "reference_drop_foreign_key",
            "DELETE",
            "/references/{id}/foreign-keys/{foreignKey}",
            "Takes a foreign key of a reference away.",
            Takes([Id, ("foreignKey", Text("The name of the foreign key, as the reference's definition reports it."))], "id", "foreignKey")),

        Changes(
            "reference_add_check",
            "POST",
            "/references/{id}/checks",
            "Gives a reference a check: a condition about one column that every row is to meet.",
            Takes([Id, ("condition", Condition())], "id", "condition")) with
        {
            Details = "It is refused while rows of the reference do not meet the condition. " + NamesNote,
        },

        Changes(
            "reference_drop_check",
            "DELETE",
            "/references/{id}/checks/{check}",
            "Takes a check of a reference away.",
            Takes([Id, ("check", Text("The name of the check, as the reference's definition reports it."))], "id", "check")),

        // Changing the rows

        ChangesRows(
            "reference_add_rows",
            "POST",
            "/references/{id}/rows",
            "Adds rows to a reference. A row whose key is already there is refused, and then none of them is added.",
            Takes([Id, ("rows", ListOf(ByColumn("A row, as an object of column name to value."), "The rows to add. Every row names the same columns."))], "id", "rows")),

        ChangesRows(
            "reference_add_or_change_rows",
            "PUT",
            "/references/{id}/rows",
            "Adds rows to a reference, and changes the rows whose key is already there to what is given.",
            Takes([Id, ("rows", ListOf(ByColumn("A row, as an object of column name to value."), "The rows to add or change. Every row names the same columns, the key columns among them."))], "id", "rows")),

        ChangesRows(
            "reference_change_row",
            "PATCH",
            "/references/{id}/rows",
            "Changes one row of a reference, found by its key: the columns given get the values given, and the others stay.",
            Takes(
                [
                    Id,
                    ("key", ByColumn("The key of the row, as an object of key column name to value.")),
                    ("values", ByColumn("The columns to change, as an object of column name to new value.")),
                ],
                "id",
                "key",
                "values")),

        ChangesRows(
            "reference_delete_row",
            "POST",
            "/references/{id}/rows/delete",
            "Removes one row of a reference, found by its key. What it held stays in the history.",
            Takes([Id, ("key", ByColumn("The key of the row, as an object of key column name to value."))], "id", "key")),

        new(
            "reference_import_rows",
            AreaName,
            "POST",
            "/references/{id}/rows/import",
            "Brings many rows into a reference in one go, from the text of a file or from rows of cells: adding them, adding or changing by key, or replacing everything the reference holds. All of them or none.",
            Takes(
                [
                    Id,
                    ("mode", OneOf(
                        "What to do about the rows the reference already holds: Add every row given and refuse one whose key is there, " +
                        "AddOrChange to change the rows whose key is there where their values differ, or Replace to do that and remove " +
                        "the rows that are not given.",
                        Enum.GetNames<ReferenceDataImportMode>())),
                    ("csv", Thing(
                        "The text of a file, given in place of rows.",
                        [
                            ("text", Text("The text: a line for each row, with the cells of a row separated by the delimiter.")),
                            ("delimiter", Text("The one character between the cells. Left out, it is found among comma, semicolon, tab, and bar.")),
                            ("hasHeader", Flag("Whether the first line names the columns. Left out, it does.")),
                        ],
                        "text")),
                    ("columns", Texts("The columns the cells are for, in order. Given with rows, and with csv only when its first line does not name them.")),
                    ("rows", ListOf(
                        new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = new JsonArray("string", "null") } },
                        "The rows, given in place of csv: each a list of the cells of its columns, in order, written as text, or null for no value.")),
                ],
                "id",
                "mode"))
        {
            Preview = AgentToolPreview.Import,
            CommentIn = AgentToolComment.Body,
            Details = "A cell is written as text, as a value is shown: a date as 2026-03-31, a number with a point before its decimals.",
        },
    ];
}
