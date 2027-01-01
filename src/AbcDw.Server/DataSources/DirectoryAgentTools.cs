using System.Text.Json.Nodes;
using static AbcDw.Server.AgentToolSchema;

namespace AbcDw.Server;

/// <summary>
/// The agent's tools for files: every endpoint of <see cref="DirectoryEndpoints"/>, each under
/// a name, with what it does and what it takes.
/// </summary>
/// <remarks>
/// <para>
/// A data source of files is a data source like any other, with one dataset, and is read,
/// described, and dropped with the tools of <see cref="DataSourceAgentTools"/>. The tools here
/// are for what only files have: the connections to directories, what a directory holds,
/// making a source of files, its files, and loading it.
/// </para>
/// <para>
/// A connection to a directory has no password, so the agent can make one for a person whose
/// role lets them, where it can make none to a server.
/// </para>
/// </remarks>
internal static class DirectoryAgentTools
{
    private const string AreaName = "files";

    public static AgentToolArea Area { get; } = new(
        AreaName,
        "Files: data that arrives as files in a directory of the host, such as CSV files. A connection goes to a " +
        "directory. A data source of files is one feed: the files of one directory under a connection that one " +
        "pattern takes, such as orders_*.csv, read as delimited text into one table, which has the source's ID, so " +
        "SQL reads it as source_orders.orders. A directory is read by as many sources as it holds kinds of file, and " +
        "a file by one of them. Making a source creates its table and copies no rows. A load copies them: an " +
        "incremental load the files that are new or have changed, a reload all of them. A source can have an " +
        "archive folder, where a file is moved once it was copied, and a rejected folder, where one is moved that " +
        "was rejected. A part of a source's directory, or of a folder, can be an environment variable, written " +
        "{env:name}, such as exports/{env:stage}: the source then reads whichever directory that is when it is " +
        "read, and follows the variable when its value changes. environment_variable_list gives the variables. " +
        "The source is read, described, and dropped with the tools for data sources.");

    private static (string, JsonObject) ArchiveFolder => ("archive", Text(
        "The folder a file is moved to once a load has copied it: a directory under the connection's that is there " +
        "already, written as the names of the directories on the way with a / between them, such as exports/archive. " +
        "A part can be an environment variable, as {env:name}. Left out or empty, a copied file stays where it arrived."));

    private static (string, JsonObject) RejectedFolder => ("rejected", Text(
        "The folder a file is moved to when a load rejected it for what it holds, written the same way, such as " +
        "exports/rejected. Left out or empty, a rejected file stays where it arrived."));

    private static (string, JsonObject) Id =>
        ("id", Text("The ID of the data source of files, as data_source_list gives it: one whose 'type' is Directory."));

    private static (string, JsonObject) ConnectionId =>
        ("id", Text("The ID of the connection to a directory, as directory_connection_list gives it."));

    private static (string, JsonObject) DirectoryPath => ("path", Text(
        "The directory, as a whole path on the host, such as /data/finance or D:\\exports. Any directory the account " +
        "the host runs as can read, apart from the host's own folders, and within the limit when the deployment sets one."));

    private static (string, JsonObject) Directory => ("directory", Text(
        "Which directory under the connection's: the names of the directories on the way with a / between them, such " +
        "as exports/2026. Left out, the connection's directory itself."));

    private static (string, JsonObject) FileDelimiter => ("delimiter", Text(
        "The one character between the cells of a row, such as a comma, a semicolon, or a tab."));

    private static (string, JsonObject) FileQuote => ("quote", Text(
        "The one character a cell is put in to hold what it otherwise could not. A double quote when left out, and " +
        "none when given as empty text."));

    private static AgentToolBinding Reads(string name, string route, string summary, string takes) =>
        new(name, AreaName, "GET", route, summary, takes);

    /// <summary>A tool whose endpoint says what the change would do before it is made.</summary>
    private static AgentToolBinding Changes(string name, string method, string route, string summary, string takes) =>
        new(name, AreaName, method, route, summary, takes) { Preview = AgentToolPreview.Plan };

    public static IReadOnlyList<AgentToolBinding> Tools { get; } =
    [
        // Reading

        Reads(
            "directory_connection_list",
            "/directory-connections",
            "Lists the connections to directories there are, each with its ID and the directory of the host it goes to.",
            Takes([])) with
        {
            Details =
                "A data source of files names one of these as its 'connectionId'. A connection to a directory " +
                "has no login and no password: the host reads the directory itself.",
        },

        Reads(
            "directory_connection_state",
            "/directory-connections/{id}/state",
            "Looks into the directory of a connection: whether it can be read, why not when it cannot, the directories in it, and how many files it holds itself.",
            Takes([ConnectionId], "id")),

        Reads(
            "directories_allowed",
            "/administration/directories",
            "Says whether the deployment limits which directories of the host a connection can be made to, and to which.",
            Takes([])) with
        {
            Details =
                "With 'limited' false, a connection can be made to any directory the host can read. With it true, only to " +
                "one of the 'directories' or to a directory under one; that limit is the host's setting, set where the " +
                "host is run, and nothing here changes it. Either way the host's own folders are refused: the one it " +
                "runs from, and those its secrets and keys are kept in.",
        },

        Reads(
            "directory_contents",
            "/directory-connections/{id}/contents",
            "Reads what a directory of a connection holds now: the directories in it, and its files, each with its name, its size, when it was last written, and the data source that reads it, when one does.",
            Takes([ConnectionId, Directory], "id")) with
        {
            Details =
                "It takes an engineer. A file with no 'sourceId' is read by no data source yet: file_source_create makes " +
                "one for it and the files named like it. Files whose names differ only in a date or a number are one " +
                "kind of file, and one source reads them all with a pattern.",
        },

        Reads(
            "directory_file_preview",
            "/directory-connections/{id}/files/{name}/preview",
            "Reads the start of a file of a directory of a connection as delimited text, such as CSV, and keeps nothing: the delimiter it found, its columns, each with what the first line calls it, a name and a data kind it could have, and its first rows as the file writes them.",
            Takes(
                [
                    ConnectionId,
                    ("name", Text("The name of the file, as directory_contents gives it.")),
                    Directory,
                    FileDelimiter with { Item2 = Text("The one character between the cells of a row. Left out, it is found from the first line.") },
                    FileQuote,
                    ("hasHeader", Flag("Whether the first line names the columns. True when left out.")),
                    ("limit", Whole("How many rows to read at most. 50 when left out.", 1, MaxRows)),
                ],
                "id",
                "name")) with
        {
            MaxLimit = MaxRows,
            Details =
                "It takes an engineer. Read a file before making a data source of files like it. The 'dataKind' of a " +
                "column is a proposal from the rows shown: a later row can hold something else, so prefer String where a " +
                "column holds codes or free text. 'problems' says what is wrong with the file as it is written. A value " +
                "in a file is read in one way only: a date as 2026-03-31, a date and time as 2026-03-31T13:45:00, a " +
                "number with a point before its decimals, true or false.",
        },

        Reads(
            "file_source_files",
            "/data-sources/{id}/files",
            "Reads how the files of a data source of files are read (its pattern, delimiter, quote, whether a first line names the columns, and where each column is found), its archive and rejected folders when it has them, and its files: each New, Loaded, Changed since it was loaded, Arriving, or Gone.",
            Takes([Id], "id")) with
        {
            Details =
                "'directoryNow', 'archiveNow', and 'rejectedNow' are the source's directory and folders as they are now, with " +
                "the value of each environment variable they name in place of the tag. " +
                "An incremental load would copy the files that are New or Changed, which is how to tell what the next load " +
                "does. A file that is Arriving was written in the last minute and is left for the next load. A Loaded " +
                "file with 'archivedAs' was moved to the archive folder, under that name. A file that is Gone keeps its " +
                "rows until a reload. A file with a 'rejection' was rejected by that " +
                "load as it is now, for that 'reason': it was not copied, and is tried again by the next load, so it " +
                "needs putting right first. When the directory could not be read, 'error' says why and the files are " +
                "those the loads copied.",
        },

        Reads(
            "file_source_check",
            "/data-sources/{id}/files/check",
            "Checks the files a load of a data source of files would copy, without loading anything: each file is read from its first line to its last as a load would read it, and the answer says for each how many rows read well and everything that is wrong with it, with the line.",
            Takes(
                [
                    Id,
                    ("type", OneOf(
                        "Which load's files to check: 'Incremental', which it is when left out, for the files that are new or have changed, or 'Reload' for every file in the directory.",
                        Enum.GetNames<DatasetLoadType>())),
                ],
                "id")) with
        {
            Details =
                "It takes an engineer, writes nothing, and can take long for large files. A file whose 'problemCount' is 0 " +
                "would be copied by a load, and one with problems would be rejected while the others are copied. A problem has the 'line' it is on, or none when it is about the file as a " +
                "whole, such as a first line that does not name a column of the source. Of a file with many problems the " +
                $"first {FileCheck.MaxProblemsKept} are given and 'problemCount' counts them all. Check before " +
                "file_source_load_start, and say which files have problems and what they are.",
        },

        Reads(
            "file_source_loads",
            "/data-sources/{id}/loads",
            "Lists the loads of a data source of files, the latest first: each with its number, whether it was incremental or a reload, how it ended, when, how many files and rows it copied and removed, the files it rejected with why, who started it, and why it failed when it did.",
            Takes([Id], "id")) with
        {
            Details =
                "'status' is Succeeded, Incomplete, or Failed. An Incomplete load rejected the files under 'rejected', each " +
                "with a 'reason' that names the line where it is about one, and copied the others. A Failed load copied " +
                "nothing, and its 'error' says why.",
        },

        // Changing

        Changes(
            "directory_connection_create",
            "POST",
            "/directory-connections",
            "Makes a connection to a directory of the host, whose files, and those of the directories under it, data sources of files can then read. Nothing is made or changed in the directory.",
            Takes(
                [
                    ("id", Text($"The ID of the new connection, which cannot be changed later: up to {DataConnection.MaxIdLength} lower-case letters, digits, and underscores, after a letter or an underscore. No connection to a server has the same ID.")),
                    DirectoryPath,
                ],
                "id",
                "path")) with
        {
            Details =
                "It takes an administrator. Making the connection is what lets the directory be read. A folder of the " +
                "host's own is refused, and so is a directory outside the limit directories_allowed tells of, when the " +
                "deployment sets one. The directory is not looked into: directory_connection_state says afterwards " +
                "whether it can be read, and why not.",
        },

        Changes(
            "directory_connection_change",
            "PUT",
            "/directory-connections/{id}",
            "Changes which directory a connection goes to. Every data source of files on it then reads the directory of the same path under the new one.",
            Takes([ConnectionId, DirectoryPath], "id", "path")) with
        {
            Details = "It takes an administrator. What the sources hold stays as it is until they are loaded again.",
        },

        Changes(
            "directory_connection_drop",
            "DELETE",
            "/directory-connections/{id}",
            "Drops a connection to a directory. The directory, and every file in it, is left as it is.",
            Takes([ConnectionId], "id")) with
        {
            Details = "It takes an administrator, and is refused while a data source of files reads a directory of the connection.",
        },

        Changes(
            "file_source_create",
            "POST",
            "/data-sources",
            "Makes a data source of files: one feed, which is the files of one directory under a connection that one pattern takes, read one way into one table. The source is recorded, its table is created under the source's ID, and the view that transformations read. No rows are copied: file_source_load_start does that.",
            Takes(
                [
                    ("id", Text($"The ID of the new data source, which is also the name of its table and cannot be changed later: up to {DataSource.MaxIdLength} lower-case letters, digits, and underscores, after a letter or an underscore. Name it for what the files hold, such as orders: SQL then reads source_orders.orders.")),
                    ("connectionId", Text("The ID of the connection to a directory the files are under, as directory_connection_list gives it.")),
                    ("directory", Text("Where the files are from the connection's directory: the names of the directories on the way with a / between them, such as exports/2026, or empty text for the connection's directory itself. A part can be an environment variable, as exports/{env:stage}, and the source then reads the directory that comes to with the variable's value, now and whenever the value changes.")),
                    ("files", Thing(
                        "Which files of the directory the source reads, and how.",
                        [
                            ("pattern", Text("Which files of the directory are the source's: the name of one file, or a pattern in which * stands for any characters and ? for any one, such as orders_*.csv. Capitals do not matter.")),
                            FileDelimiter with { Item2 = Text("The one character between the cells of a row. A comma when left out.") },
                            FileQuote,
                            ("hasHeader", Flag("Whether the first line of each file names its columns. True when left out.")),
                            ("columns", ListOf(
                                Thing(
                                    "A column of the files.",
                                    [
                                        ("name", Text("The name of the column in the table: lower-case letters, digits, and underscores, as directory_file_preview proposes one.")),
                                        ("dataKind", OneOf("The kind of value the column holds.", Enum.GetNames<SqlDataKind>())),
                                        ("isNullable", Flag("Whether a row may have no value in the column. True when left out.")),
                                        ("maxLength", Whole("The most characters a String column holds. Left out, text of any length.", 1)),
                                        ("precision", Whole("How many digits a Decimal column holds in all. Given with scale, or not at all.", 1)),
                                        ("scale", Whole("How many of a Decimal column's digits are after the decimal point.", 0)),
                                        ("header", Text("What the first line of a file calls the column, exactly, where the files name their columns.")),
                                        ("position", Whole("The place of the column in a row, counted from 1, where the files do not name their columns.", 1)),
                                    ],
                                    "name",
                                    "dataKind"),
                                "The columns of the files that the table is to have, in order. A column of the files that is left out is passed over.")),
                            ArchiveFolder,
                            RejectedFolder,
                        ],
                        "pattern",
                        "columns")),
                    ("description", Text("What the source holds and what it is for, in plain text. At most 2,000 characters.")),
                ],
                "id",
                "connectionId",
                "directory",
                "files")) with
        {
            Details =
                "Look into the directory with directory_contents and read a file with directory_file_preview first, and " +
                "give each column the 'header' it has there. Besides the columns of its files, the table has " +
                $"{FileSource.SourceFileColumn}, the name of the file a row came from, and {FileSource.LoadedAtColumn}, " +
                "when the load that copied it started: no column of the files can have either name. A directory can be " +
                "read by several sources, one for each kind of file, and a file is read by one source: a pattern that " +
                "takes a file another source reads is refused. Which files a source reads and how cannot be changed " +
                "afterwards: it is dropped, with data_source_drop, and made again. Its folders can be, with " +
                "file_source_folders_change.",
        },

        Changes(
            "file_source_folders_change",
            "PUT",
            "/data-sources/{id}/folders",
            "Gives a data source of files the folders its files are moved to, in place of those it had: an archive folder for files a load copied, and a rejected folder for files a load rejected. Both are given each time, and one that is left out is taken away.",
            Takes([Id, ArchiveFolder, RejectedFolder], "id")) with
        {
            Details =
                "A folder is a directory under the source's connection that is there already, is not the directory the " +
                "files arrive in, and is not a directory any source reads: AbcDw makes no directory. A file is moved " +
                "once the load that dealt with it is kept, under its own name with what became of it and when before its " +
                "extension, such as orders_01.archived.20270102-060012.csv, so no file is ever written over. Its rows " +
                "still name the file as it arrived. Beside a file in the rejected folder a note is written, named as the " +
                "file is there with .problems.txt after it, which says everything that is wrong with the file, by line. The next load also moves the files earlier loads copied that are " +
                "still where they arrived. A reload reads the files in the archive folder and those that arrived. A " +
                "source with a folder leaves a file that was written in the last minute for the next load, since it " +
                "may still be being written: file_source_files shows it as Arriving. Files that were moved before a " +
                "folder is changed or taken away stay where they are.",
        },

        new(
            "file_source_load_start",
            AreaName,
            "POST",
            "/data-sources/{id}/loads",
            "Loads a data source of files from its files, incrementally unless a reload is asked for, and says how the load went.",
            Takes([Id, ("type", Text("'Incremental', which it is when left out, or 'Reload'."))], "id"))
        {
            CommentIn = AgentToolComment.Body,
            Details =
                "It reads the files and changes what the source's table holds, and can take long. An incremental load " +
                "copies the files that are new and those that changed since they were copied, in place of what the table " +
                "held of them, and leaves the rows of files that are gone. A reload copies every file that is there, in " +
                "place of what the table held. A file is copied whole or not at all: one that cannot be read, or holds a " +
                "row that is refused, is rejected, and the others are copied. 'status' is then Incomplete and 'rejected' " +
                "names each such file with the 'reason'. A rejected file changes nothing, under a reload too: the table " +
                "keeps what it held of it, and the next load tries it again. Say which files were rejected and why. " +
                "'status' is Failed, with 'error', when the load as a whole could not be done, and then nothing was copied. " +
                "A load that did not fail and has an 'error' could not move a file to a folder: say so, with why. " +
                "file_source_files says beforehand which files a load would copy, and file_source_check whether each " +
                "of them would be copied, with everything that is wrong with one that would not.",
        },
    ];
}
