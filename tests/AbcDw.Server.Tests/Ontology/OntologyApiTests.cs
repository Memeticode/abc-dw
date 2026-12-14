using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace AbcDw.Server.Tests;

/// <summary>
/// The business ontology through the API: registering, reading, changing, and removing its
/// objects, their revisions, listing and finding them, the graph, the knowledge domains, and
/// the tags.
/// </summary>
/// <remarks>
/// A database has one ontology, whose IDs are given once and whose changes are counted. So
/// each test here has an API over a database of its own.
/// </remarks>
public sealed class OntologyApiTests(ApiFixture api) : ApiTests(api)
{
    private const string NoUser = "test_user_no_auth";

    private const string Objects = "/api/ontology/objects";

    private const string Domains = "/api/ontology/domains";

    private async Task<TestApi> StartAsync()
    {
        var own = await Api.StartApiAsync(await Api.CreateDatabaseAsync());
        await new AbcDwDatabase(own.Sql).SetUpAsync();
        return own;
    }

    private static object Population(
        string id,
        string? name = null,
        string[]? subsetOf = null,
        string? membership = null,
        string[]? domains = null,
        string[]? tags = null,
        string? documentation = null,
        string? comment = null,
        int? fromRevision = null,
        string? singularName = null) => new
        {
            kind = "Population",
            id,
            name = name ?? id,
            singularName = singularName ?? id,
            subsetOf,
            membership,
            domains,
            tags,
            documentation,
            comment,
            fromRevision,
        };

    private static object Relation(string source, string predicate, string target, string[]? domains = null, string[]? tags = null) =>
        new { kind = "Relation", id = $"{source}--{predicate}--{target}", name = predicate, domains, tags };

    private static object Rule(string id, string subject, string statement = "It must hold.", string[]? references = null) =>
        new { kind = "Rule", id, name = id, subject, statement, references };

    private static async Task<JsonNode> RegisterAsync(TestApi own, params object[] objects)
    {
        JsonNode? last = null;
        foreach (var each in objects)
        {
            last = await ReadAsync(await own.Client.PostAsJsonAsync(Objects, each), HttpStatusCode.Created);
        }

        return last!;
    }

    private static async Task<JsonNode> GetAsync(TestApi own, string path) =>
        await ReadAsync(await own.Client.GetAsync(path), HttpStatusCode.OK);

    private static string? Text(JsonNode? node) => node?.GetValue<string>();

    private static string?[] Texts(JsonNode? array) => array!.AsArray().Select(Text).ToArray();

    private static string?[] Each(JsonNode? array, string property) => array!.AsArray().Select(item => Text(item![property])).ToArray();

    private static async Task<string> DetailAsync(HttpResponseMessage response, HttpStatusCode expected) =>
        Text((await ReadAsync(response, expected))["detail"])!;

    /// <summary>
    /// Customers, who are parties, and key accounts, who are customers. Customers place
    /// orders. One rule is about customers and refers to orders, and one is about placing an
    /// order and refers to customers.
    /// </summary>
    private static async Task RegisterSalesAsync(TestApi own) => await RegisterAsync(
        own,
        Population("party", "Parties", singularName: "Party"),
        Population("customer", "Customers", subsetOf: ["party"], membership: "Exact", singularName: "Customer"),
        Population("key-account", "Key Accounts", subsetOf: ["customer"], singularName: "Key Account"),
        Population("order", "Orders", singularName: "Order"),
        Relation("customer", "places", "order"),
        Rule("customer-has-ordered", "customer", "A customer has placed an order.", references: ["order"]),
        Rule("order-has-customer", "customer--places--order", "An order has a customer.", references: ["customer"]));

    // Registering and reading

    [Fact]
    public async Task AnOntologyStartsWithNothingAndSaysWhatItHolds()
    {
        await using var own = await StartAsync();

        var empty = await GetAsync(own, "/api/ontology");
        await ReadAsync(await own.Client.PostAsJsonAsync(Domains, new { id = "sales", name = "Sales" }), HttpStatusCode.Created);
        await RegisterAsync(own, Population("customer", domains: ["sales"], tags: ["core", "b2b"]), Population("order", tags: ["core"]));
        await RegisterAsync(own, Relation("customer", "places", "order"), Rule("order-has-customer", "customer--places--order"));
        var filled = await GetAsync(own, "/api/ontology");

        Assert.Equal(0, empty["changeNumber"]!.GetValue<long>());
        Assert.Equal(0, empty["populations"]!.GetValue<int>());
        Assert.Equal(5, filled["changeNumber"]!.GetValue<long>());
        Assert.Equal(2, filled["populations"]!.GetValue<int>());
        Assert.Equal(1, filled["relations"]!.GetValue<int>());
        Assert.Equal(1, filled["rules"]!.GetValue<int>());
        Assert.Equal(1, filled["domains"]!.GetValue<int>());
        Assert.Equal(2, filled["tags"]!.GetValue<int>());
    }

    [Fact]
    public async Task APopulationIsRegisteredAndReadBackAsItIsRegistered()
    {
        await using var own = await StartAsync();
        await ReadAsync(await own.Client.PostAsJsonAsync(Domains, new { id = "sales", name = "Sales" }), HttpStatusCode.Created);
        await RegisterAsync(own, Population("party", "Parties", singularName: "Party"));

        var response = await own.Client.PostAsJsonAsync(Objects, new
        {
            kind = "population",
            id = "customer",
            name = " Customers ",
            singularName = " Customer ",
            documentation = "Who buys.\r\n",
            subsetOf = new[] { "party" },
            membership = "Exact",
            domains = new[] { "sales" },
            tags = new[] { "core", "b2b" },
            comment = "Agreed with sales",
        });
        var created = await ReadAsync(response, HttpStatusCode.Created);
        var read = await GetAsync(own, $"{Objects}/customer");

        Assert.Equal("/api/ontology/objects/customer", response.Headers.Location?.OriginalString);
        var definition = created["definition"]!;
        Assert.Equal("customer", Text(definition["id"]));
        Assert.Equal("Population", Text(definition["kind"]));
        Assert.Equal("Customers", Text(definition["name"]));
        Assert.Equal("Customer", Text(definition["singularName"]));
        Assert.Equal("Who buys.", Text(definition["documentation"]));
        Assert.Equal(["party"], Texts(definition["subsetOf"]));
        Assert.Equal("Exact", Text(definition["membership"]));
        Assert.Equal(["sales"], Texts(definition["domains"]));
        Assert.Equal(["b2b", "core"], Texts(definition["tags"]));

        // What its kind does not say is left out.
        Assert.Null(definition["source"]);
        Assert.Null(definition["subject"]);
        Assert.Null(definition["statement"]);
        Assert.Null(definition["references"]);

        Assert.Equal(1, created["revision"]!.GetValue<int>());
        Assert.Equal(NoUser, Text(created["createdBy"]));
        Assert.Equal(NoUser, Text(created["changedBy"]));
        Assert.Null(created["removedAt"]);
        Assert.Equal(["party"], Texts(created["links"]!["ancestors"]));
        Assert.Empty(created["links"]!["children"]!.AsArray());
        Assert.Equal(
            ["It is declared exact with one parent and no rule, so it has exactly the members of 'party'."], Texts(created["notes"]));
        var party = Assert.Single(created["related"]!.AsArray());
        Assert.Equal("party", Text(party!["id"]));
        Assert.Equal("Population", Text(party["kind"]));
        Assert.Equal("Parties", Text(party["name"]));
        Assert.False(party["isRemoved"]!.GetValue<bool>());
        Assert.Equal(created.ToJsonString(), read.ToJsonString());
    }

    [Fact]
    public async Task AnObjectIsReadWithWhatOtherObjectsSayOfIt()
    {
        await using var own = await StartAsync();
        await RegisterSalesAsync(own);

        var customer = await GetAsync(own, $"{Objects}/customer");
        var relation = await GetAsync(own, $"{Objects}/customer--places--order");
        var rule = await GetAsync(own, $"{Objects}/order-has-customer");

        var links = customer["links"]!;
        Assert.Equal(["key-account"], Texts(links["children"]));
        Assert.Equal(["party"], Texts(links["ancestors"]));
        Assert.Equal(["key-account"], Texts(links["descendants"]));
        Assert.Equal(["customer--places--order"], Texts(links["outgoingRelations"]));
        Assert.Empty(links["incomingRelations"]!.AsArray());
        Assert.Equal(["customer-has-ordered"], Texts(links["rules"]));
        Assert.Equal(["order-has-customer"], Texts(links["referrers"]));

        // It has a rule now, so it has something to be exact about.
        Assert.Empty(customer["notes"]!.AsArray());
        Assert.Equal(
            ["customer--places--order", "customer-has-ordered", "key-account", "order-has-customer", "party"],
            Each(customer["related"], "id"));
        Assert.Equal(["Relation", "Rule", "Population", "Rule", "Population"], Each(customer["related"], "kind"));
        Assert.Equal(["places", "customer-has-ordered", "Key Accounts", "order-has-customer", "Parties"], Each(customer["related"], "name"));
        Assert.Equal(
            [null, "A customer has placed an order.", null, "An order has a customer.", null], Each(customer["related"], "statement"));

        // What a relation runs between is read from its ID.
        Assert.Equal("Relation", Text(relation["definition"]!["kind"]));
        Assert.Equal("customer", Text(relation["definition"]!["source"]));
        Assert.Equal("places", Text(relation["definition"]!["predicate"]));
        Assert.Equal("order", Text(relation["definition"]!["target"]));
        Assert.Null(relation["definition"]!["subsetOf"]);
        Assert.Null(relation["definition"]!["singularName"]);
        Assert.Equal("Customer", Text(customer["definition"]!["singularName"]));
        Assert.Equal(["order-has-customer"], Texts(relation["links"]!["rules"]));
        Assert.Empty(relation["links"]!["children"]!.AsArray());
        Assert.Equal(["customer", "order", "order-has-customer"], Each(relation["related"], "id"));

        // What a rule is about tells which kind of rule it is.
        Assert.Equal("customer--places--order", Text(rule["definition"]!["subject"]));
        Assert.Equal("RelationConstraint", Text(rule["definition"]!["ruleKind"]));
        Assert.Equal("An order has a customer.", Text(rule["definition"]!["statement"]));
        Assert.Equal(["customer"], Texts(rule["definition"]!["references"]));
        Assert.Equal(["customer", "customer--places--order"], Each(rule["related"], "id"));
        Assert.Equal(
            "Membership", Text((await GetAsync(own, $"{Objects}/customer-has-ordered"))["definition"]!["ruleKind"]));
    }

    [Fact]
    public async Task ARequestSaysWhatItsKindOfObjectCanSayAndNothingElse()
    {
        await using var own = await StartAsync();
        await RegisterAsync(own, Population("customer"), Population("order"));

        Assert.Equal(
            "The request does not say which kind of object to register. Its kind is Population, Relation, or Rule.",
            await DetailAsync(await own.Client.PostAsJsonAsync(Objects, new { id = "party", name = "Party" }), HttpStatusCode.BadRequest));
        Assert.Equal(
            "'subject' is said of a rule, not of a population.",
            await DetailAsync(
                await own.Client.PostAsJsonAsync(Objects, new { kind = "Population", id = "party", name = "Party", subject = "customer" }),
                HttpStatusCode.BadRequest));
        Assert.Equal(
            "'singularName' is said of a population, not of a rule.",
            await DetailAsync(
                await own.Client.PostAsJsonAsync(
                    Objects, new { kind = "Rule", id = "a-rule", name = "A rule", subject = "customer", statement = "S.", singularName = "A rule" }),
                HttpStatusCode.BadRequest));
        Assert.Equal(
            "Population 'party' needs a singular name, which says what one of its members is called.",
            await DetailAsync(
                await own.Client.PostAsJsonAsync(Objects, new { kind = "Population", id = "party", name = "Parties" }), HttpStatusCode.BadRequest));
        Assert.Equal(
            "Population 'customer' needs a singular name, which says what one of its members is called.",
            await DetailAsync(await own.Client.PutAsJsonAsync($"{Objects}/customer", new { name = "Customers" }), HttpStatusCode.BadRequest));
        Assert.Equal(
            "'subsetOf' is said of a population, not of a relation.",
            await DetailAsync(
                await own.Client.PostAsJsonAsync(
                    Objects, new { kind = "Relation", id = "customer--places--order", name = "places", subsetOf = new[] { "customer" } }),
                HttpStatusCode.BadRequest));
        Assert.Equal(
            "'membership' is said of a population, not of a rule.",
            await DetailAsync(
                await own.Client.PostAsJsonAsync(
                    Objects, new { kind = "Rule", id = "a-rule", name = "A rule", subject = "customer", statement = "S.", membership = "Exact" }),
                HttpStatusCode.BadRequest));
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Objects, Population("Sales_Order")), HttpStatusCode.BadRequest, "cannot be the ID of a population");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Objects, new { kind = "Relation", id = "places", name = "places" }),
            HttpStatusCode.BadRequest,
            "cannot be the ID of a relation");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Objects, new { kind = "Entity", id = "party", name = "Party" }), HttpStatusCode.BadRequest);
        await AssertProblemAsync(await own.Client.GetAsync($"{Objects}/No%20Id"), HttpStatusCode.BadRequest, "is not written as the ID");
        await AssertProblemAsync(await own.Client.GetAsync($"{Objects}/party"), HttpStatusCode.NotFound, "The ontology has no object 'party'.");
        Assert.Equal(2, (await GetAsync(own, Objects))["totalCount"]!.GetValue<int>());
    }

    [Fact]
    public async Task WhatTheOntologyAsItIsRefusesIsAnswered409WithTheReason()
    {
        await using var own = await StartAsync();
        await RegisterSalesAsync(own);

        Assert.Equal(
            "Population 'customer' is already registered.",
            await DetailAsync(await own.Client.PostAsJsonAsync(Objects, Population("customer")), HttpStatusCode.Conflict));
        Assert.Equal(
            "Population 'supplier' cannot be a subset of 'vendor': the ontology has no such population.",
            await DetailAsync(await own.Client.PostAsJsonAsync(Objects, Population("supplier", subsetOf: ["vendor"])), HttpStatusCode.Conflict));
        Assert.Equal(
            "Population 'party' cannot be a subset of what it lists, because populations would then be subsets of each other in a " +
            "circle: 'party' is a subset of 'key-account', which is a subset of 'customer', which is a subset of 'party'.",
            await DetailAsync(
                await own.Client.PutAsJsonAsync($"{Objects}/party", Population("party", "Parties", subsetOf: ["key-account"])),
                HttpStatusCode.Conflict));
        Assert.Equal(
            "Population 'customer' cannot be removed because relation 'customer--places--order' runs from it, rule " +
            "'customer-has-ordered' is about it, population 'key-account' is a subset of it, rule 'order-has-customer' refers to it. " +
            "Those have to be removed or changed first.",
            await DetailAsync(await own.Client.DeleteAsync($"{Objects}/customer"), HttpStatusCode.Conflict));
        Assert.Equal(7, (await GetAsync(own, "/api/ontology"))["changeNumber"]!.GetValue<long>());
    }

    // Changing

    [Fact]
    public async Task AChangeIsTheNextRevisionOfAnObjectAndSaysWhichRevisionItWasMadeFrom()
    {
        await using var own = await StartAsync();
        await RegisterSalesAsync(own);

        var changed = await ReadAsync(
            await own.Client.PutAsJsonAsync(
                $"{Objects}/customer",
                new
                {
                    name = "Clients",
                    singularName = "Client",
                    subsetOf = new[] { "party" },
                    membership = "Constrained",
                    tags = new[] { "core" },
                    fromRevision = 1,
                }),
            HttpStatusCode.OK);
        var stale = await own.Client.PutAsJsonAsync(
            $"{Objects}/customer", new { name = "Buyers", singularName = "Buyer", subsetOf = new[] { "party" }, fromRevision = 1 });
        var same = await ReadAsync(
            await own.Client.PutAsJsonAsync(
                $"{Objects}/customer",
                new { name = "Clients", singularName = "Client", subsetOf = new[] { "party" }, tags = new[] { "core" }, fromRevision = 2 }),
            HttpStatusCode.OK);

        Assert.Equal("Clients", Text(changed["definition"]!["name"]));
        Assert.Equal("Client", Text(changed["definition"]!["singularName"]));
        Assert.Equal("Constrained", Text(changed["definition"]!["membership"]));
        Assert.Equal(["core"], Texts(changed["definition"]!["tags"]));
        Assert.Equal(2, changed["revision"]!.GetValue<int>());
        Assert.Equal(
            $"Population 'customer' was changed since revision 1: it is at revision 2 now, last changed by {NoUser}. Read it again " +
            "and make the change to what it says now.",
            await DetailAsync(stale, HttpStatusCode.Conflict));

        // Saved as it is, it stays at its revision.
        Assert.Equal(2, same["revision"]!.GetValue<int>());
        Assert.Equal(Text(changed["changedAt"]), Text(same["changedAt"]));
    }

    [Fact]
    public async Task AnObjectKeepsItsIdItsKindAndWhatARuleIsAbout()
    {
        await using var own = await StartAsync();
        await RegisterSalesAsync(own);

        Assert.Equal(
            "The request is for 'customer' and says it is of 'client'. The ID of an object cannot be changed.",
            await DetailAsync(
                await own.Client.PutAsJsonAsync($"{Objects}/customer", new { id = "client", name = "Client" }), HttpStatusCode.BadRequest));
        Assert.Equal(
            "'customer' is a population and cannot be changed into a rule. An ID names one object for good.",
            await DetailAsync(
                await own.Client.PutAsJsonAsync(
                    $"{Objects}/customer", new { kind = "Rule", name = "Customer", subject = "party", statement = "S." }),
                HttpStatusCode.Conflict));
        Assert.Equal(
            "Rule 'customer-has-ordered' is about 'customer', and what a rule is about cannot be changed. Remove the rule and " +
            "register another about 'party'.",
            await DetailAsync(
                await own.Client.PutAsJsonAsync(
                    $"{Objects}/customer-has-ordered", new { name = "customer-has-ordered", subject = "party", statement = "S." }),
                HttpStatusCode.Conflict));
        await AssertProblemAsync(
            await own.Client.PutAsJsonAsync($"{Objects}/supplier", new { name = "Supplier" }), HttpStatusCode.NotFound, "no object 'supplier'");

        // A relation is changed in what it is called and filed under, which is all it says beside its ID.
        var relation = await ReadAsync(
            await own.Client.PutAsJsonAsync($"{Objects}/customer--places--order", new { name = "Places", tags = new[] { "core" } }),
            HttpStatusCode.OK);
        Assert.Equal("Places", Text(relation["definition"]!["name"]));
        Assert.Equal("customer", Text(relation["definition"]!["source"]));
        Assert.Equal(2, relation["revision"]!.GetValue<int>());
    }

    // Removing

    [Fact]
    public async Task AnObjectIsRemovedOnceNothingNamesItAndKeepsItsRecord()
    {
        await using var own = await StartAsync();
        await RegisterSalesAsync(own);

        var removal = await own.Client.DeleteAsync($"{Objects}/key-account?comment=No%20longer%20used&fromRevision=1");
        var removed = await GetAsync(own, $"{Objects}/key-account");
        var again = await own.Client.DeleteAsync($"{Objects}/key-account");
        var customer = await GetAsync(own, $"{Objects}/customer");

        Assert.Equal(HttpStatusCode.NoContent, removal.StatusCode);
        Assert.NotNull(removed["removedAt"]);
        Assert.Equal(NoUser, Text(removed["removedBy"]));
        Assert.Equal(2, removed["revision"]!.GetValue<int>());

        // It is read with what it said when it went, and nothing says anything of it.
        Assert.Equal(["customer"], Texts(removed["definition"]!["subsetOf"]));
        Assert.Null(removed["links"]);
        Assert.Equal(
            "Population 'key-account' was removed. Register it again to bring it back.",
            await DetailAsync(again, HttpStatusCode.Conflict));
        Assert.Empty(customer["links"]!["children"]!.AsArray());
        await AssertProblemAsync(await own.Client.DeleteAsync($"{Objects}/supplier"), HttpStatusCode.NotFound, "no object 'supplier'");

        var listed = await GetAsync(own, Objects);
        var withRemoved = await GetAsync(own, $"{Objects}?removed=true");
        Assert.DoesNotContain("key-account", Each(listed["items"], "id"));
        Assert.Contains("key-account", Each(withRemoved["items"], "id"));
        Assert.Equal(6, listed["totalCount"]!.GetValue<int>());
        Assert.Equal(7, withRemoved["totalCount"]!.GetValue<int>());

        // Registered again, it is the same object at its next revision.
        var back = await RegisterAsync(own, Population("key-account", "Key Accounts", singularName: "Key Account"));
        Assert.Equal(3, back["revision"]!.GetValue<int>());
        Assert.Null(back["removedAt"]);
    }

    // Revisions

    [Fact]
    public async Task TheRevisionsOfAnObjectHoldTheWholeDefinitionEachTime()
    {
        await using var own = await StartAsync();
        await RegisterAsync(
            own, Population("party", "Parties", singularName: "Party"), Population("prospect", "Prospects", singularName: "Prospect"));
        await RegisterAsync(
            own,
            Population("customer", "Customers", subsetOf: ["party", "prospect"], comment: "Agreed with sales", singularName: "Customer"));
        await ReadAsync(
            await own.Client.PutAsJsonAsync(
                $"{Objects}/customer", new { name = "Clients", singularName = "Client", subsetOf = new[] { "party" }, comment = "Renamed" }),
            HttpStatusCode.OK);
        await own.Client.DeleteAsync($"{Objects}/prospect");
        await own.Client.DeleteAsync($"{Objects}/customer?comment=Merged%20into%20party");

        var answer = await GetAsync(own, $"{Objects}/customer/revisions");

        var revisions = answer["revisions"]!.AsArray();
        Assert.Equal([3, 2, 1], revisions.Select(revision => revision!["revision"]!.GetValue<int>()));
        Assert.Equal(["Removed", "Changed", "Registered"], Each(revisions, "kind"));
        Assert.Equal(["Merged into party", "Renamed", "Agreed with sales"], Each(revisions, "comment"));
        Assert.All(revisions, revision => Assert.Equal(NoUser, Text(revision!["changedBy"])));
        Assert.Equal([6L, 4L, 3L], revisions.Select(revision => revision!["changeNumber"]!.GetValue<long>()));
        Assert.Equal(["Clients", "Clients", "Customers"], revisions.Select(revision => Text(revision!["definition"]!["name"])));
        Assert.Equal(["Client", "Client", "Customer"], revisions.Select(revision => Text(revision!["definition"]!["singularName"])));
        Assert.Equal(["party", "prospect"], Texts(revisions[2]!["definition"]!["subsetOf"]));
        Assert.Equal(["party"], Texts(revisions[0]!["definition"]!["subsetOf"]));

        // The same definition as text that is written the same way every time, to set two entries against each other.
        var document = Text(revisions[2]!["document"])!;
        Assert.StartsWith(
            "{\n  \"kind\": \"population\",\n  \"id\": \"customer\",\n  \"name\": \"Customers\",\n  \"singularName\": \"Customer\",",
            document);
        Assert.Equal(Text(revisions[0]!["document"]), Text(revisions[1]!["document"]));

        // What an old entry names is still told, also when it was removed since.
        Assert.Equal(["party", "prospect"], Each(answer["related"], "id"));
        Assert.Equal(["Parties", "Prospects"], Each(answer["related"], "name"));
        Assert.Equal([false, true], answer["related"]!.AsArray().Select(related => related!["isRemoved"]!.GetValue<bool>()));
        await AssertProblemAsync(await own.Client.GetAsync($"{Objects}/supplier/revisions"), HttpStatusCode.NotFound, "no object 'supplier'");
    }

    // The rules of an object are no part of its definition, so what was done to them is asked for apart.
    [Fact]
    public async Task WhatWasDoneToTheRulesAboutAnObjectIsReadWithTheRulesThatWereRemovedSince()
    {
        await using var own = await StartAsync();
        await RegisterSalesAsync(own);
        await RegisterAsync(own, Rule("customer-is-named", "customer", "A customer has a name."));
        await ReadAsync(
            await own.Client.PutAsJsonAsync(
                $"{Objects}/customer-has-ordered",
                new
                {
                    name = "Has ordered",
                    subject = "customer",
                    statement = "A customer has placed at least one order.",
                    references = new[] { "order" },
                    comment = "Made plainer",
                }),
            HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.NoContent, (await own.Client.DeleteAsync($"{Objects}/customer-is-named?comment=Not%20needed")).StatusCode);

        var answer = await GetAsync(own, $"{Objects}/customer/rule-revisions");

        var revisions = answer["revisions"]!.AsArray();
        Assert.Equal(
            ["customer-is-named", "customer-has-ordered", "customer-is-named", "customer-has-ordered"],
            revisions.Select(revision => Text(revision!["definition"]!["id"])));
        Assert.Equal(["Removed", "Changed", "Registered", "Registered"], Each(revisions, "kind"));
        Assert.Equal([2, 2, 1, 1], revisions.Select(revision => revision!["revision"]!.GetValue<int>()));
        Assert.Equal(["Not needed", "Made plainer", null, null], Each(revisions, "comment"));
        Assert.Equal(
            ["A customer has a name.", "A customer has placed at least one order.", "A customer has a name.", "A customer has placed an order."],
            revisions.Select(revision => Text(revision!["definition"]!["statement"])));
        Assert.All(revisions, revision => Assert.Equal("customer", Text(revision!["definition"]!["subject"])));

        // The rules are named with what they are called now, and one that was removed says so.
        Assert.Equal(["customer", "customer-has-ordered", "customer-is-named", "order"], Each(answer["related"], "id"));
        Assert.Equal(["Customers", "Has ordered", "customer-is-named", "Orders"], Each(answer["related"], "name"));
        Assert.Equal(
            [false, false, true, false], answer["related"]!.AsArray().Select(related => related!["isRemoved"]!.GetValue<bool>()));

        // The rules about a relation are read the same way, an object without rules has none, and its own revisions say nothing of them.
        var ofPlacing = await GetAsync(own, $"{Objects}/customer--places--order/rule-revisions");
        Assert.Equal(["order-has-customer"], ofPlacing["revisions"]!.AsArray().Select(revision => Text(revision!["definition"]!["id"])));
        Assert.Empty((await GetAsync(own, $"{Objects}/order/rule-revisions"))["revisions"]!.AsArray());
        Assert.Single((await GetAsync(own, $"{Objects}/customer/revisions"))["revisions"]!.AsArray());
        await AssertProblemAsync(
            await own.Client.GetAsync($"{Objects}/supplier/rule-revisions"), HttpStatusCode.NotFound, "no object 'supplier'");
    }

    // Listing and finding

    [Fact]
    public async Task TheObjectsAreListedAndNarrowedToAKindADomainAndATag()
    {
        await using var own = await StartAsync();
        await ReadAsync(
            await own.Client.PostAsJsonAsync(Domains, new { id = "sales", name = "Sales and Customer Management" }), HttpStatusCode.Created);
        await RegisterAsync(
            own,
            Population(
                "customer",
                "Customers",
                domains: ["sales"],
                tags: ["core"],
                documentation: "A party that has placed an order.",
                singularName: "Customer"),
            Population("order", "Orders", tags: ["document"], singularName: "Order"),
            Relation("customer", "places", "order"),
            Rule("order-has-customer", "customer--places--order", "Every order must be associated with a customer."));

        var all = await GetAsync(own, Objects);
        var items = all["items"]!.AsArray();

        Assert.Equal(4, all["totalCount"]!.GetValue<int>());
        Assert.Equal(["customer", "customer--places--order", "order", "order-has-customer"], Each(items, "id"));
        Assert.Equal(["Population", "Relation", "Population", "Rule"], Each(items, "kind"));
        Assert.All(items, item => Assert.Null(item!["match"]));
        Assert.Equal(["sales"], Texts(items[0]!["domains"]));
        Assert.Equal(["core"], Texts(items[0]!["tags"]));
        Assert.Equal("customer", Text(items[1]!["source"]));
        Assert.Equal("places", Text(items[1]!["predicate"]));
        Assert.Equal("order", Text(items[1]!["target"]));
        Assert.Equal("customer--places--order", Text(items[3]!["subject"]));
        Assert.Equal("RelationConstraint", Text(items[3]!["ruleKind"]));
        Assert.Equal("Every order must be associated with a customer.", Text(items[3]!["statement"]));
        Assert.Null(items[0]!["subject"]);

        // A population is listed with what one of its members is called, and nothing else is.
        Assert.Equal("Customers", Text(items[0]!["name"]));
        Assert.Equal("Orders", Text(items[2]!["name"]));
        Assert.Equal(["Customer", null, "Order", null], Each(items, "singularName"));

        Assert.Equal(["order-has-customer"], Each((await GetAsync(own, $"{Objects}?kind=Rule"))["items"], "id"));
        Assert.Equal(["customer", "order"], Each((await GetAsync(own, $"{Objects}?kind=population"))["items"], "id"));
        Assert.Equal(["customer"], Each((await GetAsync(own, $"{Objects}?domain=sales"))["items"], "id"));
        Assert.Equal(["order"], Each((await GetAsync(own, $"{Objects}?tag=document"))["items"], "id"));
        Assert.Empty((await GetAsync(own, $"{Objects}?tag=document&domain=sales"))["items"]!.AsArray());

        // A part of what was found, and how many there are in all.
        var part = await GetAsync(own, $"{Objects}?limit=2&offset=1");
        Assert.Equal(["customer--places--order", "order"], Each(part["items"], "id"));
        Assert.Equal(4, part["totalCount"]!.GetValue<int>());
        await AssertProblemAsync(await own.Client.GetAsync($"{Objects}?limit=0"), HttpStatusCode.BadRequest, "The limit is at least 1");
        await AssertProblemAsync(await own.Client.GetAsync($"{Objects}?offset=-1"), HttpStatusCode.BadRequest, "cannot be negative");
        Assert.Equal(
            "'Entity' is not a kind of object of the ontology. The kinds are Population, Relation, and Rule.",
            await DetailAsync(await own.Client.GetAsync($"{Objects}?kind=Entity"), HttpStatusCode.BadRequest));
        await AssertProblemAsync(await own.Client.GetAsync($"{Objects}?kind=1"), HttpStatusCode.BadRequest, "is not a kind of object");
    }

    [Fact]
    public async Task ASearchFindsObjectsByWordsAndSaysHowEachWasFound()
    {
        await using var own = await StartAsync();
        await ReadAsync(
            await own.Client.PostAsJsonAsync(Domains, new { id = "sales", name = "Sales and Customer Management" }), HttpStatusCode.Created);
        await RegisterAsync(
            own,
            Population(
                "customer",
                "Customers",
                domains: ["sales"],
                tags: ["core"],
                documentation: "A party that has placed an order.",
                singularName: "Customer"),
            Population("order", "Orders", domains: ["sales"], tags: ["document"], singularName: "Purchase"),
            Relation("customer", "places", "order"),
            Rule("order-has-customer", "customer--places--order", "Every order must be associated with a customer."));

        var byWord = await GetAsync(own, $"{Objects}?search=CUSTOMER");
        var inStatement = await GetAsync(own, $"{Objects}?search=associated");
        var inDocumentation = await GetAsync(own, $"{Objects}?search=placed");
        var twoWords = await GetAsync(own, $"{Objects}?search=customer%20order&kind=Population");
        var inSingularName = await GetAsync(own, $"{Objects}?search=purchase");

        // The plainest finds first: it is the ID, it is in the ID, it is in what the domain is called.
        Assert.Equal(["customer", "customer--places--order", "order-has-customer", "order"], Each(byWord["items"], "id"));
        Assert.Equal(["ExactId", "Id", "Id", "Domain"], Each(byWord["items"], "match"));
        Assert.Equal(4, byWord["totalCount"]!.GetValue<int>());

        Assert.Equal(["Statement"], Each(inStatement["items"], "match"));
        Assert.Equal(["Every order must be associated with a customer."], Each(inStatement["items"], "excerpt"));
        Assert.Equal(["customer"], Each(inDocumentation["items"], "id"));
        Assert.Equal(["Documentation"], Each(inDocumentation["items"], "match"));
        Assert.Equal(["A party that has placed an order."], Each(inDocumentation["items"], "excerpt"));

        // A population is called in the plural, and is found by what one of its members is called too.
        Assert.Equal(["order"], Each(inSingularName["items"], "id"));
        Assert.Equal(["SingularName"], Each(inSingularName["items"], "match"));
        Assert.Equal(["Purchase"], Each(inSingularName["items"], "singularName"));

        // Every word has to be said somewhere, within what the search is narrowed to.
        Assert.Equal(["order", "customer"], Each(twoWords["items"], "id"));
        Assert.Equal(["Domain", "Documentation"], Each(twoWords["items"], "match"));
        Assert.Empty((await GetAsync(own, $"{Objects}?search=warehouse"))["items"]!.AsArray());
        await AssertProblemAsync(
            await own.Client.GetAsync($"{Objects}?search={new string('a', 501)}"), HttpStatusCode.BadRequest, "The most allowed is 500");
    }

    // The graph

    [Fact]
    public async Task TheGraphIsReadWholeOrAsThePartAroundOneObject()
    {
        await using var own = await StartAsync();
        await RegisterSalesAsync(own);

        var whole = await GetAsync(own, "/api/ontology/graph");
        var near = await GetAsync(own, "/api/ontology/graph?focus=order");
        var alone = await GetAsync(own, "/api/ontology/graph?focus=order&steps=0");
        var further = await GetAsync(own, "/api/ontology/graph?focus=order&steps=2");

        Assert.Null(whole["focus"]);
        Assert.Equal(
            ["customer", "customer--places--order", "customer-has-ordered", "key-account", "order", "order-has-customer", "party"],
            Each(whole["nodes"], "id"));
        Assert.Equal(
            ["Customers", "places", "customer-has-ordered", "Key Accounts", "Orders", "order-has-customer", "Parties"],
            Each(whole["nodes"], "name"));
        Assert.Equal(
            ["Subset", "Relation", "RuleSubject", "RuleReference", "Subset", "RuleSubject", "RuleReference"], Each(whole["edges"], "kind"));
        var runs = whole["edges"]![1]!;
        Assert.Equal("customer", Text(runs["from"]));
        Assert.Equal("order", Text(runs["to"]));
        Assert.Equal("customer--places--order", Text(runs["definedBy"]));

        // The object first, then what is one step from it, and what those say of each other.
        Assert.Equal("order", Text(near["focus"]));
        Assert.Equal(["order", "customer", "customer--places--order", "customer-has-ordered"], Each(near["nodes"], "id"));
        Assert.Equal(["Relation", "RuleSubject", "RuleReference"], Each(near["edges"], "kind"));
        Assert.Equal(["order"], Each(alone["nodes"], "id"));
        Assert.Empty(alone["edges"]!.AsArray());
        Assert.Equal(7, further["nodes"]!.AsArray().Count);
        Assert.Equal(7, further["edges"]!.AsArray().Count);

        await AssertProblemAsync(await own.Client.GetAsync("/api/ontology/graph?focus=supplier"), HttpStatusCode.NotFound, "no object 'supplier'");
        await AssertProblemAsync(await own.Client.GetAsync("/api/ontology/graph?focus=No%20Id"), HttpStatusCode.BadRequest);
        await AssertProblemAsync(
            await own.Client.GetAsync("/api/ontology/graph?focus=order&steps=9"), HttpStatusCode.BadRequest, "from 0 to 5 steps");
    }

    [Fact]
    public async Task WhatStandsInTheWayOfARemovalAndWhatAChangeReachesCanBeAskedFirst()
    {
        await using var own = await StartAsync();
        await RegisterSalesAsync(own);

        var ofCustomer = await GetAsync(own, $"{Objects}/customer/dependents");
        var ofKeyAccount = await GetAsync(own, $"{Objects}/key-account/dependents");
        var reached = await GetAsync(own, $"{Objects}/party/impact");

        Assert.Equal(["Relation", "RuleSubject", "Subset", "RuleReference"], Each(ofCustomer["dependents"], "kind"));
        Assert.Equal(
            ["customer--places--order", "customer-has-ordered", "key-account", "order-has-customer"],
            Each(ofCustomer["dependents"], "definedBy"));
        Assert.Equal(
            [
                "relation 'customer--places--order' runs from it",
                "rule 'customer-has-ordered' is about it",
                "population 'key-account' is a subset of it",
                "rule 'order-has-customer' refers to it",
            ],
            Each(ofCustomer["dependents"], "says"));
        Assert.Equal(["places", "customer-has-ordered", "Key Accounts", "order-has-customer"], Each(ofCustomer["related"], "name"));

        // Nothing names it, so it can be removed.
        Assert.Empty(ofKeyAccount["dependents"]!.AsArray());

        // The nearest first. An order is at the end of a relation and rests on nothing here.
        Assert.Equal(
            ["customer", "customer--places--order", "customer-has-ordered", "key-account", "order-has-customer"], Each(reached, "id"));
        Assert.Equal(["Customers", "places", "customer-has-ordered", "Key Accounts", "order-has-customer"], Each(reached, "name"));
        Assert.DoesNotContain("order", Each(await GetAsync(own, $"{Objects}/order-has-customer/impact"), "id"));
        await AssertProblemAsync(await own.Client.GetAsync($"{Objects}/supplier/dependents"), HttpStatusCode.NotFound);
        await AssertProblemAsync(await own.Client.GetAsync($"{Objects}/supplier/impact"), HttpStatusCode.NotFound);
    }

    // Previews

    [Fact]
    public async Task APreviewShowsTheStepsAndWhatIsWorthASecondLookAndChangesNothing()
    {
        await using var own = await StartAsync();

        var registering = await ReadAsync(
            await own.Client.PostAsJsonAsync($"{Objects}?preview=true", Population("vip", "VIP", membership: "Exact", tags: ["core"])),
            HttpStatusCode.OK);

        Assert.True(registering["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(
            [
                "Insert 1 row into table ontology.state",
                "Insert 1 row into table ontology.object",
                "Insert 1 row into table ontology.population",
                "Insert 1 row into table ontology.object_tag",
                "Insert 1 row into table ontology.object_revision",
            ],
            Each(registering["steps"], "description"));
        Assert.Equal(
            ["It is declared exact and has no parent and no rule, so nothing says which things are its members."],
            Texts(registering["warnings"]));
        await AssertProblemAsync(await own.Client.GetAsync($"{Objects}/vip"), HttpStatusCode.NotFound);
        Assert.Equal(0, (await GetAsync(own, "/api/ontology"))["changeNumber"]!.GetValue<long>());

        await RegisterSalesAsync(own);
        var changing = await ReadAsync(
            await own.Client.PutAsJsonAsync(
                $"{Objects}/key-account?preview=true", new { name = "Key Accounts", singularName = "Key Account", subsetOf = new[] { "party" } }),
            HttpStatusCode.OK);
        var unchanged = await ReadAsync(
            await own.Client.PutAsJsonAsync(
                $"{Objects}/key-account?preview=true",
                new { name = "Key Accounts", singularName = "Key Account", subsetOf = new[] { "customer" } }),
            HttpStatusCode.OK);
        var removing = await ReadAsync(await own.Client.DeleteAsync($"{Objects}/key-account?preview=true"), HttpStatusCode.OK);

        Assert.True(changing["wouldSucceed"]!.GetValue<bool>());
        Assert.Contains("Delete the rows filtered on population_id of table ontology.population_parent", Each(changing["steps"], "description"));
        Assert.Empty(changing["warnings"]!.AsArray());
        Assert.Empty(unchanged["steps"]!.AsArray());
        Assert.True(removing["wouldSucceed"]!.GetValue<bool>());
        Assert.Contains("Delete the rows filtered on id of table ontology.population", Each(removing["steps"], "description"));

        // What would be refused is refused in the preview too, with the reason.
        await AssertProblemAsync(
            await own.Client.DeleteAsync($"{Objects}/customer?preview=true"), HttpStatusCode.Conflict, "cannot be removed because");
        Assert.Equal(["customer"], Texts((await GetAsync(own, $"{Objects}/key-account"))["definition"]!["subsetOf"]));
        Assert.Equal(7, (await GetAsync(own, "/api/ontology"))["changeNumber"]!.GetValue<long>());
    }

    // Knowledge domains and tags

    [Fact]
    public async Task AKnowledgeDomainIsAddedReadChangedAndRemoved()
    {
        await using var own = await StartAsync();

        var response = await own.Client.PostAsJsonAsync(Domains, new { id = "sales", name = " Sales ", description = "Who buys what." });
        var added = await ReadAsync(response, HttpStatusCode.Created);
        await RegisterAsync(own, Population("customer", domains: ["sales"]), Population("order", domains: ["sales"]));
        await ReadAsync(await own.Client.PostAsJsonAsync(Domains, new { id = "accounting", name = "Accounting" }), HttpStatusCode.Created);
        var listed = await GetAsync(own, Domains);
        var changed = await ReadAsync(
            await own.Client.PutAsJsonAsync($"{Domains}/sales", new { name = "Sales and Customer Management" }), HttpStatusCode.OK);
        var inUse = await own.Client.DeleteAsync($"{Domains}/sales");
        var unused = await own.Client.DeleteAsync($"{Domains}/accounting");

        Assert.Equal("/api/ontology/domains/sales", response.Headers.Location?.OriginalString);
        Assert.Equal("sales", Text(added["id"]));
        Assert.Equal("Sales", Text(added["name"]));
        Assert.Equal("Who buys what.", Text(added["description"]));
        Assert.Equal(NoUser, Text(added["createdBy"]));
        Assert.Equal(0, added["objects"]!.GetValue<int>());
        Assert.Equal(["accounting", "sales"], Each(listed, "id"));
        Assert.Equal([0, 2], listed.AsArray().Select(domain => domain!["objects"]!.GetValue<int>()));
        Assert.Equal("Sales and Customer Management", Text(changed["name"]));
        Assert.Null(changed["description"]);
        Assert.Equal(2, changed["objects"]!.GetValue<int>());
        Assert.Equal(
            "Knowledge domain 'sales' cannot be removed because 2 objects are filed under it: 'customer', 'order'. Take them out " +
            "of the domain first.",
            await DetailAsync(inUse, HttpStatusCode.Conflict));
        Assert.Equal(HttpStatusCode.NoContent, unused.StatusCode);
        Assert.Equal(["sales"], Each(await GetAsync(own, Domains), "id"));
        Assert.Equal("Sales and Customer Management", Text((await GetAsync(own, $"{Domains}/sales"))["name"]));
    }

    [Fact]
    public async Task ADomainThatCannotBeOrIsNotThereIsRefused()
    {
        await using var own = await StartAsync();
        await ReadAsync(await own.Client.PostAsJsonAsync(Domains, new { id = "sales", name = "Sales" }), HttpStatusCode.Created);

        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Domains, new { id = "Sales", name = "Sales" }),
            HttpStatusCode.BadRequest,
            "cannot be the ID of a knowledge domain");
        await AssertProblemAsync(
            await own.Client.PostAsJsonAsync(Domains, new { id = "accounting" }), HttpStatusCode.BadRequest, "needs a name");
        Assert.Equal(
            "Knowledge domain 'sales' already exists.",
            await DetailAsync(await own.Client.PostAsJsonAsync(Domains, new { id = "sales", name = "Again" }), HttpStatusCode.Conflict));
        Assert.Equal(
            "There is no knowledge domain 'accounting'.",
            await DetailAsync(await own.Client.GetAsync($"{Domains}/accounting"), HttpStatusCode.NotFound));
        await AssertProblemAsync(
            await own.Client.PutAsJsonAsync($"{Domains}/accounting", new { name = "Accounting" }), HttpStatusCode.NotFound);
        await AssertProblemAsync(await own.Client.DeleteAsync($"{Domains}/accounting"), HttpStatusCode.NotFound);
        Assert.Equal(
            "The request is for 'sales' and says it is of 'selling'. The ID of a knowledge domain cannot be changed.",
            await DetailAsync(
                await own.Client.PutAsJsonAsync($"{Domains}/sales", new { id = "selling", name = "Selling" }), HttpStatusCode.BadRequest));
        Assert.Equal(
            "Population 'customer' cannot be filed under 'accounting': there is no such knowledge domain.",
            await DetailAsync(
                await own.Client.PostAsJsonAsync(Objects, Population("customer", domains: ["accounting"])), HttpStatusCode.Conflict));

        // A preview of each changes nothing.
        var adding = await ReadAsync(
            await own.Client.PostAsJsonAsync($"{Domains}?preview=true", new { id = "accounting", name = "Accounting" }), HttpStatusCode.OK);
        var removing = await ReadAsync(await own.Client.DeleteAsync($"{Domains}/sales?preview=true"), HttpStatusCode.OK);
        Assert.True(adding["wouldSucceed"]!.GetValue<bool>());
        Assert.True(removing["wouldSucceed"]!.GetValue<bool>());
        Assert.Equal(["sales"], Each(await GetAsync(own, Domains), "id"));
    }

    [Fact]
    public async Task TheTagsAreListedWithHowManyObjectsHaveEach()
    {
        await using var own = await StartAsync();
        await RegisterAsync(own, Population("customer", tags: ["core", "b2b"]), Population("order", tags: ["core", "document"]));
        await RegisterAsync(own, Relation("customer", "places", "order", tags: ["core"]));

        var tags = await GetAsync(own, "/api/ontology/tags");

        Assert.Equal(["b2b", "core", "document"], Each(tags, "tag"));
        Assert.Equal([1, 3, 1], tags.AsArray().Select(tag => tag!["objects"]!.GetValue<int>()));
    }

    // Who and whether

    // Who did something is the user of the request as the server knows it, whatever the request says.
    [Fact]
    public async Task WhoRegisteredAnObjectIsNotWhatTheRequestSays()
    {
        await using var own = await StartAsync();

        var created = await ReadAsync(
            await own.Client.PostAsJsonAsync(
                Objects,
                new
                {
                    kind = "Population",
                    id = "customer",
                    name = "Customers",
                    singularName = "Customer",
                    createdBy = "mallory",
                    changedBy = "mallory",
                    user = "mallory",
                }),
            HttpStatusCode.Created);
        var revisions = await GetAsync(own, $"{Objects}/customer/revisions");

        Assert.Equal(NoUser, Text(created["createdBy"]));
        Assert.Equal(NoUser, Text(created["changedBy"]));
        Assert.Equal([NoUser], Each(revisions["revisions"], "changedBy"));
    }

    [Fact]
    public async Task ADatabaseThatIsNotSetUpIsAnsweredWithWhereToSetItUp()
    {
        await using var notSetUp = await Api.StartApiAsync(await Api.CreateDatabaseAsync());

        foreach (var response in new[]
                 {
                     await notSetUp.Client.GetAsync("/api/ontology"),
                     await notSetUp.Client.GetAsync(Objects),
                     await notSetUp.Client.GetAsync($"{Objects}/customer"),
                     await notSetUp.Client.PostAsJsonAsync(Objects, Population("customer")),
                     await notSetUp.Client.GetAsync("/api/ontology/graph"),
                     await notSetUp.Client.GetAsync(Domains),
                     await notSetUp.Client.GetAsync("/api/ontology/tags"),
                 })
        {
            var problem = await ReadAsync(response, HttpStatusCode.Conflict);
            Assert.Equal("database-not-set-up", Text(problem["code"]));
        }
    }
}
