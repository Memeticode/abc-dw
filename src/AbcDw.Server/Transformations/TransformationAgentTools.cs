using System.Text.Json.Nodes;
using static AbcDw.Server.AgentToolSchema;

namespace AbcDw.Server;

/// <summary>
/// The agent's tools for transformations and for refreshing them: every endpoint under
/// <c>/transformations</c> that is not about a validation, <c>/transformation-graph</c> and
/// what is under it, those under <c>/refreshes</c>, and those for the tags transformations are
/// marked with, each under a name, with what it does and what it takes.
/// </summary>
/// <remarks>
/// <para>
/// The words here are what the agent reads to choose a tool and to call it rightly, so they
/// say what a transformation is made of and in which order one is written: looked at, tried,
/// registered, and refreshed, as <see cref="TransformationEndpoints"/> does each.
/// </para>
/// <para>
/// Two tools carry SQL and change nothing: one says what a statement returns and reads, the
/// other runs it and answers with its first rows. The deployment holds such a statement to
/// one SELECT over what is registered, and undoes the transaction it runs in, so they are run
/// when the agent uses them, for an engineer, as the page runs them while SQL is written.
/// </para>
/// <para>
/// A tool that changes something takes what the endpoint's request takes, but for two things
/// that are the person's to say when they confirm: why the change is made, and that tables
/// may be cleared by it.
/// </para>
/// </remarks>
internal static class TransformationAgentTools
{
    private const string AreaName = "transformations";

    private static readonly string Table = DataTransformationInternalDefinition.OutputSchema;

    public static AgentToolArea Area { get; } = new(
        AreaName,
        "Transformations: each one SELECT statement whose result is kept as a table of the warehouse, with its columns, " +
        "merge key, indexes, and constraints, the history of its definition, the rows its table holds, the refresh " +
        "runs that load those tables in the order they read each other, and the schedules that start such runs by " +
        "themselves. A transformation reads datasets, references, " +
        $"and the tables of other transformations, and nothing else. In SQL, its table is its ID in the schema {Table}, " +
        $"such as {Table}.customer_orders. A refresh is incremental or a reload, and a transformation takes an " +
        "incremental one once it has incremental SQL: transformation_change gives it that, transformation_try_sql runs " +
        "its incremental query, and refresh_start and the schedules say the type. Transformations can be marked with " +
        "tags that people make up, such as bronze, silver, and gold: the tools whose names begin with " +
        "transformation_tag keep the tags, and transformation_set_tags marks a transformation.");

    private const string TagsNote =
        "A tag here is a word people mark transformations with, such as gold or PII, and has nothing to do with the " +
        "tags of incremental SQL. It is named by its 'id', a number, as transformation_tag_list gives it, since its " +
        "name can change.";

    private const string RowSetNote =
        "The answer has 'columns' (each with its name and data kind), 'rows' (each a list of values in the order of " +
        "the columns), and 'totalRowCount', which counts every row that matches, not only those of this page.";

    private const string SqlNote =
        "The SQL is one SELECT statement, in the SQL of the deployment's database. It names " +
        "what it reads with the schema, as transformation_readable gives each: a dataset, a reference, or the table of " +
        "another transformation. " + VariablesNote;

    /// <summary>What SQL is told of environment variables, wherever a tool takes SQL.</summary>
    internal const string VariablesNote =
        "Where a value differs from one deployment to the next, such as how many days are kept, the SQL names an " +
        "environment variable with a tag, {env:retention_days}, in place of the value: environment_variable_list " +
        "gives the variables there are. The tag stands bare, without quotes, and the database is given the variable's " +
        "value there as a value of its kind. Use one that exists where it fits, and write no value of a variable into " +
        "SQL. Only an administrator makes a variable, under Environment on the Administration page.";

    private static readonly string IncrementalNote =
        "A transformation can have incremental SQL, so that a refresh need not read everything again. Its SQL then " +
        "holds a tag, {incremental}, where a piece of SQL belongs that stands there only in an incremental refresh, and " +
        "'incremental' gives that piece: usually a condition with the word that joins it, such as AND modified_at >= " +
        $"(SELECT max(modified_at) FROM {Table}.orders), which may read the transformation's own table. SQL that reads " +
        "several places takes a tag with a name for each, {incremental:web}, and a piece with that 'name'. Every tag " +
        "needs its piece and every piece its tag. An incremental refresh adds and changes the rows the SQL then " +
        "returns and deletes none, so rows that left the source stay until a reload. To make a registered " +
        "transformation incremental: read it with transformation_get, find the column that says what is new, which " +
        "its SQL has to return so that its table has it, write the SQL with the tag and the piece, look at the two " +
        "queries with transformation_inspect_sql, and propose transformation_change with everything else as it was. " +
        "Once it is changed, transformation_try_sql with incrementalQuery true shows what an incremental refresh would " +
        "read now. The first refresh after the change reloads it, and the ones after that are incremental.";

    private const string NamesNote =
        "The index or constraint gets its name from AbcDw. transformation_get reports that name afterwards, and it is " +
        "what the index or constraint is dropped by.";

    // What the tools take, piece by piece.

    private static (string, JsonObject) Id => ("id", Text("The ID of the transformation, as transformation_list gives it."));

    private static (string, JsonObject) RunId => ("id", Text("The ID of the refresh run, as refresh_list and refresh_start give it."));

    private static (string, JsonObject) Sql => ("sql", Text("One SELECT statement that returns the rows the table is to hold."));

    private static (string, JsonObject) PageLimit => ("limit", Whole("How many to read at most. 50 when left out.", 1, MaxRows));

    private static JsonObject Column() => Thing(
        "A column of a transformation's table.",
        [
            ("name", Text("The column's name, which is the one the SQL returns it under.")),
            ("dataKind", OneOf("The kind of value the column holds, as the SQL returns it.", Enum.GetNames<SqlDataKind>())),
            ("isNullable", Flag("Whether a row may hold no value in the column. Left out, it may. A merge key column may not.")),
            ("maxLength", Whole("The most characters a String column holds. Left out, text of any length.")),
            ("precision", Whole("How many digits a Decimal column holds in all. Given with scale, or not at all.")),
            ("scale", Whole("How many of a Decimal column's digits are after the decimal point.")),
        ],
        "name",
        "dataKind");

    /// <summary>What a transformation is made of, which registering one and changing one both take whole.</summary>
    private static (string, JsonObject)[] Definition =>
    [
        ("name", Text($"What the transformation is called where it is shown to people, when that is not its ID. At most {DataTransformation.MaxNameLength} characters.")),
        ("description", Text($"What it is for, in plain text. At most {DataTransformation.MaxDescriptionLength:N0} characters.")),
        Sql,
        ("columns", ListOf(Column(), "The columns the SQL returns, under the same names and in the same order, as transformation_inspect_sql answers them for the SQL.")),
        ("mergeKeyColumns", Texts("The columns that together tell one row from another, by which a refresh matches the rows the SQL returns with the rows of the table. At least one.")),
        ("identityColumn", Text("The name of an identity key to give the table: a column the database numbers, which is the table's primary key and which the SQL does not return. Left out, the table has none.")),
        Incremental,
        TagIds("The tags to mark it with, by their numbers as transformation_tag_list gives them. Left out, a new transformation has none and one that is changed keeps the ones it has. An empty list takes them all away."),
    ];

    private static (string, JsonObject) TagIds(string description) =>
        ("tagIds", ListOf(new JsonObject { ["type"] = "integer" }, description));

    private static (string, JsonObject) TagId => ("id", Whole("The number of the tag, as transformation_tag_list gives it."));

    /// <summary>What a tag is made of, which creating one and changing one both take whole.</summary>
    private static (string, JsonObject)[] Tag =>
    [
        ("name", Text($"What the tag is called: one line of at most {DataTransformationTag.MaxNameLength} characters. No two tags have names that differ only in their capitals.")),
        ("description", Text("What the tag means, and when a transformation gets it, in plain text.")),
        ("color", OneOf("The colour the tag is shown in. Left out, it has none.", Enum.GetNames<DataTransformationTagColor>())),
    ];

    private static (string, JsonObject) Incremental => (
        "incremental",
        ListOf(
            Thing(
                "A piece of incremental SQL.",
                [
                    ("name", Text("The name of the tag it stands for, as in {incremental:name}. Left out for the tag without a name, {incremental}.")),
                    ("sql", Text("The piece, with the word that joins it to what stands before the tag, such as WHERE or AND.")),
                ],
                "sql"),
            "The incremental SQL: one piece for each tag the SQL holds. Left out, the transformation has none, and its SQL has no tags."));

    private static (string, JsonObject) ScheduleId => ("id", Text("The ID of the schedule, as refresh_schedule_list gives it."));

    private static (string, JsonObject) Cron => (
        "cron",
        Text("When it is due, as a cron expression of five fields: minute, hour, day of the month, month, day of the week, such as 0 6 * * MON-FRI. No seconds, and no words such as @daily."));

    private static (string, JsonObject) TimeZone => (
        "timeZone",
        Text("The time zone whose time of day and days the expression names, as the tz database calls it, such as Europe/Oslo. Left out, UTC."));

    /// <summary>What a schedule is made of, which creating one and changing one both take whole.</summary>
    private static (string, JsonObject)[] Schedule =>
    [
        ("description", Text("What the schedule is for, in plain text.")),
        Cron,
        TimeZone,
        ("all", Flag("True to refresh every transformation. Given, or transformationIds, never both.")),
        ("transformationIds", Texts("The IDs of the transformations to refresh, when not all of them.")),
        ("withUpstream", Flag("True to refresh, before the ones named, every transformation they read.")),
        ("withDownstream", Flag("True to refresh, after the ones named, every transformation that reads them.")),
        ("isEnabled", Flag("False to keep the schedule switched off, so that it is never due. Left out, it is switched on.")),
        ("type", Text("'Incremental', which it is when left out, or 'Reload': how the runs it starts refresh, as for refresh_start.")),
    ];

    private const string OwnerNote =
        "Whoever confirms it becomes the schedule's owner: the runs it starts are started as them, and only while " +
        "they may refresh.";

    private static AgentToolBinding Reads(string name, string route, string summary, string takes) =>
        new(name, AreaName, "GET", route, summary, takes);

    /// <summary>A tool that carries SQL to an endpoint that changes nothing, and so is run when the agent uses it.</summary>
    private static AgentToolBinding Tries(string name, string route, string summary, string takes) =>
        new(name, AreaName, "POST", route, summary, takes) { ChangesNothing = true };

    /// <summary>A tool whose endpoint says what the change would do before it is made, and keeps why it was made.</summary>
    private static AgentToolBinding Changes(string name, string method, string route, string summary, string takes) =>
        new(name, AreaName, method, route, summary, takes)
        {
            Preview = AgentToolPreview.Plan,
            CommentIn = method == "DELETE" ? AgentToolComment.Query : AgentToolComment.Body,
        };

    public static IReadOnlyList<AgentToolBinding> Tools { get; } =
    [
        // Reading the transformations

        Reads(
            "transformation_list",
            "/transformations",
            "Lists the transformations there are, each with its description, what its table holds since when, how its latest execution went, and how its validations stand.",
            Takes([])) with
        {
            Details =
                "'publication' is null for a table that was never loaded, and 'cleared' says that a change emptied the table " +
                "and it has not been refreshed since. 'tags' are the tags each is marked with: to find the transformations " +
                "of a tag, look for it there.",
        },

        Reads(
            "transformation_get",
            "/transformations/{id}",
            "Reads one transformation: its SQL, incremental SQL, columns, merge key, identity key, indexes, and constraints, what it reads and what reads it, how it stands, and what no longer agrees with the database.",
            Takes([Id], "id")) with
        {
            Details =
                "'table' is the table its rows are in, 'reads' what its SQL reads, and 'readBy' the transformations built on " +
                "it. 'incremental' is its incremental SQL, a piece for each tag of its SQL, 'incrementalSql' the query " +
                "that comes of the SQL with each tag replaced by its piece, and 'fullSql' the SQL without its tags. " +
                "'tags' are the tags it is marked with, which are words people gave it and no part of its SQL.",
        },

        Reads(
            "transformation_readable",
            "/transformations/inspect/readable",
            "Lists everything the SQL of a transformation may read, each with the schema and name the SQL names it by and its columns: the datasets, the references, and the tables of the transformations.",
            Takes([])) with
        {
            Details = "Read it before writing SQL, for the names and the columns there are.",
        },

        Reads(
            "transformation_graph",
            "/transformations/{id}/graph",
            "Reads the chains one transformation is part of: everything it is built on, every transformation built on it, and which reads which.",
            Takes([Id], "id")),

        Reads(
            "transformation_graph_all",
            "/transformation-graph",
            "Reads every transformation with everything any of them reads, and which reads which.",
            Takes([])),

        Reads(
            "transformation_graph_of_dataset",
            "/transformation-graph/datasets/{sourceId}/{datasetId}",
            "Reads what is built on one dataset of a data source: the transformations that read it, every transformation built on those, and which reads which.",
            Takes(
                [
                    ("sourceId", Text("The ID of the data source the dataset belongs to.")),
                    ("datasetId", Text("The ID of the dataset, as the tools for data sources give it for its source.")),
                ],
                "sourceId",
                "datasetId")) with
        {
            Details =
                "'nodes' has the dataset first, then the transformations, the nearest first. The transformations that read " +
                "the dataset themselves are the readers in 'edges' of what the dataset is read as. With the dataset alone " +
                "in 'nodes', no transformation reads it.",
        },

        Reads(
            "transformation_graph_of_source",
            "/transformation-graph/sources/{sourceId}",
            "Reads what is built on a data source as a whole: its datasets that a transformation reads, the transformations that read them, every transformation built on those, and which reads which.",
            Takes([("sourceId", Text("The ID of the data source."))], "sourceId")) with
        {
            Details =
                "'nodes' has the datasets first, then the transformations. A dataset of the source that is not in 'nodes' " +
                "is read by no transformation, and with no 'nodes' at all nothing reads the source.",
        },

        Reads(
            "transformation_graph_of_reference",
            "/transformation-graph/references/{id}",
            "Reads what is built on one reference: the transformations that read its table or the table that records its changes, or refer to it by a foreign key, every transformation built on those, and which reads which.",
            Takes([("id", Text("The ID of the reference, as the tools for reference data give it."))], "id")) with
        {
            Details =
                "'nodes' has the table of the reference first, then the table that records its changes when a transformation " +
                "reads that, then the transformations, the nearest first. With the table of the reference alone in 'nodes', " +
                "no transformation is built on it.",
        },

        Reads(
            "transformation_revisions",
            "/transformations/{id}/revisions",
            "Lists the revisions of a transformation's definition, the newest first: the SQL of each with its columns and merge key, who made it, when, and why.",
            Takes([Id], "id")),

        Reads(
            "transformation_changes",
            "/transformations/{id}/changes",
            "Lists what was done to a transformation, the latest first: that it was registered, each change to it, each index and constraint added or dropped, and the tags it was given and lost, with who, when, and why.",
            Takes([Id], "id")) with
        {
            Details = "'tagsAdded' and 'tagsRemoved' of an entry name the tags by the names they had then, which a tag may no longer have.",
        },

        Reads(
            "transformation_rows",
            "/transformations/{id}/rows",
            "Reads a page of the rows a transformation's table holds, sorted and filtered as asked, and counts the rows that match.",
            Takes(
                [
                    Id, Limit, Offset,
                    ("sort", Text("Column names separated by commas, each with a leading - to sort from largest to smallest, such as customer,-amount.")),
                    ("filter", Texts(
                        "Conditions every row is to meet, each written column:operator:value, such as customer:Contains:acme, or " +
                        "column:operator for IsNull and IsNotNull.")),
                ],
                "id")) with
        {
            MaxLimit = MaxRows,
            Details =
                "These are the rows of the last refresh that succeeded, not what the SQL would return now: for that, " +
                "transformation_try_sql. The operators of a filter are Equal, NotEqual, LessThan, LessThanOrEqual, " +
                "GreaterThan, GreaterThanOrEqual, Contains, StartsWith, IsNull, and IsNotNull. A value is written as it is " +
                "shown: a date as 2026-03-31, a number with a point before its decimals. To count rows, read with limit 1 " +
                "and look at totalRowCount. " + RowSetNote,
        },

        Reads(
            "transformation_executions",
            "/transformations/{id}/executions",
            "Reads a page of the times a transformation was refreshed, the newest first: how each went, which load it ran, incremental or a reload, why it failed when it did, and how many rows it read, added, changed, and deleted.",
            Takes([Id, Limit, Offset], "id")) with
        {
            MaxLimit = MaxRows,
        },

        // Looking at SQL and trying it

        Tries(
            "transformation_inspect_sql",
            "/transformations/inspect",
            "Says what a SELECT statement returns and reads, without running it or registering anything: its columns, each with the data kind it would have, and the datasets, references, and transformations it reads. A statement that cannot be a transformation is refused with why.",
            Takes([Sql, Incremental, ("id", Text("The ID of the transformation the SQL is of or is to be of, which refusals name."))], "sql")) with
        {
            Details =
                SqlNote + " Its 'columns' are what a transformation with this SQL is registered with. SQL that holds tags " +
                "of incremental SQL is looked at without them. Given 'incremental', the answer also has the two queries " +
                "that come of it: 'fullSql' and 'incrementalSql'. The incremental query itself is looked at by the " +
                "database when the transformation is registered or changed.",
        },

        Tries(
            "transformation_try_sql",
            "/transformations/inspect/rows",
            "Runs a SELECT statement that could be a transformation and answers with the first rows it returns and how many it returns in all. Nothing is registered or kept.",
            Takes(
                [
                    Sql,
                    PageLimit,
                    Incremental,
                    ("id", Text("The ID of a registered transformation, whose table the incremental query is run against.")),
                    ("incrementalQuery", Flag("True for the rows of the incremental query, which takes 'incremental' and 'id'. Left out, the rows of the SQL without its tags.")),
                ],
                "sql")) with
        {
            MaxLimit = MaxRows,
            InQuery = new HashSet<string> { "limit" },
            Details =
                SqlNote + " The statement does run: one that reads a source on another server reads that server now, and it " +
                "is given a limited time. So try what the task needs, and filter or aggregate in the SQL where the whole " +
                "would be large. With 'incrementalQuery' true it answers with what an incremental refresh of a registered " +
                "transformation would add or change now, going by what its table holds. " + RowSetNote,
        },

        // Changing the transformations

        Changes(
            "transformation_register",
            "POST",
            "/transformations",
            "Registers a transformation: its definition is recorded and its table is created, empty until it is refreshed. It starts with one validation, that its table has rows.",
            Takes(
                [
                    ("id", Text($"The ID of the new transformation, which is also the name of its table and cannot be changed later: up to {DataTransformation.MaxIdLength} lower-case letters, digits, and underscores, after a letter or an underscore.")),
                    .. Definition,
                ],
                "id",
                "sql",
                "columns",
                "mergeKeyColumns")) with
        {
            Details =
                "Go in this order: transformation_readable for what there is to read, transformation_try_sql until the " +
                "SQL returns what is wanted, transformation_inspect_sql for its columns, then this. The merge key has to " +
                "be unique in what the SQL returns, or the refresh fails. The table has no rows until it is refreshed, " +
                "which refresh_start proposes. " + IncrementalNote + " " + SqlLayoutNote,
        },

        Changes(
            "transformation_change",
            "PUT",
            "/transformations/{id}",
            "Changes a transformation: it becomes what is given, whole. What is left out is taken away, not kept.",
            Takes([Id, .. Definition], "id", "sql", "columns", "mergeKeyColumns")) with
        {
            WarningsAcceptedAs = "clearTable",
            Details =
                "Read the transformation with transformation_get first and give everything it has that is to stay: name, " +
                "description, SQL, columns, merge key, identity key, and incremental SQL. Its tags stay unless 'tagIds' is given. A change its table cannot take with its rows in " +
                "it, such as another merge key or a column of another kind, clears the table, and the tables whose rows " +
                "refer to its rows, until they are refreshed. The answer then has 'warnings' that say which: tell the " +
                "person. Whether to clear is theirs to accept when they confirm. " + IncrementalNote + " " + SqlLayoutNote,
        },

        Changes(
            "transformation_remove",
            "DELETE",
            "/transformations/{id}",
            "Removes a transformation: its table with every row, its validations, and the record of it. It cannot be undone.",
            Takes([Id], "id")) with
        {
            CommentIn = AgentToolComment.None,
            Details = "It is refused while something still reads its table: another transformation, a validation of another one, or a foreign key.",
        },

        Changes(
            "transformation_add_index",
            "POST",
            "/transformations/{id}/indexes",
            "Gives the table of a transformation an index, ordered by the columns given.",
            Takes([Id, ("columns", ReferenceAgentTools.IndexColumns())], "id", "columns")) with
        {
            Details = NamesNote,
        },

        Changes(
            "transformation_drop_index",
            "DELETE",
            "/transformations/{id}/indexes/{index}",
            "Takes an index of a transformation's table away.",
            Takes([Id, ("index", Text("The name of the index, as transformation_get reports it."))], "id", "index")),

        Changes(
            "transformation_add_constraint",
            "POST",
            "/transformations/{id}/constraints",
            "Gives the table of a transformation a constraint, which a refresh that would break it fails on: columns that are unique together, a check every row meets, or a foreign key to a reference or to another transformation.",
            Takes(
                [
                    Id,
                    ("kind", OneOf(
                        "Unique for columns that are unique together, Check for a condition every row meets, or ForeignKey for columns that refer to another table.",
                        Enum.GetNames<DataTransformationConstraintKind>())),
                    ("columns", Texts("The columns that are to be unique together, for Unique, or that are to refer to the other table, for ForeignKey.")),
                    ("condition", ReferenceAgentTools.Condition()),
                    ("target", Thing(
                        "What a foreign key refers to.",
                        [
                            ("kind", OneOf("Reference or Transformation.", [nameof(DataTransformationDependencyKind.Reference), nameof(DataTransformationDependencyKind.Transformation)])),
                            ("id", Text("The ID of the reference, or of the transformation.")),
                            ("columns", Texts("The columns of its key that the columns refer to, in the same order. Left out, the key of the reference, or of the transformation's table.")),
                        ],
                        "kind",
                        "id")),
                ],
                "id",
                "kind")) with
        {
            Details =
                "Give 'columns' for Unique, 'condition' for Check, and 'columns' with 'target' for ForeignKey. It is refused " +
                "while rows of the table break it. " + NamesNote,
        },

        Changes(
            "transformation_drop_constraint",
            "DELETE",
            "/transformations/{id}/constraints/{constraint}",
            "Takes a constraint of a transformation's table away.",
            Takes([Id, ("constraint", Text("The name of the constraint, as transformation_get reports it."))], "id", "constraint")),

        // Refreshing

        Reads(
            "refresh_list",
            "/refreshes",
            "Reads a page of the refresh runs, the newest first: what each was asked to refresh, by whom and why, how it stands, and what came of it for each transformation it covered.",
            Takes([Limit, Offset])) with
        {
            MaxLimit = MaxRows,
        },

        Reads(
            "refresh_get",
            "/refreshes/{id:guid}",
            "Reads one refresh run as it stands now, with what came of it so far for each transformation it covers.",
            Takes([RunId], "id")) with
        {
            Details =
                "A run goes on after it was started. Read it again to see how it went: its 'status', which says whether " +
                "everything was loaded, and its 'summary', which counts how the transformations ended, names the ones " +
                "that published nothing with the reason, and says how the validations went. A validation that did not " +
                "pass leaves the run succeeded. Each of its 'executions' has the rest.",
        },

        new(
            "refresh_start",
            AreaName,
            "POST",
            "/refreshes",
            "Starts a refresh run, incremental unless a reload is asked for, which loads the tables of the transformations it covers with what their SQL returns now, in the order they read each other, and checks their validations: of every transformation, or of the ones named.",
            Takes(
                [
                    ("all", Flag("True to refresh every transformation. Given, or transformationIds, never both.")),
                    ("transformationIds", Texts("The IDs of the transformations to refresh, when not all of them.")),
                    ("withUpstream", Flag("True to refresh, before the ones named, every transformation they read.")),
                    ("withDownstream", Flag("True to refresh, after the ones named, every transformation that reads them.")),
                    ("type", Text("'Incremental', which it is when left out, or 'Reload'.")),
                ]))
        {
            CommentIn = AgentToolComment.Body,
            Details =
                "It reads the sources, changes what the tables hold, and can take long. Confirmed, the run is started and " +
                "goes on by itself: you are told its ID, and refresh_get says how it went. Only one run goes on at a time. " +
                "An incremental run adds and changes the rows the incremental SQL of a transformation lets through and " +
                "deletes none, and reloads every transformation that has no incremental SQL, whose table is empty, or " +
                "whose definition changed since it was last loaded: each of a run's 'executions' says which 'load' it ran " +
                "and, under 'reloadReason', why it reloaded. A reload brings every table to exactly what its SQL returns, " +
                "rows that left the source deleted. Ask for a reload when rows may have been deleted at the source.",
        },

        new(
            "refresh_cancel",
            AreaName,
            "POST",
            "/refreshes/{id:guid}/cancel",
            "Asks for a refresh run that is going on to be cancelled: the load it is at is undone, and the transformations whose turn had not come are not loaded.",
            Takes([RunId], "id")),

        // The schedules that start refresh runs by themselves

        Reads(
            "refresh_schedule_list",
            "/refresh-schedules",
            "Lists the schedules of refreshes: what each refreshes, when it is due as a cron expression and in words, when it is next due, who owns it, whether it is switched on, and what came of the latest moment it was due.",
            Takes([])) with
        {
            Details =
                "'hostStartsSchedules' is false for a host that was told to start none: its schedules are kept and nothing " +
                "comes of them. 'latestMoment' has an 'outcome' (Started, StartedLate, Waiting, Skipped, NotStarted), the " +
                "'runId' of the run that was started, which refresh_get reads, and a 'note' that says why none was.",
        },

        Reads(
            "refresh_schedule_get",
            "/refresh-schedules/{id}",
            "Reads one schedule, with the next moments it is due at, what came of the latest moments it was due, and what was done to it by whom and why.",
            Takes([ScheduleId], "id")),

        Reads(
            "refresh_schedule_times",
            "/refresh-schedule-times",
            "Says a cron expression in the time of a time zone in words, and as the next moments it is due at, without keeping anything. What is no expression is answered with what is wrong with it.",
            Takes([Cron, TimeZone], "cron")) with
        {
            Details = "Use it before proposing a schedule, to be sure the expression is due when the person means, and tell them what it says.",
        },

        Changes(
            "refresh_schedule_create",
            "POST",
            "/refresh-schedules",
            "Creates a schedule, which starts a refresh run by itself each time it is due, incremental unless it says a reload: of every transformation, or of the ones named.",
            Takes(
                [("id", Text($"The schedule's ID: lower-case letters, digits, and underscores, starting with a letter or underscore, at most {DataRefreshSchedule.MaxIdLength} characters.")), .. Schedule],
                "id",
                "cron")) with
        {
            Details =
                OwnerNote + " A run is started within half a minute of the moment it is due, waits for a refresh that is " +
                "going on, and is skipped when its next moment comes first. Check the expression with refresh_schedule_times.",
        },

        Changes(
            "refresh_schedule_change",
            "PUT",
            "/refresh-schedules/{id}",
            "Changes a schedule: it becomes what is given, whole. What is left out is taken away or goes back to what it is when nothing is said, not kept.",
            Takes([ScheduleId, .. Schedule], "id", "cron")) with
        {
            Details =
                "Read the schedule with refresh_schedule_get first and give everything it has that is to stay. To switch one " +
                "off, give it as it is with isEnabled false. " + OwnerNote + " A moment that was waiting to start is " +
                "dropped by the change, and none before the change is made up for.",
        },

        Changes(
            "refresh_schedule_remove",
            "DELETE",
            "/refresh-schedules/{id}",
            "Removes a schedule, with the record of what was done to it and of what came of its moments. The runs it started stay.",
            Takes([ScheduleId], "id")) with
        {
            CommentIn = AgentToolComment.None,
        },

        // The tags transformations are marked with

        Reads(
            "transformation_tag_list",
            "/transformation-tags",
            "Lists the tags transformations can be marked with, in order of their names: each with its number, its name, what it means, its colour, and how many transformations are marked with it.",
            Takes([])) with
        {
            Details = TagsNote + " Which transformations a tag marks is told by 'tags' in the answer of transformation_list.",
        },

        Reads(
            "environment_variable_list",
            "/administration/environment/variables",
            "Lists the deployment's environment variables, in order of their names: each with its kind (Text, Integer, Decimal, Date, or Boolean), its value, what it is for, and what names it: transformations and validations in their SQL, and data sources of files in a directory.",
            Takes([])) with
        {
            Details =
                "A variable is a named value that differs from one deployment to the next. SQL names one with the tag " +
                "{env:name}, and its view then holds the value the variable has. When an administrator gives a variable " +
                "another value, the views of what names it are made again, and a table that was loaded before keeps its " +
                "rows until it is refreshed: 'earlierValues' in the answer of transformation_get says which tables " +
                "those are. A variable is no secret.",
        },

        Changes(
            "transformation_tag_create",
            "POST",
            "/transformation-tags",
            "Creates a tag that transformations can be marked with, and answers with it under the number it was given.",
            Takes(Tag, "name")) with
        {
            CommentIn = AgentToolComment.None,
            Details = TagsNote + " Look at transformation_tag_list first: a tag of that name may be there already. Creating a tag marks nothing: transformation_set_tags does that.",
        },

        Changes(
            "transformation_tag_change",
            "PUT",
            "/transformation-tags/{id:int}",
            "Changes a tag: it becomes what is given, whole, and stays on the transformations it marks, also under another name.",
            Takes([TagId, .. Tag], "id", "name")) with
        {
            CommentIn = AgentToolComment.None,
            Details = TagsNote + " Give everything the tag has that is to stay: a description or a colour that is left out is taken away.",
        },

        Changes(
            "transformation_tag_delete",
            "DELETE",
            "/transformation-tags/{id:int}",
            "Deletes a tag, and takes it from every transformation that is marked with it.",
            Takes([TagId], "id")) with
        {
            CommentIn = AgentToolComment.None,
            Details =
                TagsNote + " The answer has 'warnings' that say which transformations lose the tag: tell the person. Each " +
                "of them gets an entry in the record of its changes that says so.",
        },

        Changes(
            "transformation_set_tags",
            "PUT",
            "/transformations/{id}/tags",
            "Marks a transformation with the tags given, and with no others: a tag it has and that is not among them is taken from it. Its definition stays as it is.",
            Takes([Id, TagIds("The tags it is to be marked with, by their numbers. An empty list for none.")], "id", "tagIds")) with
        {
            Details =
                TagsNote + " Read the transformation with transformation_get first and give every tag that is to stay " +
                "along with the new ones. It makes no revision, and is added to the record of the transformation's " +
                "changes. A tag that does not exist yet is created with transformation_tag_create first.",
        },
    ];
}
