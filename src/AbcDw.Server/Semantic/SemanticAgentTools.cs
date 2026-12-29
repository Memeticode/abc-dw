using System.Text.Json.Nodes;
using AbcDw.Semantic;
using static AbcDw.Server.AgentToolSchema;

namespace AbcDw.Server;

/// <summary>
/// The agent's tools for the semantic layer: every endpoint <see cref="SemanticEndpoints"/>
/// maps, each under a name, with what it does and what it takes.
/// </summary>
/// <remarks>
/// <para>
/// The words here are what the agent reads to choose a tool and to call it rightly, so they
/// say what an entity, a population, and a mapping are, and how a definition is written.
/// </para>
/// <para>
/// A tool that reads, or that asks of the data through a mapping, is run when the agent uses
/// it. A tool that defines, maps, or removes is proposed, and made when the person confirms
/// it. The endpoints say nothing of a change beforehand, so what is proposed is shown as it is.
/// </para>
/// </remarks>
internal static class SemanticAgentTools
{
    private const string AreaName = "semantic_layer";

    public static AgentToolArea Area { get; } = new(
        AreaName,
        "The semantic layer: what the data means, said apart from where it is kept. An entity is a kind of thing with an " +
        "identity of its own, such as a sales order, with fields that hold a value, lead to one of another entity, or lead " +
        "to a population. A population is a set of the things of one entity, such as the open sales orders, with segments " +
        "its members can be told apart by and attributes that hold for all of them together, such as their count. A " +
        "mapping says which table or view an entity or a population is read from. Through the mappings the data is asked " +
        "in these terms: the things of an entity, or what a population says at given segment values.");

    private const string ExpressionNote =
        "An expression is written as a line of text. A field is its ID, with dots on the way to a field of something it " +
        "leads to: status, customer.country. A text stands between double quotes, and other values are written as they " +
        "are: \"open\", 42, 1234.5, true, 2026-03-01. A function of semantic_functions has what it is applied to in " +
        "brackets: equals(status, \"open\"), sum(amount), count(). There are no signs between values, since an ID may " +
        "hold a hyphen. What is saved is a tree of pieces, each an object with 'piece', which is taken in place of the line too.";

    private static (string, JsonObject) Expressions => ("expressions", OneOf(
        "How each expression is given: 'text' for the line it is written as, or 'tree' for the tree that is saved. Left out, the tree.",
        ["text", "tree"]));

    private static readonly string[] Kinds = Enum.GetNames<ValueKind>().Select(Camel).ToArray();
    private static readonly string[] Forms = Enum.GetNames<ValueForm>().Select(Camel).ToArray();

    private static string Camel(string name) =>
        name.All(char.IsUpper) ? name.ToLowerInvariant() : char.ToLowerInvariant(name[0]) + name[1..];

    // What the tools take, piece by piece.

    private static (string, JsonObject) Id(string of) => ("id", Text($"The ID of the {of}, as semantic_get gives it."));

    private static (string, JsonObject)[] Named =>
    [
        ("id", Text($"A stable ID: lower-case letters, digits, underscores, and hyphens, starting with a letter. At most {DefinitionRules.MaxIdLength} characters.")),
        ("name", Text("What it is called where it is shown to people, when that is not its ID.")),
        ("description", Text("What it means, in a few sentences of plain text.")),
    ];

    private static (string, JsonObject) Kind => ("kind", OneOf("The kind of the value.", Kinds));

    private static (string, JsonObject) FormsOf => ("forms", ListOf(
        new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(Forms.Select(form => (JsonNode?)form).ToArray()) },
        "The forms the value is held in, the outermost first: none for one value, [\"list\"] for a list, [\"list\",\"list\"] for a list of lists."));

    private static JsonObject Expression(string what) => new() { ["type"] = "string", ["description"] = $"{what} {ExpressionNote}" };

    private static JsonObject Dataset => Thing(
        "The table or view to read: of a transformation (schema warehouse), a reference (schema reference), or a dataset of a source. Never one of AbcDw's own registries.",
        [("schema", Text("Its schema.")), ("name", Text("Its name."))],
        "schema",
        "name");

    private static JsonObject Column => Thing("The column.", [("name", Text("Its name."))], "name");

    private static JsonObject EntityDefinition => Thing(
        "The entity, all of it: what is left out is taken away.",
        [
            .. Named,
            ("attributeFields", ListOf(
                Thing(
                    null,
                    [
                        .. Named, Kind, FormsOf,
                        ("expression", Text(
                            "How the value is worked out for each one from its other fields and what they lead to, written as " +
                            "the expressions of a population are: multiply(quantity, unit-price), customer.country, or " +
                            "orders.total-amount for what the population a population field leads to says of the members each " +
                            "one leads to. Numbers are worked out with add, subtract, multiply, and divide. A query reads the " +
                            "field from the data where its expression is the way to another field, as the last two are, and " +
                            "not yet where it is a calculation. Left out, the field is read from a mapping: a " +
                            "field has one source, so one that is worked out is not mapped too, and a key field is never worked out.")),
                    ],
                    "id",
                    "kind"),
                "What is known about each one as a value.")),
            ("relationFields", ListOf(
                Thing(null, [.. Named, ("target", Text("The ID of the entity the field leads to one of."))], "id", "target"),
                "What is known about each one as another thing, such as the customer of a sales order.")),
            ("populationFields", ListOf(
                Thing(
                    null,
                    [
                        .. Named,
                        ("target", Text("The ID of the population the field leads to.")),
                        ("relation", Text("The ID of the relation field, of the entity that population is comprised of, that leads back to this entity.")),
                    ],
                    "id",
                    "target",
                    "relation"),
                "What is known about each one as a population, such as the sales orders of a customer: the other side of a relation field.")),
            ("keyFields", Texts("The IDs of the fields that together tell one from another: attribute fields that hold one value, or relation fields. At least one.")),
            ("representationField", Text(
                "The ID of the attribute field that stands for one of them where it is shown to people, such as the name of a " +
                "customer in place of its number. One plain value. Left out, nothing stands for one but its key.")),
            ("fieldOrder", Texts(
                "The IDs of the fields in the order they are shown in, across the three kinds: a relation field can stand " +
                "between two attribute fields. Only fields of the entity, each once. A field left out comes after those " +
                "listed. Left out altogether, attribute fields come first, then relation fields, then population fields.")),
        ],
        "id",
        "keyFields");

    private static JsonObject PopulationDefinition => Thing(
        "The population, all of it: what is left out is taken away.",
        [
            .. Named,
            ("comprisedOf", Text("The ID of the entity whose things the population is comprised of.")),
            ("condition", Expression("Which of the entity's things are members: true or false for each one. Left out, all of them are.")),
            ("segmentFields", ListOf(
                Thing(
                    null,
                    [
                        .. Named,
                        ("kind", OneOf("The kind of value a member has for the segment, when it is a plain value. Not json.", Kinds)),
                        ("target", Text("The ID of the entity a member has one of, when it is no plain value. Give this or kind, not both.")),
                        ("expression", Expression(
                            "What a member has for the segment, from the fields of the entity: status, customer.country, a part of a " +
                            "date as year(ordered-on) or month(ordered-on), or the rank of the member among the members that are " +
                            "asked, as decile(amount), quartile(amount), or ntile(amount, 5). A rank is for a segment alone. Left " +
                            "out, it is read from a mapping.")),
                        ("values", Texts("The values the segment has, when they are known beforehand, each once.")),
                    ],
                    "id"),
                "What each member has that the population can be told apart by.")),
            ("attributeFields", ListOf(
                Thing(
                    null,
                    [
                        .. Named, Kind, FormsOf,
                        ("expression", Expression(
                            "How the value is worked out for all the members together, such as the sum of an amount. A query works it " +
                            "out from the data where it is count(), or one sum, average, minimum, or maximum of something each member " +
                            "has, which can be a field worked out as the way to what a population says: sum(spend), where the spend " +
                            "of a customer is orders.total-amount. Left out, it is read from a mapping.")),
                    ],
                    "id",
                    "kind"),
                "What is known about the population as a whole, as a value.")),
            ("relationFields", ListOf(
                Thing(null, [.. Named, ("target", Text("The ID of the entity the field leads to.")), FormsOf], "id", "target"),
                "What is known about the population as a whole, as a thing or as several, such as its top five customers.")),
        ],
        "id",
        "comprisedOf");

    private static JsonObject FieldColumns(string what) => ListOf(
        Thing(null, [("field", Text($"The ID of the {what}.")), ("column", Column)], "field", "column"), $"Each {what} with its column.");

    private static JsonObject EntityMappingDefinition => Thing(
        "The mapping of the entity.",
        [
            ("entity", Text("The ID of the entity.")),
            ("core", Thing(
                "The dataset that holds one row for each thing.",
                [
                    ("dataset", Dataset),
                    ("fields", FieldColumns("field: an attribute field that holds one value, or a relation field, whose column holds the key of the thing it leads to. Every key field is among them")),
                ],
                "dataset",
                "fields")),
        ],
        "entity",
        "core");

    private static JsonObject PopulationMappingDefinition => Thing(
        "The mapping of the population: a dataset that holds one row for each combination of segment values, as a cube does.",
        [
            ("population", Text("The ID of the population.")),
            ("dataset", Dataset),
            ("segments", ListOf(
                Thing(
                    null,
                    [
                        ("field", Text("The ID of the segment field.")),
                        ("column", Column),
                        ("all", Text("What the column holds in a row that is about all members whatever this segment. Left out, the column is empty in such a row.")),
                    ],
                    "field",
                    "column"),
                "The segments the dataset is cut by, each with its column.")),
            ("attributes", FieldColumns("attribute field that holds one value and has no expression")),
        ],
        "population",
        "dataset",
        "attributes");

    private static AgentToolBinding Reads(string name, string route, string summary, string takes) =>
        new(name, AreaName, "GET", route, summary, takes);

    /// <summary>A tool that asks something too large for an address, and changes nothing.</summary>
    private static AgentToolBinding Asks(string name, string route, string summary, string takes) =>
        new(name, AreaName, "POST", route, summary, takes) { ChangesNothing = true };

    private static JsonObject Free(string description) => new() { ["type"] = "object", ["description"] = description };

    private static AgentToolBinding Changes(string name, string method, string route, string summary, string takes) =>
        new(name, AreaName, method, route, summary, takes)
        {
            CommentIn = method == "DELETE" ? AgentToolComment.Query : AgentToolComment.Body,
        };

    public static IReadOnlyList<AgentToolBinding> Tools { get; } =
    [
        // Reading

        Reads(
            "semantic_get",
            "/semantic",
            "Reads everything the semantic layer holds: its entities, its populations, and the mapping of each that has one.",
            Takes([Expressions])) with
        {
            Details =
                "The answer has 'entities', 'populations', 'entityMappings', and 'populationMappings', each written as its definition is given. " +
                "Ask with expressions 'text' to read each expression as it is written. " + ExpressionNote,
        },

        Reads("semantic_functions", "/semantic/functions", "Lists the functions an expression can apply, each with what it does and whether it makes one of many.", Takes([])),

        Reads("semantic_entity_history", "/semantic/entities/{id}/history", "Reads what was done to an entity, the latest first, with who, when, and why, and its definition after each time.", Takes([Id("entity")], "id")),
        Reads("semantic_population_history", "/semantic/populations/{id}/history", "Reads what was done to a population, the latest first, with who, when, and why, and its definition after each time.", Takes([Id("population"), Expressions], "id")),
        Reads("semantic_entity_mapping_history", "/semantic/entities/{id}/mapping/history", "Reads what was done to the mapping of an entity, the latest first.", Takes([Id("entity")], "id")),
        Reads("semantic_population_mapping_history", "/semantic/populations/{id}/mapping/history", "Reads what was done to the mapping of a population, the latest first.", Takes([Id("population")], "id")),

        // Asking of the data

        Asks(
            "semantic_query_page",
            "/semantic/queries/pages",
            "Asks a query of the semantic layer and reads one page of its answer from the data, as the person asking may see it: " +
            "the members of a population with their fields, or its members counted and added up by segment.",
            Takes(
                [
                    ("query", Free(
                        "The query: an object with 'root', a node. A node has 'id', 'kind' ('members' for a row for each member, " +
                        "'aggregate' for a row for each combination of segment values), and 'source', which population it asks, written " +
                        "{\"universalOf\": \"entity ID\"} for every thing of an entity or {\"population\": \"population ID\"}. A members " +
                        "node has 'fields', each {\"id\", \"path\"} with the way to a field such as status or customer.country, or to " +
                        "what the population a population field leads to says of the members each row leads to, such as " +
                        "orders.order-count or orders.total-amount: one value for the row, a count of 0 where it leads to none, and " +
                        "nothing for what they come to there. A field that is worked out as such a way is asked for by its own ID. An " +
                        "aggregate node has 'segments', each {\"id\", \"segment\"}, and 'attributes', each {\"id\", \"attribute\"}. " +
                        "Either can say 'filter', a condition on one member written as an expression, such as " +
                        "and(equals(status, \"open\"), contains(customer.name, \"acme\")) or greater-than(orders.total-amount, 100), " +
                        "and 'sorts', each {\"output\", \"direction\"} with ascending or descending. How a query is written in " +
                        "full is said with report_describe.")),
                    ("node", Text("The ID of the node whose rows to read. Left out, the root.")),
                    ("total", new JsonObject
                    {
                        ["type"] = "boolean",
                        ["description"] = "True to also count the rows there are in all, whatever the page.",
                    }),
                    Limit, Offset,
                ],
                "query")) with
        {
            MaxLimit = MaxRows,
            Details =
                "The answer has 'columns', 'rows', each with its 'identity' and its 'values' by output, 'hasMore', and 'total' when it was " +
                "asked for. A column that holds a thing whose entity names a representation field says so, and each row then has " +
                "what stands for the thing under 'shown', beside its key under 'values'. To read the things of an entity, ask for a " +
                "members node over its universal population with the fields wanted.",
        },

        Asks(
            "semantic_members_page",
            "/semantic/members/pages",
            "Lists the members of a population, one page of them, without a query being written: a row for each member, with every " +
            "field of their entity that can be read from the data.",
            Takes(
                [
                    ("source", Free(
                        "The population whose members to list, written {\"universalOf\": \"entity ID\"} for every thing of an entity " +
                        "or {\"population\": \"population ID\"}.")),
                    ("filter", Text(
                        "A condition a member meets to be listed, written as an expression, such as equals(status, \"open\") or " +
                        "greater-than(orders.total-amount, 100). Left out, every member is listed.")),
                    ("sorts", ListOf(
                        Thing(
                            null,
                            [
                                ("output", Text("The ID of a field the list shows.")),
                                ("direction", OneOf("Which way. Left out, ascending.", ["ascending", "descending"])),
                            ],
                            "output"),
                        "What the rows are ordered by: the first, and among equals the next. Left out, the order of the key.")),
                    ("chosen", Free(
                        "The value of each segment the members listed are to have, by the ID of the segment, as a page that told the " +
                        "members apart by it gave the value. A segment that ranks, ranks among all the members of the population.")),
                    ("total", new JsonObject
                    {
                        ["type"] = "boolean",
                        ["description"] = "True to also count the members there are in all, whatever the page.",
                    }),
                    Limit, Offset,
                ],
                "source")) with
        {
            MaxLimit = MaxRows,
            Details =
                "The answer is a page as semantic_query_page gives one. Which fields are shown is not asked for: every field that " +
                "is read from a column or worked out by an expression is a column. Each column says 'key' when it tells a member " +
                "apart, the 'formula' that works it out when one does, and 'comparedBy', the path a condition on that column " +
                "compares. 'leftOut' names each field that could not be read, with why: such a field is left out so that the " +
                "rest is listed, and is never shown as nothing. Use this to look at the things of an entity or the members of a " +
                "population. To choose the fields, to count, or to add up, write a query for semantic_query_page.",
        },

        Reads(
            "semantic_population_values",
            "/semantic/populations/{id}/values",
            "Reads what a population says of its members from its mapping: its attributes, for all members or for those at given segment values.",
            Takes(
                [
                    Id("population"),
                    ("attributes", Texts("The IDs of the attribute fields to read. Left out, every one the mapping reads.")),
                    ("at", Texts("The segment values to narrow by, each written segment:value. A segment that is left out stands for all members.")),
                ],
                "id")) with
        {
            Details =
                "The answer is one object of attribute IDs and values. It is the one row the dataset holds for those segment values: " +
                "nothing is added up, so a combination the dataset does not hold has no answer.",
        },

        Reads(
            "semantic_segment_values",
            "/semantic/populations/{id}/segments/{segment}/values",
            "Reads a page of the values a segment of a population has in its dataset, in order.",
            Takes([Id("population"), ("segment", Text("The ID of the segment field.")), Limit, Offset], "id", "segment")) with
        {
            MaxLimit = MaxRows,
        },

        // Defining and mapping

        Changes("semantic_entity_save", "PUT", "/semantic/entities/{id}", "Registers an entity, or gives the entity of that ID another definition in place of the one it has.",
            Takes([Id("entity, which is also the id of the definition"), ("definition", EntityDefinition)], "id", "definition")),
        Changes("semantic_population_save", "PUT", "/semantic/populations/{id}", "Registers a population, or gives the population of that ID another definition in place of the one it has.",
            Takes([Id("population, which is also the id of the definition"), ("definition", PopulationDefinition)], "id", "definition")),
        Changes("semantic_entity_map", "PUT", "/semantic/entities/{id}/mapping", "Gives an entity its mapping, in place of the one it has: the dataset that holds one row for each thing, and the column of each field.",
            Takes([Id("entity"), ("definition", EntityMappingDefinition)], "id", "definition")),
        Changes("semantic_population_map", "PUT", "/semantic/populations/{id}/mapping", "Gives a population its mapping, in place of the one it has: a cubed dataset, with the column of each segment and attribute.",
            Takes([Id("population"), ("definition", PopulationMappingDefinition)], "id", "definition")),

        Changes("semantic_entity_remove", "DELETE", "/semantic/entities/{id}", "Removes an entity. It is refused while something names it or it has a mapping. Its history stays.", Takes([Id("entity")], "id")),
        Changes("semantic_population_remove", "DELETE", "/semantic/populations/{id}", "Removes a population. It is refused while something names it or it has a mapping. Its history stays.", Takes([Id("population")], "id")),
        Changes("semantic_entity_unmap", "DELETE", "/semantic/entities/{id}/mapping", "Removes the mapping of an entity, which can then no longer be read.", Takes([Id("entity")], "id")),
        Changes("semantic_population_unmap", "DELETE", "/semantic/populations/{id}/mapping", "Removes the mapping of a population, which can then no longer be read.", Takes([Id("population")], "id")),
    ];
}
