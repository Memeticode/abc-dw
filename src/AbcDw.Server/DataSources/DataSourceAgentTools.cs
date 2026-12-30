using System.Text.Json.Nodes;
using static AbcDw.Server.AgentToolSchema;

namespace AbcDw.Server;

/// <summary>
/// The agent's tools for data sources: every endpoint under <c>/data-sources</c>, each under a
/// name, with what it does and what it takes.
/// </summary>
/// <remarks>
/// <para>
/// The words here are what the agent reads to choose a tool and to call it rightly, so they
/// say what a source, a relation, and a dataset are to each other, and what an answer holds,
/// as <see cref="DataSourceEndpoints"/> gives it.
/// </para>
/// <para>
/// A tool that changes something takes what the endpoint's request takes, but for why the
/// change is made: that is for the person who confirms the change to say, not the agent.
/// </para>
/// <para>
/// A source that reads another server names a connection by its ID. Connections are not made
/// or changed here: a connection takes a password, which is typed on the pages and never
/// into a chat.
/// </para>
/// </remarks>
internal static class DataSourceAgentTools
{
    private const string AreaName = "data_sources";

    public static AgentToolArea Area { get; } = new(
        AreaName,
        "Data sources: where the data that transformations read comes from. A data source reads this database, or one " +
        "database on another server through a connection, or is one directory of files under a connection to a " +
        "directory. The relations of a source that reads a database are the tables and views it can see there, and its " +
        "datasets are the relations that were registered, each with its columns, description, column comments, and " +
        "rows. Registering copies no rows. The datasets of a directory are files, such as CSV files: registering " +
        "creates a table for their rows, and a load copies the rows of the files into it. In SQL, a dataset is the " +
        $"view of its ID in the schema {DataSource.SchemaPrefix} followed by the ID of its source, such as " +
        $"{DataSource.SchemaPrefix}erp.orders.");

    private const string RowSetNote =
        "The answer has 'columns' (each with its name and data kind), 'rows' (each a list of values in the order of " +
        "the columns), and 'totalRowCount', which counts every row that matches, not only those of this page.";

    private const string RowsOfAnotherServerNote =
        "The rows of a source on another server are fetched from that server when they are read, so read few.";

    // What the tools take, piece by piece.

    private static (string, JsonObject) Id => ("id", Text("The ID of the data source, as data_source_list gives it."));

    private static (string, JsonObject) DatasetId =>
        ("datasetId", Text("The ID of the dataset, as data_source_list and data_source_get give it for its source."));

    private static (string, JsonObject) Schema =>
        ("schema", Text("The schema of the table or view in the source's database, as data_source_relations gives it."));

    private static (string, JsonObject) Name =>
        ("name", Text("The name of the table or view in the source's database, as data_source_relations gives it."));

    private static (string, JsonObject) Sort => ("sort", Text(
        "Column names separated by commas, each with a leading - to sort from largest to smallest, such as customer,-amount."));

    private static JsonObject Relation(string description) => Thing(
        description,
        [
            ("schema", Text("The schema of the table or view, as data_source_relations gives it.")),
            ("name", Text("The name of the table or view, as data_source_relations gives it.")),
        ],
        "schema",
        "name");

    private static AgentToolBinding Reads(string name, string route, string summary, string takes) =>
        new(name, AreaName, "GET", route, summary, takes);

    /// <summary>A tool whose endpoint says what the change would do before it is made. It keeps why the change is made only where it says so.</summary>
    private static AgentToolBinding Changes(string name, string method, string route, string summary, string takes) =>
        new(name, AreaName, method, route, summary, takes) { Preview = AgentToolPreview.Plan };

    public static IReadOnlyList<AgentToolBinding> Tools { get; } =
    [
        // Reading the sources

        Reads(
            "data_source_list",
            "/data-sources",
            "Lists the data sources there are, each with its description, the connection and database it reads, or the connection and directory it is, and its datasets: their IDs, the relation each reads, and their descriptions.",
            Takes([])) with
        {
            Details =
                "A source without a connection reads this database. One whose 'type' is Directory holds files: its " +
                "'connectionId' is a connection to a directory and 'directory' says where it is under that. Start here: " +
                "every other tool of this area takes an ID this one gives.",
        },

        Reads(
            "data_source_get",
            "/data-sources/{id}",
            "Reads one data source: its description, the connection and database it reads, and its datasets, each with the view transformations read, the relation behind it, and how many columns it has.",
            Takes([Id], "id")),

        Reads(
            "data_source_state",
            "/data-sources/{id}/state",
            "Reaches the database a data source reads and says whether it answered, why not when it did not, and what no longer agrees between the source and its link.",
            Takes([Id], "id")) with
        {
            Details =
                "A source that reads this database is always reached. Use it when reading a source on another server fails, " +
                "to tell whether the server answers at all. For a source that is a directory it says whether the directory " +
                "can be read.",
        },

        Reads(
            "data_source_diagram",
            "/data-sources/{id}/diagram",
            "Reads how the datasets of a data source relate: each dataset with its columns, the primary keys and foreign keys of the relations behind them, and the relations those refer to that are not registered.",
            Takes([Id], "id")) with
        {
            Details = "When the keys could not be read, the datasets come without them and 'keysError' says why.",
        },

        Reads(
            "data_source_description_history",
            "/data-sources/{id}/descriptions",
            "Reads every revision of a data source's description, the latest first: what it said, who changed it, when, and why.",
            Takes([Id], "id")),

        // Reading what can be registered

        Reads(
            "data_source_relations",
            "/data-sources/{id}/relations",
            "Lists the tables and views a data source can see in the database it reads, which are what can be registered as datasets: each with its schema, its name, and its kind.",
            Takes([Id], "id")) with
        {
            Details = "It lists those that are registered already as well. Which are, data_source_get tells: the 'backingRelation' of each dataset.",
        },

        Reads(
            "data_source_relation_columns",
            "/data-sources/{id}/relations/{schema}/{name}/columns",
            "Reads the columns of a table or view of a data source, registered or not: each with its type there, the data kind it would have in a dataset, the comment its database keeps with it, and why it cannot be used when it cannot.",
            Takes([Id, Schema, Name], "id", "schema", "name")) with
        {
            Details =
                "Read it before registering a dataset: a column with 'unusable' cannot be part of one, and 'readings' lists " +
                "the other ways a column can be read, when it has any.",
        },

        Reads(
            "data_source_relation_constraints",
            "/data-sources/{id}/relations/{schema}/{name}/constraints",
            "Reads the constraints of a table or view of a data source, as its database has them now: primary key, unique, foreign key, and check, each with its columns and its definition.",
            Takes([Id, Schema, Name], "id", "schema", "name")) with
        {
            Details = "For a dataset, give the schema and name of its 'backingRelation': the dataset's own view has no constraints.",
        },

        Reads(
            "data_source_relation_indexes",
            "/data-sources/{id}/relations/{schema}/{name}/indexes",
            "Reads the indexes of a table or view of a data source, as its database has them now: each with what it is ordered by, whether it is unique, and the constraint it enforces when it enforces one.",
            Takes([Id, Schema, Name], "id", "schema", "name")) with
        {
            Details = "For a dataset, give the schema and name of its 'backingRelation': the dataset's own view has no indexes.",
        },

        Reads(
            "data_source_relation_rows",
            "/data-sources/{id}/relations/{schema}/{name}/rows",
            "Reads a page of the rows of a table or view of a data source without registering it, sorted as asked.",
            Takes([Id, Schema, Name, Limit, Offset, Sort], "id", "schema", "name")) with
        {
            MaxLimit = MaxRows,
            Details =
                "It takes no filter: to read rows that meet a condition, the relation is registered and read with dataset_rows. " +
                RowsOfAnotherServerNote + " " + RowSetNote,
        },

        // Reading the datasets

        Reads(
            "dataset_get",
            "/data-sources/{id}/datasets/{datasetId}",
            "Reads one dataset: the view transformations read, the relation behind it, its description, its columns with their data kinds and comments, the columns of the relation it does not have, and what no longer agrees with the database.",
            Takes([Id, DatasetId], "id", "datasetId")) with
        {
            Details =
                "A column has 'comment', which users of AbcDw gave it, and 'sourceComment', which the database behind it keeps. " +
                "'problems' says what no longer agrees between the dataset and the relation it reads, and 'readRefusal' says why " +
                "the SQL of a transformation cannot read the dataset, when it cannot. Which transformations read the dataset is " +
                "not part of the answer: transformation_graph_of_dataset, among the tools for transformations, says that, and " +
                "transformation_graph_of_source says it for every dataset of a source at once.",
        },

        Reads(
            "dataset_rows",
            "/data-sources/{id}/datasets/{datasetId}/rows",
            "Reads a page of the rows of a dataset, sorted and filtered as asked, and counts the rows that match.",
            Takes(
                [
                    Id, DatasetId, Limit, Offset, Sort,
                    ("filter", Texts(
                        "Conditions every row is to meet, each written column:operator:value, such as customer:Contains:acme, or " +
                        "column:operator for IsNull and IsNotNull.")),
                ],
                "id",
                "datasetId")) with
        {
            MaxLimit = MaxRows,
            Details =
                "The operators of a filter are Equal, NotEqual, LessThan, LessThanOrEqual, GreaterThan, GreaterThanOrEqual, " +
                "Contains, StartsWith, IsNull, and IsNotNull. A value is written as it is shown: a date as 2026-03-31, a " +
                "number with a point before its decimals. To count rows, read with limit 1 and look at totalRowCount. " +
                RowsOfAnotherServerNote + " " + RowSetNote,
        },

        Reads(
            "dataset_description_history",
            "/data-sources/{id}/datasets/{datasetId}/descriptions",
            "Reads every revision of a dataset's description, the latest first: what it said, who changed it, when, and why.",
            Takes([Id, DatasetId], "id", "datasetId")),

        Reads(
            "dataset_column_comment_history",
            "/data-sources/{id}/datasets/{datasetId}/column-comments",
            "Reads every revision of the comments users gave the columns of a dataset, the latest first: the column, what the comment said, who changed it, when, and why.",
            Takes([Id, DatasetId], "id", "datasetId")),

        // Changing the sources

        Changes(
            "data_source_create",
            "POST",
            "/data-sources",
            "Creates a data source, which reads this database, or one database on another server through a connection, or is one directory of files under a connection to a directory. It has no datasets until relations or files are registered.",
            Takes(
                [
                    ("id", Text($"The ID of the new data source, from which the name of its schema is made and which cannot be changed later: up to {DataSource.MaxIdLength} lower-case letters, digits, and underscores, after a letter or an underscore.")),
                    ("connectionId", Text("The ID of the connection the source is read through. Left out, the source reads this database.")),
                    ("database", Text("The database on the connection's server that the source reads. Given with the connectionId of a connection to a server, and only then.")),
                    ("directory", Text("For a source that is a directory: where its files are from the directory of its connection, as the names of the directories on the way with a / between them, such as exports/2026, or empty text for the connection's directory itself. Given with the connectionId of a connection to a directory, and only then.")),
                    ("description", Text("What the source is and what it holds, in plain text. At most 2,000 characters.")),
                ],
                "id")) with
        {
            Details =
                "You cannot list or make connections to servers: one takes a password, which is typed on the pages. Where " +
                "the person has not named such a connection, the 'connectionId' of the sources that data_source_list gives " +
                "shows those in use, and otherwise ask them for its ID. Connections to directories you can list, with " +
                "directory_connection_list, and directory_connection_state lists the directories under one. A database on " +
                "another server is the source of one ID only, and so is a directory.",
        },

        Changes(
            "data_source_set_description",
            "PUT",
            "/data-sources/{id}/description",
            "Gives a data source another description, or takes its description away.",
            Takes([Id, ("description", Text("What the source is and what it holds, in plain text, at most 2,000 characters. Left out or empty, the source has none."))], "id")) with
        {
            CommentIn = AgentToolComment.Body,
        },

        Changes(
            "data_source_drop",
            "DELETE",
            "/data-sources/{id}",
            "Drops a data source that has no datasets: its schema and the record of it, with every revision of its description. What it read is left as it is.",
            Takes([Id], "id")) with
        {
            Details = "It is refused while the source has datasets: those are removed first, each with dataset_remove.",
        },

        // Changing the datasets

        Changes(
            "dataset_register",
            "POST",
            "/data-sources/{id}/datasets",
            "Registers a table or view of a data source as a dataset, with the columns chosen: it is recorded, and the view that transformations read is created. No rows are copied.",
            Takes(
                [
                    Id,
                    ("datasetId", Text($"The ID of the new dataset, which is also the name of its view and cannot be changed later: up to {SourceDataset.MaxIdLength} lower-case letters, digits, and underscores, after a letter or an underscore. Usually the name of the table or view in lower case.")),
                    ("backingRelation", Relation("The table or view that supplies the dataset's rows.")),
                    ("columns", Texts("The names of the columns of the table or view that the dataset is to have, in order, as data_source_relation_columns gives them. Each keeps its name.")),
                    ("description", Text("What the dataset holds and what it is for, in plain text. At most 2,000 characters.")),
                    ("readings", new JsonObject
                    {
                        ["type"] = "object",
                        ["description"] =
                            "How to read a column that is not to be read as what its database keeps it as: an object of column " +
                            "name to one of the readings data_source_relation_columns lists for that column. Left out, every " +
                            "column is read as it is.",
                        ["additionalProperties"] = OneOf("A reading.", Enum.GetNames<SqlColumnReading>()),
                    }),
                ],
                "id",
                "datasetId",
                "backingRelation",
                "columns")) with
        {
            InBodyAs = new Dictionary<string, string> { ["datasetId"] = "id" },
            Details =
                "Read the columns with data_source_relation_columns first, and leave out those that are 'unusable'. A table or " +
                "view is a dataset once: one that is registered already is refused.",
        },

        Changes(
            "dataset_register_many",
            "POST",
            "/data-sources/{id}/dataset-batches",
            "Registers several tables and views of a data source at once, each under its name in lower case and with every column that can be used. All of them are registered, or none.",
            Takes([Id, ("relations", ListOf(Relation("A table or view to register."), "The tables and views to register."))], "id", "relations")) with
        {
            Details = "To choose the ID, the columns, or the description of a dataset, register it by itself with dataset_register.",
        },

        Changes(
            "dataset_set_description",
            "PUT",
            "/data-sources/{id}/datasets/{datasetId}/description",
            "Gives a dataset another description, or takes its description away.",
            Takes([Id, DatasetId, ("description", Text("What the dataset holds and what it is for, in plain text, at most 2,000 characters. Left out or empty, the dataset has none."))], "id", "datasetId")) with
        {
            CommentIn = AgentToolComment.Body,
        },

        Changes(
            "dataset_set_column_comment",
            "PUT",
            "/data-sources/{id}/datasets/{datasetId}/columns/{column}/comment",
            "Gives a column of a dataset a comment of the users' own, or takes it away. The comment the database behind the dataset keeps with the column is never changed.",
            Takes(
                [
                    Id, DatasetId,
                    ("column", Text("The name of the column, as dataset_get gives it.")),
                    ("text", Text("What the column holds, in plain text, at most 2,000 characters. Left out or empty, the column has no comment of the users' own.")),
                ],
                "id",
                "datasetId",
                "column")) with
        {
            CommentIn = AgentToolComment.Body,
        },

        Changes(
            "dataset_remove",
            "DELETE",
            "/data-sources/{id}/datasets/{datasetId}",
            "Removes a dataset: its view and the record of it, with every revision of its description and of the comments on its columns. The table or view it read, and every row in it, is left as it is.",
            Takes([Id, DatasetId], "id", "datasetId")) with
        {
            Details = "It is refused while a view in the database reads the dataset.",
        },
    ];
}
