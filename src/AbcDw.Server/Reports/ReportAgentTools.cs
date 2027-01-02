using System.Text.Json.Nodes;
using AbcDw.Semantic;
using static AbcDw.Server.AgentToolSchema;

namespace AbcDw.Server;

/// <summary>
/// The agent's tools for reports: every endpoint <see cref="ReportEndpoints"/> maps, each
/// under a name, with what it does and what it takes.
/// </summary>
/// <remarks>
/// <para>
/// The words here are what the agent reads to choose a tool and to call it rightly, so they
/// say what a report is made of and how its queries and its elements are written.
/// </para>
/// <para>
/// A tool that reads is run when the agent uses it, and so are the three that carry a
/// definition to check it, to read a page of it, or to list what can be chosen of a
/// selection of it, which save nothing. Saving and removing are proposed, and made when the
/// person confirms.
/// </para>
/// </remarks>
internal static class ReportAgentTools
{
    private const string AreaName = "reports";

    public static AgentToolArea Area { get; } = new(
        AreaName,
        "Reports: what to show a person of the answers the semantic layer gives. A report has a title, the queries it " +
        "asks, each a question in the terms of the semantic layer under an ID of its own, and a tree of elements that " +
        "show the answers: a metric shows one number, a table shows rows whose rows open into the rows of the next " +
        "level, and a flow holds elements one after another. It can declare parameters that whoever reads it sets, a " +
        "period and a choice of entities of a population, each bound to queries by a path of fields, such as " +
        "orders.lines.product, which says what of a row it narrows. A report holds no SQL and names no table. It is " +
        "checked against the semantic layer, read from the data page by page, and kept with a history.");

    private const string QueryNote =
        "A query is {\"root\": node}. A node is an object with 'id', its own within the query; 'kind', members or aggregate; " +
        "'source', the population it asks, written {\"population\": \"plural ID\"}; optionally 'filter', an " +
        "expression that is true or false for a member, as a line of text such as equals(status, \"open\"), a comparison of " +
        "what is calculated, such as greater-than(multiply(quantity, unit-price), 100), or the ID of a field that is true or " +
        "false, which is how some of the entities of a population are asked for; optionally 'sorts', a list of {\"output\": \"output ID\", " +
        "\"direction\": \"ascending\" or \"descending\"}; and optionally 'children'. " +
        "A node of members gives a row for each member and says 'fields', a list of {\"id\": \"output ID\", \"path\": \"field ID\"}, " +
        "where a path goes on with dots to a field of what a field leads to, such as person.name, or, through a field that " +
        "leads to many entities, to what their population says of all of them, over the ones each row leads to, such as " +
        "sales_orders.total-amount: one value for the row, a count of 0 where it leads to none, and nothing for what they come to there. " +
        "An aggregate node gives a row for each combination of the values of its 'segments', a list of {\"id\": \"output ID\", " +
        "\"segment\": \"segment ID\"}, or one row for all members when it has none. It says 'attributes', a list of " +
        "{\"id\": \"output ID\", \"attribute\": \"attribute ID\"}, each whatever its population says of all its members, a count, a " +
        "sum, or a formula of several such totals, worked out over the members of the row, and 'calculations', each {\"id\": \"output ID\", \"measure\": measure} " +
        "or {\"id\": \"output ID\", \"divide\": [measure, measure]} for the first divided by the second. A measure is " +
        "{\"attribute\": \"attribute ID\", \"scope\": \"current\", \"parent\", or \"total\", \"filter\": \"expression\"}: " +
        "the attribute over the members of the row itself, of the row above it, or of everything the query asks, and, when " +
        "a filter is given, over only those of them it is true for. So a rate is a division of a measure with a filter by " +
        "the same measure without, and a share of the row above is a division of scope current by scope parent. " +
        "Never work a share out from the rows of a page: ask the query for it. " +
        "An aggregate node can also say 'subsets', a list of {\"id\": \"output ID\", \"subset\": \"subset ID\"}: how many of " +
        "the members of the row each subset of the population holds, 0 where it holds none. Their outputs come after the others. " +
        "Each of 'children' is {\"scope\": \"parentMembers\", \"node\": node}, a node asked again for each row about the " +
        "members of that row, or {\"scope\": \"related\", \"through\": \"field ID\", \"node\": node}, asked about what a " +
        "row of members leads to through a field. An output ID is the name a report shows a value by, and it and the ID " +
        "of a node are yours to give, written as every ID is: lower-case letters, digits, underscores, and hyphens. " +
        "The populations, segments, subsets, attributes, and fields a query names are those semantic_get lists.";

    private const string ElementNote =
        "An element is an object with 'id', its own within the report, and 'kind'. " +
        "A flow: {\"id\", \"kind\": \"flow\", \"children\": [element, …]}, at least one, in the order they are read. " +
        "A metric: {\"id\", \"kind\": \"metric\", \"title\", \"query\": \"query ID\", \"node\": \"node ID\", \"output\": \"output ID\", " +
        "\"format\"}. Its node is the root of its query and an aggregate node with no segments, so that it gives one row, and " +
        "its output is an integer or a number. " +
        "A table: {\"id\", \"kind\": \"table\", \"title\", \"query\": \"query ID\", \"levels\": [level, …]}, where a level is " +
        "{\"node\": \"node ID\", \"columns\": [{\"output\": \"output ID\", \"label\": \"what the column is called\", \"format\"}, …]}. " +
        "The first level shows the root of the query and each level after it a child of the node of the level before, so that " +
        "a row opens into the rows under it. A table may stop before its query does. " +
        "A 'format' is left out, or is integer, for an integer, or percent, for a number or an integer: 0.6 is shown as 60%. " +
        "A title and a label are plain text on one line, at most 200 characters. Nothing says where on a screen an element stands.";

    /// <summary>
    /// A whole report, small, over a model that has calls with a status, a count, and a segment by country: a number,
    /// and a table of two levels with the rate of the hot leads among the calls. It is checked against that model by a
    /// test, so that it stays a report.
    /// </summary>
    public const string Example =
        """
        {"schemaVersion":1,"id":"calls-by-country","title":"Calls by country","queries":[{"id":"total","query":{"root":{"id":"all","kind":"aggregate","source":{"population":"calls"},"attributes":[{"id":"calls","attribute":"total-calls"}]}}},{"id":"by-country","query":{"root":{"id":"countries","kind":"aggregate","source":{"population":"calls"},"segments":[{"id":"country","segment":"country"}],"attributes":[{"id":"calls","attribute":"total-calls"}],"calculations":[{"id":"hot-rate","divide":[{"attribute":"total-calls","scope":"current","filter":"equals(status, \"hot\")"},{"attribute":"total-calls","scope":"current"}]}],"children":[{"scope":"parentMembers","node":{"id":"calls","kind":"members","source":{"population":"calls"},"fields":[{"id":"status","path":"status"}]}}]}}}],"root":{"id":"body","kind":"flow","children":[{"id":"count","kind":"metric","title":"Calls","query":"total","node":"all","output":"calls","format":"integer"},{"id":"rows","kind":"table","title":"Calls by country","query":"by-country","levels":[{"node":"countries","columns":[{"output":"country","label":"Country"},{"output":"calls","label":"Calls","format":"integer"},{"output":"hot-rate","label":"Hot rate","format":"percent"}]},{"node":"calls","columns":[{"output":"status","label":"Status"}]}]}]}}
        """;

    private const string ParameterNote =
        "A report can declare parameters that whoever reads it sets: a period, and some entities of a population chosen by their keys. " +
        "It then says \"schemaVersion\": 3 and 'parameters', a list of " +
        "{\"id\", \"kind\": \"dateRange\", \"label\": \"what it is called\", \"bindings\": [binding, …]} for a period and " +
        "{\"id\", \"kind\": \"selection\", \"label\", \"population\": \"plural ID\", \"bindings\": [binding, …]} for a selection, whose " +
        "population has entities told apart by one field that holds a text or an integer. A binding is " +
        "{\"query\": \"query ID\", \"path\": \"field.field.field\", \"requireMatch\": true or false}. The path names the fields that " +
        "lead from the entity the root of that query asks to what the parameter narrows by, with a dot between them: every field but " +
        "the last leads to many entities, and the last holds one date for a period, or leads to one entity of the population for a " +
        "selection. A path of one field, such as placed-on, narrows the rows of the query themselves, and says no 'requireMatch'. A " +
        "longer path, such as orders.lines.product for a query that asks customers, narrows what a row leads to along it: the orders to " +
        "those with such a line, the lines to those of the product, and with them every count and sum the row shows that is worked out " +
        "from them, while what is reached another way stays as it was. So the path says what is narrowed: orders.lines.product narrows " +
        "everything a customer has of its orders, and open-orders.lines.product only what it has of its open orders. With " +
        "'requireMatch' true, which is also what leaving it out means, a row that leads to nothing that is left is left out. With " +
        "false it stays, with counts of 0 and sums of nothing. One parameter can be bound to several queries, and to one query by " +
        "several paths. A query a parameter is not bound to is not narrowed. The report never holds what is set: that is given with " +
        "each page, as 'values' of report_page, and what can be chosen of a selection is listed by report_options. A report nobody " +
        "narrows says \"schemaVersion\": 1 and no 'parameters'. Version 2, in which a report declares one period bound by 'field' to " +
        "a field of the rows of a query whose every node is about those rows, is still read as it was kept: write version 3.";

    /// <summary>
    /// What turns the <see cref="Example"/> into a report of version 3 that declares a period and a selection, over a model whose
    /// call has a field placed-on that holds a date and a field person that leads to one entity of the population people. It is
    /// checked with the example by a test.
    /// </summary>
    public const string ParameterExample =
        """
        "schemaVersion":3,"parameters":[{"id":"period","kind":"dateRange","label":"Call date","bindings":[{"query":"total","path":"placed-on"},{"query":"by-country","path":"placed-on"}]},{"id":"person","kind":"selection","label":"Person","population":"people","bindings":[{"query":"total","path":"person"},{"query":"by-country","path":"person"}]}]
        """;

    /// <summary>What the tools that take or give a definition say of how one is written: it is said once, with the tool that checks one.</summary>
    private const string Written = "How a query and an element are written is said with report_describe, with an example.";

    private static readonly string IdNote =
        $"lower-case letters, digits, underscores, and hyphens, starting with a letter or an underscore, at most {DefinitionRules.MaxIdLength} characters";

    private static (string, JsonObject) Id => ("id", Text("The ID of the report, as report_list gives it."));

    private static JsonObject Free(string description) => new() { ["type"] = "object", ["description"] = description };

    private static JsonObject Definition => Thing(
        "The report, all of it: what is left out is taken away.",
        [
            ("schemaVersion", Whole("The version of the format: 1 for a report with no parameters, 3 for one that says 'parameters'. 2 is read as it was kept.", 1, 3)),
            ("id", Text($"A stable ID: {IdNote}. It cannot be changed later.")),
            ("title", Text("What the report is called where it is shown.")),
            ("parameters", ListOf(
                Thing(
                    null,
                    [
                        ("id", Text("The ID a value is given by, written as every ID is, at most 90 characters, and no other parameter's.")),
                        ("kind", OneOf("What whoever reads the report sets: a period, or some entities of a population.", ["dateRange", "selection"])),
                        ("label", Text("What the parameter is called where it is set.")),
                        ("population", Text("For a selection: the plural ID of the population whose entities are chosen. Left out for a period.")),
                        ("bindings", ListOf(
                            Thing(
                                null,
                                [
                                    ("query", Text("The ID of a query of the report.")),
                                    ("path", Text(
                                        "The fields that lead from the entity the root of that query asks to what the parameter narrows by, with a dot " +
                                        "between them, such as orders.lines.product, or one field of that entity itself, such as placed-on.")),
                                    ("requireMatch", Flag(
                                        "For a path of more than one field: whether a row that leads to nothing that is left is left out. True when left out. Not said for a path of one field.")),
                                    ("field", Text("In version 2 only, in place of 'path': the ID of an entity field of the population the root of that query asks, which holds a date.")),
                                ],
                                "query"),
                            "The queries the parameter narrows, each with the path it narrows it by. A query can be named more than once, by another path each time.")),
                    ],
                    "id",
                    "kind",
                    "label",
                    "bindings"),
                "What whoever reads the report may set. Said with schemaVersion 3, and left out with 1.")),
            ("queries", ListOf(
                Thing(
                    null,
                    [
                        ("id", Text($"The ID an element names the query by: {IdNote}.")),
                        ("query", Free("The question, as {\"root\": node}.")),
                    ],
                    "id",
                    "query"),
                "The questions the report asks. Several elements can show one query.")),
            ("root", Free("The element everything else is inside: a flow, or one metric or table.")),
        ],
        "schemaVersion",
        "id",
        "title",
        "queries",
        "root");

    private static (string, JsonObject) BasedOn(string of) => ("basedOn", Whole(
        $"The revision of the report that {of}, as report_get gave it. It is refused when the report was changed since: read it again then.", 1));

    private static AgentToolBinding Reads(string name, string route, string summary, string takes) =>
        new(name, AreaName, "GET", route, summary, takes);

    /// <summary>A tool that carries a definition to an endpoint that saves nothing, and so is run when the agent uses it.</summary>
    private static AgentToolBinding Asks(string name, string route, string summary, string takes) =>
        new(name, AreaName, "POST", route, summary, takes) { ChangesNothing = true };

    public static IReadOnlyList<AgentToolBinding> Tools { get; } =
    [
        Reads("report_list", "/reports", "Lists the reports there are: the ID, the title, and the revision of each, and whether it holds against the semantic layer as it is now.", Takes([])),

        Reads("report_get", "/reports/{id}", "Reads one report: its revision, its definition, and what is wrong with it now, if anything.", Takes([Id], "id")) with
        {
            Details =
                "The answer has 'revision', which a change to the report says as 'basedOn', 'definition', 'holds', and 'errors'. " +
                "A report that held when it was saved can stop holding when the semantic layer changes: the errors say what it no longer finds. " +
                Written,
        },

        Reads("report_history", "/reports/{id}/history", "Reads what was done to a report, the latest first, with who, when, and why, and its definition after each time.", Takes([Id], "id")),

        Asks(
            "report_describe",
            "/reports/describe",
            "Checks a report that is not saved against the semantic layer: whether it holds, everything that is wrong with it, and what each of its queries gives. Saves nothing.",
            Takes([("definition", Definition)], "definition")) with
        {
            Details =
                "Use it before proposing to save a report, and again after each correction. The answer has 'holds', 'errors', each with a " +
                "'code', the 'path' into the definition where it is, the 'element', 'query', and 'node' it is about, and a 'message' that " +
                "says what to put right, and 'queries', each with the 'description' of its nodes: the rows of each, what tells one row " +
                "from another, and the outputs with their kinds, which are what an element can show. " + QueryNote + " " + ElementNote +
                " " + ParameterNote + " To write a report, read what the semantic layer holds with semantic_get first, write the queries from the IDs it " +
                "gives, check the report here, and put right what the errors say until it holds. An example, for a semantic layer " +
                "with a population calls that has an entity field status, of whose entities all together the attribute total-calls and the " +
                "segment country are said: " + Example.Trim() + " The same report with a period over the day a call was placed on, a field " +
                "placed-on of the call, and a choice of the people the calls went to, a field person of the call that leads to one entity of " +
                "the population people, says in place of its schemaVersion: " + ParameterExample.Trim(),
        },

        Asks(
            "report_page",
            "/reports/pages",
            "Reads one page of the rows of a node of a query from the data, of a kept report or of a definition that is not saved, as the person asking may see them.",
            Takes(
                [
                    ("report", Text("The ID of a kept report. Give this with 'revision', or 'definition', not both.")),
                    ("revision", Whole("The revision of the kept report, as report_get or report_list gave it. Said with 'report', and left out with 'definition'.", 1)),
                    ("definition", Definition),
                    ("query", Text("The ID of the query in the report.")),
                    ("node", Text("The ID of the node whose rows to read.")),
                    ("ancestors", ListOf(
                        Thing(
                            null,
                            [
                                ("node", Text("The ID of a node above.")),
                                ("identity", Free("The 'identity' a page gave the row, whole and as it was given.")),
                            ],
                            "node",
                            "identity"),
                        "The row the node is read under, for a node that is not the root: one for each node above it, from the root down.")),
                    ("limit", Whole("How many rows to read at most. 100 when left out.", 1, MaxRows)),
                    Offset,
                    ("version", Text("The 'version' of the page the rows above were taken from. It is refused when something changed since.")),
                    ("values", Free(
                        "What is set of the parameters the report declares, by the ID of each that is set: a period as {\"from\": " +
                        "\"2026-03-02\", \"through\": \"2026-03-06\"}, two days written as year, month, and day, both taken, and a selection as " +
                        "the list of the keys that are chosen, [\"W\", \"G\"], each a text where the population is told apart by a text and a " +
                        "whole number where it is told apart by a number, as report_options gives them. Left out for nothing set: a list with no " +
                        "key is refused.")),
                ],
                "query",
                "node")) with
        {
            MaxLimit = MaxRows,
            Details =
                "The answer has 'columns' with the kind of each, 'rows', each with its 'identity' and its 'values' by output ID, 'children', " +
                "the nodes a row opens into, and 'hasMore'. To read the rows under a row, ask for a child node with 'ancestors'. A whole " +
                "number and a decimal are written as text. A page that cannot be read says why in words, and lists what is wrong, each " +
                "with where it is: that a population is not mapped to data, with what is missing; that a row above is not there now; that " +
                "the definitions changed since the rows above were read; that the kept report was saved again since the revision said, " +
                "with the one it is at: read it again with report_get then, and ask for its pages from the top; that a parameter of the " +
                "report narrows the query by a field the population no longer has, with what to change in the report. Values that are wrong " +
                "are refused with each thing that is wrong, at a path under $.values: a parameter the report does not declare, a period " +
                "for a selection or keys for a period, a key of another type than the population is told apart by, more than 100 keys. A " +
                "key that no entity has is not wrong: it narrows to nothing. With 'values', every page of the same reading " +
                "says the same ones: the rows under a row are refused when the row was read under others. Beyond the values, nothing in a request narrows what a person " +
                "may see: that is not yours to say. " + Written,
        },

        Asks(
            "report_options",
            "/reports/options",
            "Lists what can be chosen of a selection a report declares: the keys of the entities of its population, each with what stands for it, a page at a time, as the person asking may see them.",
            Takes(
                [
                    ("report", Text("The ID of a kept report. Give this with 'revision', or 'definition', not both.")),
                    ("revision", Whole("The revision of the kept report, as report_get or report_list gave it. Said with 'report', and left out with 'definition'.", 1)),
                    ("definition", Definition),
                    ("parameter", Text("The ID of a selection the report declares.")),
                    ("search", Text(
                        "What to find an entity by: those whose label holds it, or whose key does where the key is a text, whatever its " +
                        "capitals, and the one whose key is that number where the key is a number. Left out for all of them.")),
                    Limit,
                    Offset,
                ],
                "parameter")) with
        {
            MaxLimit = MaxRows,
            Details =
                "The answer has 'options', each with its 'key' and, where the population names a field that stands for its entities, a " +
                "'label', in the order of the labels, and 'hasMore'. A key is what 'values' of report_page takes for the selection, as it " +
                "is written here: a text, or a whole number. Nothing in the request says which entities there are: that is the report's " +
                "selection and what the person may see. A selection whose population the semantic layer no longer has, or whose entities " +
                "are not told apart by one text or one integer, is refused with what to change in the report. " + Written,
        },

        new AgentToolBinding(
            "report_save",
            AreaName,
            "PUT",
            "/reports/{id}",
            "Registers a report, or gives the report of that ID another definition in place of the one it has. It is refused when the report does not hold.",
            Takes(
                [
                    ("id", Text("The ID of the report, which is also the id of the definition.")),
                    ("definition", Definition),
                    BasedOn("this definition was made from. Left out for a report that is to be new"),
                ],
                "id",
                "definition"))
        {
            CommentIn = AgentToolComment.Body,
            Details =
                "Check the definition with report_describe first, and look at its pages with report_page. A report that does not hold is " +
                "answered with 'errors' and is not saved. " + Written,
        },

        new AgentToolBinding(
            "report_remove",
            AreaName,
            "DELETE",
            "/reports/{id}",
            "Removes a report. Its history stays.",
            Takes([Id, BasedOn("is removed")], "id", "basedOn"))
        {
            CommentIn = AgentToolComment.Query,
        },
    ];
}
