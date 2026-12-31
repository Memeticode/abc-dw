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
/// say what a population, an entity, and a mapping are, and how a definition is written.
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
        "The semantic layer: what the data means, said apart from where it is kept. A population is things of one kind " +
        "taken together, such as the sales orders, and one of them is an entity, with an identity of its own. A population " +
        "goes by two IDs: a plural one for all of them (sales_orders), which is its address and what a query asks, and a " +
        "singular one for one of them (sales_order). It has entity fields, which hold a value for each entity, lead to one " +
        "entity of a population, or lead to many: all that lead back by a relation field, or what an expression takes of " +
        "what another such field leads to. And it has population fields, said of all of them together: segments its entities can " +
        "be told apart by, subsets that hold some of them, such as the open sales orders, and attributes such as their " +
        "count. A subset is said once and is taken of whichever of them are asked: all, those of a row, or those an entity " +
        "leads to. A mapping says which table or view a population is read from. Through the mappings the data is asked in " +
        "these terms: the entities of a population, and what is said of all of them, counted and added up by segment.");

    private const string ExpressionNote =
        "An expression is written as a line of text. A field is its ID, with dots on the way to a field of something it " +
        "leads to: status, customer.country. A text stands between double quotes, and other values are written as they " +
        "are: \"open\", 42, 1234.5, true, 2026-03-01. A function of semantic_functions has what it is applied to in " +
        "brackets: equals(status, \"open\"), multiply(quantity, unit-price). What is made of many entities says which, " +
        "before a dot, with an operation of semantic_operations: members().count() and members().sum(amount) of the members " +
        "at hand, where a population says something of all of them, and orders.count() or orders.where(is-open).sum(amount) " +
        "of what a field leads to. There are no signs between values, since an ID may hold a hyphen. What is saved is a " +
        "tree of pieces, each an object with 'piece', which is taken in place of the line too.";

    private static (string, JsonObject) Expressions => ("expressions", OneOf(
        "How each expression is given: 'text' for the line it is written as, or 'tree' for the tree that is saved. Left out, the tree.",
        ["text", "tree"]));

    private static readonly string[] Kinds = Enum.GetNames<ValueKind>().Select(Camel).ToArray();
    private static readonly string[] Forms = Enum.GetNames<ValueForm>().Select(Camel).ToArray();

    private static string Camel(string name) =>
        name.All(char.IsUpper) ? name.ToLowerInvariant() : char.ToLowerInvariant(name[0]) + name[1..];

    // What the tools take, piece by piece.

    private static (string, JsonObject) Id(string of) => ("id", Text($"The plural ID of the {of}, as semantic_get gives it, such as sales_orders."));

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

    private static JsonObject PopulationDefinition => Thing(
        "The population, all of it: what is left out is taken away.",
        [
            ("singularId", Text(
                "The stable ID of one of them, such as sales_order: lower-case letters, digits, underscores, and hyphens, starting " +
                $"with a letter, at most {DefinitionRules.MaxIdLength} characters. Relation fields name it as their target. It " +
                "stays as it was given: a population that is there keeps its singular ID.")),
            ("pluralId", Text(
                "The stable ID of all of them, such as sales_orders, written by the same rule. It is the address of the population, " +
                "what a query asks, and what a field that leads to many names as its target. No other population has either ID.")),
            ("singularName", Text("What one of them is called where it is shown to people, such as Sales Order, when that is not the singular ID.")),
            ("pluralName", Text("What all of them are called where they are shown to people, such as Sales Orders, when that is not the plural ID.")),
            ("description", Text("What the population is, in a few sentences of plain text.")),
            ("keyFields", Texts("The IDs of the entity fields that together tell one entity from another: attribute fields that hold one value, or relation fields. At least one.")),
            ("representationField", Text(
                "The ID of the attribute field that stands for one entity where it is shown to people, such as the name of a " +
                "customer in place of its number. One plain value. Left out, nothing stands for one but its key.")),
            ("entityAttributeFields", ListOf(
                Thing(
                    null,
                    [
                        .. Named, Kind, FormsOf,
                        ("expression", Text(
                            "How the value is worked out for each one from its other fields and what they lead to, written as " +
                            "every expression is: multiply(quantity, unit-price), customer.country, or sales_orders.total-amount " +
                            "for what all sales orders say of themselves, over the sales orders each one leads to through its " +
                            "field sales_orders. Numbers are worked out with add, subtract, multiply, and divide, and a field of " +
                            "kind boolean with a comparison or with and, or, and not, as greater-than(discount-rate, 0). A query " +
                            "reads the field as what its expression comes to, wherever it is shown, compared, ordered by, added " +
                            "up, or named by another field's expression, so a field that is worked out is used as one read from a " +
                            "column is. Left out, the field is read from a mapping: a " +
                            "field has one source, so one that is worked out is not mapped too, and a key field is never worked out.")),
                    ],
                    "id",
                    "kind"),
                "What is known about each entity as a value.")),
            ("entityRelationFields", ListOf(
                Thing(
                    null,
                    [.. Named, ("target", Text("The singular ID of the population the field leads to one entity of, such as customer."))],
                    "id",
                    "target"),
                "What is known about each entity as one entity of a population, such as the customer of a sales order.")),
            ("entityPopulationFields", ListOf(
                Thing(
                    null,
                    [
                        .. Named,
                        ("target", Text("The plural ID of the population whose entities the field leads to, such as sales_orders.")),
                        ("relation", Text(
                            "The ID of the relation field of that population that leads back to this one: the field then leads " +
                            "to every entity that leads back. Give this or expression, not both.")),
                        ("expression", Expression(
                            "The entities the field leads to, worked out from another field of the entity that leads to many, in " +
                            "place of a relation: all or some of what that field leads to. Some of them are taken with where and " +
                            "a condition over the fields of one of them, as orders.where(equals(status, \"open\")) for the open " +
                            "orders of a customer or lines.where(greater-than(multiply(quantity, unit-price), 100)) for the large " +
                            "lines of an order, or with a subset of the population they are of, as orders.open-orders. A row " +
                            "opens into such a field as into any other. A field has no filter: which entities it leads to is " +
                            "said this way.")),
                    ],
                    "id",
                    "target"),
                "What is known about each entity as many entities of a population, such as the sales orders of a customer, or the " +
                "open ones among them: the other side of a relation field, which is all of them, or what an expression takes of " +
                "another such field.")),
            ("entityFieldOrder", Texts(
                "The IDs of the entity fields in the order they are shown in, across the three kinds: a relation field can stand " +
                "between two attribute fields. Only entity fields, each once. A field left out comes after those listed. Left " +
                "out altogether, attribute fields come first, then relation fields, then population fields.")),
            ("populationSegmentFields", ListOf(
                Thing(
                    null,
                    [
                        .. Named,
                        ("kind", OneOf("The kind of value a member has for the segment, when it is a plain value. Not json.", Kinds)),
                        ("target", Text("The singular ID of the population a member has one entity of, when it is no plain value. Give this or kind, not both.")),
                        ("expression", Expression(
                            "What a member has for the segment, from the entity fields: status, customer.country, a part " +
                            "of a date as year(ordered-on) or month(ordered-on), a number that is worked out, as " +
                            "multiply(quantity, unit-price), a condition, as greater-than(amount, 100), which tells the members " +
                            "apart by whether it holds, or the rank of the member among the members that are asked, as " +
                            "decile(amount), quartile(amount), or ntile(amount, 5). A rank is for a segment alone. Left out, " +
                            "nothing tells which value a member has, and a query cannot group by it.")),
                        ("values", Texts("The values the segment has, when they are known beforehand, each once.")),
                    ],
                    "id"),
                "What each entity has that all of them can be told apart by.")),
            ("populationSubsetFields", ListOf(
                Thing(
                    null,
                    [
                        .. Named,
                        ("target", Text("The plural ID of the population whose entities the subset holds, which is the population that declares it.")),
                        ("expression", Expression(
                            "Which of the members at hand the subset holds: it starts from members(), which stands for them, and " +
                            "takes those a condition about one of them holds for, as members().where(is-open) or " +
                            "members().where(greater-than(amount, 100)), or some of another subset, as " +
                            "members().open-orders.where(is-overdue). It is taken of whichever members are asked, so it never " +
                            "brings back one that was left out before it.")),
                    ],
                    "id",
                    "target",
                    "expression"),
                "Some of the entities, each said once under an ID that no segment or attribute of the population has, such as the " +
                "open orders among the sales orders. Keep the ones a population has when changing it: what a definition leaves " +
                "out, the population has no longer. What the population says of all its members is asked of a subset by " +
                "writing it after the subset: members().open-orders.total-amount, or orders.open-orders.total-amount for the " +
                "orders a field leads to.")),
            ("populationAttributeFields", ListOf(
                Thing(
                    null,
                    [
                        .. Named, Kind, FormsOf,
                        ("expression", Expression(
                            "How the value is worked out for all the members together, such as the sum of an amount. It " +
                            "says which members it is made of: members() stands for whichever are asked, so their count is " +
                            "members().count(), and a sum, average, minimum, or maximum is of something each member has, as " +
                            "members().sum(amount), which can be a number that is worked out, as " +
                            "members().sum(multiply(quantity, unit-price)), or a field worked out as the way to what is said " +
                            "of the entities it leads to: members().sum(spend), where the spend of a customer is " +
                            "sales_orders.total-amount. Some of the members are taken first with where or with a subset: " +
                            "members().where(is-open).count(), members().open-orders.total-amount. It can also calculate " +
                            "with several of those, with stated values, and with other attributes of the same population by " +
                            "their bare IDs, or compare them: " +
                            "subtract(members().sum(gross-amount), members().sum(discount-amount)), " +
                            "divide(total-amount, order-count), greater-than(order-count, 100). A field of the entity stands " +
                            "only between the brackets of an operation: what each member has is made one of first. " +
                            "It is worked out over whichever members are asked: all of them, those of a row, or those a " +
                            "filter lets in, every piece of it over the same ones. Left out, nothing says how it is worked " +
                            "out, and a query cannot read it.")),
                    ],
                    "id",
                    "kind"),
                "What is known about all the entities together, as a value.")),
            ("populationFieldOrder", Texts(
                "The IDs of the population fields in the order they are shown in, across segments, subsets, and attributes, each " +
                "once. A field left out comes after those listed.")),
        ],
        "singularId",
        "pluralId",
        "keyFields");

    private static JsonObject FieldColumns(string what) => ListOf(
        Thing(null, [("field", Text($"The ID of the {what}.")), ("column", Column)], "field", "column"), $"Each {what} with its column.");

    private static JsonObject PopulationMappingDefinition => Thing(
        "The mapping of the population.",
        [
            ("population", Text("The plural ID of the population.")),
            ("core", Thing(
                "The dataset that holds one row for each entity.",
                [
                    ("dataset", Dataset),
                    ("fields", FieldColumns("field: an attribute field that holds one value, or a relation field, whose column holds the key of the entity it leads to. Every key field is among them")),
                ],
                "dataset",
                "fields")),
        ],
        "population",
        "core");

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
            "Reads everything the semantic layer holds: its populations, and the mapping of each that has one.",
            Takes([Expressions])) with
        {
            Details =
                "The answer has 'populations' and 'populationMappings', each written as its definition is given. " +
                "Ask with expressions 'text' to read each expression as it is written. " + ExpressionNote,
        },

        Reads("semantic_functions", "/semantic/functions", "Lists the functions an expression can apply, each with what it does and whether it makes one of many.", Takes([])),
        Reads("semantic_operations", "/semantic/operations", "Lists what an expression can do with many entities, written after them with a dot, as in members().count() or orders.where(is-open): each with how it is written and what it does.", Takes([])),

        Reads("semantic_population_history", "/semantic/populations/{id}/history", "Reads what was done to a population, the latest first, with who, when, and why, and its definition after each time.", Takes([Id("population"), Expressions], "id")),
        Reads("semantic_population_mapping_history", "/semantic/populations/{id}/mapping/history", "Reads what was done to the mapping of a population, the latest first.", Takes([Id("population")], "id")),

        // Asking of the data

        Asks(
            "semantic_query_page",
            "/semantic/queries/pages",
            "Asks a query of the semantic layer and reads one page of its answer from the data, as the person asking may see it: " +
            "the entities of a population with their fields, or counted and added up by segment.",
            Takes(
                [
                    ("query", Free(
                        "The query: an object with 'root', a node. A node has 'id', 'kind' ('members' for a row for each member, " +
                        "'aggregate' for a row for each combination of segment values), and 'source', the population it asks, " +
                        "written {\"population\": \"plural ID\"}, such as {\"population\": \"sales_orders\"}. A members " +
                        "node has 'fields', each {\"id\", \"path\"} with the way to a field such as status or customer.country, or, " +
                        "through a field that leads to many entities, to what their population says of all of them, over the ones each " +
                        "row leads to, such as sales_orders.order-count or sales_orders.total-amount: one value for the row, a count of 0 where " +
                        "it leads to none, and nothing for what they come to there. A field that is worked out as such a way is asked for by its own ID. An " +
                        "aggregate node has 'segments', each {\"id\", \"segment\"}, 'attributes', each {\"id\", \"attribute\"}, and " +
                        "'subsets', each {\"id\", \"subset\"}, which count how many of the members of a row a subset of the population holds. " +
                        "Either can say 'filter', a condition on one member written as an expression, such as " +
                        "and(equals(status, \"open\"), contains(customer.name, \"acme\")) or greater-than(sales_orders.total-amount, 100), " +
                        "which is how some of the entities of a population are asked for, and 'sorts', each {\"output\", \"direction\"} " +
                        "with ascending or descending. How a query is written in full is said with report_describe.")),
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
                "asked for. A column that holds an entity whose population names a representation field says so, and each row then " +
                "has what stands for the entity under 'shown', beside its key under 'values'. To read the entities of a population, " +
                "ask for a members node over the population with the fields wanted.",
        },

        Asks(
            "semantic_members_page",
            "/semantic/members/pages",
            "Lists the entities of a population, one page of them, without a query being written: a row for each, with every " +
            "entity field that can be read from the data.",
            Takes(
                [
                    ("source", Free(
                        "The population whose entities to list, written {\"population\": \"plural ID\"}, such as {\"population\": \"sales_orders\"}.")),
                    ("filter", Text(
                        "A condition an entity meets to be listed, written as an expression, such as equals(status, \"open\") or " +
                        "greater-than(sales_orders.total-amount, 100). Left out, every one is listed.")),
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
                        "members apart by it gave the value. A segment that ranks, ranks among all the entities of the population.")),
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
                "rest is listed, and is never shown as nothing. Use this to look at the entities of a population. To choose the " +
                "fields, to count, or to add up, write a query for semantic_query_page.",
        },

        // Defining and mapping

        Changes("semantic_population_save", "PUT", "/semantic/populations/{id}", "Registers a population, or gives the population of that plural ID another definition in place of the one it has.",
            Takes([Id("population, which is also the pluralId of the definition"), ("definition", PopulationDefinition)], "id", "definition")),
        Changes("semantic_population_map", "PUT", "/semantic/populations/{id}/mapping", "Gives a population its mapping, in place of the one it has: the dataset that holds one row for each entity, and the column of each field.",
            Takes([Id("population"), ("definition", PopulationMappingDefinition)], "id", "definition")),

        Changes("semantic_population_remove", "DELETE", "/semantic/populations/{id}", "Removes a population. It is refused while something names it or it has a mapping. Its history stays.", Takes([Id("population")], "id")),
        Changes("semantic_population_unmap", "DELETE", "/semantic/populations/{id}/mapping", "Removes the mapping of a population, which can then no longer be read.", Takes([Id("population")], "id")),
    ];
}
