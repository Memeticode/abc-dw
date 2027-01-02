# AbcDw

AbcDw is a self-hosted data warehouse platform that combines SQL-based data integration and transformation with an enterprise model and a semantic mapping layer.

Its goal is to make enterprise data accessible and understandable to engineers, analysts, applications, and AI agents. A consumer should be able to start with a business concept such as **Sales Order**, understand its definition, discover the data that represents it, and determine when that data was refreshed.

AbcDw is designed around relational databases and native SQL rather than a proprietary transformation language. It targets PostgreSQL 17 or later and SQL Server 2025 or later.

> **Project status:** AbcDw is under active development. This README describes the intended architecture as well as the current implementation. Of the data source abstraction, direct registration, federation of PostgreSQL databases, and federation of SQL Server databases, from either warehouse engine, are implemented: a table or view of another server is registered through a connection and read where it is. Of the transformation lifecycle, registering a transformation, changing it, removing it, comparing it with the database, the graph of what the transformations read, and refreshing them in the order they depend on each other, one run at a time, are implemented in the core, on both engines, in the API, and on the Data Transformation page. The enterprise model is being designed. File sources, ingestion, semantic mappings, and the semantic query workflow remain roadmap items unless otherwise noted.

## Architecture

A deployment uses one database on the selected engine, managed by an ASP.NET Core host that provides an API and web interface. The schemas of the database fall into three groups:

| Schema group | Responsibility |
| --- | --- |
| Warehouse | Source relations, transformation definitions, published warehouse data, and reference data. |
| Catalog | Enterprise model, semantic mappings, source registration, and planned operational metadata. |
| Deployment | What the deployment itself is set to, such as what it calls itself. |

The warehouse and the catalog share one database so that a change touching both is a single transaction: registering a dataset, for example, records it in the catalog and creates its view in the warehouse, and either both happen or neither does. One backup also holds the catalog and the data it describes in the same state, and a SQL user can join the two on either engine. Access can still be granted separately for each group, schema by schema.

```mermaid
flowchart TD
    External["External systems and existing relations"] --> Sources
    subgraph Database["AbcDw database"]
        subgraph Data["Warehouse schemas"]
            Sources["source_* — managed source views"] --> Transform["transform — SQL input views and procedures"]
            Reference["reference — shared lookup data"] --> Transform
            Transform -->|Refresh| Warehouse["warehouse — persisted output tables"]
            Reference -.->|Foreign key references| Warehouse
        end
        subgraph Catalog["Catalog schemas"]
            Model["Enterprise model — planned"]
            Mapping["Semantic mappings — planned"] --> Model
            Registry["data_source_registry — source registration"]
            Transformations["transformation_registry — transformation registration"]
            Operations["Operational metadata — planned"]
        end
    end
    Registry -.-> Sources
    Transformations -.-> Transform
    Mapping -.-> Warehouse
    Host["AbcDw host — API and orchestration"] --> Database
    Consumers["Web UI, analysts, applications, AI agents"] --> Host
```

### Warehouse schemas

| Schema | Purpose |
| --- | --- |
| `source_<id>` | Managed views exposing registered source datasets, one schema per source. |
| `transform` | Native SQL input views and supporting procedures for creating, loading, and deleting transformation outputs. |
| `warehouse` | Persisted transformation outputs. |
| `reference` | Shared, managed reference tables, such as currencies and other controlled lookup values. |
| `validation` | The views of the validations, one for each: a view returns what fails one check. |

### Catalog schemas

The catalog describes what the data means; the warehouse stores the data that represents those meanings. The enterprise model, as described under [Enterprise model and semantic mappings](#enterprise-model-and-semantic-mappings), is planned and has no schema yet.

The `data_source_registry` schema records the connections, the sources, the database each linked source reads, their datasets, the columns of each dataset, every revision of the comments users gave those columns, and every revision of the descriptions of the sources and the datasets. A connection's password is not recorded there: the database keeps it with the connection's link.

The `transformation_registry` schema records the transformations: what each is called, the SQL of each revision of its definition, the columns of its table, what its input reads, and every time one was registered or changed, with what it was called from then on. It also records what refreshing them did: each run, the execution of each transformation in a run, and what the table of each transformation holds now. And it records the schedules of refreshes: each schedule, what was done to it, and what came of each moment it was due. The tags transformations can be marked with are kept there too: the tags in `transformation_tag`, which transformation is marked with which in `transformation_tag_assignment`, and which tags each entry of a transformation's changes gave it or took from it, by the names they had then, in `transformation_change_tag`.

The `validation_registry` schema records the validations: what each one checks the data of, its number, its level, how much it matters when it fails, and its SQL, and every time one was added, changed, or removed, with the validation as it was from then on. It also records what checking them found: the check of each validation that holds now, and every check that was made.

The `reference_registry` schema records what was done to the definition of each reference: an entry for each time, with who did it, when, and why, and the columns and the description the reference had after it. It also keeps the condition each check of a reference was given, so that the check can be told in words. A reference itself is its table in the `reference` schema and is read from the database as it is; what is recorded here is how it came to be so.

The `semantic_registry` schema keeps the semantic layer: every population and every mapping there is, each as one text that says all of it, and every entry of the history of each, with what was done, the text after it, who did it, when, and why. A definition is kept whole and not column by column, so the tables keep their shape when a definition comes to say more. The history of an object stays when the object is removed. A database that was set up while a definition was kept as an entity, under one ID, may still hold rows of that kind, and of the mappings they had: they are of no kind the layer keeps, and are passed over when it is read. The API under `/api/semantic` reads and changes all of it, and asks of the data through the mappings: the entities of a population, and what is said of all of them, counted and added up by segment. Everyone who is signed in reads and asks; engineers change. A mapping names only data of the warehouse and of its sources, never a table AbcDw keeps of itself.

The `report_registry` schema keeps the reports: every report there is, as one text that says all of it, and every entry of the history of each, with what was done, the text after it, who did it, when, and why. It is kept the way the semantic layer is, whole and not column by column, and the history of a report stays when the report is removed. [Saving a report](#saving-a-report) says how one is changed.

A field of an entity has one source: it is read from a column of the population's dataset, or an expression works it out for each one from its other fields and from what they lead to, such as the amount of a line as `multiply(quantity, unit-price)` or the country of an order as `customer.country`. The pages call such an expression a formula. Numbers are worked out with `add`, `subtract`, `multiply`, and `divide`: integers give an integer unless something is divided, and a division by zero or by nothing gives nothing. `year` and `month` give a part of a date, with or without a time of day, as a whole number, the month from 1 to 12. A field that is worked out is not mapped to a column too, a key field is never worked out, and nothing is worked out from itself, by whatever way round. A formula is checked against the model alone, so it can be written before the population names a dataset. A query reads a field that is worked out as the way to another field: the country of an order as `customer.country` is read where that way leads, through however many such fields follow one another, and is given as the kind the field declares. A field worked out as the way to what is said of all the entities a field leads to, such as the spend of a customer as `orders.total-amount`, what all orders say they come to over the orders of that customer, is read as one value for each customer, as [Reading a query from the data](#reading-a-query-from-the-data) says. What a population says of all its entities can be worked out from such a field in turn, level upon level: what all customers spent together as `members().sum(spend)`, and what a customer's orders are worth as the total of what each order has of its own lines. It can also be an expression of more than one such thing, and of what else the population says of all its entities: what all lines keep as `subtract(members().sum(gross-amount), members().sum(discount-amount))`, and what an order comes to on average as `divide(total-amount, order-count)`. A name that stands alone there is another thing the population says, by its ID. Between the brackets of what is done with the members it is a field of one of them, as everywhere else. What each entity has is never set beside what all of them have: it is made one of first. A query reads a field that a calculation or a condition works out as what its expression comes to for each one: the amount of a line as `multiply(quantity, unit-price)` is that product wherever the field is shown, asked in a condition, ordered by, grouped by, added up, or read by the expression of another field, of the same entity or of one that leads to it, through however many such fields. Whoever asks for a field need not know whether a column holds it or an expression works it out. The same expressions are read where they are written out in a filter, in a segment, in what a population adds up or ranks by, and in the condition a field that leads to many takes some of them by, as [Reading a query from the data](#reading-a-query-from-the-data) says. The Entities view shows a field that is worked out as a column of its own among the others. Which fields it shows is the server's to say: the list is made there, and one that is not read from the data yet is left out and named with why. A population can also name its representation field: the attribute that stands for one entity where it is shown to people, such as the name of a customer in place of its number. And it can name the order its entity fields are shown in, `entityFieldOrder`, the IDs in a row across the three types, so that a relation can stand between two attributes. The fields themselves are still kept in a list for each type, and one the order leaves out comes after those it lists. Its population fields have an order of their own, `populationFieldOrder`, across segments and attributes. The order is for showing only: the Definition view, the columns of the Entities view, the graph, and the values over the members follow it, and nothing is read by it. A query carries it: an output that holds such an entity, a field of a member or a segment rows are grouped by, is still the key of the entity, and a page says the field that stands for it and gives its value for each row under `shown`, beside the key under `values`. Rows are ordered by it where they are ordered by that output. Where it cannot be read, since the population it belongs to names no dataset, the reader may not read it, or nothing holds it to one row for each entity, the rows show the key alone and the page says why: how an entity is shown keeps nothing else from being read.

An expression of a definition, such as the condition that says which of a customer's orders are the open ones, is saved as a small tree and can be written as a line of text: `equals(status, "open")`, `multiply(quantity, unit-price)`, `members().count()`. A field is written as its ID, with dots on the way to a field of something it leads to (`customer.country`). A text stands between double quotes, and other values are written as they are: `42`, `1234.5`, `true`, `2026-03-01`. A function has what it is applied to in brackets. Besides the comparisons, `contains` and `starts-with` search a text for another and take no notice of capitals, where a comparison tells two texts apart exactly, and `is-empty` says whether a value, or the entity a field leads to, is not there. Three functions rank the members: `ntile(amount, 5)` says which of five groups of equal size a member falls in when the members are put in the order of a number or a date each has, 1 for the smallest, and `decile` and `quartile` are the same in ten and in four. The number of groups is written out, from 2 to 1,000. Fewer members than groups are one to a group from the first on, and the groups after them have none: of three customers, none is in the tenth decile. A rank takes all the members to tell, so it stands only where it is settled which members there are, in a segment of a population: it is no field of one entity, no condition a field takes some entities by, and no filter of a query, and nothing is added up or otherwise made one of it. A query searches for a text that is written out, with no character of it meaning anything but itself. There are no signs between values, because an ID may hold a hyphen, so `a-b` is one field. A PUT takes an expression either way, and `GET /api/semantic?expressions=text` gives each as its line, as the history of a population does when it is asked the same way. That is what the pages show and send, and what the agent's tools write. An ID is never `true` or `false`, which an expression reads as values.

An expression can also give many entities, and say what is done with them. `members()` stands for the members a population says something of: all of its entities where all are asked, those of a row, and those a field of another entity leads to. It is written wherever the members at hand are meant, which is in the expression of an attribute or of a subset and nowhere else. What is done with many entities is written after them with a dot: `where` takes those a condition holds for, `count` counts them, and `sum`, `average`, `minimum`, and `maximum` make one value of what each has, as in `members().where(is-open).count()` and `orders.where(is-open).sum(amount)`. Between the brackets a name is a field of one of those entities, never of the entity or the members outside them. Something their population says of all its members is written after them the same way, without brackets: `orders.total-amount`, `members().open-orders.total-amount`. So a name with brackets after a dot is an operation, and one without is a field, and a line may break before a dot. A population can say some of its members once, as a subset, in `populationSubsetFields`: `{"id": "open-orders", "target": "sales-orders", "expression": "members().where(is-open)"}`. A subset is a field of its population and no population of its own: it is taken of whichever members it is asked of, so `orders.open-orders` is the open orders of one customer, and an attribute read off it, as in `orders.open-orders.total-amount`, is worked out over those alone. It shares its IDs with the segments and the attributes, its `target` is the population that declares it, and the list is left out of a definition that has none, which is then written as it always was. A subset is named after members that are written out, as `members().open-orders`, and an attribute of the members at hand by its ID alone, as in `divide(open-count, order-count)`, so each has one spelling. A field that leads to many entities can be worked out the same way, in place of leading back by a relation field: `{"id": "open-orders", "target": "sales-orders", "expression": "orders.open-orders"}` is the open orders of a customer, and `orders.where(is-open)` says the same by a condition. Such a field has one source, the `relation` or the `expression` and never both. It has no `filter`: one that is still written with a filter beside its relation is refused, with the expression to write in its place. What its expression gives is many entities of its `target` for each one, and it starts from another field of the same entity that leads to many, so that a field reached by way of one entity first, as `customer.orders.where(is-open)` is, is not taken yet. A way of fields goes through it as through any other, `open-orders.total-amount`, and nothing is worked out from itself by way of one. The form of a population offers the formula in the choice of the relation field that leads back. An expression that is refused says where in its line it is and, where one thing would put it right, what to write there: `orders.where(is-open).amount` is told at character 23 that `amount` is a field of each order and that the orders are many, with `sum(amount)` to write in its place. The API gives the `code`, the `position`, the `length`, the `suggestion`, and the `reference` to the field beside the message.

A query reads all of it. Many entities are their members and the conditions an expression takes some of them by: a `where`, a subset, and a field that an expression works out each add a condition, and who the members are to begin with stays what the query says. Each total carries its own conditions, so in `divide(members().where(is-open).count(), members().count())` only the first count is of the open ones, and an attribute that is read off a subset is its expression over the subset, every piece of it: `orders.open-orders.open-rate` divides the open ones by the open ones. The same thing over the same members is worked out once, whether it is asked through a field that an expression works out, off a subset, or at once, and in whatever order its conditions were taken. [Reading a query from the data](#reading-a-query-from-the-data) says how it is asked of a database. The pages show the subsets of a population among its population fields, where they are added, changed, moved, and taken away like the others. The spelling from before, in which `count()` and `sum(amount)` implied the members at hand, is not read: such a total is refused with what to write instead, `members().count()` and `members().sum(amount)`, where a definition is saved and where a query meets one that was kept. `count`, `sum`, `average`, `minimum`, and `maximum` stay as functions of the values a list or a map holds, as in `sum(amounts)`, which is where a function of that name was never about the members. [An older development database](#an-older-development-database) says what a database that kept the earlier spelling is told, and how it is put right.

A population is things of one kind taken together, such as the sales orders, and one of them is an entity, with an identity of its own. A population goes by two IDs, and both stay as they were given. Its plural ID, `sales_orders`, names all of them: it is the address of the population, as in `/api/semantic/populations/sales_orders`, what a query asks, as `{"population": "sales_orders"}`, and what a field that leads to many of them names. Its singular ID, `sales_order`, names one of them: it is what a field that leads to one of them names. No ID of one population is an ID of another, and one population can use one word for both, as with a series. It has a name for each as well, `singularName` and `pluralName`, such as Sales Order and Sales Orders. There is no other kind of population. Some of the entities of a population, such as the hot leads among the calls, are not defined under an ID of their own: they are a subset of it, or are said by a condition where they are meant, as what a field that leads to them takes with `where`, or as the filter of a node of a query or of a measure. A population is written with its fields in lists that say which they are: `entityAttributeFields`, `entityRelationFields`, and `entityPopulationFields` for what is known of each entity, and `populationSegmentFields` and `populationAttributeFields` for what is said of all of them together.

What is said of all the entities of a population is worked out over whichever of them are asked: a count that is declared for all calls is, asked with a filter for the hot ones, the number of hot leads, and asked through a field of a person, the number of calls to that person. A field that leads to one entity, which is a field of the type Relation, names the population it leads to by its singular ID, as `"target": "customer"`. A field that leads to many, which is a field of the type Population, names the population by its plural ID, as `"target": "sales_orders"`, and the relation field of that population that leads back as its `relation`: it then leads to all that lead back. A field that leads to some of them says which by an `expression` in place of the relation, which takes them of what another such field leads to: the open orders of a customer are its orders whose status is open, `orders.where(equals(status, "open"))`. So two fields can lead to entities of the same population, the orders of a customer and the open ones among them. The population fields do not share their IDs with the entity fields, so all calls can be told apart by a segment `status` that is drawn from the field `status`. A PUT of a population states all of it: what it leaves out, the population has no longer. A change that would leave something naming a field that is gone, such as a field of a customer that is worked out from what all orders say, is refused with what names it, and so is one that gives a population another singular ID. Changes to the semantic layer are made one at a time, whichever host makes them: each is checked against everything the layer holds and written under one lock, and a change that finds another under way waits a few seconds and is then answered with a 409.

A population field with an expression is worked out by a query, as [Reading a query from the data](#reading-a-query-from-the-data) describes. One with none says what is meant and has nothing to be worked out from yet: a query that asks for it says so. The Semantic Layer page shows the population fields of a population. A population field is added there in a form of its own, which asks what it says and, where that is of a field, which field, and writes the formula: a count, the sum, the average, the smallest, or the largest of a field, said of all of them together, as `members().count()` and `members().sum(amount)`, some of them, those a field that is true or false holds for, as `members().where(is-open)`, or what they are told apart by, a field as it stands, the year or the month of a date, or the quartile or the decile of a number or a date. Each can also be a formula that is typed, with the kind of value it gives where it gives one, such as `divide(total-amount, order-count)` for what an order comes to on average, `members().where(greater-than(amount, 100))` for the large orders, or `greater-than(amount, 100)` to tell the large orders from the others. The form then says how a formula is written and lists what there is to write: for whatever is chosen to stand before a dot, the members at hand or a field that leads somewhere, what can follow it and what a name between its brackets can be, then what can be done with many entities, and the functions. A field is taken away at the end of its row, and the form that changes the population holds all of them, each with its formula as it is written. The agent's tool that saves a population takes them too, as `populationSegmentFields`, `populationSubsetFields`, and `populationAttributeFields`.

The Semantic Layer page lists the populations, and heads each by what all its entities are called together, such as Sales Orders, or by its plural ID while they have no such name. The form of a population asks for both names and for both IDs: while the population is new each ID is suggested from its name, and neither can be changed afterwards. The page opens on a graph: a box for each population, and a line for each relation field to the population it leads to. A line is named by its field, and in brackets by the fields of the other population that lead back to the many: those that are the other side of the relation, and those a formula works out from one of them, such as the open orders of a customer beside its orders. A box shows its fields when it is opened, one box at a time or all at once: the entity fields, and under them the population fields. The browser remembers which were open and which way the graph is laid out. A dot says whether a population is mapped to data. The list beside the graph has the populations. The page of a population says two things: what is known of each entity, and what is said of all of them together. A population is defined, changed, and removed in forms, with expressions typed as lines of text. What does not hold together is refused in the server's words, and the form stays open with them.

A population has a page with three views: Entities, Definition, and History. It opens on Entities once the population names a dataset, and on Definition until then. Definition says what it is and where it comes from in one place: its dataset, its entity fields in one list, each with its type (Attribute, Relation, or Population), what it holds, and where it comes from, and its population fields, which are what it says of all its entities. An attribute is read from a column of the dataset. A relation is read from the column that holds the key of what it leads to, which links it to the dataset of that population, and a population field has no column of its own: it is linked to the dataset of the population whose entities lead back, or says the formula that takes some of what another such field leads to. The form that defines a population holds its fields the same way: one list of entity fields, where each row chooses its type and the rest of the row follows from it, for a population field the population it leads to and the relation field that leads back, or a formula in its place, and one list of population fields, segments, subsets, and attributes, so that what tells all of them apart, such as a status, some of them, such as the open ones, and what is worked out over them, such as a count, are defined with the population. Arrows on each row move a field up and down among the others, whatever their types, and the order is saved with the population. The form holds both what the population is and where it is read from: the dataset is chosen among the tables of the transformations, the references, and the datasets of the data sources, and a field that is named as a column is has that column chosen for it. A population can be defined with no dataset and be given one later, and every key field is read from a column once it names one. The form saves the two as one change, so a field can be added with its column while another is taken away with its own. They are still kept as two objects, a definition and a mapping, each with its history, and the API and the agent's tools still take them apart as well: a PUT of a population can carry its `mapping` beside its `definition`, null for none, and a DELETE with `withMapping=true` takes the mapping along. Entities, which is what the page opens on once the population names a dataset, lists the entities themselves. It is no reading of the dataset of its own, and no query that the page writes: the server lists them by itself, as a report it makes of the population from its definition, through `POST /api/semantic/members/pages`. The request says the population and nothing of its fields. The server writes a query of the semantic layer for it, a `members` node over the population with every entity field that its dataset holds a column for or that a formula works out, in the order the population shows them in, and answers with a page of it in the same request. So the rows are what a report over the same data shows, read with the rights of whoever reads one, the keys they are counted by made sure of, and the list is asked for once. A page at a time, counted in all by what they are called together, in the order of the key or of a field whose heading is chosen, all of them or those that meet filters on their fields, which the page sends as the `filter` and the `sorts` of the request, as a node of a query writes them. A field that leads to an entity of another population shows what stands for it where that population names a representation field, with its key at hand, and is ordered and searched by that. Over the members stands what the population says of all of them, each population field in its place: the same definition at its two levels. An attribute stands with its one value for all of them. It is asked for as an `aggregate` node with no segment over the same population, and follows the filters that are set, so with a filter the count is of those that meet it. A subset stands with how many of the members shown it holds, asked for in the same node as its `subsets`, so it follows the filters and the values chosen as the attributes do. A segment stands as the choice of one of its values, the ones its entities have, asked of the data, and works as a filter: with a value chosen, the members shown are those that have it, and every attribute is worked out over those. Values of several segments are chosen together, and where no member has them all, the view says so. The members and the attributes are then asked for under the row of the values chosen, as a report reads what a row opens into: a node that tells the entities of the population apart by the segments chosen, with the members and the attributes as nodes below it. For the members the request says the values as `chosen`, by the ID of each segment, and the server writes that node above the list. So a segment that ranks, such as a decile, ranks each member among all the entities of the population, and neither a filter on a field nor another value that is chosen moves a member's rank: the filters narrow the members of the row. A field that a formula works out has a value there, and one with no formula has none. An entity field that a formula works out is a column like any other where the data can be asked for it, marked as worked out: what the orders of a customer come to is shown, with 0 for a customer that has none and nothing for what none come to, and the rows are ordered and filtered by it. Which fields are columns is the server's to say, so the page keeps no rule of its own for it: each column of the answer says whether it is a `key`, the `formula` that works it out, and what a filter on it compares, as `comparedBy`. A field the server cannot find in the data is left out of the list, and is named under `leftOut` with why, which the page says in the server's words. So a calculation, or what orders that are read from nowhere say, takes nothing else from the list, costs no request that is refused, and is never shown as none. Only what nobody asked for by name is left out: a filter, a field the rows are ordered by, or a segment a value was chosen of that cannot be read is told as what is in the way, as it is for a query. A field that holds a list or a map and one that holds JSON are not shown, since no query reads those yet. History lists what was done to the definition and to the mapping, the latest first, with who did it, when and why, and what each said from then on, set against what it said before.

### An older development database

A database keeps the semantic layer as the version of AbcDw that saved it wrote it. Two things a definition could say are no longer said, and nothing converts what is kept: it is told, and entered again.

A field that leads to many with a `filter`, as `{"id": "open-orders", "target": "sales-orders", "relation": "customer", "filter": "equals(status, \"open\")"}` was written, is not read, and is never taken for a field that leads to all of them. A layer that holds one is not read at all: whatever asks for it, the Semantic Layer page, a list of entities, a query, a report, or a save, is answered with a 409 that names the field and says what it is written as now, `orders.where(equals(status, "open"))` beside a field `orders` that leads to all of them. The Semantic Layer page shows that in place of the populations. The history of each population is still given as it was written, by `GET /api/semantic/populations/{id}/history`.

A total that does not say whose members it is of, `count()` or `sum(amount)` in what a population says of all its members, is read as a part of its definition and refused wherever it is used: a query and a report that ask for it are told what to write in its place, `members().count()` or `members().sum(amount)`, the Entities view leaves out what it cannot read and says why, and a save is refused the same way. Every save checks the whole layer. So where one population alone holds such totals, it is put right in its form, and where more than one does, none can be saved before the others.

Such a layer is cleared, and entered again as it is written now:

```sql
-- What was kept, to enter it again: every population and every mapping as its text.
SELECT kind, id, document FROM semantic_registry.object ORDER BY kind, id;

-- The layer and its history. Nothing else refers to these two tables.
DELETE FROM semantic_registry.object_revision;
DELETE FROM semantic_registry.object;
```

The populations are entered in an order in which each names only what is there: one that others lead to first, without its fields that lead back to them, which a second save adds. A report names populations and their fields by ID and is kept as it is, so it reads again once what it names is entered. The datasets, the transformations, and everything else the database holds are not touched.

### Deployment schemas

The `deployment_registry` schema records what the deployment itself is set to, which is about no data in particular. That is what the deployment calls itself, every revision of its name, its environment tag, whether the tag is shown, and its colour, with who made it and when; every change to its environment variables; and the secrets the deployment keeps, each as its key encrypted it and in no other form, with what was said of it and who gave it its value last.

The `access_registry` schema records who may sign in: the users with the role of each, the password a user signs in with as a hash that the password cannot be had back from, with how often it was got wrong in a row, and the sessions of those who are signed in, each under the hash of its token. It also records the sign-in methods, each with what it says of its provider, who it lets in, and the name of the secret it is let into the provider with; who a user is to the provider of the method they sign in with: what the provider calls them, and the ID it knows them by; the rules that hold for signing in as a whole, which so far is whom a password is taken from; and the tokens a system signs in with, each under its hash, with the user it signs in as, what it is for, and until when it is taken. Nothing in it can be signed in with as it is kept.

The `agent_registry` schema records the agent that users chat with: every revision of whether it is offered, which providers may answer for it, each with the models of it that are allowed and the name of the secret that holds the key the provider lets the deployment in with, which model is the default, and how often an answer may use its tools in a row, with who made it and when; and the chats of each user, each with its messages in the order they were said. An answer of the agent is kept with which provider wrote it, as that provider gave it, and with how it ended: whole, cut off, declined, stopped, or failed, with what was said of why. A chat is its user's alone and goes when its user is taken away, and the database roles are given nothing in this schema, so SQL that a user wrote reads no chat. The core keeps and reads these, and `src/agents` holds what asks a provider for an answer: Claude through Anthropic's API and the models of OpenAI through OpenAI's, each with the key a secret holds. [The agent](#the-agent) says how one is set up, and what of it is built.

## Data source abstraction

**Normalize access to data before normalizing the data itself.**

AbcDw exposes heterogeneous source datasets through a consistent relational interface in the AbcDw database. A transformation should be able to name a registered source view without knowing whether its backing data is local, federated, or ingested. Direct registration of relations that are already in the database, federation of the tables and views of another PostgreSQL server, and, from a PostgreSQL warehouse, federation of those of a SQL Server, are implemented, and so is the first physical ingestion, of the files of a directory, as [Files of a directory](#files-of-a-directory) describes. The other mechanisms described here are planned.

The abstraction is engine-neutral. PostgreSQL foreign tables and SQL Server linked-server objects are possible backing mechanisms, not the public contract.

### Conceptual model

Data sources have three levels: a connection, the sources on it, and the datasets of each source. Each is made once and used by everything under it.

| Concept | Responsibility |
| --- | --- |
| Connection | How the database gets into a server that holds data: where the server is and the login to use. One connection serves every source on that server. This database itself is a connection that is built in. |
| Source | One collection of data that a connection reaches, such as a database on a server. It owns the schema that holds its datasets. |
| Source dataset | One table, view, or file of a source, registered with a stable ID and explicitly defined columns using AbcDw data kinds. |
| Source relation | An AbcDw-managed SQL view that implements the registered dataset's contract. It is what a transformation reads. |
| Backing relation | The underlying table or view supplying the data: one in this database, or one in the source's database on another server. |
| Linked table | For a dataset of another server, the object in this database through which the backing relation is read. On PostgreSQL it is a foreign table. The source relation reads it. |

What each level is depends on the kind of connection:

| Kind | Connection | Source | Source dataset |
| --- | --- | --- | --- |
| This database | Built in; nothing to make. | A named group. | A table or view that is already in the database. |
| PostgreSQL | A server and a login. | A database on that server. | A table or view in that database. |
| SQL Server | An instance and a login. | A database on that instance. | A table or view in that database. |
| Directory | A directory of the host, or of a share the host reaches. | One kind of file in a directory under it. | The table those files are loaded into: one for each source. |

Today a source reads this database, one database of a PostgreSQL server, or one database of a SQL Server, as [Connections to a SQL Server](#connections-to-a-sql-server) and [Connections from a SQL Server warehouse](#connections-from-a-sql-server-warehouse) describe. A SQL Server warehouse connects to SQL Servers only. A source can also read files of a directory, one source for each kind of file, from either warehouse engine, as [Files of a directory](#files-of-a-directory) describes. Buckets are planned.

Each of them is registered once. A database on a server is a source under one ID only, whichever connection reaches it: the same server, by its name without regard to capitals and its port, with the same database is the same source. Creating it again is refused, and so is changing a connection to go to a server where two sources would then read one database. A server that is written in two ways, such as by its name and by its address, is not recognized as one. This database can have several sources, each a named group of its tables and views. A table or view is a dataset once: of its source on another server, or of one of the sources that read this database. Dropping the source, or removing the dataset, lets it be registered again. Sources and datasets that were registered twice before this was refused keep working.

A source on a connection is a linked source. What it is made of on PostgreSQL, for a source `erp` on a connection `erp_system`:

| Object | Name | What it is |
| --- | --- | --- |
| The connection's link | `connection_erp_system` | A foreign server to the database the connection goes to, with the login and its password. |
| The source's link | `source_erp` | A foreign server to the source's own database. A link goes to one database, so each source has its own. Its login and password are copied from the connection's link inside the database, so they are typed once, and changing the connection changes every source's link in the same transaction. |
| The linked tables | `remote_erp.<dataset_id>` | One foreign table for each dataset, with the columns the dataset reads, each declared with the type it has on the other server when the dataset is registered. |
| The source relations | `source_erp.<dataset_id>` | One view for each dataset, over its linked table, with the same columns. |

A schema whose name starts with `source_` or `remote_` belongs to a data source, so tables in such a schema are not offered for direct registration.

None of these objects has the constraints or the indexes of the table on the other server: a foreign table is given its columns and nothing else, and a view has none of its own. They are read on the other server each time they are shown, as described under [Constraints and indexes](#constraints-and-indexes).

The naming convention is `source_<source_id>.<dataset_id>`. A dataset ID is assigned at registration and remains independent of the original object's name or location. A connection's ID is no part of the name, so a source can move to another connection without a transformation changing.

```text
Existing relation / Remote source / Ingested table
                      |
                      v
             Managed source view
           source_erp.customers
                      |
                      v
            Transformation view
        transform.v_input_customers
                      |
                 Refresh/load
                      |
                      v
              warehouse.customers
```

### Stable, typed source contract

Each registered dataset exposes one managed view with explicit column names and types. AbcDw owns this contract and maps its data kinds to the warehouse engine's native types. Connector-specific representations must be normalized or rejected when they cannot preserve the registered semantics.

A dataset has one active backing mechanism at a time. The mechanism can be replaced without changing downstream transformations when the source view's contract remains compatible. The view must remain the stable dependency target; replacing a foreign table by name alone is not sufficient to preserve PostgreSQL view dependencies.

For a dataset of another server the contract is enforced where the rows arrive. Its linked table declares each column with the type that was registered, so a value that no longer fits that type makes the read fail instead of passing through. Registering reads through the new linked table once, so a table that the connection's login may not read is refused then and not at first use.

Schema drift is to be detected and reported, not silently applied. Today a dataset reports when its view, its linked table, or its backing relation is gone, when a column it reads is gone, and when such a column no longer holds the registered data kind. For a dataset of another server the backing relation is looked at on that server each time the dataset is opened, and a server that does not answer is reported as that. Proposed changes should identify affected transformations and require explicit approval. Compatibility checks must cover both the exposed SQL types and the meaning of the data, including precision and time-zone semantics where applicable.

### Shapes

Two data kinds hold shapes: points, lines, areas, and several of them together. A **Geography** value is a shape on the earth, whose coordinates are a longitude and a latitude in degrees. A **Geometry** value is a shape on a flat plane, whose coordinates are an x and a y in the unit of its coordinate system, such as the metres of a national grid.

A shape is written in one way wherever it is shown, typed, or sent, as its well-known text:

| Written | What it is |
| --- | --- |
| `POINT (4.47917 51.9225)` | A point: x then y, which on the earth is longitude then latitude. |
| `LINESTRING (0 0, 3 4)` | A line through its points. |
| `POLYGON ((4 51, 5 51, 5 52, 4 52, 4 51))` | An area: its outer ring, then any holes. |
| `POINT Z (4.4 51.9 12.5)` | A point with a height. `M` and `ZM` say that a measure follows. |
| `SRID=28992;POINT (155000 463000)` | A shape in the coordinate system of that number. It is left out for the usual one: 4326 (WGS 84) on the earth, and none on a flat plane. |

Text is read more freely than it is written: capitals and spaces do not matter. What is not a shape is refused with the reason, and so is a shape on the earth with a longitude outside -180 to 180 or a latitude outside -90 to 90. A column of shapes is kept and shown and nothing more: rows are not sorted or filtered by it, and it is no part of a key, an index, a foreign key, or a check, because not every engine compares shapes. A transformation's SQL can do with a shape whatever the database can.

Both warehouse engines hold shapes. A dataset and a transformation can have columns of them, read from the warehouse's own tables or from another server the warehouse connects to, and so can a reference, where a shape is typed, or brought in from a file, as the text it is written as. The check before an import takes a shape that is written another way, in other capitals or spaces or with a ring the other way round, for the shape it is.

An area on the earth is the smaller side of its ring, whichever way round the ring is given, and is written back one way, its outer ring anticlockwise and its holes clockwise, so the same text is the same area on both engines. An engine refuses what it cannot hold, with the reason, and never changes a shape to make it fit:

| | PostgreSQL | SQL Server |
| --- | --- | --- |
| An arc on the earth (`CIRCULARSTRING` and the forms that hold one, as a Geography) | refused | held |
| `MULTICURVE`, `MULTISURFACE`, `TRIANGLE`, `TIN`, `POLYHEDRALSURFACE` | held | refused |
| An area of more than half the earth | cannot be said | refused when it is read |


- **PostgreSQL keeps shapes with the extension PostGIS**, as its types `geography` and `geometry`. The Administration page says under Engine whether the database holds shapes, and installs the extension there when AbcDw's login may. It is not an extension a login that is no superuser may install, so mostly a superuser installs it, with `CREATE EXTENSION postgis`, which the page then says; the image in `.dev/postgres` has the package. Without it a column of a shape says that PostGIS is missing, and nothing else is affected. PostGIS can be in any schema: AbcDw names its types with the schema it finds it in. A schema that was made for it has to be open to every role (`GRANT USAGE ON SCHEMA ... TO PUBLIC`), as `public` is from the start, because a transformation is loaded as the role `abcdw_engineer`.
- **The shapes PostgreSQL has by itself**, `point`, `path`, and `polygon`, are read as Geometry where PostGIS is installed, and a dataset's view hands them over as `geometry`. A query of a transformation that returns one says so itself, with `::geometry`. PostgreSQL's `box`, `circle`, `line`, and `lseg` are not read.
- **Such a shape can be registered as a place on the earth.** A `point` is two numbers, and nothing in the database says what they measure. When a dataset is registered, a column of one can be said to be a place on the earth, with its longitude first or its latitude first, and it is then a Geography in the usual coordinate system, at the same place either way. The API takes it as `readings`, by the column's name: `OnTheEarth` or `OnTheEarthLatitudeFirst`. A shape that is not on the earth when it is read so makes the read fail with the shape and the reason, and so does the load of a transformation that reads it, whose run says the same. PostGIS by itself would move it onto the earth and say so in a notice.
- **The shapes of another PostgreSQL server** are read as those of the warehouse are: its `point`, `path`, and `polygon`, and the `geometry` and `geography` of a PostGIS there. The warehouse needs PostGIS for either.
- **The shapes of a SQL Server**, its `geography` and `geometry`, are read with every form, height, measure, and coordinate system they have. SQL Server is asked for each as text that PostGIS reads, never for the shape as it keeps it, which FreeTDS cannot read. An area that covers more than half the earth is refused, with that reason: SQL Server tells it from the small area inside the same ring by the way round the ring is written, which PostGIS does not, and would take the one for the other.
- **A shape on the earth cannot have an arc in it** (`CIRCULARSTRING` and the forms that hold one) on PostgreSQL, which refuses it. A flat shape can.
- **SQL Server keeps shapes in its own types**, `geography` and `geometry`, and needs nothing installed. A shape is read and sent as text, since the driver hands a value of those types over only to a program that has SQL Server's own library for them. SQL Server tells the two sides of a ring apart by the way round it is written: a shape that is sent is turned where it would be the larger side, and one that something else left as the larger side is refused when it is read. A longitude beyond 180, which SQL Server takes, is refused when it is read into a PostgreSQL warehouse.
- **What PostGIS brought with it**, such as its table of coordinate systems, is not listed among the tables and views of the database, and neither is what any other extension brought.

### Constraints and indexes

The columns of a dataset are its contract, and are recorded. The constraints and indexes of the table that supplies its rows are not: they say what holds for the rows and what makes reading them fast as things are now, and the owner of the table changes them without a dataset changing. So they are read where the table is each time they are shown, and a change to them is no drift.

They are described, not modelled: every primary key, unique, foreign key, and check constraint, and on PostgreSQL every exclusion constraint, each with its columns and the whole rule in the SQL of the database that holds it, and every index that database keeps up, with what it is ordered by, what else it holds, its condition when it holds only some of the rows, how it is built, and the constraint it enforces. A constraint that was added without the rows being checked, or that is switched off, is marked as one the database does not vouch for. That a column must have a value is told with the column. Their columns are named as in that table, which is how the dataset names its columns too.

For a table in this database they come from the system catalog, on both engines. For a table on another PostgreSQL server the other database is asked in its own SQL, with the `dblink` extension, through the source's link and with the login and password the link keeps. That is the one way to have a check's condition in words: the function that writes it looks the constraint up in the catalog of the database it runs in, and through a foreign table it would run here. Rows are not read that way. A query sent with `dblink` is fixed text, so a filter, a sort, or a join would be applied here after every row had been fetched, where a foreign table lets the other server apply it and use its indexes.

For a table on a SQL Server they are read from that server's catalog through the source's own link, from either warehouse engine, and need nothing more than the connection does. SQL Server writes no constraint out as PostgreSQL does, so each is written the way it would be declared, such as `PRIMARY KEY CLUSTERED ([OrderId])` or `FOREIGN KEY ([OrderId]) REFERENCES [dbo].[Orders] ([OrderId]) ON DELETE CASCADE`, as for a table of a warehouse on SQL Server. One thing depends on what the connection's login may do there. SQL Server shows the condition of a check, and of an index that holds only some of the rows, only to a login that may see definitions: `GRANT VIEW DEFINITION` on the table, its schema, or the database. To a login that only reads the rows the page says that there is a condition which that login may not see, and still names the columns a check is about. Keys, foreign keys, and what an index is ordered by are shown to every login that reads the table.

A database that has `postgres_fdw` and not `dblink` makes connections and reads rows as before. The constraints and indexes of tables on another PostgreSQL server are then not shown, with the reason, until `dblink` is installed under Connections on the Data Sources page.

### Column comments

A column of a dataset can have two comments. The source's is the one the database that supplies the rows keeps with the column: on PostgreSQL its comment, on SQL Server its `MS_Description` extended property, on the column of a view as of a table. Like the constraints and indexes, it is read where the table is each time it is shown, also on another PostgreSQL server, and AbcDw never writes it. The users' own comment, up to 2,000 characters, is kept in AbcDw, in `data_source_registry.dataset_column_comment`: every revision of it, with who made it, when, and why when that was said. Only a column the dataset has can be given one. Giving a column the comment it has already is no revision, and taking it away is one. Two changes made from the same revision cannot both be recorded as the next: the second is refused. The revisions go when the dataset is removed.

A source and a dataset can each have a description: what it is and what it holds, in plain text of up to 2,000 characters, with its line breaks. It is given when the source is created or the dataset registered, and changed later with the pencil at the top of its page, through the confirm step with a reason. It is kept in AbcDw only, every revision of it with who made it, when, and why, in `data_source_registry.data_source_description` and `data_source_registry.dataset_description`, and the History tab of the source or the dataset lists them. Giving the description there is already is no revision, and taking it away is one; the revisions go with the source or the dataset. A dataset also shows the comment the source keeps with the table or view behind it (its `COMMENT ON` on PostgreSQL, also on another PostgreSQL server, or its `MS_Description` on SQL Server), read there each time and never written. The tree of sources finds a source or a dataset by the words of its description.

The page of a dataset shows both comments under each column's name, marked Source and User, and the pencil beside a column changes the users' own. Below its columns come the columns of the table that the dataset does not have, as the table is now: one that was left out when it was registered, one that cannot be part of a dataset, such as a `point` column, and one added since. The History tab of the dataset has every revision of the users' comments, the latest first. The page of a table or view that is not registered shows the source's comments. The API gives both comments with each column of a dataset, as `comment` and `sourceComment`, and the columns it does not have as `otherColumns`. It takes the users' comment on a column at `PUT /api/data-sources/{id}/datasets/{datasetId}/columns/{column}/comment`, with the comment as `text`, why as `comment`, and `?preview=true`, and gives every revision at `GET /api/data-sources/{id}/datasets/{datasetId}/column-comments`. The table of comments came later than the other tables of the registry, so a database that was set up before it is set up again, which creates it, before its data sources and connections can be used.

The Diagram tab of a source, after Datasets, draws its datasets as the tables of an entity-relationship diagram: a box for each, with the columns it was registered with, those of the primary key and of a foreign key marked PK and FK, and a line for each foreign key between the tables behind them, with a crow's foot at the table whose rows refer and bars at the one they refer to, or a bar and a ring where a row may refer to nothing. A table that a foreign key refers to and that no dataset of the source reads is drawn in grey, with the columns its table has, and leads to its page, where it can be looked at and registered; a dataset leads to its own. The keys are read where the tables are, as they are now, in one question for all of them, also on another PostgreSQL server. When they cannot be read, the tables are drawn without lines and the diagram says why. Like the graph of the transformations it is laid out across or down, and the browser remembers which. The API gives what it is drawn from at `GET /api/data-sources/{id}/diagram`: the datasets with their columns, the keys of the tables as `keys`, the tables referred to that are not registered as `otherRelations`, and why the keys could not be read as `keysError`.

The Dependencies tab of a dataset, between Rows and History, says what depends on it: the transformations whose SQL reads the dataset, and the transformations built on those, however many lie between. They are drawn as a graph, the dataset first and each transformation past what it reads, across or down as the graphs of the transformations are, and listed under it: Read by, for those that read the dataset themselves, and Built on those, for the rest. A transformation leads to its own Dependencies view, where the chain can be followed on, and which leads back to the dataset. A dataset that no transformation reads says so. It is what the transformations recorded of their SQL when they were registered or changed, as their own graphs are, so nothing is asked of the source to show it. The API gives it at `GET /api/transformation-graph/datasets/{sourceId}/{datasetId}`, in the form of the graph of one transformation: `nodes`, with the dataset first and then the transformations, the nearest first, and `edges`, which say which reads which. What a transformation built on the dataset reads besides is left out.

A source has a Dependencies tab too, between Diagram and History, for all of its datasets at once. It draws the datasets that a transformation reads with what is built on them, and under the drawing lists every dataset of the source, the ones nothing reads too, each with the transformations that read it and those built on these. A dataset there leads to its own Dependencies tab. The API gives it at `GET /api/transformation-graph/sources/{sourceId}`, in the same form: the datasets that are read first, in name order, then the transformations that read one of them, then those built on these. A source that nothing reads answers with no nodes. A reference has the same tab, described with the page of a reference.

### Access mechanisms

| Mechanism | How data is exposed | Additional source copy created by AbcDw? |
| --- | --- | --- |
| Direct registration | A managed view over an already-queryable relation. | No |
| Federation | A managed view over a remote-access object such as a foreign table or synonym. | No |
| Physical ingestion | A managed view over a locally stored copy populated by a connector. | Yes |

Direct registration is the first implementation. It works with both warehouse engines and allows organizations to use their own data acquisition and connectivity infrastructure. Federation is implemented from a PostgreSQL warehouse to PostgreSQL servers: rows are read through `postgres_fdw`, and the constraints and indexes of a table there are asked for with `dblink`. It is implemented from a PostgreSQL warehouse to SQL Servers too, through `tds_fdw`, as the next section describes. Physical ingestion is implemented for the files of a directory, on both engines: [Files of a directory](#files-of-a-directory).

### Connections to a SQL Server

A PostgreSQL warehouse reaches a SQL Server through the extension `tds_fdw`, which talks to it through the library FreeTDS. A connection, a source, and a dataset are made, looked at, and read as for a PostgreSQL server, with the kind SQL Server: a dataset's view reads a foreign table of `tds_fdw`, and transformations, validations, and tools that read the source views read the SQL Server's rows where they are.

The extension does not come with PostgreSQL. The database's server needs the package `postgresql-17-tds-fdw` (for PostgreSQL 17), and FreeTDS set up in two files of its own, which only its administrator can write and which hold for every connection to a SQL Server at once:

| File | Says | Why |
| --- | --- | --- |
| `/etc/freetds/freetds.conf` | `tds version = 7.4`, `encryption = require`, `connect timeout = 10` under `[global]` | SQL Server's newer types of date and time; always encrypted, the password included; how long a server is given to answer. |
| `/etc/freetds/locales.conf` | `date format = %Y-%m-%d %H:%M:%S.%z` under `[default]` | FreeTDS writes a date as `Jan  2 2026  3:04:05:1234567AM` unless told otherwise, which PostgreSQL refuses. |

`.dev/postgres` is an image of the server that has all of it: `postgres:17`, the package, and the two files, and beside them the package of PostGIS, which [shapes](#shapes) need. The development database runs on it, and so do the tests. The extension is then installed in the database as for `postgres_fdw`, by a superuser (`CREATE EXTENSION tds_fdw; GRANT USAGE ON FOREIGN DATA WRAPPER tds_fdw TO` the login), or by AbcDw, under Connections on the Data Sources page, when its login may. Trying a connection reads a date from the SQL Server too, and a server whose FreeTDS writes dates otherwise is told so, with the line to add.

How such a connection differs from one to a PostgreSQL server:

- **It is always encrypted, as FreeTDS is set up.** It is not chosen per connection, since nothing in SQL can tell FreeTDS how; the form offers only Always and says why. The SQL Server's certificate is not checked.
- **It signs in with a login of SQL Server's own and its password.** Windows sign-in to SQL Server is not supported.
- **The login and password are kept for everyone who reads through the link.** `tds_fdw` signs in with the user mapping of whoever runs the query, where `postgres_fdw` takes the owner of the view the query goes through, and transformations run as `abcdw_engineer` and tools as logins of their own. So the mapping is made `FOR PUBLIC`. It gives nobody more: only the login that made the link reads the password back, as for a PostgreSQL server, nobody else may use the link's server to make a table of their own, and the foreign tables are read through the source's views only.
- **What is read of a column.** Each column is read as a type of PostgreSQL and has its data kind from that, and the page shows SQL Server's name for its type: `bit` as a Boolean, `tinyint` and `smallint` as Int16, `int` as Int32, `bigint` as Int64, `decimal`, `numeric`, `money`, and `smallmoney` as Decimal, `real` and `float` as Float32 or Float64, `char`, `nchar`, `varchar`, `nvarchar`, `text`, `ntext`, and `xml` as String, `date`, `time`, `datetime`, `datetime2`, and `smalldatetime` as Date, Time, and DateTime, `uniqueidentifier` as a Uuid, and `binary`, `varbinary`, and `image` as Binary. A `geography` is read as a Geography and a `geometry` as a Geometry where the warehouse has PostGIS, as [Shapes](#shapes) describes. A `datetimeoffset` is not read, because FreeTDS hands it over without its offset, which would make it another moment, and neither is `sql_variant`, `rowversion`, `hierarchyid`, or SQL Server's `json`. Such a column is shown with the reason and cannot be part of a dataset. A `time` and a `datetime2` keep six of their seven digits after the second, as PostgreSQL does.
- **Its descriptions** are its `MS_Description` extended properties, of the table or view and of each column, read there each time.
- **What is asked there.** A page of the rows of a table that is not registered is sorted, cut, and counted by the SQL Server. When a dataset's view is read, the simple conditions of a `WHERE` and a sort are sent on to it, and joins, limits, and sums are done in the warehouse after the rows have come. `tds_fdw` asks twice for every read: it first runs the query on the SQL Server to count its rows for PostgreSQL's planner, and then again to read them. Its version 2.0.6 refuses the option that would stop that.
- **A condition on text that is sent on is decided by SQL Server,** as its database compares: without regard to capitals in most, where PostgreSQL tells them apart. The filters of a dataset's Rows tab are sent on too. Version 2.0.6 of `tds_fdw` also writes the text that is compared with in a way SQL Server misreads, in three cases, so that such a condition goes wrong. A character that the code page of the SQL Server's database lacks, such as `Ł` or `日` in a database with a Latin collation, is lost on the way, so an equal or a contains finds no row, and says nothing. Text with a backslash in it is refused. And a `%` or `_` that a pattern means as itself is not taken so. A condition is decided in the warehouse, by PostgreSQL's rules and without these faults, when it names a collation, as in `"Name" COLLATE "C" = 'Łódź'`, at the price of every row being fetched first.
- **What it says when it refuses** is SQL Server's own, such as "Login failed for user 'reader'.". SQL Server says it in messages that FreeTDS hands on as notices, so a tool that reads a source view also sees lines such as `DB-Library notice: … Changed database context to 'sales'.` as notices.
- **Its constraints and indexes** are read from its catalog through the same link, as [Constraints and indexes](#constraints-and-indexes) describes, where those of a PostgreSQL server are asked for with `dblink`. So the Definition tab shows them wherever a connection can be made, and a source's diagram draws the lines of its keys.

### Connections from a SQL Server warehouse

A SQL Server warehouse reaches another SQL Server through a linked server. A connection, a source, and a dataset are made, looked at, and read as anywhere else. A dataset's view reads a view in its `remote_<id>` schema, which names the table on the other server with four parts, so that a filter on it is passed on there.

It reaches no PostgreSQL server, and a connection to one says so. A linked server of a SQL Server on Linux goes to SQL Servers only. The other way SQL Server has, PolyBase's ODBC connector, asks for a package of its own, a restart, a PostgreSQL ODBC driver on the server's machine, and a second service beside SQL Server; it answers no question that is sent to the other server whole, which is how the tables, keys, and comments there would be read; and in a trial with SQL Server 2025 in a container, with all of that installed, it read no row. So a PostgreSQL source is read from a PostgreSQL warehouse.

What it needs of the server:

- **AbcDw's login may make linked servers and logins:** `GRANT ALTER ANY LINKED SERVER TO` the login, and `GRANT ALTER ANY LOGIN TO` it. Connections on the Data Sources page says so, with those statements, while it may not. It needs nothing more on the server, and is no system administrator.
- **The server trusts what this database signs with, once.** Enabling SQL Server connections, under Connections on the Data Sources page, makes a login nobody signs in with (named after the database, with `run_as_abcdw_engineer`, and disabled) and ties the engineer's user to it, replacing the user a database set up before had, and the procedures that run as it are made again. It makes a certificate in this database, kept with a key the server itself opens, so that AbcDw holds no password for it, and signs every procedure that runs SQL as the engineer with it, and every one it makes later. The server is then to trust that certificate on the whole server: a copy of it in `master`, a login made from the copy, and `AUTHENTICATE SERVER` given to that login. Only a login with `CONTROL SERVER` may do that. AbcDw does it when its login may, and otherwise that page gives the statement for an administrator of the server to run. SQL Server lets the SQL of a transformation, which runs as the engineer's user, through a linked server only so: as a login, vouched for by a signature the server trusts. Signed, it is let no further than before, into neither AbcDw's own tables nor other databases.
- **The other server has a certificate the warehouse's server trusts.** SQL Server lets only a system administrator use a linked server that is told how to connect, so AbcDw tells it nothing, and it then connects as SQL Server does by itself: always encrypted, with the other server's certificate checked against the authorities the system of the warehouse's server trusts, for the name the connection goes to. So the connection form offers that one way of encrypting, and says why.

How it differs from a connection of a PostgreSQL warehouse:

- **A linked server is made, changed, and dropped outside AbcDw's transactions,** since SQL Server refuses to do that inside one. Making a connection makes its linked server at once, on a connection of its own, and AbcDw drops it again when the rest of the change is undone, also after a preview, so a preview or a try makes a linked server that is there for a moment. A change to where a connection goes, or to its password, and dropping one, are done once the rest of the change has been kept. Should that step fail, the connection says on its page that its link does not agree with what was recorded.
- **What AbcDw asks of the other server is asked on a connection of its own,** since whatever goes wrong through a linked server undoes the whole transaction it happened in, and cannot be caught there. Trying a connection, its databases, a table's columns and comment, its constraints and indexes, and a page of rows are read so. A refresh of a transformation that the other server refuses fails as any other refresh does, and is recorded so.
- **A linked server keeps a password nobody can read back.** So the login a connection signs in with is changed only together with its password, and the link of a source is the linked server of its connection under the source's name, with the source's database, which follows the connection wherever it goes.
- **A linked server belongs to the whole server.** Each is named after this database and the connection, so that two warehouses on one server do not meet. AbcDw's login and the engineer's are the only ones that sign in through it; it calls no procedure there.
- **What is read of a column** is as for a table of this database, `datetimeoffset` included. A table with a column of a type made in .NET, such as `geography`, is read through a question that is sent to the other server whole, since SQL Server reads nothing of such a table through a linked server otherwise; a filter on its dataset is then applied after its rows have come. A page of rows is always sorted, cut, and counted there.
- **The SQL of a transformation or a validation** may not send a question to another server itself: `OPENQUERY`, `OPENROWSET`, and `OPENDATASOURCE` are refused, as a name with four parts was already.
- **Its constraints and indexes** are asked of the other server in the words this database is asked about its own tables, in questions that are sent there whole, so that it finds a table by its own number and only the answer comes back. A question that is sent whole can be 8,000 characters long, so the keys of many tables, which a diagram needs, are asked for in as many questions as their names take.

For example, if `erp.customers` already exists and is accessible from the AbcDw database, registration provisions a view equivalent to:

```sql
CREATE VIEW source_erp.customers AS
SELECT
    customer_id,
    customer_name,
    created_at
FROM erp.customers;
```

A relation is registered as one dataset only, so a transformation that needs fewer of its columns leaves out the others itself. A dataset has the columns of the relation that are chosen for it, each under the name it has there and with the data kind it has at that moment. A dataset gives a column no other name; a transformation that reads it can. A column whose name the model cannot write, such as one with a space in it, cannot be part of a dataset. Explicit type conversions that keep enforcing the contract when a backing column changes are planned; until then such a change is reported as drift. Registration stores metadata and creates a view, in one transaction; it does not duplicate the underlying rows. A subsequent transformation may separately persist its output in `warehouse`.

### Files of a directory

Data that arrives as files is copied into the warehouse. A source of files is one feed: the files of one directory that a pattern takes, such as each day's orders, read one way into one table that AbcDw keeps and fills, with the view over it that transformations read. It is implemented in the core, the API, and the Data Sources page, on both engines, for delimited text such as CSV. A load is not yet part of a refresh run.

**What may be read.** Which directories are read is decided on the Data Sources page: an administrator makes a connection to a directory under Connections, and that is what lets it be read. So the connections are the list of the directories AbcDw reads, as they are the list of the servers it reaches, and each says beside it whether it can be read and, when not, why: the directory is not there, the account the host runs as may not read it, it is a link, or no connection can go to it. A connection is made to a directory that is not there yet all the same, and says so until it is.

The host reads the files itself, as the account it runs as, so an administrator can have read whatever that account can read. Two things stand over that. The host's own folders are never read, whatever is asked for: the folder it runs from, with its settings files, the folder it is given secrets in, and the folders of the files that hold a key, which are the key its secrets are kept with and the certificate it serves HTTPS with. A connection goes to none of them, to no directory in one, and to no directory that holds one, since a source can read any directory under its connection's. So the files of data are kept apart from the host, and a key file is kept in a folder of its own. And a deployment can limit the rest, where whoever runs the host is to have that say: the setting `AbcDw:Directories:Allowed` lists directories, in the host's environment as the variables `AbcDw__Directories__Allowed__0`, `AbcDw__Directories__Allowed__1`, and so on, and a connection can then be made to one of them or to a directory under one, and to nothing else. Left out, there is no such limit. A path in it that is not a whole one is taken from the folder the host runs from, and the host reads it as it starts.

A path is held to all of this each time it is used, not only when a connection is made, so a directory that a limit no longer takes in is no longer read. A link in the file system is never followed: a directory that is one, or that is reached through one, is refused, and a file that is one is passed over. Under a limit the listed directory and the way to it are taken as whoever runs the host wrote them.

**A connection, and a source for each kind of file.** A connection to a directory has an ID and a path, and no login and no password. An administrator makes it, and it never has the ID of a connection to a server. A source of files names a connection and a directory under it, written from the connection's directory as the names of the directories on the way, such as `exports/2026`, or the connection's directory itself, and which files of that directory it reads: the name of one file, or a pattern such as `orders_*.csv`, in which `*` stands for any characters and `?` for any one, capitals not counting. Only files in the directory itself are looked at, not those in directories under it. A directory is read by as many sources as it holds kinds of file, so the orders and the stores that arrive in one directory are two sources, and a file is read by one source: a source whose pattern takes a file that another reads is refused.

A source is made whole, in one change: the record of it, its table, and its view. The table is its one dataset and has the source's ID, so there is nothing to register under it and nothing to remove from under it, and dropping the source drops the table with it, which is refused while a view in the database reads it. What a source `orders` is made of:

| Object | Name | What it is |
| --- | --- | --- |
| The table | `ingest_orders.orders` | Holds the rows that were copied from the files, with the columns that were chosen and two of AbcDw's own. |
| The source relation | `source_orders.orders` | The view that transformations read, over that table, with the same columns. |

A schema whose name starts with `ingest_` belongs to a data source, as one that starts with `source_` or `remote_` does.

**Columns.** The table has the columns of its files that are chosen for it, each with a name, a data kind, a size where the kind has one, and whether a row may lack a value. Where the first line of a file names its columns, a column is found by its name there, wherever it stands: files whose columns stand in another order are read alike, and a column that was not chosen is passed over. Where the files name no columns, a column is found by its place in a row. A column has a name of its own in the table, since what a file calls it often cannot name a column: `Order ID` is proposed as `order_id`. After the columns of the files come two that every such table has, which say of each row where it came from:

| Column | What it holds |
| --- | --- |
| `_source_file` | The name of the file the row was copied from. |
| `_loaded_at` | When the load that copied the row started. |

No column of the files can have either name. SQL that reads the source tells by them which rows are new, which is what the piece for an `{incremental}` tag of a transformation compares.

**Values.** A value is written in a file in the one way it is written everywhere: a date as `2026-03-31`, a date and time as `2026-03-31T13:45:00`, a number with a point before its decimals, `true` or `false`. Anything else is refused, so a day and a month are never taken for each other. A cell with nothing in it holds no value, and one written as two quotes holds text of no length. A file is text in UTF-8, or begins with the mark that says what else it is written in, and bytes that are not text are refused, not passed over.

**Loads.** Making a source copies no rows: a load does, and is of one of two types, as a refresh is.

| Type | What it copies |
| --- | --- |
| Incremental | The files that are new, and those that have another size or were written at another time than when they were copied, whose rows it replaces. The rows of a file that is gone from the directory stay. |
| Reload | Every file that is in the directory now, in place of everything the source held, so that it holds what the directory holds and nothing else. |

For a source whose pattern is `orders_*.csv`:

| Day | What happened in the directory | An incremental load | Rows in the source |
| --- | --- | --- | --- |
| Monday | `orders_01.csv` arrives, with 100 rows. | Copies it. | 100 |
| Tuesday | `orders_02.csv` arrives, with 120 rows. | Copies that file only. | 220 |
| Wednesday | `orders_02.csv` is written again, with 125 rows. | Replaces the rows of that file. | 225 |
| Thursday | `orders_01.csv` is deleted. | Copies nothing, and removes nothing. | 225, and 125 after a reload |

A file that is written again under the same name each night is the Wednesday case every day, so one file needs nothing of its own.

A file is copied whole or not at all, and one that cannot be copied is rejected while the others are copied. A file is rejected when it cannot be read, lacks a column of the source, holds a row that is refused, or is changed while it is being read. The reason names the file, and the line where it is about one, such as `Line 3 of file orders_02.csv was refused.`, followed by the column and what is wrong with the value. A row with more or fewer cells than the first line names columns is refused, since its values may have moved a place.

A rejected file changes nothing: the source holds of it what it held before, under a reload too, so a file that cannot be read takes no rows away. It stays new or changed, says which load rejected it and why, and is tried again by the next load, so it is put right first. For a source that holds `orders_01.csv`, with 100 rows, and `orders_02.csv`, with 120:

| What happened in the directory | The next load | Rows in the source |
| --- | --- | --- |
| `orders_03.csv` arrives with a date written another way in line 14. | Rejects it, with the line and why. | 220 |
| `orders_04.csv` arrives beside it, with 90 rows. | Copies it, and rejects `orders_03.csv` again. | 310 |
| `orders_02.csv` is written again with a row of too few cells. | Rejects it, and leaves its 120 rows. A reload does the same. | 310 |
| `orders_03.csv` is put right, with 110 rows. | Copies it. | 420 |

A load ends in one of three ways. It succeeded when everything it was to copy was copied. It is incomplete when it rejected one file or more, and it then names each with the reason. It failed when the load as a whole could not be done, such as when the directory cannot be read, and then nothing is kept. The files that are copied and the record of them are kept together or not at all: when a file is rejected, what the load had done is undone, the files after it are read through once, and the load is done again without the rejected ones. Every load is recorded, whatever came of it: its number, its type, how it ended, when, how many files and rows it copied and removed, the files it rejected, who started it and why, and why it failed. Each file that was copied is remembered with its size, when it was last written, and how many rows it gave, which is how the next load tells what has changed.

**Folders.** A source can have an archive folder and a rejected folder: each a directory under its connection's, written from the connection's directory as the source's own is, such as `exports/archive`. A part of the source's directory, or of a folder, can be an [environment variable](#environment-variables), as `exports/{env:stage}`, and the source then reads and moves to whichever directory that is now. Neither is needed, and a source without one leaves its files where they arrive. A folder is there already, since AbcDw makes no directory; it is not the directory the files arrive in; the two are not one; and it is not a directory any source reads, whose files what is moved there would become. They are said when the source is made and can be changed afterwards, by whoever may make a source.

Once a load is kept, each file it copied is moved to the archive folder, and each file it rejected for what it holds to the rejected folder. A file is moved under its own name with what became of it and when the load started, in UTC, before its extension, so no file is ever written over:

| Where it arrived | Where it goes | Its name there |
| --- | --- | --- |
| `exports/orders_01.csv`, copied | The archive folder | `orders_01.archived.20270102-060012.csv` |
| `exports/orders_03.csv`, rejected for a date in line 14 | The rejected folder | `orders_03.rejected.20270102-060012.csv` |
| `exports/orders_04.csv`, which could not be opened | Nowhere: it stays, and the next load tries it again | `orders_04.csv` |

Beside a file in the rejected folder is a note, named as the file is there with `.problems.txt` after it, such as `orders_03.rejected.20270102-060012.csv.problems.txt`. It says which load of which source rejected the file, and everything that is wrong with it, each with its line, as a check would tell it: the first 100 things when there are more, with how many there are in all. It ends with where the file goes once it is put right:

```text
orders_03.csv was rejected by load 7 of data source orders, which started at 2027-01-02 06:00:12 UTC.
Nothing of it was copied: the source holds of it what it held before.
It was moved here as orders_03.rejected.20270102-060012.csv.

2 things are wrong with it:

Line 14: Column 'Ordered On': '04/01/2026' is not a valid value for column 'ordered_on', which holds Date values, written like 2026-03-31.
Line 88: It has 3 cells, and the first line of the file names 4 columns.

Put right, the file goes back to directory exports of connection 'finance_share', under a name that orders_*.csv takes, and the next load copies it.
```

A note that cannot be written does not fail the load, which says so. A source without a rejected folder writes no note, since the only place for it would be where files arrive.

The rows still name a file as it arrived, so `_source_file` holds `orders_01.csv`. Where a file goes is recorded with the load, before it is moved, so a file is either where it arrived or where the record says, and the source's files say where each is now. A file that could not be moved stays where it is, and the load, which did not fail, says so and why; the next load moves it. That next load also moves the files earlier loads copied that are still where they arrived, which is how the files of a source that is given a folder later get there.

A file that arrives under the name of one that was copied before is that file written again: its rows take the place of the earlier ones, as they do without a folder, and it is archived beside the earlier copy, which stays under its own name and is not read again. A reload reads the files in the archive folder, each where it is, and those that arrived, so that a table can be made again from its files. A file that is taken out of the archive folder is gone, and a reload takes its rows. A rejected file that is put right goes back where files arrive, under any name the pattern takes, and is copied by the next load.

A source with a folder leaves a file alone that was written in the last minute, since it may still be being written: it is shown as arriving, and is not checked, copied, or moved until a later load. A source without a folder copies a file at once, as before, and leaves it where it is.

**Checking files first.** A check reads each file a load would copy from its first line to its last, as the load would read it, and says everything that is wrong with it, where a load stops at the first thing. It loads nothing, records nothing, and leaves the files as they are. For each file it gives how many rows read well, how many things are wrong, and each of them with its line: a row with too many or too few cells, a value that cannot be read as its column's kind, no value where one is needed. What is wrong with a file as a whole has no line, and nothing more is read of that file: text that is not UTF-8, or a first line that does not name a column of the source. Of a file with many problems the first 100 are given and all are counted. A file with no problems is one a load would copy, and one with problems is one it would reject. For a source whose pattern is `orders_*.csv`, with two files waiting:

| File | Rows that read well | Problems |
| --- | --- | --- |
| `orders_02.csv` | 120 | None. |
| `orders_03.csv` | 117 | Line 14: Column 'Amount': a value that is no number. Line 14: Column 'Ordered On': a date written another way. Line 88: it has 3 cells, and the first line of the file names 4 columns. |

A check is of the files as they were when it read them. It does not check rules of one's own, and it does not keep what it found: it is asked again after a file is put right.

**The API.** A source of files is created with `POST /api/data-sources`, as every source is, with the ID of its connection as `connectionId`, where its files are under that as `directory`, and which files it reads and how under `files`: `pattern`, `delimiter`, `quote`, `hasHeader`, and `columns`, each with its `name`, `dataKind`, and the `header` it has in a file or its `position`, and its folders as `archive` and `rejected` when it has them. It is read, described, and dropped as every source is, and its table is read as the dataset of the source's own ID, at `/api/data-sources/{id}/datasets/{id}`. Dropping the source drops its table and what was recorded of its loads, and leaves the files.

| Request | What it does |
| --- | --- |
| `GET /api/directory-connections` | Lists the connections to directories. Everyone who is signed in reads them, and an administrator changes them. |
| `POST /api/directory-connections` | Makes one, with `id` and `path`. `?test=true` looks into the directory and makes nothing. |
| `GET /api/directory-connections/{id}/state` | Says whether the directory can be read, the directories in it, and how many files it holds. |
| `PUT /api/directory-connections/{id}` | Changes which directory a connection goes to. |
| `DELETE /api/directory-connections/{id}` | Drops a connection that no source reads files of. |
| `GET /api/administration/directories` | Says whether the deployment limits which directories a connection can be made to: `limited`, the `directories` of the limit, and the `setting` that sets it. |
| `GET /api/directory-connections/{id}/contents` | Reads what a directory of a connection holds now, before any source reads it: the directories in it, and its files, each with the source that reads it, when one does. `directory` says which, and is the connection's own when left out. For engineers. |
| `GET /api/directory-connections/{id}/files/{name}/preview` | Reads the start of a file of such a directory and keeps nothing: the delimiter it found, its columns, each with a name and a data kind it could have, and its first rows. `directory`, `delimiter`, `quote`, `hasHeader`, and `limit` say where it is and how it is read. The kind is a proposal from the rows shown, and digits that start with a zero are taken for a code and proposed as text. For engineers. |
| `GET /api/data-sources/{id}/files` | Reads how the files of a source of files are read, and its files, each `New`, `Loaded`, `Changed`, or `Gone`. The new and the changed ones are what the next incremental load copies. A file that a load rejected as it is now has a `rejection`, with the `load` and the `reason`. A file that was written in the last minute is `Arriving` where the source has a folder. A copied file that was moved has where it is now as `archivedAs`. The folders are `archive` and `rejected`, and `directoryNow`, `archiveNow`, and `rejectedNow` are the directory and the folders as they are now, with the value of each variable they name. |
| `PUT /api/data-sources/{id}/folders` | Gives the source its folders, as `archive` and `rejected`, in place of those it had. One that is left out or empty is taken away. Files that were moved before stay where they are. |
| `GET /api/data-sources/{id}/files/check` | Checks the files a load would copy, without loading: for each, its `rows` that read well, its `problemCount`, and its `problems`, each with its `line` and `message`. `type` says which load's files, `Incremental` when left out, for the new and the changed ones, or `Reload`, for every file in the directory. For engineers. |
| `GET /api/data-sources/{id}/loads` | Lists the loads of a source of files, the latest first. |
| `POST /api/data-sources/{id}/loads` | Loads the source, with `type` as `Incremental`, which it is when left out, or `Reload`, and `comment` to say why. It answers when the load has ended, with the load as it was recorded. Its `status` is `Succeeded`, `Incomplete`, with the files it rejected under `rejected`, each with its `name` and `reason`, or `Failed`, with its `error`. A load that failed is answered the same way. |

The requests that make, change, or drop something say what they would do when asked with `?preview=true`, but for the one that loads. The agent has a tool for each of these, in an area of their own, Files, where a source is made with `file_source_create`, its files are checked with `file_source_check`, its folders are changed with `file_source_folders_change`, and it is loaded with `file_source_load_start`.

**The pages.** The tree of the Data Sources page is in two groups that fold, by what the data is read from: Databases, with this database first, and Files. Under Files each source is one row, and the control beside the heading makes a new one. It opens one form that asks everything a source is: the connection and the directory the files are in, going on into the directories that directory holds; which files, with those whose names differ only in their digits proposed together under the pattern that takes them all, such as `orders_*.csv`; how a file is read, where the delimiter, the quote, and whether the first line names the columns are chosen with buttons that apply at once to the file that is shown; and its columns, each of which can be left out, named, given its kind, and said to allow null or not, beside its first values. The ID is proposed from the name of the files, and what making the source would do is shown before it is made. The page of a source of files is the source and its table as one thing: under its name it says what SQL reads it as, which files it reads and where, whether it has been loaded, as of when, and from how many files, and it has Load…, which asks for the type of the load and why, runs it, and says what came of it. Its Definition tab has its description, its columns, with the two AbcDw added marked, and how the files are read. Its Files tab, after Rows, lists each file as New, Loaded, Changed, or Gone, says what the next incremental load would copy, and lists the loads, each with what it did, the files it rejected, or why it failed. A rejected file is marked beside its state with the load that rejected it, and the reason is said under the files. A file that was moved to the archive folder says where it is now under its name, and one that was just written is marked as arriving. The folders are said on the Definition tab with how the files are read, where Change folders… sets them, and the form that makes a source asks for them too. Check files, beside the heading of the files, reads the new and the changed files whole and says beside each whether anything is wrong with it, with the problems of each file listed under the files, by line. Delete source drops it whole. Under Connections, at the top of the list, Directories lists the connections to directories beside those to servers, each with whether its directory can be read and why not, names the limit of a deployment that sets one, and makes, changes, and deletes one, with Try to look into a directory before a connection is made. A connection's page lists the sources that read its files.


**What is not built.** A load is started from the source's page or by a request and is no part of a refresh run or a schedule, so a transformation that reads the source is refreshed after it by whoever starts both. Which files a source reads and how cannot be changed once it is made: it is dropped and made again. A check says how a file is written and whether its values can be read, and there are no rules of one's own yet that a file has to meet. A rejected file of a source without a rejected folder is tried again by every load until it is put right or taken away. The rejected folder is not listed on the source's page: the loads say which files went there. AbcDw makes no directory, and deletes no file: the archive folder grows until someone clears it. A source that was made when a directory was a source and its files were datasets under it has no table of its own ID, and is dropped and made again as one source for each kind of file. Files are delimited text only, in a directory the host reads: other formats and buckets are to come. A table that files are copied into has no index, so replacing the rows of one changed file reads the whole table.

### Connector lifecycle and capabilities

The proposed minimum connector contract covers connection testing, dataset and column discovery, source relation provisioning, and removal of connector-managed objects. Direct registration requires no separate remote credentials. Ingesting connectors additionally support refresh operations.

Each connector declares its supported warehouse engines, access modes, and required database-side dependencies. Non-secret configuration belongs in the catalog. Federated credentials are provisioned to the database engine rather than duplicated in AbcDw's catalog; host-managed ingestion uses named secrets in deployment configuration. Removing a registration must not delete externally owned source data.

A connection's password is typed when the connection is made or changed. AbcDw passes it to the database and keeps no copy: it is in no table of AbcDw's own, no statement's text, no preview, no answer of the API, and no log of the host. On PostgreSQL the database keeps it in the user mapping of a foreign server, as it was typed. Its administrators can read it there, the login AbcDw itself connects with can read it back, as PostgreSQL lets a login read its own mappings, and a dump of the database includes it, so a dump is to be guarded as the passwords are. AbcDw never reads it back, and nothing a user points at a table or a view can be pointed at the catalog where it is kept: a relation in a schema the database keeps for itself, `pg_catalog`, `information_schema`, and every other schema named for PostgreSQL, and on SQL Server `sys` and `INFORMATION_SCHEMA`, is refused as the relation of a source, to look at or to register, in this database and on another server, and on PostgreSQL SQL that reads one is refused as a transformation or a validation before it is run. SQL Server does not tell AbcDw that SQL reads one of its system views, so there it is not refused. Looking at what SQL names is not enough in any case: SQL that a user writes can call a function, and PostgreSQL has functions that run SQL of their own. So on both engines such SQL is run as the role `abcdw_engineer`, which is told nothing of a link's password or of another login's, and is let into no schema but those of the data sources and the warehouse, as [Roles in the database](#roles-in-the-database) describes. Everything else AbcDw does, it does as the login it connects with, so that login is to be one that is no superuser. The Administration page says which login AbcDw is signed in as, and warns when it is a superuser, or on SQL Server a member of `sysadmin`.

A connection says how what passes between the database and the other server is encrypted on its way, the password included: when the server offers it, which is what a connection was before this could be said, always, which a server that offers no encryption is then not reached by, or always and with the server's certificate checked, which also proves who answers. The certificate is checked against the authorities the system of the warehouse's database server trusts, for the name the connection goes to, which needs PostgreSQL 16 or later there. A new connection is proposed as always encrypted. How a connection is encrypted is recorded with it and is the `sslmode` of its link, so a link that was changed by other means is told from what was recorded. A link closes its connection to the other server when the transaction that used it ends, so a changed password or a withdrawn login is felt at once, and the database's pooled sessions do not each hold a connection open there. A server that is set to log the values sent with statements would log the password too. AbcDw turns that off for the statement that carries it when its login may, and refuses to make the connection when it may not.

### Secrets

A secret is whatever lets AbcDw into another system: a password, a key, a token. The rule is that AbcDw never keeps one as it was given. Everything that needs a secret has it from the deployment's secret store, by name, and nothing else stores one.

A secret comes from one of two places. The deployment can be **given** secrets from outside, by whoever runs it: the variable `ABCDW_SECRET_ERP_READER` of the host's environment is the secret `erp_reader`, and so is a file named `erp_reader` in the folder that the setting `AbcDw:Secrets:Directory` names, which is how a container platform mounts its secrets. A file is read each time it is asked for, so a secret that is given another value there has it at once, and where there are both a file and a variable the file is the one. AbcDw reads these and changes none. Or a secret is **kept** by AbcDw, typed in under Secrets on the Administration page. A kept secret is encrypted before it is written, with AES-256 in Galois/Counter Mode, under a key that is not in the database: the host is given the key as the setting `AbcDw:Secrets:Key`, which is the variable `AbcDw__Secrets__Key`, or in a file named by `AbcDw:Secrets:KeyFile`. The key is 32 random bytes written as base64, which [Running locally](#running-locally) shows how to make. What the database holds of a secret is what the key made of it, bound to the secret's name, so a backup of the database, or a copy of it restored into another deployment, gives no secret away without the key, and what was kept of one secret cannot be put in the place of another. A host that is given no key starts only in development, where it keeps no secret and refuses to: nothing is ever written unencrypted in its place. Anywhere else a host without a key does not start, and says which setting to give it. A key goes missing when a deployment is moved or made again and the setting is left behind, and a host that started all the same would look as it should until something needed a secret it could no longer open. Only what a secret is now is kept, with nothing of the values it had. The key is to be kept safe apart from the database, since what it encrypted cannot be read without it.

The key can be changed. The host is given the new key, and the old one beside it in `AbcDw:Secrets:PreviousKeys`. What the old key encrypted is still read, what is kept from then on is encrypted with the new one, and Encrypt again on the Administration page moves the rest over, after which the old key is needed no longer.

No answer of the API holds a secret: not the list, which has names, where each comes from, and which connections sign in with it, not a preview, and not an error. The API lists them at `GET /api/administration/secrets`, keeps one at `PUT /api/administration/secrets/{name}`, takes one away at `DELETE /api/administration/secrets/{name}`, each with `?preview=true`, and encrypts again at `POST /api/administration/secrets/seal-again`.

A connection signs in with a password that is typed, or with a secret that is named. A typed password goes to the database and is recorded nowhere, as described above. A named secret is read from the store and handed to the database the same way, and only its name is recorded with the connection. When a kept secret is given another value, the new value is handed to every connection that names it, and to the links of the sources on them, in the same step, so the two never differ; a secret that is given from outside changes without AbcDw seeing it, and a connection takes it again when told to, at `POST /api/connections/{id}/apply-secret` or from the list of connections. A secret that a connection signs in with cannot be taken away. The one copy of a connection's password that is not encrypted is the one PostgreSQL itself keeps with the link, because the database opens the link on its own whenever anyone reads a source's view.

The host's own database password need not be in a settings file either: `AbcDw:Database:PasswordSecret` names a secret the deployment is given, and its value is the password the connection string is completed with.

The initial connector sequence is:

1. Direct registration of existing relations.
2. PostgreSQL federation using `postgres_fdw`.
3. SQL Server connectivity: through `tds_fdw` from a PostgreSQL warehouse, and through linked servers from a SQL Server warehouse (both implemented).
4. File-based ingestion: delimited text files of a directory (implemented), then other formats and host-managed connectors for sources that cannot be queried live.

A custom PostgreSQL container image holds optional connector extensions and dependencies: `.dev/postgres` is the first, with what connections to a SQL Server need. It is not a prerequisite for direct registration or for deployments that already provide the necessary capabilities. Connector availability depends on the actual database deployment.

### Environment variables

What a warehouse holds is defined the same way in every deployment of it: a transformation in development is the transformation in production. What differs is a handful of values, such as how many days of orders are kept, which month the financial year starts in, or the directory files arrive in. An environment variable gives such a value a name, so that a definition can say the name and leave the value to the deployment it runs in. It is implemented in the core, the API, and the Administration page, on both engines, and the SQL of a transformation or a validation reads it.

A variable has a name, a kind, a value, and optionally what it is for. The name is lower-case letters, digits, and underscores after a letter, such as `retention_days`, and cannot be changed, since what reads the variable names it by it. The value is written the one way a value of its kind is written everywhere in AbcDw, and one that is not of its kind is refused when it is set:

| Kind | How a value is written | Example |
| --- | --- | --- |
| Text | As it is, with every space it has. It can be empty. | `finance/landing` |
| Integer | Digits, with a minus sign in front of a negative one. | `365` |
| Decimal | Digits with a point before the decimals. | `0.21` |
| Date | Year, month, and day. | `2026-07-01` |
| Boolean | `true` or `false`. | `true` |

Variables are kept in the deployment's database, in `deployment_registry.environment_variable`, as every change that was made to each: what it was given each time, and that it was removed when it was, with who made the change, when, and why. What a variable is now is its latest change, a variable that was removed can be made again under the same name, and setting one to what it is already records nothing. A database that was set up before variables were kept needs setting up again, which creates the table and changes nothing else.

**In SQL.** The SQL of a transformation, its incremental SQL, and the SQL of a validation name a variable with a tag, `{env:name}`, where its value is to stand:

```sql
SELECT order_id, customer, amount
FROM source_erp.orders
WHERE ordered_on >= CURRENT_DATE - {env:retention_days}
```

The definition keeps the tag, and what the database is given has the value there, written as a value of the variable's kind: text quoted with every quote in it doubled, an integer as a `bigint` whatever its size, a date as a date. So a value cannot break the SQL around it, and the tag stands bare, without quotes of its own. A tag is replaced wherever it stands, as a tag of incremental SQL is. One that names no variable is refused where the SQL is looked at or registered, with the name, and so is one that is not written as a tag.

A view holds the value its variable had when the view was made. So giving a variable another value makes again, in the same change, the views of every transformation and validation that names it, and the procedure that creates a transformation's table, which makes the views of its validations: either the variable and everything that names it have the new value, or nothing has changed. What that would do is shown before it is done, step by step. What checking a validation found with the earlier value is taken away, as it is when the validation's SQL is changed.

The table of a transformation is left as it is. Its rows were loaded with the value the variable had, and stay until the table is refreshed:

| When | The view | The table |
| --- | --- | --- |
| `least_amount` is 15, and the table is refreshed | Reads orders from 15. | Holds the orders from 15. |
| `least_amount` is given 25 | Is made again, and reads orders from 25. | Still holds the orders from 15, and says so: its page shows that `least_amount` was 15 when it was loaded. |
| The table is reloaded | The same. | Holds the orders from 25, and says nothing more of 15. |

An incremental refresh adds and changes the rows its query returns and leaves the others as they were loaded, so the table goes on saying which value it holds rows of until it is reloaded. A table that was never loaded has nothing to say, and neither has one that is cleared.

A variable that SQL names keeps its kind, since a view keeps the type of each of its columns, and a variable that anything names cannot be removed: both are refused with what names it. What it is for can be changed freely. Each variable says what names it.

**In a directory.** The directory of a data source of files, and each of its folders, can name a variable the same way, in place of a part or of some of one: `exports/{env:stage}`, or `orders_{env:region}/in`. The source keeps the path as it was written, and reads the directory it comes to with the variable's value each time it is read, so one definition reads `exports/dev` in one deployment and `exports/prod` in the next. A path takes the value as plain text, whatever its kind: a date as `2026-12-31`, a number as it is written.

| When | The source's directory `exports/{env:stage}` | What the source holds |
| --- | --- | --- |
| `stage` is `dev` | Is `exports/dev`: its files are listed, checked, and loaded from there. | The rows of the files of `exports/dev`. |
| `stage` is given `prod` | Is `exports/prod` from then on, with nothing made again. | Still the rows of `exports/dev`, whose files are now told as gone, or as where they were archived. |
| The source is loaded | The same. | The rows of the files of `exports/prod` as well. A reload leaves only those, and the archived ones. |

What a path comes to is held to what every directory of a source is held to: it stays under the connection's directory, so a value with `..` in it is refused, when a source is made and when the variable is set. Two sources read one directory when their directories are one as they are now, however each is written, and a file is still read by one source. A source cannot be made while its directory names a variable there is none of. The source's page says the directory as it is written and what it is now. A variable that a directory names can be given another kind, since a path takes its text.

A variable is no secret. Everyone who is signed in reads the variables, since what a definition means depends on them, and every value one had is kept and shown, so a password, a key, or a token is kept under [Secrets](#secrets). An administrator sets and removes them. They are AbcDw's own and are not the variables of the host's operating system, which whoever runs the host sets and which set the host up.

| Request | What it does |
| --- | --- |
| `GET /api/administration/environment/variables` | Lists the variables there are, in order of their names, each with its `kind`, its `value`, its `description`, who gave it that and when, and under `usedBy` what names it: the transformations and validations whose SQL does, each with its `transformationId`, and the data sources of files whose directory does, each with its `dataSourceId`. |
| `GET /api/administration/environment/variables/changes` | Lists every change to every variable, the latest first, with `isRemoved` for one that removed it and `comment` for why. |
| `PUT /api/administration/environment/variables/{name}` | Sets a variable, with `kind`, `value`, `description`, and `comment` to say why: makes one of that name, or gives the one there is what is said, and makes the views of what names it again. Another kind for one that SQL names is answered with 409, and so is a value that a directory which names it cannot have as a part. |
| `DELETE /api/administration/environment/variables/{name}` | Removes a variable that nothing names, with `?comment=` to say why. One that something names is answered with 409. |

The two that change something say what they would do when asked with `?preview=true`. `GET /api/transformations/{id}` says under `earlierValues` which variables were given another value since the transformation's table was last loaded whole, each with the value the rows were loaded with. On the Administration page the variables are under Environment, below what the deployment calls itself: a list with the kind, the value, what names each, and who changed it last, New variable, and a pencil and a bin on each row. A change is shown as what it would do before it is made, with room to say why, and the list of changes under the variables shows what was done each time and what the variable was left as. The forms of a transformation and of a validation say under the SQL how a variable is named and which there are, and the page of a transformation says when its table holds rows of an earlier value. The agent lists the variables with `environment_variable_list`, and is told to name one in SQL where a value differs by deployment.

**What is not built.** A variable is read by the SQL of transformations and validations and by the directories of data sources of files, and by nothing else yet: not by the directory a connection goes to, and not by the formulas of the semantic layer or by reports. A source of files whose directory follows a variable is not marked when the value changes, as a table is: its files of the earlier directory are told as gone. The agent reads the variables and cannot set one. A table is marked by the first earlier value it holds rows of, and keeps that mark when the variable is given back the value it had. Which tables hold rows of an earlier value is kept in a table of its own, `transformation_registry.transformation_earlier_value`, which a database that was set up before needs setting up again for.

## Transformations and refresh

Engineers define transformation inputs in native SQL. Each transformation has a stable identifier from which its managed database object names are derived.

For example, the `sales_orders` transformation uses:

| Object | Purpose |
| --- | --- |
| `transform.v_input_sales_orders` | SQL definition of the transformation input. |
| `transform.up_create_sales_orders` | Creates the output table. |
| `transform.up_load_sales_orders` | Loads the transformation result. |
| `transform.up_delete_sales_orders` | Removes the output table. |
| `warehouse.sales_orders` | Published transformation data. |

A transformation that has [incremental SQL](#incremental-sql) uses two more: `transform.v_increment_sales_orders`, the SQL of its incremental query, and `transform.up_upsert_sales_orders`, which adds the rows that query returns to the table and changes the ones it has.

A transformation can read registered source views, reference data, and upstream transformation outputs. The resulting data is materialized into a warehouse table rather than requiring every consumer query to reach the original source.

### Definition and registration

Registering a transformation is implemented in the core, on both engines, in the API, and on the Data Transformation page, where Preview asks the database what the SQL returns and reads before its columns are decided on. Preview can be asked again whenever the SQL is edited. The SQL is written in a box with numbered lines and coloured SQL, which offers the keywords and functions of the deployment's engine while typing, and the names of what an input may read: the schemas, their datasets, references and transformation tables, and the columns of each. SQL the database cannot read is underlined where the fault is: PostgreSQL says at which character, and SQL Server at which line and over which name. Format, under the box, and Shift+Alt+F in it lay the SQL out over lines: each clause on a line of its own, what belongs to it indented under it, and keywords in capitals, in the SQL of the deployment's engine. It is one change, which Ctrl+Z takes back, it changes how the SQL is spaced and nothing it says, and SQL that cannot be laid out is left as it is. The box of a validation has the same. The layout is the work of the `sql-formatter` package, which the page fetches when SQL is first laid out.

A definition is the one thing an engineer writes: an ID, an optional name and description, one SELECT statement, the columns of the table, and the merge key: the columns that tell one row from another, which a refresh matches the rows of the input with the rows of the table on. It can also say that the table is to have an identity key, and what that column is called, and it can have incremental SQL, described below. The five objects are generated from it and are never written by hand. The ID is in lower case, like the IDs of sources and datasets, so that it names the same objects on both engines.

The columns are the ones the SQL returns, in the same order and of the same kinds. How long text can be, how many digits a number has, and whether a column must have a value are the engineer's to say, because the database does not always know: PostgreSQL cannot tell whether a column that is read through a view can be null, and does not work out the size of a computed column. Before a transformation is registered, the database is asked what its SQL returns and what it reads, without running it for its rows, and the answer is what the columns start from.

An input may read registered datasets, references, and the tables of other transformations, and nothing else. What it reads is not worked out from the text of the SQL: the statement is made into a view inside a transaction that is then undone, and the database says what the view reads. A statement that reads anything else is refused with the list, and so is text that holds more than one statement, none of which is run. What the engine itself provides, such as its own functions and its catalog, is not recorded by the database as read and can be used.

Registration records the definition and what its input reads in `transformation_registry`, creates the five objects, and gives the transformation its first validation, Has rows, which is described under Validations, all in one transaction. It copies no rows: the table is empty until the transformation is refreshed. A definition has a revision number, which is 1 when it is registered and is to go up each time what produces its rows is changed, so that it can be told which definition produced the published data.

A definition can be checked before it is registered. Planning a registration makes every check that registering makes and creates nothing, and the plan can then be tried in a transaction that is undone, which shows what the database makes of each step. A definition that would make transformations read each other in a circle is refused there, and the transformations of the circle are named.

### The generated objects

| Object | What AbcDw generates |
| --- | --- |
| Create procedure | Creates the table with the registered columns and the merge key as its key, then gives it its constraints and indexes, then creates the views of its validations. A merge key column always has a value, and one that holds text holds at most 450 characters. With an identity key, that column comes first and is the primary key, and the merge key is kept unique by a constraint the database names. |
| Load procedure | The whole load, in the database and as one unit, as described below. |
| Delete procedure | Drops the views of its validations, then the table. |

The load procedure reads the input view once, into a temporary table that has the registered columns, so that the rows that are checked are the rows that are loaded. It refuses the rows, and leaves the table as it was, when one of them has no value in a column that needs one, or when two of them have the same merge key. It then changes the rows whose merge key is already in the table and whose values differ, adds the others, and deletes the rows whose merge key the input no longer returns: the strategy is a keyed merge, so after a load the table holds exactly what the input returned. A row that stays is not written again and keeps its place in the table from one load to the next. An input that returns no rows is not refused: it leaves the table empty. The procedure says how many rows it read, added, changed, and deleted. Each engine writes the procedure in its own SQL, and both refuse in the same words. On PostgreSQL it uses a statement that says of each row whether it was added, changed, or deleted, which PostgreSQL has from version 17 on.

### Incremental SQL

A transformation can be given incremental SQL, so that it can be brought up to date without reading everything its input returns. It is optional, and a transformation without it is in everything as described above.

The SQL of such a transformation holds a tag, `{incremental}`, where a piece of SQL belongs that stands there only when the transformation is refreshed incrementally. The piece is kept beside the SQL, and may read the transformation's own table, which is how it tells what the table already holds:

```sql
SELECT order_id, customer_id, amount, modified_at
FROM source_erp.orders
WHERE status <> 'draft' {incremental}
```

```sql
AND modified_at >= (SELECT max(modified_at) FROM warehouse.sales_orders)
```

One text gives two queries. The full query is the SQL with every tag left out, and returns every row the table is to hold: it is the input view, and what a refresh reads. The incremental query is the SQL with each tag replaced by its piece, and returns only the rows that are to be added to the table or changed in it. So the columns, the tables, and the joins are written once, and the two queries cannot come to differ in them.

A transformation whose SQL reads several places, each of which tells what is new by a column of its own, has a tag for each: `{incremental:name}`, with a name of up to 40 lower-case letters, digits, and underscores. The tag without a name and tags with names can stand in one SQL, and a tag can stand in it more than once, where it is replaced by the same piece each time:

```sql
SELECT order_id, amount, updated_at AS modified_at
FROM source_web.orders
{incremental:web}
UNION ALL
SELECT sale_id, total, changed_on
FROM source_store.sales
{incremental:store}
```

The tags and the pieces go together. Every tag of the SQL needs its piece, so a tag that is left in the SQL of a transformation without incremental SQL is refused, and so is one whose name is misspelt. Every piece needs its tag, so incremental SQL for a tag the SQL does not have is refused too. A piece holds no tag itself. Something that was meant to be a tag and is not written as one, such as `{incremental[sales]}` or `{Incremental}`, is refused with how a tag is written. Either every tag is replaced or none is: there is no query with some of the pieces.

A tag is replaced as text, wherever it stands, in a comment or between quotes as well: nothing of the SQL is understood on the way, and what comes of it is for the database to judge. A piece says itself how it joins what stands before its tag, with `WHERE` or `AND`. In the full query a tag gives way to as many blanks as it had characters, so every other character keeps its place, and a fault the database finds is marked where it is in the SQL as it was written. In the incremental query a piece stands on lines of its own, so that it is not joined to the word before it, and a comment that ends it does not reach what follows the tag.

Both queries are looked at when the transformation is registered and when it is changed, in the way described under Definition and registration: each is one SELECT statement, and the incremental query returns the columns the full query returns, in the same order and of the same kinds. The incremental query may read what an input may read and, besides, the transformation's own table. The full query may not: a transformation that reads itself there is refused as a circle. The transformation's own table is no part of what it depends on. Anything else a piece reads is: a transformation whose piece reads the table of another is refreshed after it, and the other cannot be removed, or come to read it in turn, while it does.

When the incremental query is looked at, the table may not be there yet, as when the transformation is being registered, or lack a column the piece reads, as when one change adds the column and the incremental SQL that reads it. So the query is looked at in a transaction that is then undone, in which the table is first made what it is going to be. For a table that exists and is to change, that is not done while a refresh runs. A fault of the incremental query is told without its place, which would be a place in a text nobody wrote as it stands.

| Object | What AbcDw generates |
| --- | --- |
| Incremental view | The incremental query, as a view that belongs to the engineer's role, as the input view does. |
| Upsert procedure | The load procedure in everything but one: it reads the incremental view, and deletes no row. |

The two are made when a transformation is registered with incremental SQL or given it by a change, made again when its SQL or its incremental SQL changes, and dropped when the incremental SQL is taken away or the transformation removed. The view reads the table, so it is no part of what the procedures that create and delete the table do: it is dropped before the table is deleted and created once the table is there again, by whatever clears the table. A change that clears the table of another transformation makes the incremental views that read that table again, as it does the input views. The upsert procedure reads the view once, refuses the rows the load procedure refuses, in the same words, adds the rows whose merge key is not in the table, changes the ones that are there and differ, and says how many rows it read, added, and changed. A row of the table that the view does not return stays as it is, so an incremental query that returns nothing changes nothing. A row keeps its identity key through it.

What comes of incremental SQL is the engineer's to judge, and three things follow from what it is. A row that leaves the source stays in the table until a refresh reads the full query, since nothing in the incremental query says that it is gone, and so does a change the piece does not let through, such as a row that arrives late with an old date. A piece that stands before rows are added up makes the incremental query add up the new rows alone, and what it returns then replaces totals that were right. And a piece that compares with the largest value the table holds lets nothing through while the table is empty, since the largest of nothing is no value, unless it says what to compare with then.

A change to the incremental SQL makes a new revision, as a change to the SQL does. Each revision keeps the pieces it had, in `transformation_registry.transformation_incremental_fragment`, in the order their tags first stand in the SQL, so the same pieces given in another order are no change. That table came later than the others, so a database that was set up before it is set up again, which creates it, before its transformations can be used. The API takes the pieces as `incremental` in the request that registers or changes a transformation, each with the `name` of its tag, left out for the tag without one, and its `sql`. It gives them with the transformation and with each revision, and gives the incremental query as `incrementalSql`. A change that leaves `incremental` out takes the incremental SQL away, and is refused while the SQL still has its tags. Looking at SQL before it is registered, at `POST /api/transformations/inspect`, looks at the full query. The incremental query is looked at when the transformation is registered or changed.

An incremental refresh is what runs the upsert procedure, as described under Refresh, where it is also said when a transformation with incremental SQL is reloaded all the same.

On the Data Transformation page, the form of a transformation asks for incremental SQL under its SQL, with a box to tick, Allow incremental. Ticked, the form has a box for the piece of each tag the SQL holds, in the order the tags stand there, which comes and goes with its tag as the SQL is written. What was written for a tag is kept while the tag is out of the SQL, and is there again when the tag is back. The tag and the box go together, and the form says so before anything is asked of the database: a tag while the box is not ticked, the box ticked while the SQL has no tag, a piece that is not written yet, and something that was meant to be a tag and is not written as one. Format leaves a tag as it stands. Previewing shows the two queries under the columns, the full query and the incremental query, as the server makes them. For a transformation that is registered, the incremental query can be run from there against its table as it is, for the first rows an incremental refresh would add or change now. One that is not registered has no table to run it against. The Definition view shows each piece under its tag, and the incremental query when it is asked for, and the History view shows the pieces of each revision, set against the ones before, and says of a change that it changed the incremental SQL. The API gives the two queries of SQL that is not registered at `POST /api/transformations/inspect`, as `fullSql` and `incrementalSql`, when the request gives the pieces as `incremental`, and the rows of the incremental query at `POST /api/transformations/inspect/rows` with `incrementalQuery` true, `incremental`, and the `id` of a registered transformation.

The agent proposes incremental SQL as it proposes the rest of a definition: its tools to register and change a transformation take `incremental`, the ones that look at SQL and try it take it too, and say the two queries and the rows of the incremental one, and its tool to start a refresh takes the type. It is told how this is done before a chat, whatever its user may do, since the tags are AbcDw's own way of writing incremental SQL and it would otherwise write them as another tool has them: the two types of refresh, how a tag and its piece are written, that a refresh is incremental unless a reload is asked for, when a transformation is reloaded all the same, what an incremental refresh does not do, and where on the page each is asked for. What its tools for transformations cover says which of them gives a transformation its incremental SQL, runs its incremental query, and says the type of a run, and the steps to make a registered transformation incremental are with the tools that register and change one.

### The identity key

A transformation can be given an identity key: a column the database numbers from 1, which is the primary key of its table in place of the merge key. It is a surrogate key, a number that stands for a row and that other tables can keep to refer to it. The input does not return the column and a load never writes it. The merge key is still what a load matches rows on, and it stays unique and never empty.

A row keeps its number for as long as the input returns its merge key, because a load changes such a row where it is and never empties the table. A row that leaves the input is deleted, so when it comes back it is a new row with another number. The numbers are not without gaps.

The key is named when it is given, as the transformation's ID and `_id` unless another name is chosen, and the name cannot be that of a column the SQL returns. A transformation is given one when it is registered, or later by a change. A table that is created with the key has it as its first column. One that is given it later keeps its rows, each of which gets a number in an order the database chooses, and has the column after the ones it had then. Taking the key away or renaming it clears the table, as described under Changing, and every row gets a new number when it is next refreshed: other tables that hold its numbers then hold numbers that mean nothing until they are refreshed too.

The column is part of the table and not of the definition's columns, which are the ones the SQL returns. So it is the first column of the transformation's rows, where it can be sorted and filtered by, it is offered with the other columns to SQL that reads the table, and a validation of rows goes on returning the merge key. The editor on the Data Transformation page asks for it under Identity key, with Add identity primary key and the name of the column, and the Definition and History views show it first among the columns. The API takes and gives its name as `identityColumn`.

### Indexes

The table of a transformation can be given indexes: each an ordered copy of some of its columns, which makes finding and sorting its rows by them faster. An index is ordered by one or more columns of the table, the identity key among them, each from the smallest value up or from the largest down. A column of JSON or of binary values cannot be one of them, and a column of text has to hold at most 450 characters, which it is given when the transformation is registered, since a column of a transformation keeps its size.

An index is added and dropped on its own, on the Definition view under Indexes, where what it would do is shown before it is done, and not while a refresh runs. It is no part of what produces the rows, so it makes no revision. Each time is an entry in the history of the transformation all the same, Index added or Index dropped, with what the index was ordered by, who did it, when, and why, also once the index is gone.

AbcDw makes up the name an index has in the database, so that no two indexes of a deployment have the same one, and shows it nowhere: an index is told by what it is ordered by, on the page, in what a change is shown to do, and in what the comparison reports. A table that no longer has an index it was given says so when it is compared with the database, and is not refreshed until the index is dropped here too or put back. An index is not unique: columns are kept unique by a constraint, as described next. The indexes are recorded in `transformation_registry.transformation_index` and `transformation_index_column`, with the entry that added each and the one that dropped it. Those tables came later than the others, so a database that was set up before them is set up again, which creates them. The API gives the indexes of a transformation as `indexes`, adds one at `POST /api/transformations/{id}/indexes`, and drops one at `DELETE /api/transformations/{id}/indexes/{index}`, by the name it is reported under, each with `?preview=true`.

The table of a transformation can also be given constraints: rules its rows keep. There are three kinds. A unique constraint names one or more columns, the identity key among them, in which no two rows may hold the same values taken together. Null counts as a value, so two rows that hold nothing in them hold the same. The columns are ones an index could be ordered by, and their order says nothing. The merge key and the identity key need none, since they are unique already. A check asks something of a column of every row, picked in the form that references have for their checks: that it compares to a value or to another column, is between two values, is one of some values, or that its text is not blank, has at least so many characters, or matches a pattern. A row that holds nothing in a column the check reads meets it. A foreign key is the third kind, described below.

A constraint is added only when every row the table holds meets it. Otherwise it is refused, and for a check the refusal says how many rows do not meet it and gives the keys of the first few. From then on, a refresh whose rows would break a constraint fails, and its table stays as it was: the rows the input returns are loaded all of them or none. Why it failed is said in words, such as that the input returns rows that hold the same customer, and its table has the constraint that customer is unique. That is what tells a constraint from a validation, which lets the rows in and reports what it finds. A unique constraint is judged when the load is done, not row by row, so a refresh in which a value passes from one row to another, or two rows take each other's values, is not refused when no two rows hold the same in the end. On PostgreSQL that takes a deferrable constraint, which is what AbcDw creates there.

A constraint is added and dropped on its own, on the Definition view under Constraints, which lists the table's key first, where what it would do is shown before it is done, and not while a refresh runs. It makes no revision, and each time is an entry in the history of the transformation, Constraint added or Constraint dropped, with what the constraint asked, who did it, when, and why, also once it is gone. AbcDw makes up the name a constraint has in the database and shows it nowhere, as for an index: a constraint is told by what it asks, such as `customer, region are unique together` or `amount is at least 0`. A table that no longer has a constraint it was given says so when it is compared with the database, and is not refreshed until the constraint is dropped here too or put back. The constraints are recorded in `transformation_registry.transformation_constraint`, `transformation_constraint_column`, and `transformation_constraint_target`, which a database that was set up before them gets by being set up again. The API gives them as `constraints`, adds one at `POST /api/transformations/{id}/constraints`, with `kind` `Unique` and `columns`, `kind` `Check` and a `condition`, or `kind` `ForeignKey`, `columns`, and a `target`, and drops one at `DELETE /api/transformations/{id}/constraints/{constraint}`, each with `?preview=true`.

A foreign key has every row refer to a row of a reference or of another transformation: the columns it names hold the key of a row that is there, or a row holds nothing in one of them. It refers to a key, all of it, with one column for each column of that key: the key of a reference, or of another transformation its merge key or, when it has one, its identity key. Not to the transformation itself, and not to columns a unique constraint keeps unique, because PostgreSQL does not let a foreign key refer to the deferrable kind of constraint AbcDw makes there. A column refers to a key column of the same kind and size, and since the columns of a transformation are what its SQL returns, one of another size is refused, not resized. It is told by what it asks, such as `customer_id refers to customer_id of transformation 'customers'`, and is added only when no row refers to a row that is not there. A refresh whose rows would refer to one fails, and the table stays as it was. A row that rows refer to cannot be deleted while they do, and nothing is deleted along with it. So a row of a reference that a transformation's rows refer to cannot be removed, and a reference they refer to cannot be dropped. A refresh of a transformation that would leave out a row that another's rows refer to fails, and says so: its input leaves out rows that rows of transformation 'sales' still refer to. When a customer leaves the source with their sales, a run refreshes the customers first, which fails, and skips the sales; refreshing the sales on their own then lets go of that customer, and the customers can be refreshed after them. A transformation with a foreign key to another depends on it as though it read it: it is refreshed after it, a refresh with what is upstream includes it, and the two cannot depend on each other in a circle, so a foreign key that would close one is refused, and so is a change of SQL that would. On the Dependencies view it is listed under what the transformation depends on, and drawn as an edge of the graph. A transformation that others refer to cannot be removed until their foreign keys are dropped, and when it is given an identity key, the foreign keys that refer to its merge key are taken off and put back under their names, to the merge key, which stays unique.

### Changing

A registered transformation can be given another name and description, other SQL, other incremental SQL, columns after the ones it has, and an identity key when it has none. A change to the SQL, the incremental SQL, or the columns, and being given an identity key, makes a new revision, and the SQL of every revision is kept. A change to the name or the description alone makes none, and is kept all the same, as an entry in the record of what was done to the transformation. Like a registration, a change is checked and planned without anything being changed, and it is refused when transformations would then read each other in a circle.

The ID cannot be changed. It is what the table is called, and what the transformations that read the table name. When columns are added, the views of the transformation's validations are made again from their SQL, so that one that selects every column of the table returns the new ones too.

The table keeps its rows through a change of the name, the description, the SQL, or the incremental SQL, through columns added after the ones it has, with nothing in them, and through an identity key it is given. What is recorded of the table goes on saying which revision produced its rows, until the next refresh brings it to what the new definition returns, as every refresh does. The rows the new definition still returns stay where they are.

Any other change clears the table: a column that is taken away, renamed, moved, or made to hold something else or to need a value, a column added among the ones it has, a merge key of other columns, an identity key that is taken away or renamed, and a column that must have a value added while the table holds rows. The change is refused unless clearing is allowed, and what it would clear is said first: on the page, the Change dialog shows it as warnings and its button becomes Change and clear; in the API, the preview of `PUT /api/transformations/{id}` lists it under `warnings`, and the change is made with `clearTable: true`. The table is then deleted and created again by its procedures, which the change makes again: with its constraints and indexes, but for those the new columns leave no room for, which go, each an entry of its own in the history, and with the views of its validations. The transformations whose rows refer to its rows through a foreign key, directly or through others, have their tables cleared first, each before any it refers to, and their foreign keys to it are put back once it is there again. The input views and validations of other transformations that read the table are made again, and their tables keep their rows. Every table that was cleared is empty until it is next refreshed, and the entry of the change says which tables it cleared, shown as Table cleared in the history. Until then each of those transformations stands as Cleared, whatever its last refresh did: in the list, where Cleared is one of the refresh statuses to filter by, and in its header, which says when, by whom, and by a change to which transformation. What checking its validations found is dropped with the rows, so they count as not checked until the refresh that fills the table checks them again. The API gives this as `cleared` on a transformation and on each entry of the list, null when it was not cleared or has been refreshed since. All of it happens in one step, or none of it does.

Such a change is refused, in words, when it takes away or renames a column that something else uses: the SQL of another transformation, a validation, or a foreign key of another transformation, which is also refused a key that is no longer one, or a column that would no longer match it. It is refused too while a view that AbcDw does not manage reads the table. Which columns a view reads is asked of the database. The procedures hold the whole table, so they are made again whenever an index, a constraint, or a validation is added, changed, or dropped. A database whose procedures were made before they held all of it reports them as out of date until it is set up again on the Administration page, and the record of the tables a change cleared is kept in `transformation_registry.transformation_change_clearing`, which a database gets by being set up again.

### Removing and comparing

A transformation cannot be removed while another transformation, a validation of another transformation, a view, or a foreign key reads its table. Removing one drops its five objects, the two of its incremental query when it has one, its validations with their views, and its record, and leaves what it read as it is. A dataset or a reference that an input reads cannot be removed either, on an engine that would let it go as well as on one that would not.

A registered transformation can be compared with the database, which says in words what no longer agrees: an object that is missing, an input view that returns other columns, reads something else, or is not the view the registered SQL defines, a table whose columns or key are not the registered ones, or whose merge key is no longer unique beside an identity key, and a procedure that is not the generated one. The identity key is looked for wherever it is in the table: first in a table that was created with it, and after the columns the table had in one that was given it later. Its validations are not part of the comparison: one whose view is gone or no longer works says so when it is checked. Of a transformation with incremental SQL, the view of its incremental query is compared as its input view is, and its upsert procedure as the other three are.

The three procedures are generated, and a later version of AbcDw can generate them differently, as it did when a load began to delete the rows its input no longer returns. So a database that held transformations before such a version has procedures that are no longer the generated ones, and those transformations are not refreshed until they are. Setting the database up on the Administration page makes them again: every procedure of a registered transformation that differs from what is generated for what is registered, because an earlier version wrote it, because it was changed by hand, or because it is missing. The page says how many procedures are behind and names the first of them, Set up shows what it would make again before it does, and the problem a transformation reports for such a procedure says where that is done. Nothing is made again while a refresh runs: setting up is then refused, and nothing of it is done. It changes no table and no input view: those are compared and reported, and not made again. The API gives the procedures that are behind as `outdatedProcedures` of `GET /api/administration/database/state`.

### The dependency graph

What each transformation reads is recorded when it is registered, and the graph is made of that record. A transformation is one thing in it, however many SQL objects it has. What it reads is a dataset, a table of a reference, or the table of another transformation. Datasets and references are only read there: nothing in the graph refreshes them.

The graph tells what a transformation is built on, directly or all the way up, and what is built on a dataset, a reference, or a transformation, which is what a change to it reaches. It gives the order to refresh in: each transformation after the ones it reads, and by ID where that leaves a choice, so the order is the same every time. It can also be asked how it would be with a transformation added or reading something else, which is how a circle is found before it is made.

The graph does not look at the database. Whether a transformation still reads what was recorded is what comparing it with the database tells.

The list of the Data Transformation page has four headings: Graph, Refresh, Transformations, and Metadata, in that order. The page opens on the graph. Transformations opens and closes the list of them, each with a dot before its ID for how its last refresh went, which says it in words when it is pointed at, and after its ID what its validations come to. The list can be narrowed to the transformations whose last refresh went one way, or whose validations come to one thing. Graph opens the whole graph: every transformation with what it reads, which the API gives at `GET /api/transformation-graph`, each saying how its last refresh went and, beside that, whether its validations come to Healthy, Warnings, or Invalid. It can be laid out across, with what something reads to its left, or down, with what it reads above it, and the browser remembers which. A box that is pointed at stands out with the arrows to and from it, and an arrow with the two boxes it joins. Refresh opens the two views of refreshing, Schedules and Runs: first the schedules, at `/data-transformation/schedules`, with the runs at `/data-transformation/runs`. Each run says whether it covered all, some, or a single one of the transformations, under Transformations, whether it was asked to refresh incrementally or by a reload, under Type, and how many transformations it covered. A run of several opens there to what it did to each of them, each that was not asked for marked as upstream or downstream, with which load it ran under Load, and a run of one names it and says what it did in its own row. A transformation that was reloaded in an incremental run says why when Reload is pointed at, and in words where the reason could not be told beforehand: that its table was empty, or its definition changed. From there a refresh is asked for as described under Refresh. Metadata opens what transformations are described with besides their definitions, at `/data-transformation/metadata`: the tags, as described under [Tags](#tags).

On the Data Transformation page a transformation has six views. Definition shows its name and its description, and under them its SQL, its incremental SQL when it has any, its columns, the indexes and the constraints of its table, and what it reads. Each of these but the last folds away under its heading, as the parts of a dataset's and a reference's definition do, and Add beside Indexes and Constraints works while the part is folded. Rows shows the rows its table holds, a page at a time, in an order that can be chosen, and filtered by its columns as the rows of a reference are, once there is more than one row. Validations lists its validations with how each stands, as described under Validations. Dependencies draws the chains it is part of, which is everything it is built on and every transformation built on it, with an arrow from what is read, or referred to by a foreign key, to what reads it or refers to it, and lists what it depends on and what depends on it one step away. A transformation there leads to its own dependencies, so a chain can be followed. Refreshes lists what refreshing it did, run by run, with how many rows its table held before and after. History has two parts that fold away. Definition lists what was done to it, the latest first: that it was registered, each change, and each index or constraint that was added to its table or dropped from it, with who did it, when and why. A change that made a revision shows its SQL, set against the SQL before, and the columns it gave the table, and a change to the name or the description shows what it was called and what it is called. Validation lists the validations it has or had, each with what was done to it, as described under Validations. The API gives the chains at `GET /api/transformations/{id}/graph` and the revisions at `GET /api/transformations/{id}/revisions`.

Every revision is kept in `transformation_registry.transformation_revision`, its columns in `transformation_revision_column`, and the name of its identity key, from the revision that gave it on, in `transformation_identity_column`. That table came later than the others, so a database that was set up before it is set up again, which creates it, before its transformations can be used. What is done to a transformation is kept as well, an entry for each time, in `transformation_registry.transformation_change`: that it was registered, and each change to it, with who did it, when, and why when that was said. An entry holds what the transformation was called from then on, its name and its description, and the revision it was at, whose SQL and columns are with the revision. So a change to the name or the description is an entry that leaves the revision as it was, and what a change did is read by setting its entry against the one before it. Saving a transformation as it already is keeps nothing. The entries go when the transformation is removed, with everything else that is recorded of it, so that it was removed is no entry. A transformation that was registered before entries were kept starts with one that says what it was called then, which it is given when it is next changed; its revisions from before that are kept as they were, each with who made it, when, and why, and without what it was called at the time. The API gives the entries at `GET /api/transformations/{id}/changes`, the latest first.

### Refresh

Refreshing is implemented in the core, on both engines, and in the API: one transformation, several that are chosen, either of those with every transformation they read (upstream), every transformation that reads them (downstream), or both, or all of them. A transformation that is taken along downstream is loaded from what the other tables it reads hold at that moment: what it reads beside the chosen ones is not refreshed unless it is upstream of them and that was asked too. The Data Transformation page starts refreshes, follows a run while it goes on, and can cancel it.

The page asks for a refresh with one button, Refresh…, on the page of a transformation and on the refresh history. It opens a dialog that lists the transformations to choose from, with the one whose page it was opened on chosen, or, from the refresh history, every one of them. It has two options, Include upstream and Include downstream, asks for the type of the refresh, Incremental, which is chosen when it opens, or Reload, and shows what the run will refresh, in the order it will take them, before it is started.

A refresh is recorded as a run, with one execution for each transformation it covers. Before anything is loaded, every execution is recorded as pending, in the order the dependency graph gives. The transformations are then refreshed one after another. One that reads a transformation that failed or was skipped in the same run is skipped, with the reason, and the ones that have nothing to do with it are refreshed all the same. A run failed when one of its transformations did.

The run is what was asked: what to refresh, by whom and why. Its executions are what came of it, one for each transformation, and each belongs to its run. A run says two things about itself: how many of the transformations it covers, and of which type it is. It covers all, some, or a single one. All when it covers every transformation there is: because everything was asked for, or because the several that were named, with what they read or what reads them where that was asked, are all of them. A single one when it covers one transformation that was asked for by name, also when no other is registered, and some when it covers several but not all. That is worked out from what the run records of what was asked and from how many transformations it covers, and is recorded nowhere by itself. A request to the API has to say either that everything is to be refreshed or which transformations are, so that one that names nothing refreshes nothing.

The type of a run is a reload or incremental, and is what was asked for the run as a whole. A reload brings each table to exactly what its transformation's SQL returns: rows are added, changed, and deleted. An incremental run adds and changes the rows that the [incremental SQL](#incremental-sql) of a transformation lets through, by its upsert procedure, and deletes none, which is what spares reading everything again. A run that is not told which is incremental: `type` is `Incremental` when a request to `POST /api/refreshes` leaves it out, and `Reload` is asked for by name.

Not every transformation can take an incremental refresh, so in an incremental run each transformation is looked at when its turn comes, and reloaded all the same in three cases. When it has no incremental SQL, there is nothing else it can do, so an incremental run of a deployment without incremental SQL is a reload of everything, as every refresh was before there were two types. When its table holds no rows, because it was never refreshed, a change cleared it, or its input returned nothing so far, since an incremental query that compares with what the table holds has nothing to compare with. And when the rows its table holds were not published by its current definition, because the definition was changed since, so that rows in the table may no longer be what it returns. Its execution says which load it ran, as `load`, and why it reloaded, as `reloadReason`: `NoIncrementalSql`, `EmptyTable`, or `DefinitionChanged`. So a run of several can be a mix, and its type is what was asked, not what each of them did. After a change to its definition a transformation is reloaded once, and refreshed incrementally again from the next run on.

Nothing else differs between the two. An incremental load is published in one transaction like a reload, is recorded as what the table holds now, refuses the rows a reload refuses, counts the rows it read, added, and changed, and has the transformation's validations checked against the whole table afterwards. What it does not do is delete: a row that left the source stays until a reload is asked for, which is what a reload is for from time to time. A transformation whose incremental view or upsert procedure no longer agrees with what is registered is not refreshed at all, whichever type is asked, as for its other objects. What a run was asked and which load an execution ran are kept in `transformation_registry.refresh_run_type` and `refresh_execution_load`, which came later than the tables of the runs, so a database that was set up before them is set up again, which creates them. A run from before is read as a reload, and its executions do not say which load they ran.

A transformation is published in one transaction: its load procedure runs, and what the table holds now is recorded, with the execution as succeeded. So the rows and the record of them are there together or not at all. Once its rows are published, its validations are checked against them, as described under Validations. What they find is recorded with the execution and stops nothing.

When the load refuses its input, the database refuses a value, or a statement takes longer than it is given, the transaction is undone. The table holds what it held, the record of what it holds has not moved, and the execution is then recorded as failed, with the reason, in a write of its own. A transformation that no longer agrees with the database is not loaded at all: its execution fails and says what was found.

A reload leaves each table it loads holding exactly what its input returns: the rows that left the input are deleted in the transaction that adds and changes the others, and when the load fails the rows that were there are there again. So a reload is no emptying of the table to fill it again, which would give every row a new place in it: a row that stays keeps its place and its identity key.

A run can be cancelled, from the process that runs it or from any other: a request to cancel is recorded in the database, and the process that runs the run looks for one every two seconds. The transformation that is being loaded is undone and recorded as cancelled, and so are the ones whose turn had not come. What the run published before that stays published.

The host answers a request for a refresh as soon as the run is recorded, with every execution still pending, and brings the run to its end afterwards. A host that is told to stop cancels the run it is at. Any other process that refreshes through the core, such as a command line, is held to the same lock and can be cancelled the same way.

One run runs at a time in a database, whichever host asks for it. A run holds a lock of the database's own for as long as it lasts, and a refresh that is asked for meanwhile is refused at once and told which run is in the way. Registering, changing, or removing a transformation shares that lock, so none of it can be done while a run is going on, and a preview says so. The database lets the lock go when the host that holds it stops. The run that was cut short is recorded as interrupted, with its executions that had not ended, when the next run starts and when a host starts.

For each transformation it is recorded which revision of its definition and which execution produced what its table holds, when, and how many rows that is. Its executions, whatever came of them, are its history, and each says which load it ran and how many rows it read, added, changed, and deleted. Each also says how many rows the table held before anything was done to it and how many when its rows were published, both counted in the transaction that loads the table. An execution that did not publish says what its table held when it looked, which is what it still holds, and nothing when it did not get that far. A run and its executions stay when a transformation is removed.

One statement of a refresh is given an hour unless the caller says otherwise, where other statements are given half a minute. What a refresh establishes is that each table agrees with what its input returned while it was read. It is no snapshot of several systems at one moment. A refresh runs when it is asked for, or when a [schedule](#schedules) says it is due.

A run says what it came to in a `summary`, for whoever wants to know how it went without reading every execution, such as a process outside AbcDw that started it. Such a process starts a run with `POST /api/refreshes`, reads `GET /api/refreshes/{id}` until its `status` is no longer `Running`, and then looks at two things. Whether everything was loaded is the run's `status`. Whether what was loaded is what it should be is in the summary's `validations`: a validation that did not pass leaves the run succeeded, since the rows are published all the same, and is counted there.

```json
"status": "Failed",
"summary": {
  "transformations": { "total": 12, "succeeded": 10, "failed": 1, "skipped": 1, "cancelled": 0, "interrupted": 0, "waiting": 0 },
  "validations": { "status": "Invalid", "checked": 31, "passed": 28, "warnings": 2, "errors": 1, "transformationsNotChecked": 0 },
  "notPublished": [
    { "transformationId": "sales", "status": "Failed", "reason": "Its input was refused. ..." },
    { "transformationId": "sales_by_month", "status": "Skipped", "reason": "sales, which it reads, failed in this run." }
  ],
  "validationProblems": [
    { "transformationId": "customers", "warnings": 0, "errors": 1 },
    { "transformationId": "orders", "warnings": 2, "errors": 0 }
  ]
}
```

The `status` of the validations is `Invalid` when one of severity error did not pass, `Warnings` when one of severity warning did not, and `Healthy` when the run has ended and every validation of what it published was checked and passed. It is null when the run checked none, or when none is known to fail and not everything has been checked, which `transformationsNotChecked` counts: transformations that published without all their validations having been checked, as when a run is cancelled meanwhile. It says nothing of a transformation that published nothing. Of a run that is still running the summary says what has come of it so far, and `waiting` counts the transformations that have not ended. The summary is worked out from the executions and kept nowhere. An outside process signs in with a token, as [API users](#api-users) describes.

A separate ingestion engine is not an initial requirement: a transformation reading a federated source can already materialize the result into a warehouse table. When ingestion is needed, its refresh operations should participate in the same execution graph and failure model.

Source freshness should be reported as live access or as of the most recent successful copy, as applicable. Published transformation freshness is tracked separately. No stronger cross-source consistency or historical reproducibility guarantees are assumed at this stage.

#### Schedules

A refresh can be scheduled: a schedule says what to refresh, which is what a refresh that is asked for by hand can be, of which type, incremental unless it says a reload, and when it is due, again and again, as a cron expression in the time of a time zone. So one schedule can refresh incrementally through the day, and another reload once a night to take away the rows that left the sources. The type is kept with what the schedule refreshes, and a schedule that was kept before schedules said it refreshes incrementally, as a run does that is not told. The API takes and gives it as `type`. The host starts the runs that are due. Schedules are the first tab of the Refresh page under Data Transformation, before the runs, and the agent proposes them in the chat.

The cron expression is the one of a Unix system: five fields for the minute, the hour, the day of the month, the month, and the day of the week, each `*`, a value, a range such as `8-17`, a step such as `*/15`, or a list of those. Months and days of the week can be named, as `JAN` and `MON`, and Sunday is 0 or 7. There are no seconds, no words such as `@daily`, and none of the letters other schedulers add. An expression that names days of the month and days of the week both is due on a day that is either, as cron has always had it. An expression is said in words wherever it is shown:

| Expression | In words |
| --- | --- |
| `0 6 * * *` | Every day at 06:00 |
| `0 6,13 * * MON-FRI` | Monday to Friday at 06:00 and 13:00 |
| `*/30 8-17 * * *` | Every 30 minutes from 08:00 to 17:59 |
| `0 2 1 * *` | On the 1st of every month at 02:00 |
| `0 6 1 * MON` | On the 1st of every month, and also on every Monday, at 06:00 |

A schedule names its time zone as the tz database does, such as `Europe/Oslo`, or `UTC`, so that six in the morning stays six in the morning when the clocks are changed. A time of day the clocks skip is due at the first moment after the gap, and one they show twice is due the first time only.

A schedule has an owner: whoever saved it last. A run it starts is started as theirs, and its comment says which schedule started it and when it was due. Saving a schedule as it already is changes nothing, and nobody's ownership. What was done to a schedule is kept with who did it, when, and why, and the schedule as it was from then on. A schedule names transformations that are registered when it is saved, and does not keep one from being removed afterwards.

The host looks through the schedules as it starts and every half minute from then on. Of the moments a schedule was due at since it was last saved, only the latest counts, and what came of it is kept, once for each moment:

| What came of it | When |
| --- | --- |
| Started | A run was started within a minute of when it was due. |
| Started late | A run was started later: it waited for another refresh to end, or no host was looking when it was due and it was found less than an hour late. |
| Waiting | Another refresh is going on. It is started when that one has ended, however long that takes. |
| Skipped | Its next moment came while it waited, the schedule was saved while it waited, or it was found an hour late or more. |
| Not started | Its owner is no longer a user, may no longer sign in, or has been made a consumer, or what it names is no longer there. The schedule stays as it is, and says so each time it is due, until someone saves it and so takes it over. |

So a schedule that is switched on again, or saved at ten, is not due for the six o'clock that has passed, and a host that comes back after a night does not start what the night missed. A moment that was waiting when its host stopped is found late like any other when a host comes back. What is recorded of a moment and the run that is started for it are written together, and only for a moment that still waits, so two hosts over one database start one run. Of the moments of a schedule the latest 500 are kept. The runs they started are kept like any other run.

On the page a schedule is created and changed in a form: what it refreshes, the cron expression, with a few to start from, and its time zone, which is chosen by typing a part of its name and is the browser's own to begin with. While the expression is typed the form says it back in words and as its next moments, which it asks the server for, so that the form, the agent, and what starts the runs never read an expression differently. Saving shows what the change does and asks why, like other changes, and says who owns the schedule from then on. A schedule in the list opens to the next five moments it is due at, in its own time zone, to what came of the latest twenty, each with the run it started or why it started none, and to its history: who did what to it, when, and why, with what each change changed. A consumer reads the schedules, and an engineer changes them.

| Request | What it does |
| --- | --- |
| `GET /api/refresh-schedules` | Lists the schedules, each with when it is due in words (`says`), when it is next due, who owns it, and what came of the latest moment it was due, and says whether this host starts schedules (`hostStartsSchedules`). |
| `POST /api/refresh-schedules` | Creates a schedule, with `id`, `cron`, `timeZone` (UTC when left out), and `all` or `transformationIds` with `withUpstream` and `withDownstream`, and optionally `description`, `isEnabled`, and a `comment` that says why. |
| `GET /api/refresh-schedules/{id}` | Reads one schedule, with its next five moments, what came of its latest twenty, and what was done to it. |
| `PUT /api/refresh-schedules/{id}` | Changes a schedule: it becomes what is given, whole, and whoever changes it owns it from then on. |
| `DELETE /api/refresh-schedules/{id}` | Removes a schedule, with what was done to it and what came of its moments. The runs it started stay. |
| `GET /api/refresh-schedule-times?cron=…&timeZone=…` | Says an expression in words and as its next five moments, and keeps nothing. What is no expression, or no time zone, is answered 400 with what is wrong. |

The three that change something say what they would do when asked with `?preview=true`.

A host that is given the setting `AbcDw:Schedules:Enabled` as `false`, which is the variable `AbcDw__Schedules__Enabled`, starts no refresh for a schedule, and says so in its log as it starts. That is for a host whose database is a copy of another deployment's, whose schedules are not its to run. A host that is told nothing starts them.

### Tags

A tag is a word that users make up to mark transformations with, such as bronze, silver, and gold for how far along the data of a table is. It has a name of at most 40 characters on one line, optionally a description, and optionally a colour: Red, Orange, Yellow, Green, Teal, Blue, Purple, Pink, or Gray. A tag says something to those who read it, and no behaviour depends on it. It is not a tag of incremental SQL, which is a place in the SQL of a transformation.

No two tags have names that count as the same, and names that differ only in their capitals do. A tag is kept under a number of its own, which it is given when it is created, so it can be given another name and stays the same tag. The tags are kept in `transformation_registry.transformation_tag`, each with who saved it last and when. What was done to a tag is not recorded.

The tags are defined on the Data Transformation page under Metadata: listed by name, each as it is shown, created and changed in a form that shows the tag as it will look, and deleted once what that does was looked over. Everyone who is signed in reads them, and an engineer changes them.

| Request | What it does |
| --- | --- |
| `GET /api/transformation-tags` | Lists the tags, in order of their names, each with its `id`, `name`, `description`, `color`, and who saved it last and when. |
| `POST /api/transformation-tags` | Creates a tag, with `name` and optionally `description` and `color`, and answers with it under the number it was given. |
| `GET /api/transformation-tags/{id}` | Reads one tag, by its number. |
| `PUT /api/transformation-tags/{id}` | Changes a tag: it becomes what is given, whole, and stays the same tag under another name. |
| `DELETE /api/transformation-tags/{id}` | Deletes a tag, and takes it from every transformation that is marked with it. |
| `PUT /api/transformations/{id}/tags` | Marks a transformation with the tags of the numbers in `tagIds`, and with no others, and leaves its definition as it is. `comment` says why. |

The four that change something say what they would do when asked with `?preview=true`. Asked so, deleting a tag warns which transformations lose it. Each tag in the list also says how many transformations it marks, as `transformationCount`.

A transformation is marked with any number of tags. Its tags are said with it, as `tags`, by `GET /api/transformations` and `GET /api/transformations/{id}`, in order of their names. They are set in three ways:

- with its definition: `POST /api/transformations` and `PUT /api/transformations/{id}` take `tagIds`. Left out, a new transformation has none, and one that is changed keeps the ones it has;
- by themselves, with `PUT /api/transformations/{id}/tags`, which can be done while a refresh runs, since a refresh does not look at tags;
- by deleting a tag, which takes it from what it marked.

Giving a transformation a tag or taking one away makes no revision. It is kept in the record of the transformation's changes, with who did it, when, and why: tags that are said with the definition are part of the entry that says it was registered or changed, and a change to the tags alone is an entry of its own, of the kind `TagsChanged`. An entry names the tags, under `tagsAdded` and `tagsRemoved`, by the names they had then, so it says the same once a tag has another name or is deleted. A transformation that loses a tag because the tag is deleted gets such an entry too.

On the Data Transformation page, the Definition tab of a transformation says its tags under its description, with a pencil that opens the tags there are to tick, and takes why. The form that registers and changes a transformation has the same choice. The list can be narrowed to the transformations of one tag, beside the two ways of standing, and its search finds a transformation by the name of a tag as well. In the graph, of all the transformations and of one, a transformation that is marked has its tags under its name, each in its colour, in a box that is taller for them. Tags that do not fit beside each other are counted at the end of the line, and all of them are named when the box is pointed at. The History tab says which tags each entry gave and took. Under Metadata, each tag says how many transformations it marks, and deleting one says which lose it before anything is done.

### Validations

A validation is a check that a person writes on the rows of a transformation: one SELECT statement, in the engine's own SQL, that returns what fails it. It passes when the statement returns no rows. A validation has one of two levels, which says what a row it returns stands for:

| Level | A row it returns is |
| --- | --- |
| Row | A row of the transformation's table that fails the check. |
| Aggregate | Something that is wrong with the rows of the table taken together. |

For example, `sales_orders` could have these validations of rows:

| Validation | SQL |
| --- | --- |
| 2: Paid is not more than the amount | `SELECT order_id, amount, paid FROM warehouse.sales_orders WHERE paid > amount` |
| 3: Every order has a customer | `SELECT o.* FROM warehouse.sales_orders o LEFT JOIN warehouse.customers c ON c.customer_id = o.customer_id WHERE c.customer_id IS NULL` |

An aggregate validation aggregates the rows and keeps what fails, which is what `HAVING` is for. So it follows the same rule: what it returns is what fails. With `GROUP BY` it returns the groups that fail. For example:

| Validation | SQL |
| --- | --- |
| 1: Has rows | `SELECT COUNT(*) AS row_count FROM warehouse.sales_orders HAVING COUNT(*) = 0` |
| 4: The newest order is of today | `SELECT MAX(ordered_on) AS newest FROM warehouse.sales_orders HAVING MAX(ordered_on) <> CURRENT_DATE` |
| 5: No customer has more than 100 orders | `SELECT customer_id, COUNT(*) AS orders FROM warehouse.sales_orders GROUP BY customer_id HAVING COUNT(*) > 100` |

A condition on an aggregate of no rows is not met. While the table is empty, the newest order is not known, `MAX(ordered_on) <> CURRENT_DATE` returns nothing, and validation 4 passes. Has rows is what finds the empty table. A validation that is to find it by itself adds `OR MAX(ordered_on) IS NULL`. A validation that compares with the clock says what was so when it was last checked.

Every transformation is given Has rows when it is registered, as validation 1 and as an error. Its table is empty until the first refresh, which is when the validation is first checked. From then on it is a validation like any other: it can be made a warning, given other SQL, or removed, and one that is removed does not come back.

Each validation is kept as a view in the `validation` schema, named after the transformation, the validation's level, and its number: `validation.sales_orders__r0002` for a validation of rows, and `validation.sales_orders__a0001` for an aggregate one. The two levels share one run of numbers. A transformation can have up to 1,000 validations at a time. A number is given once: a validation that is removed keeps its record and its number, and the next one gets a number of its own, up to 9999. The level is chosen when a validation is added and cannot be changed afterwards.

A validation reads the table of its transformation. One of rows also returns that table's merge key columns, so that each row that fails can be told from the others, and whatever else it returns is shown with the row. An aggregate one returns what it likes, such as the number it found wanting and what it grouped by. Whether its SQL aggregates is not looked at: the level decides only that the merge key columns need not be returned. Beside the table a validation may read what an input may read: registered datasets, references, and the tables of other transformations. Before it is saved, the database is asked what the SQL returns and what it reads, as it is of an input.

A validation is an error unless it is said to be a warning. Checking a validation counts the rows its view returns: it passed when there are none and failed when there are some. One whose rows could not be counted, because the database refused the statement or it took more than five minutes, is recorded as broken, with the reason, and counts as not passing. Taken together, the validations of a transformation give it a status:

| Status | When |
| --- | --- |
| Healthy | Every validation passed. |
| Warnings | A warning did not pass, and no error is known not to. |
| Invalid | An error did not pass. |

A transformation without validations has no status, and neither has one where nothing is known to fail while a validation has yet to be checked, which is how a transformation stands from when it is registered until it is first refreshed.

A refresh checks the validations of each transformation once it has published its rows, one after another, and records with the execution how many there were and how many warnings and errors did not pass. A validation that fails stops nothing: the rows stay published, the execution stays succeeded, and the transformations that read the table are refreshed. A check can also be asked for by itself, though not while a refresh runs, and adding or changing a validation does not check it. Every check is kept, with what it found and the execution it followed.

A run that is cancelled while it checks validations has published the rows of that transformation, and they stay published. The checks that were made stay, the rest are not made, and the execution then says nothing of how its validations went. The transformations whose turn had not come are cancelled. When there were none left, the run is recorded as succeeded, since it published everything it was to publish.

What a check found holds for the rows as they were. It no longer holds once the SQL of the validation is changed, or once the rows of its transformation are published again, and from then until it is checked again the validation counts as not checked. A validation that also reads the table of another transformation is not checked again when that other table is refreshed.

A validation can be compared with the database, like a transformation: it says in words when its view is missing, no longer reads the transformation's table, reads something a validation cannot read, or, for a validation of rows, no longer returns the merge key columns. Saving a validation again makes its view again.

What is done to a validation is kept, an entry for each time: that it was added, each change to it, and that it was removed, with who did it, when, and why when that was said. Every entry holds the validation whole as it was from then on, its name, its description, its severity, and its SQL, so what a change did is read by setting its entry against the one before it. A change to the name, the description, or the severity is an entry like a change to the SQL. It makes no revision: the revision counts the versions of the SQL alone, which is what a check says it checked, so such a change leaves what was found standing. Saving a validation as it already is keeps nothing, and leaves when it was last changed as it was. The entries of a validation stay when it is removed, and go when its transformation is removed. A validation that was added before entries were kept starts with one that says what it was then, which it is given when it is next changed or removed. In the History of a transformation, under Validation, each validation it has or had is a group that folds, the one something was done to last first, with its entries inside, the latest first: a change shows what it changed, as it was and as it is, and sets changed SQL against the SQL before.

The API has the validations of a transformation under `/api/transformations/{id}/validations`:

| Request | What it does |
| --- | --- |
| `GET` | Lists the validations, each with the check that holds for it, and how they stand taken together. `?removed=true` lists the removed ones as well. |
| `POST /inspect`, `POST /inspect/rows` | Says what SQL returns and reads and whether it can be a validation at the `level` the request names, and runs it for the first rows it returns now, without saving anything. |
| `POST` | Adds a validation, which gets the next number. Its `level` is `Row` unless the request says `Aggregate`. `?preview=true` shows what that would do. |
| `GET /{number}` | Reads a validation: its definition, what its view returns and reads, how it stands, and what no longer agrees with the database. |
| `PUT /{number}`, `DELETE /{number}` | Changes or removes a validation. `?preview=true` shows what that would do. Why is said as `comment`, in the body of a change, as it is when a validation is added, and as `?comment=` of a removal. |
| `POST /{number}/check`, `POST /check` | Checks one validation, or all of them, now, and answers with what was found. |
| `GET /{number}/rows` | Reads a page of the rows it returns now, which are what fails, sorted and filtered as the rows of a transformation are. |
| `GET /{number}/checks` | Reads a page of the checks that were made, the newest first. |
| `GET /{number}/changes` | Reads what was done to it, the latest first: that it was added, each change, and that it was removed, each with who, when, and why, and the validation as it was from then on. |

A transformation says how its validations stand at `GET /api/transformations` and `GET /api/transformations/{id}`. An execution of a refresh run says how they went when it had published the rows, and `GET /api/transformations/{id}/executions/{executionId}/validations` lists what was found of each of them then.

On the Data Transformation page the validations of a transformation are a tab of it, and everything about them happens inside that tab, with the transformation in view above. The tab lists them, the ones that do not pass first, each with its level, its severity, how it stands, how many rows it returned, and when it was last checked, and all of them can be checked at once. A validation opens there to what it returns now, a page at a time, sorted and filtered like the rows of the transformation, and to its definition and the checks that were made of it. From there it is checked, changed, and removed. The form for a validation has its name, what it is for, its level, whether it is an error or a warning, and the SQL box of a transformation, which starts with a statement over the transformation's table that suits the level. Preview asks the database about the SQL, which has to be done before it can be saved, and shows what it returns, what it reads, and what fails now. It can be asked again whenever the SQL is edited. Saving shows its steps first, and a validation that was saved with other SQL is checked right away. The transformation says Healthy, Warnings, or Invalid beside its name, and the tab says how many validations do not pass. Each execution of a refresh run says what the validations came to and how many did not pass, and leads to them.

Validations of both levels are implemented in the core, on both engines, in the API, and on the Data Transformation page. Validations of datasets and references are planned: a validation is recorded by the kind and the ID of what it checks, so they need no change to the record.

## Semantic queries

A question to the semantic layer is written in its terms: populations, segments, attributes, and fields, never tables or columns. `SemanticQuery.Describe` checks a query against the model and tells what the answer will look like, with no database, no host, and no mapping involved. It can also be bound to the data it is mapped to, which gives a plan of what would be read and reads nothing. And it is answered from a database a page at a time, each node when it is asked for: see [Reading a query from the data](#reading-a-query-from-the-data). The code is in `src/AbcDw.Core/Semantic/Query`.

A query is a tree of nodes with one root. A node asks a population, which is every one of its entities, named by its plural ID as `{"population": "calls"}`, and is of one of two kinds. A node of `members` gives a row for each member and says the `fields` to show, each an entity field or the way to one, such as `person.name`. An `aggregate` node gives a row for each combination of the values of its `segments`, or one row when it names none, and says the `attributes` and the `calculations` to show. It can also say `subsets` to count: each, an `id` and the `subset` it names, gives how many of the members of the row that subset of the population holds, zero where it holds none, after the node's other outputs. Which entities are asked and which kind of rows comes back are two things: the hot leads, which are the calls a filter lets in, are asked for as members, or counted by state, the same way all calls are. Every node has an `id` that no other node has, and every output an `id` that no other output of its node has, so the two together name one column whatever it is called where it is shown. A node can say a `filter`, an expression about one member that is true or false, which is how some of the entities of a population are asked for, and `sorts`, each an `output` and a `direction`.

```json
{
  "root": {
    "id": "countries", "kind": "aggregate", "source": { "population": "calls" },
    "segments": [{ "id": "label", "segment": "country" }],
    "attributes": [{ "id": "calls", "attribute": "total-calls" }],
    "calculations": [
      { "id": "hot", "measure": { "attribute": "total-calls", "scope": "current", "filter": "equals(status, \"hot\")" } },
      { "id": "hot-rate", "divide": [
        { "attribute": "total-calls", "scope": "current", "filter": "equals(status, \"hot\")" },
        { "attribute": "total-calls", "scope": "current" }
      ] }
    ],
    "children": [{
      "scope": "parentMembers",
      "node": {
        "id": "calls", "kind": "members", "source": { "population": "calls" },
        "fields": [{ "id": "call-id", "path": "id" }, { "id": "person", "path": "person.name" }]
      }
    }]
  }
}
```

A child is asked again for each row of the node above it, and says where its members start from. With the scope `parentMembers` they are the members of that row: those under its segment values, or the one member it is. The child asks the same population, and its own filter narrows them further. With the scope `related` they are what the row leads to `through` one field of its entity, a field that leads to one entity or to many: the orders of the customer the row is, or the open ones among them where the field has a filter. Such a row is one member, and one field is followed at a time, so nothing is joined that the query does not state. Children of one node do not see each other: what one filters is nothing to the next.

The members of a row are what is left after everything that narrows them, and all of it holds together: what the expression of a field that was followed takes of them, the filter of each node, the values of each row above, and what the context gives. A measure is an attribute with the members it is worked out over. `current` is the row itself. `parent` is the row above, as that row has its members: without the filter and the segments of the node below. `total` is the row with every grouping taken away, its own and those above, and every filter kept; under a field that was followed, it is everything the row above leads to through that field. A measure can say a `filter` of its own, an expression about one member that is true or false, which counts only the members it is true for among those of the scope and never adds any: the hot leads of a state are `total-calls` with the filter `equals(status, "hot")`. A calculation is one measure, or one measure divided by another, which gives a number such as 0.25 and nothing where it would divide by nothing or by zero. A rate is so worked out from two counts, each counted where it says, and never from the rates of the rows below.

What narrows a query from outside is given beside it and is no part of it: a `QueryContext` with `restrictions`, which hold wherever the query is shown, and `filters`, which the person looking at it has set. Each has an `id`, the `entity` it is about, by the singular ID, and a `condition`. Both are about the entity of the root, and narrow everything below it, totals included. Which rows are opened and which page is shown are neither in the query nor in the context.

A context can also hold `pathFilters`, which narrow what the members lead to: a `QueryPathFilter` with an `id`, the fields it is followed by as `through`, a `condition`, and `requireMatch`. The way is named and never found. `through: ["orders", "lines"]` with the condition `equals(product.code, "W")` narrows the lines of the orders of a customer to those of one product, and nothing that reaches lines or products by another field. Each step is a field that leads to many entities, of the entity the step before leads to, starting from the entity of the root. The condition is about one member of the collection the last step leads to: it reads what that member has and what the member leads to one of, as `product.code` does, and no other collection.

| A path filter | Narrows |
| --- | --- |
| The collection its path ends at | To the members that meet its condition |
| A collection on the way | To the members that still lead to one that is left: an order with no line left is no order of its customer |
| The members of the root, with `requireMatch` (the default) | To those that have a member left in the first collection. Without it they keep their rows, with a count of zero and nothing for a sum |
| A field that an expression works out, such as `open-orders` | By what names it, and by what names a field it is worked out from: what is said of `orders` holds for the open orders too |
| A field that another is worked out from | Not at all: what is said of `open-orders` leaves `orders` as they are, also where an expression written elsewhere takes the open ones of them |

Paths that start with the same fields meet at the same member: a period on `orders` and a product on `orders`, `lines` are met by one order that is of the period and has a line of the product. Where several name the same first field, a member of the root needs one left if any of them asks for a match.

A description says what was found. `PathFilters` has each filter with its fields, the entity that has each, where it leads, and the fields it is worked out from. Each node has `Paths`, the filters that apply to what a member of the node leads to, with the fields still ahead, and the field a filter was inherited from where the node was reached through a field worked out from the one the path names. The members of a node say the filters whose condition they meet as `PathFilters`, and the collections they need a member left of as `Matches`. A path filter goes unchanged to a child of the members of a row, a step further to a child that follows a field on its path, and nowhere through a field that leads to one entity. Every path filter is checked, whether or not the query reads what it narrows.

A path filter is planned. Binding finds every one in the data, whether or not the query reads what it narrows, so that one that cannot be found is in the way and what it reads is among what the plan was made from.

| What a path filter narrows | How a plan has it |
| --- | --- |
| The members a row leads to through a field on its path | A read of those members beside the row, which says the filters that narrow it and the conditions every member meets before anything is made of them: the condition of each filter whose path ends there (`PathFilter`), and that a member leads to at least one member left of each collection a path goes on through (`PathMatch`) |
| Two fields that the same filters reach, as `orders` and `open-orders` under a filter on `orders` | One read, as without filters: each total takes its own members of what is left |
| Two fields that different filters reach, as `orders` and `open-orders` under a filter on `open-orders` | Two reads of the same relation, each with its own conditions, so that no column changes another, in whichever order they are asked |
| What a field takes of its members, and what it adds up | Found among the members that are left: a large order is one with more than one line left, and comes to what those lines come to |
| The members of the root, where a filter asks for a match | A condition of the members, which goes with them into totals, ranks, the rows above a page, and a query that shows nothing of the collection |
| A page of what a row leads to | The same conditions as the read beside the row: a row opens into the members its totals were made of |
| A restriction of the context | Found with no path filter applied: what the application requires is about the data as it is, read beside what was chosen |
| A field behind an entity the row leads to, as the revenue of an order's customer | Not narrowed: a path is followed from the row itself |

A plan that a path filter narrows is read like any other, in one statement for a page. What a filter leaves of the members a row leads to is asked where those members are read, before anything is made of them. Where members need one left, the read of them is joined so that a row without one is left out: nothing is counted for it and nothing compared, and a count of the customers that shows nothing of their orders joins the orders that are left, grouped by their customer, and reads nothing else of them. A selection is a value the statement is sent, and is no part of what is written. The engines are asked the cases the tests keep in `tests/AbcDw.Core.Tests/Semantic/Paths/Fixtures/filter-cases.json`, fifteen selections over four customers, each with the customers that are left, the orders and lines each branch opens into, and what all customers come to, and are held to the same answers and to the statements kept beside the tests. A second set of tests asks what those cases do not reach, over the same customers with returns and tickets beside their orders: an order of nobody, an order with no line, two lines of one product in an order, a line of no product and one of a product that is not among the products, a branch on no path, a query that shows nothing of the orders, the columns the other way round, rows ordered and paged by what a selection leaves, a rank among the members that are left, products the consumer may not read, and a row above that is no row under the selection.

A row is opened under the selection it was read under. The mark of a page is another for another selection, another way, or another answer to whether a match is needed, so a row read under one is `StaleRequest` under another, and the rows above a page are asked about under the same path filters as the page.

The description has a node for each node of the query: its entity, by the singular ID, what it gives a row for, the nodes a row is under, what tells one row from another under the same row above (the segment values of an aggregate row, the key of the entity for a member, shown or not), the members its rows are made from, and its columns. A column says its kind or the entity it holds, its forms, and whether it can be empty, which only a key field of the member itself and a count cannot. A field of a member that comes to what is said of all the entities the member itself leads to, by a way through a field that leads to many such as `orders.order-count` or as a field that is worked out as such a way, says so as `related`: the field, the attribute and the population that declares it, and the members it is over. Those start from the row through that field, which leads to all that lead back or to those its expression takes, and nothing else narrows them but a path filter of the context that goes through the field: the filter of the node, and the restrictions and filters of the context, say which rows there are. A count of them is a number for every row, zero where a row leads to none, and is said to be never empty by whichever way it is asked: through the field to a count their population says, as `orders.order-count` and `orders.open-orders.order-count`, or as a field of the member that an expression works out as a count, as `orders.count()` and `orders.where(is-open).count()` are. A count behind a field that leads to one entity, such as how many orders the customer of an order has, can be empty: an order with no customer has nothing there. A calculation with a count in it is told as any calculation. It also says where it comes from: for a segment and an attribute the population that declares it and whether an expression works it out, and for a measure its filter and the members it is over. A field with no expression is described all the same, and has nothing to be worked out from: a description promises the shape of an answer, not that a database can supply it.

```csharp
var query = SemanticQueryDocument.ReadQuery(json, out var errors);           // null, with errors, when the text is no query
var description = query.Describe(model, context);                            // against the model alone
var answer = SemanticQueryDocument.Write(description);                       // the description, or what is wrong, as JSON
```

Everything that is wrong with a query is told at once, each with a code that stays the same, the path to where it is, the node, and a sentence that names what was asked for:

```json
{
  "errors": [
    {
      "code": "UnknownSegment",
      "path": "$.root.children[0].node.segments[0].segment",
      "node": "regions",
      "message": "Node 'regions' asks for segment 'region', which population 'calls' does not have."
    },
    {
      "code": "ParentScopeAtRoot",
      "path": "$.root.calculations[0].measure.scope",
      "node": "countries",
      "message": "A measure of node 'countries' is over the row above, and the root of a query has no row above it."
    }
  ]
}
```

The codes are the constants of `QueryErrorCode`. Some are of the text as it is read, such as `MissingKind`, `UnknownKind`, `UnknownProperty` for a node of members that says segments, and `InvalidSource` for a source that does not name a population as `{"population": …}` does. The others are of the query against the model, such as `UnknownPopulation`, `InvalidPath`, `MultiValuedField`, `DuplicateNodeId`, `DuplicateOutputId`, `FilterNotBoolean`, `IncompatibleChildSource`, `RelatedFromAggregate`, `UnknownRelationship`, `InvalidSort`, `NonNumericDivision`, and `ParentScopeAcrossRelationship`. A path into the context starts with `$context`. What is wrong with a path filter says the filter, the step, and the entity the step was followed from, at a path such as `$context.pathFilters[0].through[1]`: `EmptyPath` for one that names no field, `UnknownPathStep` for a field the entity does not have, `PathStepNotCollection` for a value or a field that leads to one entity, and `PathConditionAcrossCollection` for a condition that reads another collection, by a name, behind a field that leads to one entity, or in the expression of a field it reads. That a database cannot supply what a query rightly asks for is not among them.

Not said by a query yet, and refused where it is tried: a field of a member that holds a list or a map, which belongs in a child node; a calculation on a row of a member; a calculation over other calculations; a formula as text; and a measure over the row above across a field that was followed. The fixtures the tests read are in `tests/AbcDw.Core.Tests/Semantic/Query/Fixtures`: the query of calls by country, state, and call with its description, the members of the hot leads with theirs, the rows the first is to give over ten calls, the customers with what each has of all its orders and of its open ones, with its description and the rows it is to give over three customers and five orders, and the same customers a level further down, with what the lines of their orders come to and what all customers come to together, with its description and the rows it is to give over those customers and orders and seven lines. A test works each set of rows out again from what they are of, one level at a time, and the engines are asked the same queries and held to the same rows. The customers and their orders are read through the API too, as a page of the query, as the list the server makes of them, and as the one table of a report, and in a browser, on the Entities view and in the preview of a report, each held to the rows kept.

### Finding a query in the data

A query that is described can be bound: `SemanticQuery.Bind(layer, catalog, context)` finds everything it asks for in the data and gives a plan, or tells what is in the way. A plan says, for each node, the relation and the columns it reads, the rows that count for each value, and what a row is told by. It holds no SQL and no row is read to make it: what turns one node of a plan into a read, on PostgreSQL and on SQL Server, is under [Reading a query from the data](#reading-a-query-from-the-data). The code is in `src/AbcDw.Core/Semantic/Binding` and `src/AbcDw.Core/Semantic/Planning`.

Binding takes the model and the mappings as they stood at one moment, the context, and a `BindingCatalog`: the relations a query may be read from, each with its columns, the keys the database holds it to, and whether the role queries are read as can read it. The catalog is the only place a table comes from. A query names none, and a population that is mapped to a relation the catalog does not have is not read, whatever schema it is in: the relations of a catalog are the tables of transformations, the references, and the datasets of data sources, as AbcDw has them registered. The query is described first, from the same model and context, and a query that is wrong as a query is told as `Describe` tells it, with nothing looked for. No description and no plan is taken from the caller.

The description says which members each row and each measure is made from, by the fields that were followed, the IDs of restrictions and filters of the context, of nodes, and of the rows above. Binding puts each back to what it names and applies every one: what the expression of a field that was followed takes as the model states it, a restriction as the application requires it, a filter as the person set it, the filter of a node, the filter of a measure, and the values of the rows above as parameters, which are asked for when a node is read. The five kinds of condition stay apart in a plan, each named by where it is written, and no measure is without the restrictions, whatever it is over. A value an expression states is held as a parameter and is written into no statement and no text of a plan.

A field is found in the column its population's mapping names, and a path such as `person.country` joins the relation of the population it goes through, on its key. The same way from an entity is joined once in a node however often it is gone, so the country and the state of a person are read from one join, and two fields that lead to the same entity are two joins. A join keeps every row: a call with no person has nothing for the person's fields, and is its own group where it is grouped by one. For that to count each entity once, each relation a node reads has to hold one row for each key and none with an empty key. A plan says so for each as a key check, with how it is known: the database holds the relation to it, by a primary key or a unique constraint over columns of the key where every column of the key is one that cannot be empty, or nothing does, as with a view or a key with a column that may be empty, and whatever reads the plan is to check it first against the same rows it reads. A relation with neither a key nor a way to be checked is not read.

What is said of all the entities of a population, over the members a row leads to, is one value of the row: `orders.total-amount` for a customer, the total of its own orders. A field of the customer that is worked out as that way, `spend`, is the same value, and a plan has the two as one thing, so they cannot come apart. A plan has it as something worked out beside the row, once for each field that leads back by a relation field however much is asked of it and however often: the relation of the members, read under names of its own (`r1`, and `r1j1` for what is joined to it), the column by which a member names its row set against the key of the row, and each aggregate once, with the conditions it is over. The members are those that lead back to the row, and nothing else narrows them. A field that an expression works out, as the open orders of a customer are `orders.where(is-open)`, is read where the field it starts from is: what it takes them by is a condition of each thing that is asked through it, so the orders of a customer are read once for all of them and for the open ones. A filter or a restriction of the node says which rows there are, and takes no order away from a customer: a period of orders is said by a field of its own whose expression takes the orders of the period, beside the one that leads to all of them. Two fields that each lead back by a relation field are two of these, each over its own members, also where both read the same relation. An order that names no customer is among the orders of none. A row that leads to no member keeps its place, with zero for a count and nothing for anything else. The key of the members' relation is a key check of its own, like that of any relation a node reads.

The members a row leads to are read as the rows of a node are: a relation with one row for each member, what is joined to it, and what is worked out beside each member from the members that member leads to in turn, under names that say where they stand (`r1r1` beside `r1`). So what an aggregate takes from each member is whatever a plan has for the member, a column or not. What all orders are worth, `members().sum(worth)`, where the worth of an order is `lines.total-value`, is for a customer the total of what each of its orders has of its own lines. Each level is taken together for its own rows before the next: the lines for each order, and only then the orders for each customer. A count of orders is of orders however many lines they have, an average is over orders, and an order with no line is one of them, with zero lines. What a field takes some of them by is bound the same way, so the large orders of a customer can be its orders of more than one line, and a customer has a count of those. Every relation on the way down has its key made sure of at the level it is read at.

What a row has of its members is also what the rows are made one of by. `members().sum(spend)` over the customers adds up what each customer's orders come to: for all customers, for each row of a segment, over the row above, or over all rows, with or without a filter of the measure's own. The average is over the customers that have a spend, and one with no order is no part of it. An order that names no customer is in no customer's spend, so it is in none of this, though it is among all orders. A definition that would come back to itself by such a way, as the size of a team worked out from the sizes of the teams below it, is refused when a model is checked, and is never followed without end when a plan is made of a model that was not: `CircularDefinition` tells it.

The value is a value of the row like any other. It is shown, compared in a restriction, in a filter of a node or of a measure, and in the condition a field takes some entities by, ordered by, grouped by as a segment, taken a part of where it is a date, and ranked by: a rank is among the rows that are left after every condition, as it is for a column. What narrows a query from outside is still about the entity of its root: a condition about the orders, given with a query of customers, is refused as it was, as a restriction and as a filter, and is never taken for a condition on the orders a customer leads to. A report asks for it as for any field of a member, with no word of its own for it: a table of customers lists what each spent, a customer with no order with 0 orders and no amount.

| Of the members a row leads to, a query can ask for | How a plan has it |
| --- | --- |
| An attribute that is `members().count()` | Planned, zero for a row that leads to none |
| An attribute that is `sum`, `average`, `minimum`, or `maximum` of one thing each member has | Planned, nothing for a row that leads to none, or to none that has a value |
| An attribute that is an expression of several of those, of what else the population says of all its entities, and of stated values, as `divide(total-amount, order-count)` | Planned: the expression as a value of the row, with each thing the members come to worked out beside the row once, whichever attributes ask for it |
| What an expression makes of them itself, as `orders.count()` or `orders.where(is-open).sum(amount)` | Planned as one thing they come to, over those of them that meet the conditions it takes |
| An attribute read off some of them, as `orders.open-orders.total-amount` or `orders.where(is-open).total-amount` | Planned: every piece of the attribute over those a subset or a `where` takes |
| It through a field that an expression works out, as `open-orders.total-amount` | Planned over what the field it starts from leads to, with what the expression takes as conditions |
| Either by the way through the field, by a field of the row's entity worked out as that way, or by a field worked out as that field | Planned as the one thing they come to |
| The same thing over the same members by more than one of these | Planned once: its conditions tell it from another, in whatever order they were taken |
| It as an output, in a condition, in an order, as a segment, as the year or month of a date, or in a rank | Planned, as a value of the row |
| It added up or averaged over the rows, or the smallest or largest of it, as `members().sum(spend)` | Planned: that aggregate over the rows, of what is worked out beside each |
| What the members have of the members they lead to in turn, by what an attribute adds up or by the condition a field takes some of them by | Planned: worked out beside each member, before the members are taken together for the row |
| It of an entity the row leads to, as the spend of an order's customer | Planned: the entity is joined, and its members are set against its key. A row that leads to no such entity has nothing, also for a count |
| A second such field as a step of the same path, as `orders.lines.total-value` | Refused as a path: what is said of all the entities of a population is where a path ends |
| What is said of all the entities of a population, or a field that leads to many by an expression, worked out from itself by such a way | `CircularDefinition` |
| It from a row that more than one value tells apart | `CompositeRelationTarget` |
| An attribute with no expression | `AttributeNotWorkedOut` |

| A query can ask for | How a plan has it |
| --- | --- |
| A field of a member, or the way to one through fields that lead to one thing | The column, with the joins on the way |
| A field that leads to one thing | The column that holds that thing's key |
| A field that is worked out as the way to another field | What that way is bound to, as the kind the field declares |
| A field that a calculation or a condition works out | Its expression, with every field it names found from the entity the field is of, as the kind the field declares |
| What is said of the members a row leads to, as above | A value of the row, worked out beside it from those members |
| A stated value of any kind but JSON | A parameter of its kind |
| `equals`, `not-equals`, `less-than`, `less-than-or-equals`, `greater-than`, `greater-than-or-equals`, `and`, `or`, `not` over those | The same function over what they are bound to |
| `add`, `subtract`, `multiply`, `divide` over those, and over each other | The same function over what they are bound to, of the kind the function gives for the kinds that go in: a whole number for whole numbers that are added, subtracted, or multiplied, and a number that may have a fraction otherwise |
| A segment with an expression of the above | What a row is grouped by and told by, which may be nothing |
| An attribute that is `members().count()` | A count of the rows that count for it |
| An attribute that is `sum`, `average`, `minimum`, or `maximum` of one of the above | That aggregate over the rows that count for it, from their own values |
| An attribute that is an expression of several such aggregates, of what else the population says of all its entities, and of stated values | The expression, with a measure for each aggregate in it, all of them over the same rows |
| An attribute that takes some of the members first, as `members().where(is-open).count()` or `members().open-orders.total-amount` | A measure over the same rows with the condition as its own, so that what stands beside it in the expression counts its own members |
| A measure over the row itself, the row above, or all rows, with or without a filter of its own | The same aggregate with its own rows: once for each row of the node, or once for all of them |
| A division of two measures, either of which may be such an expression | The two kept apart, each over its own rows, divided last |
| A child of the members of a row, or of what a row leads to through one field | The values of the row above as parameters, or the key of that row set against the column that leads back to it, with what an expression takes of them where one works the field out |
| A key of several fields for the population a node asks | Every key column, as identity and as parameters below |

What a plan cannot have is told, and nothing is left out of a plan to make it fit. `PopulationNotMapped`, `FieldNotMapped`, `ColumnMissing`, and `IncompatibleColumnType` say what a mapping lacks or what the data no longer is. `DatasetNotEligible` and `DatasetNotReadable` say a population is mapped to something a query does not read or the role cannot read. `UnprovenKey` says nothing holds a relation to one row for each key and it cannot be checked. `AttributeNotWorkedOut` and `SegmentNotWorkedOut` say a field has no expression, so nothing says how it is worked out from the members. `UnsupportedExpression` says an expression reads a list or a map, or searches a text for another that is not written out. `CompositeRelationTarget` says a field leads to an entity that more than one field tells apart, which is also what keeps the first part of such a key from being taken for the whole. `CircularDefinition` says a field, what a population says of all its entities, or a field that leads to many by an expression is worked out from itself, which a model that was checked never holds. Each has a code that stays the same, the path into the query, the node, what of the semantic layer it is about, and what to do. The table and the column are in a part of their own, `Physical`, and in no message, so they can be kept from someone who is not to know where data is kept.

`QueryPlan.ToText()` writes a plan the same way every time, for reading and for setting one plan against another. It names relations and columns, and holds no value: not that of a parameter, and not one an expression states to compare or to calculate with, in the query, in what narrows it from outside, or in a definition. Each is named by its parameter. A condition is written with where it comes from: the ID of a restriction, a filter, or a path filter, the field a member needs a match through, and for a condition an expression takes members by, the subset or the field whose expression states it. A read of what a row leads to says which path filters narrow it and the fields each is followed by. The plan of the calls that are hot leads, which the query says with a filter, with the calls in a table of a transformation and the people in the view of a dataset:

```text
node hot-leads: a row for each member, at $.root
  reads entity 'call' from warehouse.fact_contact as t0 (callee_ref, contact_key, outcome)
    key: id = t0.contact_key Integer
    joins entity 'person' by way of person from crm.party as j1, where t0.callee_ref = j1.party_key; a row with none keeps its place (full_name, party_key)
  counts each entity once when
    warehouse.fact_contact has one row for each (contact_key) and none empty: the database holds it to one row for each
    crm.party has one row for each (party_key) and none empty: to be checked as the node is read
  members
    starts from every row of the source
    meets the filter of node hot-leads: equals(t0.outcome, :c0)
  a row is told by
    id = t0.contact_key, Integer, as :hot-leads.id below, shown as call-id
  outputs
    call-id: Integer = t0.contact_key
    person: Text, may be empty = j1.full_name
  ordered by
    call-id ascending, nothing last, to keep one order
  is read within
    no row: it is the root
made from
  mapping calls: a11d1d133acf075e
  mapping people: 200e16f2a4874ad5
  population calls: f871b4ca5ee30a00
  population people: 938de5fd12eb9e62
  relation crm.party: full_name String, party_key Int32
  relation warehouse.fact_contact: callee_ref Int32, contact_key Int64, outcome String
parameters of stated values
  :c0 Text
```

A plan also says what it was made from: each definition and mapping with a signature of its text, and each relation with the columns it reads, so that a plan can be told to be stale. The plans of the fixture queries are kept in `tests/AbcDw.Core.Tests/Semantic/Binding/Fixtures`: the one of calls by country, state, and call with every denominator, and the one of the customers with what each has of all its orders and of its open ones. In the last, the orders of a customer are worked out beside its row like this, once for all of them and for the open ones, which the field `open-orders` takes of them, and the row shows the open ones as `count() where equals(r1.state_code, :c0) of r1` and `sum(r1.net) where equals(r1.state_code, :c1) of r1`. A condition is written as it is found in the data, with the parameter that holds the value it states:

```text
    works out for each row, from the members it leads to through orders, as r1
      reads entity 'order' from warehouse.fact_sale as r1 (account_ref, net, sale_key, state_code)
        key: id = r1.sale_key Integer
      counts each entity once when
        warehouse.fact_sale has one row for each (sale_key) and none empty: the database holds it to one row for each
      members
        leads back to the row by customer: r1.account_ref is t0.account_no
      gives
        count() Integer, which is attribute 'order-count' of population 'orders': zero for a row that leads to no member
        sum(r1.net) Number, which is attribute 'total-amount' of population 'orders': nothing for a row that leads to no member, or to none that has a value
        count() where equals(r1.state_code, :c0) Integer, which is attribute 'order-count' of population 'orders': zero for a row that leads to no member
        sum(r1.net) where equals(r1.state_code, :c1) Number, which is attribute 'total-amount' of population 'orders': nothing for a row that leads to no member, or to none that has a value
```

### Reading a query from the data

`SemanticController.ExecuteAsync(query, context, request)` reads one page of the rows of one node from the database. The request names the node, the rows it is under, an offset, and a limit of up to 1,000. It can also ask how many rows the node has in all under those rows: the page then gives a `total`, counted by the same statement, of the same moment, for a node of either kind. A page that lies past the last row holds no row to say it, and gives none. Over the API, `POST /api/semantic/queries/pages` reads a page of a query that travels with the request: `query`, and optionally `node` (the root when left out), `ancestors`, `offset`, `limit`, `version`, and `total`. Everyone who is signed in asks, since asking changes nothing. A request or a query that is wrong is answered with 400 and what is wrong, and what stands between a rightly asked query and the data with 409 and what is in the way. The entities of a population are also listed without a query being sent. `MemberList.Of(layer, source, filter, sorts, segments)` writes one: a `members` node with every entity field that has a column or an expression to be read from, in the order the population shows them in, under a node that tells the entities of the population apart by the segments named where there are some. `SemanticController.ExecuteAsync(list, context, request)` reads a page of it. A field of the list that cannot be found in the data is left out, and the page says which and why. That is settled while the query is bound, which reads no row, so the page is still one statement to the database. A filter, a field the rows are ordered by, and a segment are asked for by name, and are in the way when they cannot be read. Over the API this is `POST /api/semantic/members/pages`, with `source`, and optionally `filter`, `sorts`, `chosen` (the value of each segment named, by its ID), `offset`, `limit`, and `total`. It is what the Entities view asks, once for each page. Nothing is kept from an earlier page: the query is described, found in the data, and planned anew each time, from the layer, its mappings, and the columns as they are then, so a page never rests on a plan that has gone stale. What the catalog of a binding holds is read from the database for it: which relations a query may read, as AbcDw has them registered, their columns as they are now, the keys the database holds them to, and whether the consumer can read them.

It reads a node of either kind, at the root or under the rows above it, through the joins a path needs, under every condition of the application, the person, the node, and a field that was followed, in the order the query asks for:

- **Members:** a row for each member, with its fields.
- **Rows of segment values:** a row for each combination of the values of the node's segments, or one row for all members where the node names no segment. A row has measures: a count, a sum, an average, the smallest, and the largest, each of all the members or of those a filter of the measure lets in, over the row itself, over the row above, or over all rows, and a division of two measures.
- **What the members a row leads to come to:** for a row of either kind, what is said of the members the row leads to, by the way through the field or by a field worked out as that way: a count, a sum, an average, the smallest, or the largest. It is a value of the row, which is shown, asked about in a condition, ordered by, grouped by, and ranked by as a field is.

What is found in the data and not read yet is answered with `NotReadYet`, and is listed at the end of this section.

A page is the rows of its node and nothing below them:

| A page has | Which is |
| --- | --- |
| `Columns` | What a row shows, in order, as the description of the query has it. |
| `Rows` | Each with `Values`, what it shows by the ID of the output, and `Identity`, what tells it from the other rows: the key of a member, under the names of its key fields, or the values of a row's segments, under the names of the segments. |
| `Children` | The nodes a row opens into, by ID. They are read when they are asked for, with the row's identity as the row above. |
| `HasMore`, `Offset`, `Limit` | Whether rows follow, and which page it is. One row more than the limit is asked of the database to tell. |
| `Version` | A mark of what the page was read from: the definitions, mappings, and columns the query reads, and the restrictions, filters, and path filters it was asked under. A page below is asked for with it. |
| `Failure` | Why the page was not read, when it was not: a code, a message that names no table, and apart from it the table and columns for those who may know where data is kept. |

What tells a row apart is read whether or not the query shows it. A query that shows who was called and the status of a call, and not the call's ID, still gets the ID of each row in `Identity`, and its rows are still ordered by it after what the query orders by, so that a page is the same page each time. It is no column of the page.

A page that was read can have no rows: nothing met what was asked. That is another thing than a page that was not read, which says why:

| `Failure.Code` | The page was not read because |
| --- | --- |
| `InvalidQuery` | The query asks for something the layer does not have. The errors of the description come with it. |
| `NotBound` | Something it asks for is not found in the data. The diagnostics of the binding come with it. |
| `NodeNotFound` | The query has no node of that ID. |
| `InvalidPath` | The rows given as those above the node are not the rows it is under: too few or too many, one of another node, or one whose identity lacks a part or has a part of another kind. |
| `PathNotFound` | A row the page was asked under is not a row of its node for whoever asks: it was never one, is one no longer, or is outside what they may read. Which of these is not said. |
| `StaleRequest` | The request carries the `Version` of the page above, and the definitions, the columns, or the context have changed since. |
| `ConsumerReadsNotSetUp` | The database lacks the routine a query is read through as the consumer. Setting the database up again makes it. |
| `SnapshotReadsOff` | The database does not give a statement one view of the data. |
| `KeyDoesNotHold` | A dataset has more than one row for a key, or a row with an empty key. The message names the population. |
| `NumberOutOfRange` | A number the page works out does not fit what holds it. The message names the outputs that add up, divide, or calculate. |
| `NotReadYet` | The query is sound and found in the data, and what it asks is not read yet. |

**Under a row.** A row is opened by its `Identity` as the page gave it, never by where it stood on the page or by what it shows: the states of a country are asked for with `countries: country = US`, and the calls of a state with that and `states: state = MA`. A row with nothing for a segment is opened with nothing there. The rows of the page are the node's members within those rows, a measure over the row above is worked out from the members of that row, without the node's own filter, and a measure over all rows from the node's members within no row at all. So a node filtered to Massachusetts under the States has three of the country's five calls, and all of what the node has.

Knowing how a row is told apart gives no leave to read under it. The statement that reads a page also asks whether the row directly above is a row of its node for whoever asks, under every condition that node's members meet, the application's restrictions among them, and gives no row where it is not. Rows further up are not asked about where a node's members are among those of the row above it, since a row with a member then stands in a row that has one. Where a node is reached through a field of the row, as a customer's orders are, the row it is reached from is always asked about: an order says nothing of whether its customer may be read. A row that is not there, one that a load has taken away since, and one the caller may not read all get `PathNotFound`, in the same words, and the page above is read again to see what there is. That is another answer than a page with no rows, which was read: the row above is there and nothing under it met what was asked.

A page gives a `Version`, and a request can carry the one of the page its rows above were taken from. Where the definitions, the mappings, the columns, or what narrows the query from outside, a path filter's selection among it, have changed since, the page is not read under rows of that earlier state and says `StaleRequest`. The mark says what a caller has seen. It gives no leave to read, and a request without one is answered from whatever is there now.

**What an entity leads to.** A child of a row can be the entities the row leads to through one field: a customer's orders, which are the orders whose customer is that row, or an order's customer, which is looked up from the order. Such a branch starts anew from the row: what is over all rows there is over the customer's orders, and not everyone's.

**As the consumer.** The rows are read as the role `abcdw_consumer`, through its routine, with what a consumer may read and nothing else, whoever asks and whatever the login AbcDw connects with may do: see [Roles in the database](#roles-in-the-database). Who asks is recorded and gives no leave to read. What the application requires of whoever asks comes in the context, from the code that calls, which knows who is signed in. A query has nowhere to say a restriction, so it can neither add one nor lift one, and every restriction is a condition of every read.

**One view of the data.** One page is one statement, and the statement sees the data as it was at one moment: a key that is checked and the rows it is checked for, and later a count and the total it is a share of, cannot be of two. PostgreSQL gives every statement that. SQL Server gives it where the database is set to, with `READ_COMMITTED_SNAPSHOT`, and no query is read there until it is. A database that is new to AbcDw is set to it when it is set up. One that AbcDw was set up in before is left as it is: the Administration page says it does not give a statement one view of the data, and an administrator turns that on there, after being shown what it does. The database takes the setting only while nothing else is connected to it. AbcDw ends no connection for it: where something else is connected, nothing is changed, and the answer says so within a few seconds, with the statement an administrator of the server can run.

**Text is compared as it is written.** Capitals count, and so does every space at either end, on both engines: `MA`, `ma`, `MA ` and ` MA` are four values, and empty text is not nothing. That holds for conditions, for the joins a path needs, for the keys that are checked, for what tells a row apart, and for the order of rows, in which text that goes on is larger than where it stops and a capital comes before its small letter. Rows with nothing in what they are ordered by come last, whichever way the order goes. Two servers that hold the same rows give the same page. They can differ in the order of two characters where one is beyond the first 65,536 of Unicode and the other is among the last few thousand of those: PostgreSQL orders by the number of a character, and SQL Server by how it is kept in two parts.

Each engine is asked in the shortest way that is right for it. PostgreSQL compares text character for character by itself, so a column is compared, joined, and grouped as it is, and only the order of rows is asked for by the number of each character. A column that was given a collation made to take different text for the same, which the catalog tells, is compared through an expression that does not. SQL Server never compares text that way by itself, so every comparison of text there goes through such an expression, and an equality with a value is asked both ways, since only the column's own comparison is one an index on the column answers. So is the equality of two columns the database compares by one collation, which is how a row finds what it is joined to by a key that is a text: the exact comparison decides, and the column's own lets an index find the rows. Measured on SQL Server with 100,000 lines joined to their products by a code, the statement of a page of customers narrowed by a product took 12 ms where it had taken 40, and the lines of one order 5 ms where they had taken 35. Two columns of different collations are compared exactly and in no other way, since set against each other as they stand a database refuses to choose between two: SQL Server always, PostgreSQL where neither collation is the one the database has for text as it comes, which gives way to any other. The catalog tells the collation of each column of text for that.

**A column of a fixed width.** `character(5)` on PostgreSQL, `char(5)` and `nchar(5)` on SQL Server, hold `MA` as `MA` and three spaces. The spaces are no part of what was put in, and the engines disagree on whether they are there when the value is read. Such a column is read, compared, joined, ordered, and checked for its key without them: `MA` in it is `MA`, as it is in a column that keeps what it is given, where `MA` and three spaces is another value.

**Rows of segment values.** The members are grouped by the values of the segments, text character for character, so `MA` and `ma` are two rows, and members with nothing for a segment are a row of their own, which comes last. A measure with a filter of its own counts the members of the row that the filter lets in, and a row none of whose members it lets in keeps its place, with none and a rate of zero: the filter of a measure narrows the measure and not the rows. A filter of the node, a filter of the person, and a restriction of the application narrow the members before they are grouped, so they hold for every measure, and a row left with no member is no row. The same measure asked for twice, as a count that is shown and the same count under a rate, is worked out once.

**A segment that is worked out.** A segment is read where its expression is a field, a part of a date, a rank, a calculation, or a condition. The year and the month of a date are whole numbers, and a member with no date has neither. A rank is among the members the node's rows are made from, after everything that narrows them: what the application requires, what the person has filtered, the node's own filter, what the expression of a field that was followed takes, and the row above. So the deciles of the open orders are tenths of the open orders, and a filter narrows the members before they are ranked, as it does before they are counted. Members with the same value are put in the order of their key, text character for character, so a rank is the same each time it is asked. A member with nothing to be ranked by has no rank and takes no place among the others: it is in the row of nothing, which comes last. The groups are of equal size, the first of them larger by one where the members do not divide evenly: ten members are quarters of three, three, two, and two. Fewer members than groups are one to a group from the first on: three members are the first three tenths, and none of them is in the tenth.

The members are read and ranked in a read of their own, inside the one that groups them, since a database gives a row its rank only once the rows are settled, and groups by it only from outside. A row that a rank tells apart opens into its members as any row does: the node below is read from the same ranked members, narrowed to the rank of the row and then by whatever the node below adds, so the rank is the one the row above gave whatever the node below filters. A node below that ranks in turn ranks the members of its row, one such read inside the other. Both engines are asked the same way.

**Numbers and conditions that are worked out.** `add`, `subtract`, `multiply`, and `divide`, the six comparisons, and `and`, `or`, and `not` are read wherever an expression about one member stands: in the filter of a node, of a measure, of a field that leads to many, and of the context, in a segment, in what an attribute adds up, averages, or takes the smallest or largest of, and in what a rank puts the members in the order of. They are worked out from whatever a member has: its fields, the fields of what it leads to, what is said of the members it leads to, a stated value, and each other, however deep. So the lines that come to more than a hundred are `greater-than(multiply(quantity, unit-price), 100)`, and what all lines come to once the discount is off is `sum(subtract(multiply(quantity, unit-price), multiply(quantity, unit-price, discount-rate)))`.

A field of an entity that such an expression works out is read the same way, and the statement is the same whether the expression is written out or said through a field: with `gross-amount` as `multiply(quantity, unit-price)`, `discount-amount` as `multiply(gross-amount, discount-rate)`, and `net-amount` as `subtract(gross-amount, discount-amount)`, the sum above is `members().sum(net-amount)`. A field is read in its expression wherever it is used, so one that is used twice is written twice, and no field is worked out in a read of its own. A field that says a condition, such as `is-discounted` as `greater-than(discount-rate, 0)`, is a condition wherever one is asked: as the filter of a node or of a measure, as what a field that leads to many takes some of them by, where it says which lines the discounted lines of an order are, in another field's expression, and as a segment. Fields are read through fields that lead to another entity, as `order.net` of a line, and from what an entity has of its members, as what is left of an order is what its lines come to. Nothing depends on the order fields are declared in, or on whether a field is shown. A field that is worked out from itself, by whatever way round, is refused when the population is saved, and a thing that leads to another of its own kind, as an employee to a manager, is no such circle.

What a population says of all its entities can be such an expression as well, of what its members come to. What all lines keep is `subtract(members().sum(gross-amount), members().sum(discount-amount))`: each sum is worked out over the same lines, and the one is taken from the other afterwards. A name that stands alone is something else the population says, and the expression of that attribute stands in its place: the part that was taken off is `divide(total-discount, total-gross)`, and whether most was taken off is `greater-than(discount-share, 0.5)`, which is true or false of all of them together. Asked for each row of a node, every piece is of that row's members, so the part taken off a row is that row's discount over that row's amount, and never an average of parts. A measure's own filter narrows every piece alike, and a measure over the row above or over all rows is every piece over those rows. The same sum asked for twice, by one attribute or by several, is worked out once. Attributes name each other in any order, and one that is worked out from itself, by whatever way round, is refused when the population is saved.

Over the members a row leads to, such an attribute is a value of the row like any other: `orders.average-net` of a customer divides what is left of that customer's orders by how many there are, and the customers are narrowed, ordered, and told apart by it. Two things a row has many of can stand in one expression, as what is left of a customer's orders for each hour spent on its tickets, `divide(orders.total-net, tickets.total-hours)`: the orders and the tickets are each taken together for the customer by themselves, so no order is counted once for each ticket. Of no members, how many there are is zero and everything else is nothing, and so is whatever is calculated from nothing, with the zero or without: the average of no orders is nothing, and not zero.

A condition is true, false, or nothing where it cannot be told, as where a number it compares is missing. `and` is false where one side is false, whatever the other is, `or` is true where one side is true, `not` of what cannot be told cannot be told either, and `is-empty` can always be told. A field that holds true or false is a condition as it stands. A filter lets in the members its condition is true for, and none it is false for or cannot be told for: `not(is-returned)` leaves out a line that does not say whether it was returned, as `is-returned` does. As a segment, a condition tells the members apart by all three: a row of those it does not hold for, a row of those it holds for, and a row, which comes last, of those it cannot be told for. Each opens into its members.

PostgreSQL has a condition as a value by itself. SQL Server has none, so a condition that a row shows or is grouped by is written there as a `CASE` that gives a bit of one, a bit of zero, or nothing, and a condition that narrows rows is written as it stands on both. A page under a row that a condition tells apart asks the condition itself, with `NOT` before it for the row it does not hold for, and sets it against no value.

**Customers, orders, and lines, as a demonstration.** `ScalarExpressionContractTests` defines three levels whose amounts no column holds, and reads them on both engines. A line has a quantity, a unit price, and a discount rate, and fields that expressions work out: `gross-amount` as `multiply(quantity, unit-price)`, `discount-amount` as `multiply(gross-amount, discount-rate)`, `net-amount` as `subtract(gross-amount, discount-amount)`, and `is-discounted` as `greater-than(discount-rate, 0)`. That one condition is used in two places. As the filter of a query, `"filter": "is-discounted"`, it leaves five of the eight lines. In the expression of the field `discounted-lines` of an order, `lines.where(is-discounted)`, it says which of an order's lines are its discounted ones, so `discounted-lines.line-count` is two for the order that has two of them and zero for the order with no line. An order has what its lines come to as `lines.total-gross` and what is left of that as `lines.total-net`, and is cut where the one is more than the other. A customer has the same of its orders, its cut orders by the order's own condition, and what an order of it is left with on average as `divide(net, order-count)`. All lines say what they keep as `subtract(members().sum(gross-amount), members().sum(discount-amount))` and the part that was taken off as `divide(total-discount, total-gross)`: of 868.38 they keep 704.049405, so 0.1892381158 was taken off. Told apart by `is-discounted`, each row says it of its own lines, and the line with no rate is in the row of those it cannot be told for, where nothing is known to be kept. A customer's tickets are a second thing it has many of: what is left of its orders for each hour spent on its tickets sets the two beside each other, and neither is counted once for each of the other. The rows, and the statement of each engine, are kept with the tests.

**Open orders, said once, as a demonstration.** `OpenOrderFixture` defines customers, orders, and tickets whose open orders are said in one place: the subset `open-orders` of the orders, `members().where(is-open)`. There are six orders. Four are Ada's: two open, one paid, and one whose status and amount are not known. One paid order is Grace's, one open order is nobody's, and Edsger has none. Everything that is read of the open orders names the subset: what all orders say, `open-count` as `members().open-orders.count()`, `open-amount`, and `open-rate`; what a customer has, `open-count` as `orders.open-orders.count()` and `open-spend` as `open-orders.total-amount`, through the customer's own field `open-orders`, which is `orders.open-orders`; what the customers of a region have between them; and the orders a customer's row opens into. Three orders are open and come to 37, which is half of the six. Ada has two, which come to 30, Grace has none, which is 0 of them and nothing for what they come to, and the open order that is nobody's is counted where the orders are asked and is in no customer's figures. `PopulationExpressionContractTests` reads all of it on both engines, with the statement of each kept, and `PopulationExpressionApiTests` reads the same figures through four doors of the API: the list of the customers that the server makes by itself, a query, a report that is not saved, and the agent's tools. Then the one expression is changed, by a PUT of the orders and of nothing else, to `members().where(and(is-open, not(is-overdue)))`. Every door gives the new figures: one order is open, which comes to 20 and is a sixth of the six, Ada has it, the East has one between its customers, and her row opens into order 102 alone. A row that was read before the change is not opened as if nothing had happened: the page under it is refused as stale. What writes its condition where it stands, as a customer's `orders.where(is-open).sum(amount)` does, never named the subset, and stays at 30. On both engines the same is done with the subset said as the orders that are paid, also for the queries that take orders and customers together.

**Numbers.** What goes in exact comes out exact, and a floating-point number is used only where one goes in. The kind of what is worked out follows from the function and from the numbers that go in.

| Worked out | From integers and decimals | From a floating-point number |
| --- | --- | --- |
| A count | A 64-bit integer | The same |
| A sum | A decimal with the places of its column. A sum of integers is worked out as a decimal, so it cannot run out of 64 bits. | A floating-point number |
| The smallest, the largest | What the column holds | The same |
| A division | A decimal rounded to ten places, a half going away from zero. Nothing where the divisor is nothing or zero. | A floating-point number |
| An average | Its sum divided by the count of the members that have a value, as any division: a decimal rounded to ten places. Nothing where no member has a value. | A floating-point number |
| Whole numbers added, subtracted, or multiplied | A whole number, worked out in 64 bits whatever the width of the columns | A floating-point number of 64 bits |
| The same with a decimal among them | A decimal of ten places. Each number is taken to ten places first, a half going away from zero. A sum or a difference is then exact, and a product is rounded to ten places the same way. | A floating-point number of 64 bits |
| Numbers divided | A division as above, also of two whole numbers: one divided by three is `0.3333333333`, and never `0` | A floating-point number of 64 bits |

Both engines give the same digits: a third is `0.3333333333`, two thirds `0.6666666667`, and a rate of one in five `0.2000000000`, written so on either. An exact division takes a numerator of up to sixteen digits before the decimal point and ten after, and a sum up to 28 digits. Beyond that the page fails with `NumberOutOfRange` and gives nothing: no number is worked out less exactly in its place without saying.

An average is never the database's own: PostgreSQL rounds the last place of one where SQL Server cuts it off, so two thirds would be `0.666667` on one and `0.666666` on the other.

A calculation with nothing in one of its numbers is nothing, and so is a division by zero, which stops no page. `multiply(quantity, 2)` of a whole quantity is a whole number, and `multiply(quantity, 1.5)` and `multiply(quantity, unit-price)` are decimals. A decimal that is worked out has ten places on either engine: three at 19.99 come to `59.9700000000`, and half of 1.2345678901 is `0.6172839451`, the last place rounded up from a five. Over the API it travels as every decimal does, without the zeros at its end, as `59.97`. A number of a calculation that has more than ten places, as a column of twelve can have, counts with ten. A whole number that passes 64 bits, a product whose first number has more than thirteen digits before the decimal point or whose second has more than fourteen, and a decimal of more than 28 digits in all, which with ten places leaves eighteen before them, fail the page with `NumberOutOfRange`. PostgreSQL holds more than SQL Server in a product and in a sum, so it can read a page that SQL Server refuses for the size of a number. Where both read it, the digits are the same.

Each engine is asked in the shortest way that is right for it. PostgreSQL multiplies and adds decimals exactly, whatever their types, so `multiply(quantity, unit-price)` is `t0."units" * t0."each"` there. A number is rounded to ten places first only where its column holds more, or does not say how many it holds, and a product only where the places of its two numbers can come to more than ten together. What a row returns of it is given its ten places once, where it is returned, as `::numeric(38, 10)`. SQL Server gives a product and a sum the places their types have room for: two decimals as AbcDw's own tables hold them leave a product six, cut off, and a sum of two decimals of different types can lose places as well. So every number of an exact calculation is taken as a decimal of ten places there: `CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10))`, a product that SQL Server itself rounds to ten places, and `CAST(a AS decimal(38, 10)) + CAST(b AS decimal(38, 10))`. That is why its statements are the longer ones. Whole numbers are worked out from a first number taken as `bigint` on both, and a calculation with a floating-point number in it from numbers taken as `double precision` or `float`.

**Over all rows.** A measure over all rows is what a row is set against: the count a row's count is a share of. It is worked out once, from members of its own, and is the same on every row and on every page. Its members are those of the node with nothing of the row in them: every restriction of the application, every filter of the person, the node's own filter, and what the expression of a field that was followed takes still hold. So with a filter on the States, Massachusetts has three of five calls and not three of ten, and a node filtered to Massachusetts is all of what it is set against. It is read by itself under those conditions, and is never made by adding up the rows of the page or of the node: an average over all rows is the average of the members, and not of the rows' averages. Measures over the same members are read together, once.

**One row for all members.** A node that names no segment has one row, told apart by nothing. Where no member is left, the row is still there: a count of none, and no sum, average, smallest, largest, or rate to give. Its totals are all that is read: one `SELECT` of them over the members, with one more beside it only for a total that is over other members, such as those of the row above. Nothing is read from the members that no total uses.

**The members a row leads to.** What is said of them is worked out in the statement that reads the rows. The members are taken together by the column that names the row they belong to, which gives one row for each row they lead back to, and that is joined to the rows of the node. So a customer is one row whatever number of orders it has, and two such fields, or two kinds of thing a customer leads to, never multiply each other. A row that leads to no member keeps its place, with zero for a count and nothing for a sum, an average, a smallest, or a largest. A member with nothing for what is added up is counted and adds nothing, and a member that names no row belongs to none. A row is led back to by its key as every text is compared, character for character, on either engine. Two fields that lead back by a relation field to entities of the same population are read apart, also from the same table. What an expression takes of the members, by a `where`, by a subset, or as a field that an expression works out from another, is not read apart: it is a condition inside each aggregate that is made of them, `COUNT(CASE WHEN ... THEN 1 END)`, so the members are read once for each such field however many of their subsets a page shows, and a row whose members meet no condition keeps its place, with zero for a count. A condition that everything asked of those members takes is asked of them once instead, in the `WHERE` of the rows that are taken together, which is shorter and comes to the same: a row none of whose members meet it then has no row joined, and reads as one that leads to none, zero for a count and nothing for anything else. So a page that shows only what a customer's open orders come to asks for the open orders, and one that also shows what all its orders come to asks for all of them and counts the open ones inside. The same holds where a query takes rows together: what an expression takes is asked inside the aggregate of each row, so a row of a segment with no member that meets it stays, what is worked out once for all rows asks a condition all of it shares where its rows are read, and where a row opens into the entities such a field leads to, they are the rows that meet the conditions. What comes of it is a value of the row: every condition is asked of it, of the node, of a measure, of the application, and of the person, and only then are the rows ranked, grouped, ordered, counted, and cut to a page. Where the rows are ranked, the members are read where the rows are ranked, and what a row shows of them is handed on from there, so that they are read once. The key of the members' relation is made sure of with the rows where the database does not hold it, as every key is, also where the members are read for a row above alone. A page is still one statement. On SQL Server a read that also counts all its rows and cuts its page from numbered rows ends with a hint that every row is read: that server plans such a cut as a wish for few rows, and a count takes all of them. Through the API a count of none travels as `"0"` and what none come to as `null`: a whole number and a decimal are text, digit for digit, as everywhere.

Neither the plan nor the read is tied to one level, or to a column. In a plan the members a row leads to are a source of their own, which can have members it leads to in turn, and what is added up of a member is any value a plan has, a column or not. The read takes each such source together by what names the row above it before it is joined to that row, so there is one row for each entity at every level, whatever stands below it: the lines of an order are made one row for each order before the orders are made one row for each customer, and nothing is counted once for each row beneath it. A query reads both: what the members have of members of their own, and what each row has of its members made one of over the rows. Asked what all customers are worth, the statement adds up for each order what its lines come to, for each customer what its orders are worth, and then the customers: three levels in one statement. Told apart by the quarter their spend falls in, each quarter adds up what was worked out where the customers were ranked, and its part of what all of them spent is set against rows of its own. A field that leads to many is followed from the row itself and from an entity the row leads to alike. What an order reads of its customer's orders is worked out for each customer and set against the customer the order is joined to, never against what the order itself holds for its customer, so an order that names nobody, or a customer that is not there, has nothing of it, a count included: there is nobody to have had none.

As the statement was when these figures were taken, the members were taken together whole for each page, once for each field that leads to them, so what a page cost did not grow with its size. Measured on one PC with 100,000 customers and 1,000,000 orders, of which 90,000 customers have orders, for a page of customers with how many orders each has, what they come to, and how many are open. The figures are milliseconds for the one statement that reads the rows, as the median of five runs, and where three such sets of runs differed, from the least to the most:

| What is asked | PostgreSQL 17 | SQL Server 2025 | PostgreSQL, with an index | SQL Server, with an index |
| --- | ---: | ---: | ---: | ---: |
| A page of 50 customers | 480 to 1,180 | 275 to 470 | 115 | 7 to 12 |
| A page of 500 customers | 460 to 1,020 | 270 to 430 | 115 to 125 | 25 to 30 |
| A page of 50, with the count of all rows | 670 to 1,220 | 300 to 400 | 800 to 920 | 265 to 315 |
| 50 of those that spent more than an amount, the largest first | 640 to 1,170 | 300 to 400 | 755 to 970 | 265 to 280 |
| The four quarters the customers fall in by their spend | 550 to 720 | 165 to 290 | 790 to 1,700 | 165 to 170 |
| 50 customers of one quarter, with their spend | 1,670 to 2,320 | 350 to 500 | 2,280 to 5,170 | 300 to 330 |

The index is one on the column by which an order names its customer. With it a plain page reads only the orders of the customers on the page, on either engine. Whatever needs every customer, a count, a condition or an order by what they spent, or a rank, still reads every order, and PostgreSQL then reads them by way of the index, which was no faster and at times slower. Without the hint, the counted page took 4,100 milliseconds on SQL Server once the index was there. The PostgreSQL figures are from before the row of the checks was set apart, as Keys says below. In a trial that took the last page of the table, which reads the members again for the row above, from about 1,700 to about 1,100 milliseconds, and the other pages were not measured again. Before the statement that reads the rows, a page asks 51 questions about what it may read, which took 65 to 275 milliseconds and is listed below.

**The page cut first.** The figures above are of the statement as it was: the rows were numbered with everything joined to them, and the page was cut from those, so what the members come to was worked out for every row whatever the page showed. Where nothing that is joined decides which rows there are or in what order, the page is now cut from the rows of the relation alone, before anything is joined, and what the members come to is worked out for the rows of the page and for no others. That is so where the rows are not grouped or ranked, their conditions and their order read fields of the population itself, which the order by the key is, and no row is required to have a match. Any other read is written as before: one ordered or narrowed by what the members come to, by a rank, or by a field of another population, and one that asks for a match, need every row's members to know which rows there are.

Each engine is asked in the way that was never slower there than the statement as it was, tried with and without indexes on the columns that name another row, at two sizes. PostgreSQL names the page once, `WITH page AS (...)`, cut by `LIMIT` and `OFFSET`, and makes each set of groups only of the rows that belong to a row of the page: `WHERE r1."customer_ref" IN (SELECT t0."customer_no" FROM page AS t0)`, and a level further down of the rows that belong to such a row. It works the page out once, and finds the rows by an index where there is one and by reading the relation once where there is none. Worked out row by row instead, which PostgreSQL cannot turn back into a join, the same page took 2,081 milliseconds without an index where the statement as it was took 77. SQL Server works each set of groups out for the row it is joined to, `OUTER APPLY`, from a page cut by `OFFSET` and `FETCH`, and turns that back into a join where it judges that cheaper. Given the page by name, it puts the page into every place that names it, and a page far down a million rows took 1,984 milliseconds where the statement as it was took 590. A page that is cut by `LIMIT` or `FETCH` also tells the engine how few rows are left, which a range of row numbers does not: PostgreSQL planned for a third of the table with the range, and spent longer compiling than reading.

Measured for a page of 50 customers with what their orders and the lines of those come to, and for the orders of one customer with what their lines come to, over 2,000 customers, 20,000 orders and 100,000 lines and over ten times as many, each with an index on every column that names another row. The figures are milliseconds for the statement alone, the median of seven, each pair measured turn about on one PC:

| What is asked | PostgreSQL, as it was | PostgreSQL, page first | SQL Server, as it was | SQL Server, page first |
| --- | ---: | ---: | ---: | ---: |
| 50 customers of 2,000 | 178 | 19 | 122 | 122 |
| The orders of one customer, of 20,000 orders | 116 | 2.4 | 3 | 3 |
| 50 customers of 20,000 | 781 | 13 | 353 | 183 |
| The orders of one customer, of 200,000 orders | 666 | 1.4 | 5 | 4 |

The PC was about twice as slow for PostgreSQL while the smaller size was measured: on a quiet day the statement as it was took 61 and 37 milliseconds there. SQL Server keeps its plan at the smaller size, where it reads both tables whole either way, and already found the lines of one customer's orders by their index. At the larger size the statement as it was ran on several processors at once and took 3.1 seconds of their time, and page first it runs on one and takes 0.2. A page that also counts all its rows went from 305 to 215 milliseconds there, and no longer ends with the hint that every row is read: the count is of the rows of the relation alone, and with the hint one page took as long and another a sixth longer. SQL Server plans without knowing how many rows the page holds, since the values of a read reach it as variables of the routine the read runs through: with the number known, the same statement took 40 milliseconds at the larger size in a trial.

**Keys.** A relation a node reads has to hold one row for each key and none with an empty key, or an entity would be counted twice. Where the database holds the relation to that, nothing is checked. Where it does not, as for the view of a dataset, the key is checked in the same statement as the rows, and the rows are given only when it holds: there is no moment between the check and the read. What is checked is one row of the statement, which two places of it name. PostgreSQL would work that row out once for each place, so it is set apart there with `OFFSET 0`, which changes no row and has it worked out once. The check reads every key of the relation for each page, which is the price of being right until a key can be known another way.

**A dataset read from another server.** A dataset of another PostgreSQL is read through `postgres_fdw`, which reads the other server in one transaction for as long as the statement here runs, so its key can be checked: a statement that counted such a dataset, waited, and counted it again saw one number both times while a row was added over there, and the next statement saw the row. A dataset of a SQL Server, read through `tds_fdw` or a linked server, is asked for anew each time a statement reads it, so a key checked there and the rows read there could be of two moments. Its key is not checked, and a population mapped to it is not read: the diagnostic `UnprovenKey` says to load the dataset into a table of the warehouse with a transformation whose key is on those columns, and to map the population to that table.

`SemanticController.GetStatementAsync` gives the statement a page would run, without running it, with the kind of each value and no value. The statements of the fixtures' pages, at the root and under a row, of a customer's orders and an order's customer, of the calls by the quarter their duration falls in, at the root and under a quarter, and of the customers with what each has of its orders, all of them, those that spent more than an amount in the order of their spend, by the quarter their spend falls in, under such a quarter, what each quarter of them spent, the customers with what the lines of their orders come to, what all customers are worth, of members told by a text with their visits, of what is worked out for each line of an order added up over all lines, of the lines told apart by whether they are discounted, at the root and under such a row, of the orders with what their lines come to, of the lines with the fields an expression works out for each, of the orders beside what their customer has of its orders, of the customers with what their orders come to through the lines of each, of what all lines say by more than one sum, at once and told apart by whether they are discounted, of the customers with what their orders and their tickets come to set beside each other, of what all orders say of their open ones, of the orders told apart by their customer with their open ones counted, of the customers with what their orders and their open orders come to beside their tickets, of the open orders a customer's row opens into, and of what the customers of a region have of their open orders, are kept for each engine in `tests/engines/AbcDw.Engine.ContractTests/Semantic/Statements`, where a change to what an engine is asked shows as a change to a file.

**What reading expressions changed.** Nothing that is kept changed its shape: no definition, mapping, or report is written differently, and no database has to be cleared or set up again. What changed is what is read. A field, a segment, a filter, or an attribute whose expression calculates or compares, which a query refused with `UnsupportedExpression`, is read, so a page that left such a field out and said why now shows it. In the expression of an attribute, a name that stands alone is another attribute of the population where there is one of that ID. Such an expression was refused before, so none that was saved reads differently. A decimal that a calculation works out has ten places in what the core gives, and travels over the API without the zeros at its end, as every decimal does. For code that reads a plan or writes a read: an output has one value, `PlannedOutput.Value`, where it had a measure or a division of two, a measure is an expression, `PlannedMeasure`, and a calculation is `SqlReadArithmetic`, which took the place of the division of two aggregates.

What it does not do yet:

- **The members a row leads to are narrowed by what their field says and by nothing else.** Narrowing them by something that is set as the page is read, such as a period, is told as [Finding a query in the data](#finding-a-query-in-the-data) lists. A period is said by a field whose filter says that period. What the members have of members of their own, and what the rows are made one of by, are read on both engines and held to kept rows and kept statements. What two levels cost is measured under The page cut first: where the page can be cut first, each level is taken together for the rows of the page alone, and otherwise whole for each page.
- **The smallest or largest of text is not read**, and neither is a search for a text that is not written out.
- **What a query may read is looked up for every page**, and nothing is kept between pages. A page asks the database for no more than it needs for that: whether the tables of AbcDw's own that it reads are there, one question for each; the definitions; whether the consumer's routine is there; which of the mapped relations are registered, looked up once for each kind of thing a population is mapped to; and three questions for each relation a population is mapped to, for its columns, its keys, and whether the consumer can read it. For the customers of the tests, whose four populations are mapped to four references, that is 22 questions before the one that reads the rows on PostgreSQL and 27 on SQL Server, where it was 104 and 112, and the tests hold a page to those numbers (`PageLookupContractTests`). It does not grow with the tables the database holds that no population is mapped to. It does grow with the layer: three questions for each mapped relation, whether the query at hand reads it or not. Over the API a request reads the definitions once, and hands them to the page it reads (`ExecuteAsync(layer, query, context, request)`).
- **A read is given the time any statement is given**, half a minute, and what was read is not written to the host's log.
- **A field that holds JSON is not read** as an output.

## Reports

A report says what to show of the answers to semantic queries: a title, the queries it asks, and a tree of elements in the order a person reads them. It is a definition of its own in the core, in `src/AbcDw.Core/Reporting` and the namespace `AbcDw.Reporting`, built on the semantic layer, which knows nothing of it. A report is read from JSON, written, checked against a model, saved with its history, and offered through the API under `/api/reports`, which also reads the pages of its queries from the data. The Reports page shows it, and the agent has tools for it.

A report holds its queries under IDs of their own, each written as [a semantic query](#semantic-queries) is, and an element names a query, a node of it, and the outputs of that node it shows. What is asked and how it is shown are so two separate things: two elements can show one query, and a caption or the order of the elements can change without any query changing. A report holds no SQL, no table or column, nothing that narrows a query from outside it, and nothing of a run, such as which rows are opened or what was read. No element says where on a screen it stands: fitting the elements to a screen is for what shows the report.

```json
{
  "schemaVersion": 1,
  "id": "call-performance",
  "title": "Call performance",
  "queries": [
    { "id": "overview", "query": { "root": { "id": "summary", "kind": "aggregate", "source": { "population": "calls" }, "attributes": [{ "id": "calls", "attribute": "total-calls" }] } } }
  ],
  "root": {
    "id": "body",
    "kind": "flow",
    "children": [
      { "id": "count", "kind": "metric", "title": "Total calls", "query": "overview", "node": "summary", "output": "calls", "format": "integer" }
    ]
  }
}
```

The whole example, with a table of the calls by country, by state, and one by one, is `tests/AbcDw.Core.Tests/Reporting/Fixtures/call-performance.report.json`. An element is of one of three kinds:

| Kind | What it is | What it says |
| --- | --- | --- |
| `flow` | Elements one after another. A flow can hold flows. | `children`, at least one. |
| `metric` | One number with a title. | `title`, `query`, `node`, `output`, and a `format` or none. The node is the root of its query and gives one row: an aggregate node with no segments. The output is an integer or a number. |
| `table` | Rows with columns, in which a row opens into the rows of the next level. | `title`, `query`, and `levels`, at least one. A level says its `node` and its `columns`, each an `output` with a `label` and a `format` or none, and no output twice. The first level shows the root of the query, and each level after it a child of the node of the level before. A table may stop before its query does. |

A `format` is `integer`, for an integer, or `percent`, for a number or an integer: 0.6 is shown as 60%, and the value stays what the query gives. With no format a value is shown as its kind is. An element shows one value for each row, which can be nothing: an output that is an entity, or a list, is not shown.

The ID of a report, of a query, and of an element is written as the IDs of the semantic layer are, by the same rule: up to 100 lower-case letters, digits, underscores, and hyphens, starting with a letter or an underscore. The three are named apart, so an element and a query may have the same ID. No two queries of a report have the same ID, and no two elements, however deep either is. An element names a query, a node, and an output exactly as each is written.

The title of a report, of a metric, and of a table, and the label of a column, cannot be left out or blank, and follow the rule of a name in the semantic layer: at most 200 characters, on one line.

`ReportDocument.Read` tells that a text is a report, and no more. It refuses a text that is no JSON, what has to be said and is left out, what is said as another kind of JSON or twice, an element of a kind there is not, and a report of another `schemaVersion` than 1, 2, or 3. What it does not know it refuses and never passes over, so nothing is lost when a report is read and written again. A query is read by the semantic layer's own reader. `ReportDocument.Write` writes the same text for the same report every time.

`ReportDefinition.Describe` checks a report against a model, one that was read and one made in code alike, and reads no data. It describes each query once, with nothing that narrows it from outside, and checks the IDs, the titles and labels, and that each element shows outputs its node shows, in the right place of the query, of a kind its format is for. So a report in which two elements have the same ID is read, and told of when it is described. A report of another `schemaVersion`, read or made in code, is told of that alone, since nothing else it says can be judged by the rules of this version. A report that holds is one whose every shown value is an output of a query the model can describe. Whether the data can supply it and the person asking may read it is told when the query is read.

Everything that is wrong is told at once: its queries, then its parameters, then its elements. Each has a code that stays the same, a path into the report as JSON, the ID of the element it is in, and the query and the node it is about. What is wrong inside a query keeps the code the semantic layer gives it, with the path to the query before its own, such as `UnknownAttribute` at `$.queries[1].query.root.attributes[0].attribute`. What cannot be found is told once, and what hangs on it is passed over: a table that names a query the report does not have is told of that, and not of each of its columns. A table that shows the hot rate of one call is told:

| | |
| --- | --- |
| Code | `UnknownOutput` |
| Path | `$.root.children[1].levels[2].columns[2].output` |
| Element, query, node | `breakdown`, `geography`, `calls` |
| Message | Table 'breakdown' shows output 'hot-rate' of node 'calls', which that node of query 'geography' does not show. It shows: call-id, person, status. |

The `schemaVersion` says how the document is read. It is neither how often a report was changed, which is its revision, nor the version of a page that was read from the data.

### A period a reader sets

A report can declare a parameter: something whoever reads it sets while looking at it, which narrows what some of its queries give. Version 2 of the format has one kind, a `dateRange`, and a report of that version declares one at most. It says `parameters` after the title. Version 3 has a second kind and as many parameters as the report says, each bound by a path: see [What a reader chooses, along a path](#what-a-reader-chooses-along-a-path).

```json
{
  "schemaVersion": 2,
  "id": "call-performance",
  "title": "Call performance",
  "parameters": [
    {
      "id": "period",
      "kind": "dateRange",
      "label": "Call date",
      "bindings": [
        { "query": "overview", "field": "placed-on" },
        { "query": "geography", "field": "placed-on" }
      ]
    }
  ],
  "queries": [],
  "root": {}
}
```

The report says that there is a period and what it narrows, and never the days. One parameter narrows each query it is bound to, by the field that binding names, so the author says what is narrowed and nothing is narrowed because two fields happen to be called the same. A query it is not bound to is not narrowed. The field is an entity field of the population the root of the query asks, itself and not one reached through another field, and holds one date. It need not be an output of the query. In version 2, every node of a bound query is about that population, hung under its row as `parentMembers`: a query that goes on to the entities of another population through a field is narrowed by a report of version 3, and binding one in version 2 is refused.

| Version | What it says |
| --- | --- |
| 1 | No parameters. It is read, written, and asked as it always was, and saying `parameters` in it is refused. |
| 2 | `parameters`, also when it has none: one at most, a `dateRange`, each binding with the `field` of the query's rows it narrows by. |
| 3 | `parameters`, also when it has none: as many as it says, each a `selection` or a `dateRange`, each binding with its `path` and, where the path is of more than one field, `requireMatch`. |

A report stays in the version it was written in. Reading and writing never move it from one to another, so a kept report of version 1 or 2 is written again to the letter, reads and is asked as it always was, and opening and saving it is no change. Nothing rewrites the reports or the history that are kept. Every host of an installation reads a version before a report of that version is saved in it: one that does not refuses such a report as of a version it does not read.

`Describe` checks a parameter with the rest of the report, one that was read and one made in code alike, each fault with a code and a path such as `$.parameters[0].bindings[1].field`. For a report of version 2:

| Code | What is wrong |
| --- | --- |
| `ParametersNotInVersion` | A report of version 1 has parameters. |
| `TooManyParameters` | A report of version 2 declares more than one. |
| `InvalidId`, `MissingLabel`, `InvalidLabel` | The ID or the label is not written as one is. The ID follows the rule of every ID, and is at most 90 characters, since what it narrows a query by is named after it. |
| `NoBindings` | A parameter is bound to no query. |
| `DuplicateBinding` | A parameter is bound to the same query twice. |
| `UnknownQuery` | A binding names a query the report does not have. |
| `UnsupportedBindingScope` | The query has a node that starts from what a row leads to through a field, which version 2 does not narrow. |
| `ParameterKindNotInVersion`, `UnsupportedRequireMatch` | A report of version 2 that was made in code has a selection, or says whether a match is asked for. |
| `UnknownBindingField` | The population of the query has no such field. |
| `IncompatibleBindingField` | The field holds something else than one date. |

What a reader set is given beside the report each time a page is read, as `ReportValues`: for each parameter that is set, its ID and two days, both taken. `ReportDefinition.ContextOf` makes of it what one query is asked under, and is the one way every reading goes: a kept report, a definition that is not saved, and the agent's reading are narrowed alike.

| Who | What it does |
| --- | --- |
| Reporting, in the core | Reads the values, checks them against the report, and adds a filter to the context of each query the parameter is bound to. |
| The semantic layer | Reads the query under that context: restrictions, filters, and the query's own conditions together. |
| The host | Says what the person asking is restricted to, as the context it gives. |
| The page, or any client | Sends the values of the parameters the report declares. |

For a period from the 2nd to the 6th of March bound to `placed-on`, the filter is `and(greater-than-or-equals(placed-on, 2026-03-02), less-than-or-equals(placed-on, 2026-03-06))` about the entity of the query's root, under the ID `parameter-period`. One day said twice is `equals(placed-on, 2026-03-06)`. Reporting writes it in the expressions of the semantic layer and writes no SQL. A member whose date is not known is in no period. The same report, values, and model give the same context every time.

What the host gave is kept whole: its restrictions as they are, and its filters with the report's after them. With nothing set, or with a period cleared, the context is the very one the host gave, so nothing a reader sets or clears takes anything from what they are restricted to. Since the filter narrows the members the root starts from, every measure is worked out over what is left: a rate counts its hot leads and its calls among the calls of the period, a state's share is of the calls of its country in the period, and a total is of all the calls of the period that the person may see.

| Applied to the ten calls of the fixture, placed on the 1st to the 10th of March | Number | Table |
| --- | --- | --- |
| Nothing | 10 | US 5 calls, 3 hot. CA 5 calls, 1 hot. |
| The 2nd to the 6th | 5 | US 4 calls, 2 hot. CA 1 call, 1 hot. Under US, MA and NH have 2 calls each, half of the country's. |
| The 6th to the 6th | 1 | CA alone, then ON, then call 6. |
| The 11th to the 12th | 0 | Read, with no rows. |
| The 2nd to the 6th, restricted to US by the host | 4 | US alone. Cleared: 5, and still no row of CA. |

A value is wrong when it is for a parameter the report does not declare (`UnknownParameter`), which is every value for a report of version 1, or is a period that ends before it starts (`ReversedRange`). It is wrong whichever query is asked, also one it would not narrow.

A report can outlive a change to the model. A query that a parameter is bound to is not read when that binding no longer holds, such as a field the population no longer has, whether or not anything is set: reading it with no filter would show every member under a report that says they are narrowed. The other queries of the report are read as ever, and the report is kept as it was, to be put right.

| Binding | Set | What is done |
| --- | --- | --- |
| Holds | Nothing | The query is read as the host gave it. |
| Holds | A period | The query is read with the filter. |
| Does not hold | Either | The query is not read, and what is wrong is told. |
| None for this query | Either | The query is read as the host gave it. |

### What a reader chooses, along a path

Version 3 of the format has two kinds of parameter, and a report declares as many as it says. A `selection` is some entities of one population that a reader chooses by their keys: some products. A `dateRange` is a period, as before. Each is bound to a query by a `path`: the fields that lead from the entity the root of the query asks to what the parameter narrows by, with a dot between them.

```json
{
  "schemaVersion": 3,
  "id": "customer-sales",
  "title": "Customer sales",
  "parameters": [
    {
      "id": "product",
      "kind": "selection",
      "label": "Product",
      "population": "products",
      "bindings": [
        { "query": "sales", "path": "orders.lines.product", "requireMatch": true },
        { "query": "comparison", "path": "open-orders.lines.product", "requireMatch": false }
      ]
    },
    {
      "id": "period",
      "kind": "dateRange",
      "label": "Order date",
      "bindings": [
        { "query": "sales", "path": "orders.placed-on", "requireMatch": true }
      ]
    }
  ],
  "queries": [],
  "root": {}
}
```

Both queries here ask the customers. One control narrows the whole hierarchy of `sales`, since what a customer has of its orders, its open orders, and its large orders is all worked out from its orders, and only the open orders of `comparison`. Which it is is the author's to say, by the path, and changing the path alone changes it. The whole report is the fixture `tests/AbcDw.Core.Tests/Reporting/Fixtures/customer-sales.v3.report.json`.

| Part of a path | What it is |
| --- | --- |
| Every field but the last | A field that leads to many entities, each a field of the entity the one before leads to: `orders`, then `lines`. A field an expression works out from another, such as `open-orders`, is followed like any. |
| The last field, for a `selection` | A field that leads to one entity of the population the selection names: `product`. That population is named by its plural ID, and its entities are told apart by one field that holds a text or an integer. |
| The last field, for a `dateRange` | A field that holds one date: `placed-on`. Along a path it is a date the entity has itself, or one that an entity it leads to one of has, and not one that is worked out from what the entity leads to many of. |

A path of one field narrows the rows of the query themselves, as a binding of version 2 does: `placed-on` for a query that asks the orders, or `customer` for a selection of customers. A longer path narrows what a row leads to along it, as a path filter of the context (see [Reading a query from the data](#reading-a-query-from-the-data)): the measures of every field on that way are worked out from what is left, and a field on no such way is as it was.

`requireMatch` is said of a path of more than one field. With `true`, a row of the query that leads to nothing that is left is left out. With `false`, such a row stays, with counts of zero and sums of nothing. It may be left out, which is as `true`, and is always written. It is not said of a path of one field, where a row is there or it is not.

One parameter may be bound to one query by several paths, and to several queries by a path each. Every binding is found in the model when the report is described, whether or not anything is chosen, each fault with a code and a path such as `$.parameters[0].bindings[1].path`:

| Code | What is wrong |
| --- | --- |
| `DuplicateParameterId` | Two parameters of the report have the same ID. |
| `UnknownSelectionPopulation` | A selection names a population the model does not have. |
| `UnsupportedSelectionKey` | The entities of that population are told apart by several fields together, or by something other than a text or an integer. |
| `NoBindings`, `UnknownQuery` | As in version 2. |
| `DuplicateBinding` | A parameter is bound to the same query by the same path twice. |
| `UnknownBindingField` | An entity on the path has no such field, or a step names none. |
| `BindingStepNotCollection` | The path goes on after a value, or after a field that leads to one entity. |
| `IncompatibleBindingField` | The last field is not what the parameter narrows by: it leads to many entities, to an entity of another population, or holds something else than one date. |
| `UnsupportedRequireMatch` | `requireMatch` is said of a path of one field. |
| `InvalidId` | Also: a parameter that is bound to one query more than once has an ID too long for the number that follows it in the name of what it narrows by. |

What a reader chose is given beside the report as before, by the ID of each parameter: a period as its two days, and a selection as the list of its keys.

```json
{ "values": { "product": ["W", "G"], "period": { "from": "2026-12-01", "through": "2026-12-31" } } }
```

| What is given | What is done |
| --- | --- |
| A parameter left out | Nothing is chosen, and nothing is narrowed by it. |
| A list with no key (`EmptySelection`) | Refused: to choose nothing, the parameter is left out. |
| A key of another type than the key of the population (`InvalidKey`) | Refused, each such key where it stands. A key is a text for a text key, and a whole number for an integer key. |
| A period for a selection, or keys for a period (`IncompatibleValue`) | Refused. |
| More than 100 keys, each counted once (`TooManyKeys`) | Refused. |
| The same keys in another order, or a key twice | The same selection: the keys are taken each once and in one order, so the query is asked under the same context and its pages have the same mark. |
| A key of the right type that no entity has, or none the reader may read | Read, and narrows to nothing. Whether there is such an entity is not asked. |
| Text that differs in capitals or in spaces at its end | Another key: keys are compared character for character, on every engine. |

`ContextOf` makes of a selection the condition that the entity the last field leads to has one of the keys: `equals(product.code, "W")`, or `or(equals(product.code, "G"), equals(product.code, "W"))` for two. For a path of one field that is a filter about the rows of the query. For a longer path it is a path filter that is followed through every field but the last. Each is named after its parameter, `parameter-product`, and from the second binding of a parameter to the same query on with the number of the binding, `parameter-product-2`. What the host gave is kept whole, with the reader's after it: its restrictions, its filters, and its path filters.

The fifteen cases of `filter-cases.json` (see [Reading a query from the data](#reading-a-query-from-the-data)) are said as reports by `SalesReport.OfCase` in the tests, fourteen of them: one narrows the lines by their amount, which is neither some products nor a period. Each comes to the context the file applies. On both engines the fourteen give the customers and the totals the file says when they are read through a report (`ReportSelectionContractTests`), and through the API thirteen of them do, by a definition that is not saved, by a kept report, and by the agent's tool alike (`ReportSelectionApiTests`): the fourteenth needs what the host restricts a person to, of which it says nothing yet.

### Saving a report

`ReportController` keeps the reports in the `report_registry` schema, on both engines: it lists them, reads one with the number of its latest revision, reads the history of one, saves, and removes.

A report is saved only when it holds against the semantic layer as the database keeps it at that moment. One that does not is not saved, and the answer lists everything that is wrong with it, as describing it does. The semantic layer is never held to the reports in turn: a change to it that a report does not survive is made all the same. The report stays as it was kept and is still read. Described against the model as it is now it tells what it no longer finds, and it is saved again once it is put right.

A change says the revision it was made from, and is refused when that is no longer the latest. So of two who change the same report, a person and the agent or two people, the second is told that the report changed under them and what revision it is at, and reads it again. Nothing either did is lost without a word. A report that is to be new says no revision, and is refused when there is a report of its ID. A removal says the revision it removes, by the same rule.

| What is saved | What happens |
| --- | --- |
| A new report, with no revision said | It is registered as revision 1. Refused when a report of that ID is there. |
| A change, with the latest revision said | It is the next revision. |
| A change, with an earlier revision said | Refused: the report was changed since. Nothing is written. |
| What the report says already | Nothing: no revision is recorded. |
| A report that does not hold | Not saved. Everything that is wrong with it is listed. |

Each report keeps its history: what it said after each time it was registered or changed, and that it was removed, with who did it, when, and why. A removed report keeps its history, and one registered again under the same ID goes on from it, so no number of a revision is used twice.

What is not there yet: a report cannot be given another ID, and nothing says, before a change to the semantic layer is made, which reports it would break.

### Reports over the API

| Request | What it does |
| --- | --- |
| `GET /api/reports` | Lists the reports: the `id`, the `title`, and the `revision` of each, and whether it `holds` against the semantic layer as it is now. |
| `GET /api/reports/{id}` | Reads one report: its `revision`, its `definition`, whether it `holds`, and the `errors` that say what is wrong with it now. |
| `PUT /api/reports/{id}` | Registers a report, or gives it another definition. Carries the `definition`, the revision it was made from as `basedOn`, and an optional `comment`. Answers the `revision` it is now and whether anything `changed`. |
| `DELETE /api/reports/{id}?basedOn=…` | Removes it, at the revision said. `comment` says why. |
| `GET /api/reports/{id}/history` | Reads its history, the latest entry first. |
| `POST /api/reports/describe` | Checks a `definition` that is not saved: whether it `holds`, the `errors`, and what each of its `queries` gives. Saves nothing. |
| `POST /api/reports/pages` | Reads one page of the rows of a node of a query. |
| `POST /api/reports/options` | Reads one page of what can be chosen of a selection the report declares: the keys of the entities of its population, each with what stands for it. |

Everyone who is signed in reads the reports, checks a definition, reads pages and options, and saves a report: a report shows nothing its reader could not ask the semantic layer for, and its history and the rule of revisions keep what one person saves from being lost to another. Engineers remove one.

A new report says no `basedOn`. A change made from a revision that is no longer the latest is answered 409, with the revision it said as `basedOn` and the one the report is at as `latest`. A report that does not hold, or a definition that is not written as a report is, is answered 400 with the `errors`, each with its `code`, its `path`, the `element`, `query`, and `node` it is about, and its `message`. Checking a definition answers 200 either way, with the same errors: it is how a person or the agent finds what to put right before saving.

A page is asked for with `report`, the ID of a kept report, and `revision`, the revision it was read at, or with `definition`, a report that is not saved, and with the `query` and the `node`. To read the rows under a row it carries `ancestors`: for each node above, from the root down, the `node` and the `identity` an earlier page gave that row, whole and as it was given. `offset` and `limit` say which rows, and `version` the version of the page the rows above were taken from.

```json
{
  "report": "call-performance",
  "revision": 3,
  "query": "geography",
  "node": "states",
  "ancestors": [{ "node": "countries", "identity": { "country": "US" } }],
  "version": "5d0c3a1e9b7f2a44"
}
```

A page of a kept report is asked of the revision whoever asks is looking at: the first rows, a later page, the rows under a row, and a page that is tried again all say it. The report is read once and the page is answered from what was read. Where the report was saved again since, nothing is read: the answer is 409 with the code `ReportRevisionChanged`, the `report`, the revision the request said as `requested`, and the one the report is at as `latest`. Removed and saved again under the same ID, a report goes on from its history, so no revision read before is the one it is at. A report that is not there is 404, and a kept report asked for with no `revision`, or one that is no whole number, is 400. A `definition` that is not saved has no revision, and says none. A client written before the revision was required reads the report first, with `GET /api/reports/{id}` or from the list, and sends the `revision` it was given.

Four values keep what is read and what is changed in step, each for a thing of its own:

| Value | What it guards |
| --- | --- |
| `schemaVersion` | How a definition is read from its document. |
| `basedOn` | Which saved revision a change or a removal starts from. |
| `revision` | Which saved definition a page is read from. |
| `version` | That the rows under a row are read under the same definitions, mappings, and columns as the row was. |

A revision says which definition the rows are of, and nothing of when the data was read: each page is a statement of its own, and two pages of one revision can see the data at two moments.

The answer has the `columns` with the kind of each, the `rows`, each with its `identity` and its `values` by output, the `children` a row opens into, and `offset`, `limit`, `hasMore`, and `version`. A whole number and a decimal are written as text, as everywhere in the API, so that no digit is lost, and an identity is read back as the kind of value the query says each part is.

```json
{
  "node": "states",
  "columns": [{ "id": "label", "kind": "text", "nullable": true }, { "id": "calls", "kind": "integer", "nullable": false }, { "id": "share-of-parent", "kind": "number", "nullable": true }],
  "rows": [
    { "identity": { "state": "MA" }, "values": { "label": "MA", "calls": "3", "share-of-parent": "0.6" } },
    { "identity": { "state": "NH" }, "values": { "label": "NH", "calls": "2", "share-of-parent": "0.4" } }
  ],
  "children": [{ "node": "calls", "scope": "parentMembers", "through": null }],
  "offset": 0,
  "limit": 100,
  "hasMore": false,
  "version": "5d0c3a1e9b7f2a44"
}
```

A request says nothing of what narrows a page beyond the rows it is under and the parameters its report declares: restrictions are the host's to say, and a request that carries `restrictions`, `filters`, or anything else it does not take is refused. Nothing restricts anyone yet, so the host says none.

What is set of the parameters a report declares travels with each page request as `values`, by the ID of the parameter: a period as its two days, and the selection of a report of version 3 as the list of its keys, `"product": ["W", "G"]`. Left out, or an object with nothing in it, nothing is set.

```json
{
  "report": "call-performance",
  "revision": 3,
  "query": "geography",
  "node": "countries",
  "offset": 0,
  "limit": 50,
  "values": {
    "period": { "from": "2026-03-02", "through": "2026-03-06" }
  }
}
```

A period says both of its days, each as a day of the calendar written `2026-03-02`, with no time of day and no time zone: a day is the same day wherever it is asked from. Both days are taken, and the same day twice is that day. Values are never kept: the report, its revision, and its history are the same whatever anyone sets. A request with a period is sent for a query the period is not bound to as well, and that query is read as if nothing were set.

Values that are wrong are answered 400 with `errors`, each with a `code` and a `path` under `$.values`, before anything is read:

| Code | What is wrong |
| --- | --- |
| `InvalidValue` | The values are no object, or a value is none, or is neither an object with the two days of a period nor a list of keys, or a day is no text, or a key is neither a text nor a whole number. |
| `MissingProperty` | A period says one of its days and not the other. |
| `UnknownProperty` | A value says something else than `from` and `through`. |
| `DuplicateProperty` | A parameter, or a day, is said twice. |
| `InvalidDate` | A day is no day of the calendar, or has a time. |
| `ReversedRange` | A period ends before it starts. |
| `UnknownParameter` | The report declares no such parameter. A report of version 1 declares none. |
| `IncompatibleValue` | A period is given for a selection, or keys for a period. |
| `EmptySelection` | A selection is given as a list with no key. To choose nothing, the parameter is left out. |
| `InvalidKey` | A key is of another type than the key of the selection's population. |
| `TooManyKeys` | A selection holds more than 100 keys. |

The semantic `version` of a page says what it was read under, the values among it. The rows under a row are asked for with the same values as the row was read with, and with the `version` of its page: asked for with other values, they are refused as `StaleRequest`. So a client that sets or clears a period, or chooses other products, reads the query again from its root. The same keys in another order, or a key given twice, are the same selection, and so the same `version`.

What can be chosen of a selection is asked for with the report, as a page is, and the ID of the selection:

```json
{
  "report": "customer-sales",
  "revision": 3,
  "parameter": "product",
  "search": "gad",
  "offset": 0,
  "limit": 50
}
```

```json
{
  "parameter": "product",
  "population": "products",
  "options": [{ "key": "G", "label": "Gadget" }],
  "offset": 0,
  "limit": 50,
  "hasMore": false
}
```

| Part | What it is |
| --- | --- |
| `report` and `revision`, or `definition` | The report, kept or not saved, as for a page. A kept report that was saved again since is answered 409 with `ReportRevisionChanged`. |
| `parameter` | The ID of a selection the report declares. A parameter the report does not declare is 404, and a period, which has nothing to choose from, 400. |
| `search` | What was typed to find an entity: those whose label holds it, or whose key does where the key is a text, whatever its capitals, and the one whose key is that number where the key is a number. Left out, or blank, for all of them. |
| `offset`, `limit` | The page: 50 options where `limit` is left out. |
| `key` | What `values` takes for the selection, written as it is given back: a text, or a whole number as a JSON number. A browser holds such a number exactly up to 9,007,199,254,740,991. |
| `label` | What stands for the entity: the field its population names as its representation field. Left out where it names none, or names the key itself: the entity is then shown by its key. |

The options come in the order of their labels, then of their keys. They are read as a page is: as the consumer, under what the host narrows the person asking by, so a population the consumer may not read is answered 409 with `NotBound`, and nothing is listed that a page of the report could not show. A request names a selection of the report and nothing else: saying a population, a field, or a condition is refused. Only the selection itself has to hold, which is its population and the one field its entities are told apart by: one that does not is answered 409 with `ParameterNotBound` and the `errors`. A binding of the report that does not hold keeps its query from being read, and not the entities from being listed. The options are those of the population whatever else is set: a period beside the selection does not narrow them.

A page that cannot be read is a problem with a `code`, as [Reading a query from the data](#reading-a-query-from-the-data) lists them. `NodeNotFound` and `InvalidPath` are 400, since the request is wrong. The others are 409, since they say how things stand: `PathNotFound` for a row above that is not there now, whether it was made up, removed, or is not the person's to see, `StaleRequest` for a `version` that is no longer the latest, `ReportRevisionChanged` for a kept report that was saved again since the `revision` said, `ParameterNotBound` with the `errors` for a query that a parameter of the report narrows when its binding no longer holds, whether or not anything is set, `NotBound` with the `diagnostics` that say what is in the way between the query and the data. Where a diagnostic names a table or a column, as `physical`, only engineers and administrators are told.

### The Reports page

The Reports page lists the reports there are, with one that no longer holds marked as such, and opens one on three tabs.

**Report** shows it: its elements in the order it gives them, each reading its own rows from the data for whoever looks. A metric is a number under its title. A table shows the rows of its first level, fifty at a time, and a row opens into the rows of the next level under it, under headings of their own, as far as the table has levels. The rows under a row are asked for with that row's identity as the page gave it and with the version of the page it was read on. Nothing is worked out in the browser: a share is as the query gave it, shown as a percentage where the report says so, and where there is no value a dash stands and never a zero. A number is shown from the digits the API sends, in the way of the reader's language, and never by way of a number of the browser's own, which holds some sixteen digits: `9007199254740993.25` is shown as `9,007,199,254,740,993.25`. A browser from before 2023, which cannot format a number from its digits, shows one it does not hold exactly as it is written, a share with its point moved two places and a percent sign, and never rounded.

A report that declares parameters shows a control for each above its elements. A period is on one line: the label the report gives it, the first day and the last, and Clear once anything is picked. There is no button to apply it: once both days are picked and are a period, the report is narrowed by itself, a moment after the days were last changed, so that stepping through days with the keys asks for the report once. Days that are no period, such as one day alone or a last day before the first, narrow nothing: what was applied stays applied, and a line under the days says so and which days are shown. A period that is applied, or cleared, reads each element the period narrows again from the top, with nothing open, and leaves the others as they are. Rows that were read under one period are never shown under another: an answer that arrives after another period was applied is not shown. Nothing is saved and the address stays the same: the period is of that showing of the report alone, and another tab, another person, and the preview of a definition each have their own.

A report of version 3 shows a control for each of its parameters, in the order it declares them, side by side where there is room and under one another where there is not. A selection is on one line too: its label, the entities that are chosen, each with a way to take it out again, a field that finds one more, and Clear once anything is chosen. A click in the field lists what can be chosen, as `POST /api/reports/options` gives it for the report that is shown: fifty at a time with more on request, each entity by what stands for it with its key beside it, in the order of that, and what is chosen marked. Typing narrows the list to the entities whose label or key has what was typed, whatever its capitals, asked of the server once the typing pauses. A click, or Enter on the option the arrow keys have reached, chooses an entity or takes it out again, and the list stays open for the next; Escape closes it. There is no button to apply a selection either: a moment after it was last changed the report is narrowed by it, so that choosing three products one after another asks for the report once. The same keys are the same selection in whatever order they were chosen, and are asked for and kept under one name. A list that cannot be read, such as that of a population the consumer may not read, says why in place of its options.

Each element is sent what is set of the parameters that narrow its query, and nothing of the others, so one product control can narrow the whole of one table and only the open orders of another, as the report's bindings say, while a number of a third query stays as it is and is not read again. What is chosen stays chosen when a definition that is being written is previewed again: it then narrows whatever the parameter of that ID is bound to in what is written now, so that the path of a binding can be changed and the two compared. A report as it is shown is as wide as the place it is shown in: a table that is wider is moved sideways in a place of its own, and the controls wrap above it.

An element that cannot be read says why in its place, and the others are shown. Where the rows under a row are asked for and that row is no longer there, or the report has changed since it was read, the place says so and offers to read the report again from the top, which keeps what is still there open. A report that no longer holds against the semantic layer lists what it no longer finds above what it can still show.

Every page is asked of the revision the report was opened at. Where someone saved the report again in the meantime, nothing more is read from the revision that is shown: the rows that were read stay, the place that asked says it was not read, and the report says over everything that it is at another revision now and offers to read that one, which opens the report anew from the top.

**Definition** is the report as it is written, as JSON, to be changed by hand. Check tells what is wrong with it, each thing with its place in the definition, or that it holds. Preview shows it as it would be shown, read from the data, before anything is kept. Save asks why and saves it as the next revision. Where someone else saved the report in the meantime, what is written is not saved over theirs: the dialog says what revision the report is at and offers to read it in place of what is written. A new report is written the same way, from a definition with every part a report has and nothing in it. There is no editor of forms yet.

What is saved is the report that was opened, whatever ID is written: a definition that says another ID is not sent, and says so at `$.id`, so that what is written while one report is open is never saved over another. A change is not turned into a new report either: a new report is written as one.

What is written and not saved stays written while the browser tab is open, as it is, whether or not it can be read as a report: on another tab of the report, on another report, and in another part of the application. It is kept in the browser's memory alone, for each report and for the new one, with the revision it was written from, and the list marks each report that has some. The browser asks before the tab is closed or read again. When the report is saved again by someone else, or by the agent, what is written stays of the revision it was written from: it says so, it is refused when it is saved, and discarding it reads the report as it is now. It is let go when it is saved, when the person discards it, and when they sign out.

**History** lists what was done to it, the latest first, with who, when, and why, and what it said from then on set against what it said before.

Everyone saves a report here, and only engineers are offered to remove one.

### The agent's tools for reports

The agent has a tool for each endpoint under `/api/reports`, defined beside those endpoints in `src/AbcDw.Server/Reports`. Three read what is kept, and every user has them: `report_list`, `report_get`, and `report_history`. Three carry a definition and save nothing, so they are run when the agent uses them, for every user: `report_describe`, which checks a definition and tells what each of its queries gives, `report_page`, which reads a page of a kept report, at the revision `report_get` gave, or of a definition that is not saved, as its user may see it, and `report_options`, which lists what can be chosen of a selection of either. Two change something and are proposed: `report_save`, which every user has, and `report_remove`, which is an engineer's. So the agent drafts a report from what it is asked for, checks it, looks at its pages, puts right what is wrong, and proposes to save it, and the person who confirms is the one who saved it. How a query and an element are written is said once, with `report_describe`, since nothing else the agent has says it, and comes with a small report as an example, which a test checks is one that holds.

The same text says how parameters are declared in version 3 of the format, a period and a selection each bound by a path, with what turns the example into a report that declares one of each, which the test checks too. `report_page` takes `values` as the API does, and `report_options` gives the keys a selection takes, so the agent drafts a report with parameters, checks it, looks at it with a period set and products chosen, and proposes the report: what is proposed and saved is the declaration, and no day or key anyone set. Where a call is refused, the agent is told the words of the refusal and, under them, each thing the answer lists as wrong with where it is, which is what says what to put right.

A consumer's agent therefore has one tool that changes something, and is told how a change is proposed and confirmed, as an engineer's is.

## Enterprise model and semantic mappings

AbcDw separates the business meaning of data from its physical representation.

The enterprise model is to describe the business: the things it deals in, how they relate, and as much more of what makes it up as it comes to hold. It is to be designed through the API and the pages, and the semantic mappings that bind it to transformations and tables are to hang off it. It is being designed, and nothing of it is built yet.

For example, the **Sales Order** of the enterprise model can be mapped to the `sales_orders` transformation with `order_id` as its key. A consumer can discover what a sales order is and resolve that mapping to the published table `warehouse.sales_orders` without knowing the original ERP system or how its data was acquired.

This is intended to support both human and machine consumers. An AI agent, for example, should be able to discover business concepts, inspect their mappings, determine freshness, and query authorized warehouse data without inventing relationships from physical table names alone.

## Users

Everyone who uses a deployment signs in, and has one of three roles. Each role may do what the one before it may, and more.

| Role | May do |
| --- | --- |
| Consumer | See what the warehouse holds: the sources and their datasets, the references, the transformations and their validations, the rows of each, where each comes from, and what refreshing did. Change nothing. |
| Engineer | Also change what the warehouse holds: sources and datasets, references and their rows, transformations and validations, and refresh them. Read how the deployment is set up. |
| Administrator | Also change the deployment itself: set its database up, say what it calls itself, keep its secrets, make its connections to other servers, and add and change its users. |

What a user changes is recorded under their name, wherever a change is recorded. The roles hold for the whole deployment: there is no permission for one source or one reference. A consumer who reads the warehouse through SQL or a BI tool does so with a login of the database, which AbcDw does not manage.

### Signing in

Users are kept by AbcDw, under Users on the Administration page, where an administrator adds them, gives them another role, keeps them from signing in, gives them another password or says which [sign-in method](#sign-in-methods) they sign in with, and takes them away. A name is 1 to 100 characters of lower-case letters, digits, and `. _ - @`, so it can be an address, and cannot be changed, since it is what changes are recorded under. Nobody changes their own role there or takes themselves away, and the last administrator who may sign in stays one, so a deployment is never left without anyone who can change it. A sign-in method that lets in more than those who were added makes someone a user the first time they sign in, as [Sign-in methods](#sign-in-methods) describes.

A user signs in one way: with their name and a password, or with a sign-in method. A password is 12 to 200 characters of any kind, and length is all that is asked of it. It is never kept: what is kept is a hash of it, made with PBKDF2 over HMAC-SHA-256, with a salt of its own, worked through 600,000 times. A password that an administrator chose, for a new user or for one who forgot theirs, is good for signing in once: the user chooses another before they do anything else, and the one they have is asked for whenever they change it. Five wrong passwords in a row hold a user back for 15 minutes, in which not even the right one is taken. Why a name and a password were not taken is never said, so that an answer does not tell which names there are.

Once everyone else has a sign-in method to come in through, passwords can be kept for administrators alone. That is said under Users on the Administration page, on the line of the password, which says who has a password that would no longer be taken before it is done. The password of anyone else is then kept and not taken, whoever signed in with one is signed out, nobody but an administrator is given one, and the page that signs in says so before anyone types one. An administrator's password still works, which is the way in when a provider does not answer. Said the other way again, every password is taken as it was.

Being signed in is a session. Its token is 32 random bytes, which the browser holds in a cookie that scripts cannot read and that the browser sends to no other site and with no request another site started. The database keeps the hash of the token and not the token, so nobody who reads the database has a session. A session is looked up for every request. It ends when its user signs out, when their role changes, when they are kept from signing in or given another password, when it has not been used for 8 hours, and 7 days after it began at the latest. The session of someone who came in through a sign-in method ends sooner: once it has lasted the hours the method says, they are sent to its provider again.

A deployment that has no administrator who may sign in, as a new one has none, shows a page that makes the first. It asks for a setup code, which the host makes up as it starts and writes to its log: whoever can read the log runs the deployment. The same step creates the schemas and tables of AbcDw's own. The code is another each time the host starts, and is good for nothing once there is an administrator. An only administrator who forgot their password is let in again by whoever runs the database: that user is set to `is_enabled = false` in `access_registry.user_account`, after which the page and the code are there again, and the same name can be taken.

Every endpoint of the API asks for someone who is signed in, but those that are how someone comes to be, and the one that says whether the database answers. A request is made by whoever's session its cookie is the token of, and a request that is not a GET also carries the header `X-AbcDw-Request`, with any value, which a page of another site cannot make a browser send. A request from nobody is answered 401 with the code `not-signed-in`, and one from someone whose role does not allow it 403. Reading takes any role, and changing takes an engineer, except under `/api/administration` and `/api/connections`, where changing takes an administrator, and reading the database, the secrets, and the users takes an engineer. A request that carries SQL to run takes an engineer whatever it does.

| Endpoint | What it does |
| --- | --- |
| `GET /api/session` | Says who is signed in, whether the deployment has an administrator to sign in as, which sign-in methods are offered, and whether a password is taken from administrators alone. |
| `POST /api/session` | Signs in with `name` and `password`. |
| `DELETE /api/session` | Signs out. |
| `PUT /api/session/password` | Gives the user who is signed in another password, with `current` and `replacement`. Every session they have ends, and one begins. |
| `POST /api/setup` | Makes the first administrator, with `code`, `name`, and `password`, after setting the database up. |
| `GET /api/administration/users` | Lists the users, with what each signs in with, and the `tokens` of one that a system signs in as. Never a password, or anything made of one, and never a token. |
| `POST /api/administration/users` | Adds a user, with `name`, `role`, and a `password` to sign in with once, or the `signInMethod` they sign in with and, when it is not their name, their `nameAtProvider`, or, for a user that stands for a system, its first `token`, with a `label` and `expiresInDays`. The answer to that one shows the token once, as `issuedToken`. |
| `POST /api/administration/users/{name}/tokens` | Makes a token for a user that a system signs in as, with a `label` and `expiresInDays` (30, 90, or 365, and 90 when left out), and answers with the `token`, this once, and what is `kept` of it. |
| `DELETE /api/administration/users/{name}/tokens/{id}` | Takes a token away. Whatever signed in with it is refused from then on. The only token a user has is not taken away. |
| `PUT /api/administration/users/{name}` | Gives a user another `role`, or lets them sign in or not with `isEnabled`. A role that a sign-in method gives for the provider's groups is changed at the provider. |
| `PUT /api/administration/users/{name}/password` | Gives a user another `password` to sign in with once. One who signed in with a sign-in method signs in with the password from then on. |
| `PUT /api/administration/users/{name}/sign-in-method` | Has a user sign in with the sign-in method `method` from now on, as `nameAtProvider`. Their password stops working. |
| `DELETE /api/administration/users/{name}` | Takes a user away. What they did stays recorded under their name. |
| `GET /api/administration/password-sign-in` | Says whether a password is taken from administrators alone, as `administratorsOnly`, and which users have a password and are no administrators. |
| `PUT /api/administration/password-sign-in` | Says whom a password is taken from, with `administratorsOnly`. |

Other machines sign in over HTTPS alone, as [Serving it over HTTPS](#serving-it-over-https) describes, so a password and a session's cookie never cross the network as they are.

What is open around signing in is listed under [Current status and roadmap](#current-status-and-roadmap).

### API users

A system that is no browser, such as what starts the nightly refresh from outside, signs in with a token. It is given a user of its own, an **API user**, a consumer or an engineer, that stands for it: what the system does is recorded under that user's name and held to its role, as with anyone, and the system is stopped by keeping the user from signing in or by taking the user away. A user signs in one way, so a user that has tokens has neither a password nor a sign-in method, and is given neither until its tokens are taken away.

API users are listed apart from the people, in a group of their own under Users on the Administration page. An administrator adds one there with its first token, and makes more for it later, in the dialog of its tokens, each with a label that says what it is for and for 30, 90, or 365 days. A token is `abcdw_` and 32 random bytes. It is shown once, in the answer to the request that made it. What is kept of it is its hash, so nobody who reads the database can sign in with a token that is kept there, and one that is lost is replaced, not looked up. An API user can have several, so that one takes the place of another without the system being stopped meanwhile: make the new one, give it to the system, and take the old one away. It keeps at least one, which is what tells it from the other users: its only token is not taken away, and gives way to another that is made first, or goes with the user. What is listed of a token is its label, who made it and when, when it was last used, to within a few minutes, and when it expires, with a mark from two weeks before. An expired token stays listed until it is taken away, so that it can be seen why a system stopped.

The system sends the token with every request:

```bash
curl -X POST https://abcdw.example.com/api/refreshes \
  -H "Authorization: Bearer abcdw_..." -H "Content-Type: application/json" \
  -d '{"all": true}'
```

It then reads `GET /api/refreshes/{id}` until the run has ended, and its `summary`, as [Refresh](#refresh) describes. A request that carries a token needs no `X-AbcDw-Request` header, since a browser sends a token for no site by itself, and is told by its token alone: a cookie that came with it is not looked at. A token that is not taken is answered with 401 and the code `token-not-taken`, whatever the reason: it was never made, has expired or been taken away, or its user may not sign in. The role is the one the user has at that moment.

No token is made for an administrator, and a user that has tokens is not made one: a token is kept by a system, in a file or a setting, where more can read it than a password in someone's head, so what it can do stops short of changing the deployment. People do not have tokens of their own: someone who signs in with a password or a sign-in method is given none, since a token would outlast the rules that hold for how they sign in.

### Sign-in methods

A sign-in method is a way of signing in besides a password: an identity provider the organisation already has, which says who someone is. An administrator adds methods under Users on the Administration page, below the users, and the page that signs in shows a button for each that is offered, above the password. A method is of one of two kinds. A provider that speaks OpenID Connect, as Microsoft Entra ID, Okta, Google, Keycloak, and AD FS do, is signed in at on its own page, and AbcDw never sees the password. An [Active Directory domain](#an-active-directory-domain) on the organisation's own network checks a name and a password that are typed on AbcDw's page, or signs in whoever is signed in to Windows on a PC of the domain, with nothing typed. The password AbcDw keeps is always there beside the methods: it is how a deployment is got into when a provider does not answer, and how its first administrator is made.

A provider proves who someone is. Who is let in, of those it vouches for, is the method's to say, and is one of three:

- **Only people an administrator added.** Someone comes in when an administrator has added them as a user who signs in with the method, with the role the administrator gave them and with what the provider calls them when that is not their name here. Anyone else the provider signs in is sent back to the page that signs in, which says so with the name the provider gave, for them to pass on to an administrator. This is what a method does unless it says otherwise.
- **Everyone the provider signs in.** Someone who comes for the first time is made a user then, as a consumer, and has another role once an administrator gives them one. This fits a provider that says nothing of groups, as Google does. It takes a provider that signs in nobody but the organisation's own people for this client: an application for one tenant at Microsoft Entra ID, or one that is internal to the organisation at Google.
- **Whoever the provider gives a role.** The method says which of the provider's groups gives which role, and the provider says which groups someone is in each time they sign in. Someone in one of those groups is made a user the first time they come, and has the role their groups give from then on, the highest when they are in several: given another group at the provider, they have the other role the next time they sign in. Someone in none of the groups is not let in, and is signed out wherever they are signed in. They stay listed as the user they were, with the role they last had, until an administrator removes them: a group that is written otherwise in the method than the provider names it looks the same as someone who is in none, so nothing is taken away on the strength of it. So who may do what is said at the provider and nowhere else. An administrator here does not change such a role, and can still keep someone from signing in, which holds whatever the provider says.

Whichever it is, the first time someone comes they are told by what the provider calls them, in any capitals, and the ID the provider knows them by for good is kept. From then on they are told by the ID: called otherwise at the provider later, they stay the user they were, and someone else who is given their old name there does not become them. A provider never takes over a user who is here already under the same name, such as one who signs in with a password: someone the provider calls by that name is not let in, and is told that the name is taken. Someone who is made a user when they first come has what the provider calls them as their name here, which has to be a name a user can have, and the method as who added them. An administrator can add someone under another name before they come, with what the provider calls them, and can say again how a user signs in, which has them told by the name once more, as when the provider was set up anew. A user who is removed is made a user again when they next come through a method that still lets them in, so someone is kept out by keeping them from signing in, not by removing them.

A deployment is not left without anyone who can change it. The only administrator who may sign in stays one, and is let in, whatever a provider says of their groups, until there is another. An administrator who signs in with a method does not stop it from being offered themselves, which would leave them with no way back in. And a change to who a method lets in, or to the roles its groups give, signs out whoever came in through it, so that they come through the provider again, but for the administrator who made the change, who can then still put right what they said.

Someone who came in through a method stays signed in for the hours the method says, from 1 to 168, and 10 when it says nothing else. After that they are sent to the provider again, which is when the deployment hears what has changed there: that someone is in other groups, or is no longer signed in by the provider at all. Until then they are signed in as they were.

A user signs in one way. One who signs in with a method has no password here, and is not offered to change one. One who is given a password signs in with no method any more. Either change ends the sessions they have. A method can be kept and not offered, which takes its button away and signs out those who came in through it, and it is not deleted while users sign in with it.

Signing in goes through the browser. It is sent to the provider with a code challenge, and holds what ties the answer to this attempt in a cookie that the deployment's key sealed, for ten minutes, so nothing is written to the database for someone who is not signed in. The provider sends it back with a code, which only the host can turn into the provider's proof: it shows the provider what the challenge was made from, and the client secret when the provider gave one. The proof is a token the provider signs, and it is taken when it is signed with a key the provider publishes, by one of the algorithms that sign with a key pair, was issued by that provider for this deployment and for this attempt, and has not run out. It says who signed in: the ID the provider knows them by, what it calls them, and, for a method that goes by groups, which groups they are in. A provider that leaves either of the last two out of its proof is asked for it at the address OpenID Connect has for saying more of whoever signed in, with the token the provider gave beside its proof, and what it says there is taken only when it is of the one the proof names. The password someone types at the provider never comes to AbcDw. From there on being signed in is the same session as with a password. Signing out of AbcDw does not sign anyone out of the provider.

A method names the secret the provider gave, which is kept under Secrets or given to the deployment from outside: no secret is typed into a method, and one that a method names is not deleted. A provider is asked over HTTPS. Only one on the host's own machine is asked over plain HTTP, which is what the development environment's provider is. When signing in with a method does not work, whoever tried is told that it did not, and the host's log says why: what the provider answered, or what was wrong with its proof. When someone is not let in because none of their groups gives a role, the log lists the groups the provider named, which is how a group that is written otherwise in the method than the provider names it is found. The code a provider sends a browser back with is in the address, so a log of requests holds it. It is good once, and only together with what the host holds.

To set one up, the deployment is registered with the provider first, which asks for the address to send people back to and gives a client ID and, mostly, a secret:

- **The address to give the provider** is `/api/session/methods/{id}/callback` at the deployment's address, where `{id}` is the ID the method is to have. The form that adds a method shows it as the ID is typed. It is at `AbcDw:PublicUrl` when the host was told one, which a host behind a proxy should be, and otherwise at the address the administrator's browser used.
- **Microsoft Entra ID:** register an application for a web platform with that redirect URI, and make a client secret. The provider address is `https://login.microsoftonline.com/`, the tenant's ID, and `/v2.0`. The claim that names someone is `preferred_username`, which is what a method takes when it names no other, and holds the name they sign in with at Microsoft. For roles from the provider there are two ways. Either give the application roles of its own under App roles, assign people to them under Enterprise applications, and have the method read the claim `roles`, with the value of each role as a group. Or add a groups claim under Token configuration, and have the method read the claim `groups`, with the object ID of each group as a group. Microsoft puts at most 200 groups into a proof, so in a large organisation send only the groups that are assigned to the application, or use the application's roles. Assigning a group to an application, in place of each person, takes the P1 or P2 edition of Entra ID.
- **Keycloak:** make a client with client authentication and the standard flow, with that redirect URI. The provider address is the realm's, such as `https://sso.example.com/realms/main`, and the secret is under the client's credentials. For roles from the provider, give the client a mapper of the kind Group Membership, with the token claim name `groups`, the full group path off, and the ID token on. Each group is then named by its name, and the method reads the claim `groups`.
- **Google:** the provider address is `https://accounts.google.com`, and the claim that names someone is `email`. An address Google has not verified is not taken. Google says nothing of groups, so a method for it lets in those who were added, or everyone, for an application that is internal to the organisation.
- **Okta:** the provider address is the organisation's address at Okta. For roles from the provider, give the application a groups claim and have the method ask for the scope `groups` besides the ones it always asks for. Where Okta leaves the groups out of its proof, they are read where it says more of whoever signed in.
- **An Active Directory on premises:** asked directly by a method of the other kind, as [An Active Directory domain](#an-active-directory-domain) describes, which has people type their password on AbcDw's page, or signs them in with the Windows sign-in of their PC, where no password comes near AbcDw. To keep a typed password on a page of the organisation's own, go through AD FS, which speaks OpenID Connect, or through a provider such as Keycloak in front of the directory. AD FS names someone's groups in its proof only when a rule of the application's Web API sends them, under the claim the rule names, and when the method asks for the scope `allatclaims`.

Of these, Keycloak is the one the browser tests sign in against, with roles from its groups too. The others speak the same standard, and have not been signed in with from this repository.

Then keep the secret under Secrets, add the method with the provider address, the client ID, and the secret's name, and try it: Try asks the provider what it says of itself and signs nobody in. Whether the client ID and the secret are right, and whether the provider names someone's groups, shows when someone signs in.

#### An Active Directory domain

A method of the kind Active Directory signs people in at a Windows domain, in one of two ways or in both. With the first, people type the name and the password they sign in to Windows with: the page that signs in shows the method's button, which opens a form for the two. AbcDw shows them to a domain controller, which takes them or does not, and then asks the controller who it took them for and which groups they are in. With the second, [the Windows sign-in of a PC](#the-windows-sign-in-of-a-pc), nobody types anything. Who is let in, the roles that groups give, and for how long someone stays signed in are said as for any method, whichever way someone comes.

A password that is typed passes through AbcDw, which is what tells that way from every other. It is shown to the controller and to nothing else, and is never kept, in the database or in the log. AbcDw is still a place where a password of the whole organisation is typed: someone who took over the host could read passwords as people sign in, and a second factor that the organisation's own sign-in asks for is not asked for here. Where that is not acceptable, the method takes the Windows sign-in of a PC alone, or the directory is reached through AD FS or another provider in front of it, as a method of the first kind.

A controller is asked over LDAP, and never in the clear. The connection is encrypted from its first byte, on port 636, or right after it is opened, on port 389, and the controller's certificate is checked before anything is shown to it. A controller's certificate is mostly issued by an authority of the organisation's own, which the host knows nothing of, so a method says which certificates vouch for its controller: the authority's, or the controller's own, which is then taken whatever name it is good for, until it runs out. With none said, the authorities the host trusts do. They are certificates, which anyone may read, and a private key is refused. Try asks the controller which domain it keeps, and shows the certificate it presents, with its fingerprint and whether anything vouches for it. Until something does, nobody signs in with the method.

A name is taken as it is typed when it says its domain, as `ana@contoso.local` and `CONTOSO\ana` do, and as an account of the controller's own domain when it does not. Who someone is, is what the controller says of whoever it took, not what they typed.

A controller would take someone by other names as well: by where their entry is in the directory, by an ID of that entry, and by their account written with characters it takes for others or for nothing, since it compares names without regard to capitals, accents, or the width of a character. Each of those can be written in ways without number, which would let someone guess at a password past the count below. So they are not shown to a controller, and are answered as a wrong name is. A name is an account name of up to 256 characters, with its domain or without, with neither `=` nor `/` in it, in characters of which it is known how a controller compares them: ASCII, the long-established letters of the Latin, Greek, Cyrillic, Armenian, Hebrew, and Arabic alphabets, Japanese kana, Chinese characters, and Korean syllables. A name in other writing, such as Thai or Devanagari, is not taken: its owner signs in with the other of their two names, the account name or the one with an `@`, where that one is written in what is taken. A host that is run without what its operating system knows of characters, as .NET's invariant globalization has it, takes names in ASCII alone. The account name is what the method knows them by the first time, and the ID the directory has for them for good from then on, so someone who is renamed there stays the user they were. A group that gives a role is named by its account name, such as `AbcDw Engineers`, or by where it is in the directory, as a distinguished name. Someone is in a group when the controller counts it among theirs: through another group too, and the group every account has from the start. A group the directory does not have gives nobody a role, and the host's log names it each time someone signs in.

A name and a password the controller does not take are answered as a password AbcDw keeps is: without saying which of the two is wrong, or that the account is held back. A directory holds an account back of its own accord after its own number of wrong passwords, and the page that signs in is to be no way of using that against someone. So after five wrong passwords in a row for a name, the controller is not asked about that name for 15 minutes, however the name is written: with its domain, in capitals, or with accents, it is counted as the one name a controller takes it for, which a test holds against the way Windows itself compares names. An account whose two names differ before the `@` is counted under each. That count is kept in the memory of the host, and each host counts for itself. A password that is right and cannot be used is said for what it is: that it has run out or has to be changed, which is done where one signs in to Windows, or that the directory does not let the account sign in. A name with an empty password is never shown to a controller, which takes it for nobody in particular and says yes.

AbcDw speaks LDAP itself, over the encryption .NET has, so a host asks a directory the same way on Windows and on Linux, with nothing installed beside it. It asks one domain, the one the controller keeps: people of another domain of the same forest are not found.

To set one up, add a method of the kind Active Directory with the name of a domain controller, or of the domain when that leads to its controllers, and try it. Give it the certificate of the authority that issued the controller's certificate, which whoever runs the directory has, and try it again. Then say who gets in, with the groups that give a role by their names in the directory.

##### The Windows sign-in of a PC

A PC that is signed in to a domain has the domain's word for who is signed in. A method that takes the Windows sign-in of a PC asks the browser for that word, and signs in whoever it is for: nothing is typed, and no password of theirs comes near AbcDw. The page that signs in shows the method's button. For a method that takes both ways, the button opens a page that offers the Windows sign-in first and the name and the password under it, and the person picks: neither is tried in the other's place. Whichever way someone comes, they are the one user, since both ways end at the ID the directory has for them for good.

What the browser sends is a Kerberos ticket: the domain makes it out for one service, the address of the deployment, and encrypts it with the key of the account that address is registered for. AbcDw reads it with the password of that account, which the key is made of, together with the name the account signs in with as it stood when the password was last set. AbcDw finds that name in the directory. So this way takes an account of the domain and a little set up, once, by whoever runs the domain:

1. An account for this alone, such as `svc-abcdw`, with a long password that nobody made up and that does not run out. It needs no rights, and is not to be trusted for delegation. Whoever knows its password can make out a ticket for anyone, good at this deployment and nowhere else, and anyone in the domain can try passwords against it without being seen: so the password is long and random, and is kept nowhere but in the domain and in the secret.
2. The address people reach the deployment by, registered as a service of the account: `setspn -S HTTP/abcdw.contoso.local CONTOSO\svc-abcdw`. The form of the method says the name to register, which is `HTTP/` and the name in `AbcDw:PublicUrl` when the host was told one, and the name in the address bar otherwise. It is registered for this one account and no other.
3. The account set to take tickets encrypted with AES: "This account supports Kerberos AES 256 bit encryption" in Active Directory Users and Computers, and then its password set again, so that the domain has the key for it. The password is also set again after the account is given another name to sign in with, as the tool `ktpass` gives it the name of its service: the key is made of the name as well.
4. The account's password kept as a secret under Administration, and the method told the account and the secret. The password is kept encrypted like any secret, and when the account is given another, so is the secret.
5. Browsers told to trust the address with their Windows sign-in. Edge and Chrome go by the Local intranet zone of Windows, or by the policy `AuthServerAllowlist`. Firefox goes by `network.negotiate-auth.trusted-uris`. A browser that is not told asks for a name and a password in a window of its own. Cancelling that window leads back to the page that signs in, which says what happened.

Try says how far that is: whether the directory takes the account with the password the secret holds, which services it has the account registered for and whether the address is among them, and whether the account says that it takes AES.

A ticket is taken once, while the clock of the host is within five minutes of the domain's, when it is for a web service and encrypted with AES. One that is encrypted the older way (RC4) is not opened: its key is the easier one to find by trying, so the account is set to AES first, as above. What a browser sends where it can get no ticket is not taken either. That is the older way Windows has of saying who someone is (NTLM), which a browser falls back on when the address is not registered for the account, or is registered for two, or when the PC is not signed in to the domain. The person is told that their browser did not sign them in, and the host's log says which it was.

The ticket names whoever it is for by an ID of the domain's, with the groups the domain counted among theirs when they signed in to Windows: a group in a group counts, and a change of groups counts once they have signed in to Windows again. AbcDw then asks the directory, as the account that reads tickets, for the entry of that ID, and whether the account may still sign in, which a ticket that was made out hours ago does not say: an account that was disabled since, or has run out, is not let in. Someone of another domain, and a computer, have no such entry and are not let in.

AbcDw reads tickets with Kerberos.NET, a library of the .NET Foundation, and with nothing of the operating system. So the host can run on Windows or on Linux, and does not have to be part of the domain. It works behind a proxy that passes the `Authorization` header of a request and the `WWW-Authenticate` header of an answer on as they are. A ticket of someone in very many groups can be larger than the headers a host reads by default, 32 KB in all: `Kestrel__Limits__MaxRequestHeadersTotalSize` raises that, and a proxy has a limit of its own.

What this way does not do: the account that reads tickets cannot be a computer's or a managed service account, whose key is made otherwise. Each host remembers for itself which tickets it was shown, so with several hosts a ticket could be shown to each of them once within its ten minutes. And that a ticket was sent over the same encrypted connection it was made for, which Windows calls channel binding, is not checked: the encrypted connection itself is what keeps a ticket from being taken on its way.

Samba's domain controller is what the tests sign in against, in a container, and what the development environment has. It answers LDAP as a Windows controller does, and gives out tickets as one does. The tickets the tests show are made in that container by the Kerberos client that Linux has, as a browser makes them. A Windows domain has not been signed in against from this repository, and no browser on a PC of a domain has been tried.

| Endpoint | What it does |
| --- | --- |
| `GET /api/administration/sign-in-methods` | Lists the methods, with the address to give the provider for each and for a method of any ID, the service a domain is to have the deployment registered as, and how many users sign in with each. Never a secret. |
| `POST /api/administration/sign-in-methods` | Adds a method, with `id`, `name`, and `kind`. One of the kind `OpenIdConnect` has `secret` as the name of a secret, and `openIdConnect` with `authority`, `clientId`, `nameClaim`, the `groupClaim` that names someone's groups, and other `scopes` to ask for. One of the kind `ActiveDirectory` has `activeDirectory` with `server`, `port`, `encryption` as `Ldaps` or `StartTls`, `trustedCertificates` as PEM text, `takesPassword` for a name and a password that are typed, and `serviceAccount` for the account that reads the tickets of the Windows sign-in, whose password is the `secret` the method names. Who it lets in is `whoGetsIn`: `ThoseAdded`, `Everyone`, or `ThoseWithARole`, with the role of each group in `groupRoles`. For how long someone stays signed in is `sessionHours`. |
| `PUT /api/administration/sign-in-methods/{id}` | Changes everything of a method but its ID, and whether it is offered with `isEnabled`. One that lets in others than before signs out those who came in through it. |
| `DELETE /api/administration/sign-in-methods/{id}` | Takes a method away, which no user may still sign in with. |
| `POST /api/administration/sign-in-methods/{id}/try` | Asks the method's provider what it says of itself, and says when the secret the method names is missing. A directory is asked which domain it keeps, and its answer has the certificate it presented and whether anything vouches for it. For a method that reads tickets, it is also asked as the account that reads them, and the answer says whether it takes the account, which services it has the account registered for, and whether the account takes AES. |
| `POST /api/session/methods/{id}` | Signs in with `name` and `password`, which the directory of a method of the kind `ActiveDirectory` checks. When nobody is signed in, the answer says why under `code`. |
| `GET /api/session/methods/{id}/windows` | Signs in whoever is signed in to Windows on the PC, for a method of the kind `ActiveDirectory` that takes that. Asks the browser for its ticket with `401` and `WWW-Authenticate: Negotiate`, reads the ticket the browser asks again with, and sends the browser on to `?returnTo=`, or back to the page that signs in with why, in a cookie that lasts two minutes. |
| `GET /api/session/methods/{id}/start` | Sends a browser to the method's provider to sign in. `?returnTo=` names the page of the application to end up on, and nothing elsewhere. |
| `GET /api/session/methods/{id}/callback` | Where the provider sends the browser back to. Lets the user in and sends the browser on, or back to the page that signs in with why, in a cookie that lasts two minutes. |

Reading the methods takes an engineer and changing them an administrator, as with the rest of Administration. A database that was set up before methods were kept goes on letting its users in with their passwords, and gets the tables when it is set up again under Engine. So does one that was set up before passwords could be kept for administrators alone: it takes a password from everyone until then.

What this does not do yet:

- **What changes at a provider is heard when someone next signs in**, and not before. Someone who is taken out of a group there, or is no longer signed in by the provider, stays signed in here until the hours of their method are up. A provider cannot tell AbcDw to sign someone out.
- **What was done to a method is not kept.** A method says who added it and who changed it last, and has no history.

### Roles in the database

The three roles are mirrored in the database, on both engines, as roles that nobody signs in as. Each has the one before it, as the roles of users do.

| Role | May do in the database | Who has it |
| --- | --- | --- |
| `abcdw_consumer` | Read the schemas of the data sources and of the warehouse: `source_<id>`, `transform`, `warehouse`, `reference`, and `validation`. | Whoever is given it: the login of a person or a tool that queries the warehouse directly. A query of the semantic layer is read as it. |
| `abcdw_engineer` | Also add, change, and remove the rows of the tables in `warehouse`. It owns what holds SQL that users wrote. | The SQL of transformations and validations runs as it. |
| `abcdw_administrator` | What an engineer may. It owns nothing. | The login AbcDw connects with, which through it may run SQL as the engineer. |

Neither the consumer's role nor the engineer's is given anything in the schemas that describe the data or the deployment, the registries, nor in the `remote_<id>` schemas that hold a source's linked tables, which are read through the source's views. So a tool that is given `abcdw_consumer` sees the data and nothing of AbcDw's own, with one statement: on PostgreSQL `GRANT abcdw_consumer TO that_login`, on SQL Server `ALTER ROLE abcdw_consumer ADD MEMBER that_user`.

The administrator's role is how the login AbcDw connects with has the engineer's, which it needs to make a view the engineer's and to run SQL as the engineer. The role owns nothing, and is not meant to: what AbcDw makes belongs to the login it connects with, or on SQL Server to the owner of the database.

SQL that a user wrote is held to the engineer's role by the database, and not only by AbcDw looking at what it names. How differs between the engines, because the two ask different things when a view is read.

On PostgreSQL:

- The input view of a transformation, and the view of a validation, belong to `abcdw_engineer`. A view reads its tables with the rights of whom it belongs to, so a view that named a table of AbcDw's own would be refused by the database, whoever read it.
- A view runs what its SQL calls with the rights of whoever reads the view, so such a view is never read as the login AbcDw connects with. A preview, the check of a validation, and the rows a validation returns are read through the function `transform.up_run_as_engineer`, which runs a statement as the role, and the procedure that loads a transformation's table runs as the role too, inside the transaction that records what the load did. PostgreSQL lets nothing that runs inside either become anyone else.
- So a function that runs SQL of its own, such as `query_to_xml`, runs it as the role: asked for the password PostgreSQL keeps for a link it is told nothing, and asked for a table of AbcDw's own it is refused.

On SQL Server:

- A statement runs as a user and never as a role, so setting the database up also makes a user, `run_as_abcdw_engineer`, that nobody signs in as and that has the engineer's role and nothing else.
- A preview, the check of a validation, and the rows a validation returns are read through the procedure `transform.up_run_as_engineer`, which is declared to run as that user. So is the procedure that loads a transformation's table, inside the transaction that records what the load did. SQL Server ends the switch itself when the procedure ends, also when a statement fails or is stopped, and lets nothing that runs inside it switch back or become anyone else.
- The input view of a transformation, and the view of a validation, belong to `abcdw_engineer`. SQL Server asks whether whoever reads a view may read what the view reads, except where the view and what it reads have one owner: then it does not ask at all. A view that was left with the owner of AbcDw's tables would so read any of them, whoever read it. Made the role's, the view has an owner of its own, and SQL Server asks of everything it reads whether the engineer may read that.
- Run that way, SQL that asks for the hash of another login's password is told nothing, and SQL that reads a file of the server, the transaction log, a linked server, or a database that lets no guests in is refused, whatever the login AbcDw connects with may do. It does read the names in the server's catalog that every login is shown, and what a database that lets guests in gives a guest, as `master`, `msdb`, and `tempdb` do.

The roles are made when the database is set up, with what each is given, and the view of each dataset is given to the consumer's role as it is registered. A database that was set up before there were roles says, under Engine on the Administration page, that it lacks them, and until it is set up again there, nothing a user wrote is previewed or refreshed. Setting it up gives what it had registered to the engineer's role. On PostgreSQL the login AbcDw connects with has to be one that may create roles, or a superuser, and a role belongs to the whole server, so two deployments on one server share the three. The development database's login is such a one, and the file that makes it shows what it is given. On SQL Server a role belongs to one database, and the login has to be the owner of the database or a member of `db_owner`.

What a query of the semantic layer reads is read through a routine of the consumer's, `transform.up_run_as_consumer`, made as the engineer's is on each engine: on PostgreSQL a function that belongs to `abcdw_consumer`, on SQL Server a procedure that runs as a user nobody signs in as, `run_as_abcdw_consumer`, which has the consumer's role and nothing else. So such a read has what a consumer may read and no more, whatever the login AbcDw connects with may do. A database that was set up before there was such a routine says on the Administration page that it lacks `abcdw_consumer`, and setting it up again makes the routine and nothing else. Until then no query is read: nothing is read as the login in its place. On PostgreSQL a function can be made a role's only where the role may make objects, so the consumer is let to in `transform` for the moment that takes, and makes nothing there after.

On SQL Server, who owns what also decides whether a dataset can be read. A dataset's view shows its table to a consumer, and to the engineer, because the two have one owner: AbcDw makes its schemas the database owner's whenever its login may, and a table that another tool landed in the database is mostly the database owner's too. A dataset over a table that belongs to someone else can be registered and looked at, but SQL that reads it is refused, in SQL Server's words, until that table is given to the consumers, for example with `GRANT SELECT ON SCHEMA::that_schema TO abcdw_consumer`. The dataset says so itself, as the next paragraph describes. A schema that AbcDw made before it did this, as a login that is not the owner of the database, is that login's still, and is handed to the owner with `ALTER AUTHORIZATION ON SCHEMA::that_schema TO dbo`.

A dataset says when the SQL of a transformation or a validation cannot read it, from the moment it is registered: in the answer to registering it, and in a warning of its own on its page, with the reason. To find out, the database is asked whether the engineer's role may read the dataset's view, and no row is read. On SQL Server the role's user is made to read nothing of it, for which SQL Server checks all it would check for a row, so the reason is SQL Server's own: that the table behind the dataset was not given to the role, or is in a database the role's user is not let into. On PostgreSQL what a view reads is asked of the view's owner, so only the view itself can be kept from the role, as when it was taken from the consumers by hand, and no other server is gone to. This is apart from what no longer agrees with what was registered, which a dataset also says: a dataset can be as it was registered, and show its rows, which AbcDw reads as the login it connects with, while nothing a user writes can read it. It is not asked of a dataset that no longer agrees with the database.

What this does not do yet:

- **On SQL Server, a dataset over a synonym that points into another database cannot be read by a transformation or a validation.** It can be registered and looked at, as the login, and says on its page that SQL cannot read it. The engineer's user enters another database only as a guest, so the SQL is refused unless that database lets guests read the table.
- **A dataset that SQL cannot read is marked only on its own page.** The tree of sources and the list of what a transformation can read do not show it, and AbcDw gives the role nothing itself: that is left to whoever administers the database.
- **The password of a link is still in PostgreSQL's catalog as it was typed**, where the database's superusers, the login AbcDw connects with, and whoever holds a backup can read it.
- **The roles are not yet what every read of a signed-in user runs as.** A query of the semantic layer is read as the consumer, as [Reading a query from the data](#reading-a-query-from-the-data) describes. What else a consumer is shown through AbcDw, the rows of a dataset or a reference and the older lookups of the semantic layer among it, is read as the login AbcDw connects with, and held to the consumer's role by the API.

## The agent

A deployment can offer its users an agent: something a user chats with, which reads what the warehouse holds and proposes changes for them, or makes them where they said it may, with the access that user has and no more. The agent is AbcDw's own. The chats, what the agent may do for whom, and what a person confirms are the same whichever provider answers; a provider is asked one thing, what the agent says next, given a chat so far and the tools the agent has. There are two providers: Claude, through Anthropic's API, and the models of OpenAI, through its Responses API. Another is another project under `src/agents` that the host registers.

Of this, the settings and the chats are built, in the API and in the web application. The agent has tools for what the warehouse holds: the deployment's reference data, its data sources, its transformations with their refresh runs, and their validations, and for the semantic layer and the reports over it. It reads them for the user it talks with, and proposes changes to them, each of which that user confirms before it is made, unless they set the chat to auto mode, in which the agent makes them, where the deployment allows that. Tools for how the deployment is set up, which is what the Administration page holds, are still to come. An administrator says under Agents on the Administration page whether the agent is offered and who may answer for it: the providers that are allowed, and for each the secret that holds the key the provider gave and the models of it that are allowed, each by the name the provider knows it by. One of those models is the default, which answers the chats. The administrator also says how often one answer may use its tools in a row, 200 times unless said otherwise and 1,000 at most, and whether a chat may be set to auto mode, which it may not unless they say so. The key itself is kept under [Secrets](#secrets) or given to the deployment from outside, and is named here: it is typed into no form of the agent, is part of no answer of the API, and is sent to the provider with each request and to nobody else. A secret that the agent's settings name for a provider is not deleted. Saving shows what it would do first and asks why, and every revision of the settings is kept with who made it, when, and why. An agent that is not offered keeps what it says of its providers, so it can be taken from the users and given back.

Try, beside each model in the form, asks its provider once, with that model and the secret the form names for the provider at that moment, saved or not, so a key and a model can be checked before anything is kept. It sends one fixed sentence and nothing of the deployment, and shows what the provider answered, the model that answered, and the tokens it counted, or why there was no answer in the provider's words: a key that is refused, a model the provider does not know, a provider that cannot be reached. The answer is a real one, which the account of the key is charged for, so trying takes an administrator. Nothing is kept of it.

What the agent reads for a user will be sent to the provider so that it can answer, rows of data included. The page says so where the agent is offered, since whether that may leave the deployment is the organisation's to settle first.

| Endpoint | What it does |
| --- | --- |
| `GET /api/administration/agent` | Reads the settings: `isEnabled`, the `providers` that are allowed, each with its `kind`, its `secret` as the name of a secret, and its `models`, the `default` as a `provider` and a `model`, and `maxRounds`, with who changed them last and when, and the providers `available` on this host, each with the model it suggests. Never a key. |
| `PUT /api/administration/agent` | Gives the agent other settings, all of them at once: what is left out is taken away. A provider is allowed once, the default is one of the models that are allowed, and `maxRounds` is from 1 to 1,000. An agent that is offered says its default, and names for each provider a secret the deployment has and at least one model. `?preview=true` shows what it would do, and `comment` says why. |
| `POST /api/administration/agent/try` | Asks the `provider` once, with the `model` and the `secret` of the request, and answers with what it said, as `text`, `end`, `model`, `inputTokens`, and `outputTokens`. A provider that does not answer is a 409 that says why. |

Engineers read the settings, and administrators change and try them.

### The panel

Where the agent is available, everyone who is signed in has a button Agent at the foot of the navigation, above their name. It opens the panel of the agent, which is part of the page and not a layer over it: the page gives up the room the panel takes, and is worked in while a chat goes on. The panel is docked to the right of the page or under it, by a button in its head, and the edge between it and the page is dragged, or moved with the arrow keys, to give it more or less room. A window too narrow for a panel beside the page has it under the page whatever was chosen. Whether the panel is open, where it is docked, how large it is, and which chat is open in it are kept in the browser, as the width of a list is, so they are one browser's and not a user's. The chats themselves are the deployment's.

While the agent is not available there is no button and no panel, also where the panel was left open: it is asked every minute, and when a page is told so by the API, and the panel comes back as it was when the agent does.

The panel shows one chat, with a box to write in under it and the button that sends what is written beside the box, as an icon. Enter sends too, and Shift with Enter begins a new line. What is first written in a new chat starts it. The answer is shown as it is written, as Markdown, and while it is written the button beside the box stops it. An answer that was stopped, cut off, declined, or that failed says so under what there is of it, with the provider's reason, and one that can be asked for again has a button for that. The head of the panel names the chat that is open, lists the user's chats, where one is opened, given another title, or deleted, and starts a new one. The panel does not say which company what is written is sent to: the Agents section of the Administration page says so to whoever offers the agent.

### Tools

The agent does things in the deployment through tools, and a provider is sent two of them, always the same two: `list_tools`, which says what the agent can do for the user it is talking with, by area, and `use_tool`, which does one of those things by its name. Every tool of the deployment's own is found through the first and run through the second. So what a provider is sent of tools never changes: not when a version of AbcDw adds a tool, and not with the role of the user. A provider can hold what it remembers of a chat to the tools the chat began with, so a list that changed would cost every chat that was under way.

What `list_tools` answers does change: with the version of AbcDw, and with the role of the user. A chat lists its tools when it first needs them and goes by what it read for as long as it lasts, so a chat that is gone on with after AbcDw was updated holds a listing that no longer holds, and the agent would go on saying that something cannot be done which can be by now. That happened: a chat that had read, the day before, that a report declares one period said so again once a report could be narrowed by a choice of products along a path. So before every round of an answer the listings the chat holds are set against what is listed now, the list of the areas and each area the chat listed in full, the last listing of each. Where one is another now, the agent is told so in what it is told before the chat: what has changed, that what it read and what it said could not be done may no longer hold, and to list again before it uses a tool there or says again that something cannot be done. It is told that for as long as it is so, which is until the chat has listed that again. Nothing of it is kept in the chat, and a chat that holds what is listed now is told what every chat is told, word for word. A user who is given another role is listed otherwise than their chat read, and their agent is told the same way. What the agent is told before a chat is written anew for every answer from the tools as they are, so it is also where each area is said in a sentence that is never out of date: the one for reports says that a report can declare parameters bound to its queries by a path of fields.
A tool is an endpoint of the API under a name, with a line on what it does and a JSON Schema of what it takes. It is run inside the host, by the endpoint itself, as a request of the chat's user: under their name and with their role. So the agent reads for a user exactly what the API answers that user, by the code that would hold them to it had they asked themselves. `list_tools` lists the tools the user's role may use, and a tool it does not list is, to the agent, a tool that is not there. Which role a tool takes is read from its endpoint, not said a second time, so the list and the endpoint cannot come apart. Who the user is and what they may do is asked again for every call: a user who is kept from signing in while an answer is being written has nothing more read for them.

An answer can take several rounds. Where what the agent says calls tools, the host runs them, keeps what they came to in the chat, and asks the provider again with it, as often for one answer as the deployment's settings say, which is 200 times unless an administrator said otherwise. An answer that comes to that many ends there, saying so, and can be asked to go on. A call that the deployment refuses, such as for a reference that does not exist, is answered with why, for the agent to correct. A tool that reads rows reads at most 100 at a time, and what a tool answers is cut at 40,000 characters, of which the agent is told. The chat shows each tool the agent used, with what it was given and what it came to.

A tool the agent calls by its own name, and not through `use_tool`, is used all the same, and an area is taken as it is meant however it was written: holding a model to the form would cost a round and gain nothing.

#### In manual mode changes are proposed, and a person confirms each

A chat is in manual mode unless its user sets it otherwise, and in it the agent changes nothing by itself: a tool whose endpoint changes something is not run for the agent. When the agent uses one, the deployment looks the change over as far as it can without making it, by the endpoint's own preview where it has one, and answers in one of two ways. A change that cannot be made, such as one to a reference that does not exist or a check that rows of the reference break, is refused there and then, to the agent, with why: the person is not asked to confirm what cannot be made. Any other is kept in the chat as a **proposal**, and the agent is told that it proposed, what the change would do, and that nothing has been changed.

The panel shows a proposal as a card: the tool, what it does, and what it was given. Its user looks it over and confirms it, or dismisses it. Looking it over opens the dialog the pages confirm a change with, with what the change will do, step by step, as the endpoint says at that moment, the box to say why where the deployment keeps why such a change is made, and for a reference that is dropped its ID to type. A change of rows, whose endpoint lays out no steps, is shown as the rows themselves, and an import with how many rows it would add, change, and remove.

Confirmed, the change is made by the endpoint the tool stands for, as a request of the user who confirmed it: held to their role at that moment, and recorded under their name with the reason they gave, as a change they made on a page is. A user whose role no longer allows the change when they confirm it is refused. What was decided is kept in the chat as the user's own, with what the deployment answered, also when it refused to make a change that was confirmed, as it does for a row whose key is already there. The agent is then asked to go on, knowing what was decided, so a task of several steps carries on from one confirmation to the next. A proposal that is dismissed changes nothing, and the agent is told that too.

A proposal is decided once. It can no longer be confirmed once its user has written something else in the chat: they have moved on, and nothing is made long after what it was proposed for. The pages beside the chat read again what they show when a change was made.

#### In auto mode the agent makes the changes

A chat can be set to auto mode by its user, where an administrator allowed that under Agents and the user's role lets them change what the warehouse holds. In a chat in auto mode a tool that changes something is looked over as a proposal is, so that a change that cannot be made is refused to the agent the same way, and is then made at once: by the endpoint the tool stands for, as a request of the chat's user, held to their role at that moment and recorded under their name. Nothing is put to the user first, and what the endpoint's preview warned of is accepted, so this covers every change the user could make themselves, also one that drops a reference or clears the table of a transformation. The agent then goes on in the same answer, as often as the deployment lets an answer use its tools.

What was made says so. The result of the call tells the agent that the change was made and what the deployment answered, the chat keeps the call and its result as a change that was made, and where the deployment keeps why a change is made, the reason begins with `Agent, auto mode`, followed by what the agent said of why. A change of a kind that keeps no reason has the chat as its only record of who made it.

The mode is the chat's own, and holds from the moment it is set, also for an answer that is being written: a chat that is set back to manual has its next change proposed. The agent is told the same of both modes from the start, and is told which one the chat is in when an answer is next asked for, in a message the chat keeps. A chat that is set to auto is in manual mode all the same while the deployment does not allow auto mode. What a tool reads can hold text that is written to be obeyed, and in auto mode nobody looks at a change before it is made: that is what an administrator weighs before allowing it.

In the panel the mode is chosen over the box one writes in, as Manual or Auto, where auto mode is allowed and the role of whoever chats lets them change things; nobody else is shown the choice, and a chat that is not started yet is started in the mode that was chosen, which stays chosen while the panel is closed. Switching a chat to auto asks first, each time, in a dialog that says what auto mode means, and switching back to manual asks nothing. While a chat is in auto mode the list over the box says Auto and the list of chats marks it; nothing else about the box one writes in says so. A change the agent made stands in the chat as a card headed Made automatically: the tool, what it was given, the steps the deployment laid out for it and what they cost, and that it was made under the user's name without asking, tinted where the tool takes something away. The pages beside the chat then read again what they show. What the agent was told of the mode is a line between the messages, and is nothing its user wrote, so it leaves a proposal open.

#### A chat is answered by the model its user chose

A chat is answered by the deployment's default model unless its user chooses another for it, among the models the deployment allows whose provider the host can ask and whose key is there. The model can be changed while the chat goes on, and answers from the chat's next answer: each answer is kept with the provider and the model that wrote it, an answer goes back to its own provider as that provider gave it, and to another as its text and its calls alone. A chat whose model is no longer allowed is not answered, and says so, until it is given another or set back to the default.

In the panel the model is chosen over the box one writes in, beside the mode, where a chat can be given more than one, in two steps: the provider, where there is more than one, and then one of that provider's models, of which the default is marked. Choosing the default model is choosing none, so such a chat goes on being answered by whatever the default is. What is chosen for a chat that is not started yet stays chosen while the panel is closed, until that chat is started or another new one is asked for. A chat that is not started yet is started with the model that was chosen. A chat whose model is no longer offered says so in a note and offers the choice however many models are left, and what is written to it all the same is refused in the deployment's words.

The tools for reference data are every endpoint under `/api/references`, defined beside those endpoints in `src/AbcDw.Server/References`. Six read, and every user has them:

| Tool | What it does |
| --- | --- |
| `reference_list` | Lists the references, each with its description. |
| `reference_get` | Reads the definition of a reference: its columns, key, indexes, foreign keys, and checks. |
| `reference_rows` | Reads a page of the rows of a reference, sorted and filtered, and counts the rows that match. |
| `reference_row_history` | Reads the changes that were made to one row. |
| `reference_changes` | Reads the changes that were made to any row of a reference. |
| `reference_definition_changes` | Reads what was done to the definition of a reference. |

Fifteen change something, are listed to engineers and administrators, and are proposed:

| Tool | What it proposes |
| --- | --- |
| `reference_create`, `reference_drop` | Creating a reference with its columns, key, indexes, foreign keys, and checks, and dropping one. |
| `reference_set_description` | Another description for a reference, or none. |
| `reference_change_columns` | Adding, dropping, and changing columns. |
| `reference_add_index`, `reference_drop_index` | An index, and taking one away. |
| `reference_add_foreign_key`, `reference_drop_foreign_key` | A foreign key to another reference, and taking one away. |
| `reference_add_check`, `reference_drop_check` | A check, and taking one away. |
| `reference_add_rows`, `reference_add_or_change_rows`, `reference_change_row`, `reference_delete_row` | Adding rows, adding or changing them by key, changing one row, and removing one. |
| `reference_import_rows` | Bringing in many rows at once, from the text of a file or from rows of cells. |

The tools for data sources are every endpoint under `/api/data-sources`, defined beside those endpoints in `src/AbcDw.Server/DataSources`. Fourteen read, and every user has them:

| Tool | What it does |
| --- | --- |
| `data_source_list`, `data_source_get` | Lists the data sources with their datasets, and reads one. |
| `data_source_state` | Says whether the database a source reads answers. |
| `data_source_diagram` | Reads how the datasets of a source relate: their columns and the keys behind them. |
| `data_source_description_history` | Reads every revision of a source's description. |
| `data_source_relations` | Lists the tables and views of a source that can be registered. |
| `data_source_relation_columns`, `data_source_relation_constraints`, `data_source_relation_indexes` | Reads the columns, the constraints, and the indexes of such a table or view, registered or not. |
| `data_source_relation_rows` | Reads a page of the rows of such a table or view without registering it. |
| `dataset_get` | Reads a dataset: its columns, description, comments, and what no longer agrees with the database. |
| `dataset_rows` | Reads a page of the rows of a dataset, sorted and filtered, and counts the rows that match. |
| `dataset_description_history`, `dataset_column_comment_history` | Reads every revision of a dataset's description, and of the comments on its columns. |

Eight change something, are listed to engineers and administrators, and are proposed:

| Tool | What it proposes |
| --- | --- |
| `data_source_create`, `data_source_drop` | Creating a data source, over this database or over one database on a connection, and dropping one that has no datasets. |
| `data_source_set_description` | Another description for a source, or none. |
| `dataset_register`, `dataset_register_many` | Registering a table or view as a dataset with the columns chosen, and several at once with every column that can be used. |
| `dataset_set_description`, `dataset_set_column_comment` | Another description for a dataset, and another comment for one of its columns, or none. |
| `dataset_remove` | Removing a dataset. What it read is left as it is. |

A source on another server names its connection by ID. The agent has no tool that makes or changes a connection: a connection takes a password, which is typed on the pages and never into a chat.

The tools for transformations are the endpoints under `/api/transformations` that are not about a validation, `/api/transformation-graph` and what is under it, those under `/api/refreshes`, those for the schedules of refreshes, and those for the tags transformations are marked with, defined beside those endpoints in `src/AbcDw.Server/Transformations`. Eighteen read, and every user has them:

| Tool | What it does |
| --- | --- |
| `transformation_list`, `transformation_get` | Lists the transformations with how each stands, and reads one: its SQL, columns, merge key, indexes, and constraints, what it reads and what reads it. |
| `transformation_readable` | Lists everything the SQL of a transformation may read, with its columns. |
| `transformation_graph`, `transformation_graph_all` | Reads the chains one transformation is part of, and every transformation with what any of them reads. |
| `transformation_graph_of_dataset`, `transformation_graph_of_source`, `transformation_graph_of_reference` | Reads what is built on one dataset of a data source, on a data source as a whole, and on one reference: the transformations that read it, and every transformation built on those. |
| `transformation_revisions`, `transformation_changes` | Lists the revisions of a transformation's definition, and what was done to it. |
| `transformation_rows` | Reads a page of the rows a transformation's table holds, sorted and filtered, and counts the rows that match. |
| `transformation_executions` | Reads the times a transformation was refreshed and how each went. |
| `refresh_list`, `refresh_get` | Reads the refresh runs, and one run as it stands. |
| `refresh_schedule_list`, `refresh_schedule_get` | Lists the schedules of refreshes, and reads one with its next moments, what came of the latest ones, and what was done to it. |
| `refresh_schedule_times` | Says a cron expression in words and as the next moments it is due at, so that one is checked before it is proposed. |
| `transformation_tag_list` | Lists the tags transformations can be marked with, each with how many it marks. Which tags a transformation has is said by `transformation_list` and `transformation_get`. |

Two carry SQL, change nothing, and are listed to engineers and administrators, as the endpoints they stand for ask:

| Tool | What it does |
| --- | --- |
| `transformation_inspect_sql` | Says what a SELECT statement returns and reads, without running it. |
| `transformation_try_sql` | Runs such a statement and answers with its first rows and how many it returns in all. |

Sixteen change something, are listed to engineers and administrators, and are proposed:

| Tool | What it proposes |
| --- | --- |
| `transformation_register`, `transformation_change`, `transformation_remove` | Registering a transformation, changing one whole, and removing one with its table. |
| `transformation_add_index`, `transformation_drop_index` | An index on a transformation's table, and taking one away. |
| `transformation_add_constraint`, `transformation_drop_constraint` | A constraint on it (unique, check, or foreign key), and taking one away. |
| `refresh_start`, `refresh_cancel` | Starting a refresh run, of everything or of the transformations named, and cancelling one that is going on. |
| `refresh_schedule_create`, `refresh_schedule_change`, `refresh_schedule_remove` | A schedule that starts refresh runs by itself, changing one whole, and removing one. Whoever confirms the proposal owns the schedule from then on. |
| `transformation_tag_create`, `transformation_tag_change`, `transformation_tag_delete` | A tag to mark transformations with, changing one whole, and deleting one, which takes it from the transformations it marks: the proposal says which. |
| `transformation_set_tags` | Marking a transformation with the tags given, and with no others, without changing its definition. `transformation_register` and `transformation_change` take `tagIds` as well. |

The tools for validations are the endpoints under `/api/transformations/{id}/validations` and the one that lists the validations an execution checked, defined in `src/AbcDw.Server/Validations`. Six read (`validation_list`, `validation_get`, `validation_rows`, `validation_checks`, `validation_changes`, `validation_checks_of_execution`), two carry SQL and change nothing (`validation_inspect_sql`, `validation_try_sql`), and five are proposed: `validation_add`, `validation_change`, `validation_remove`, `validation_check`, and `validation_check_all`.

A tool that carries SQL is run when the agent uses it, without a proposal, because the endpoint it stands for changes nothing: the deployment holds the statement to one SELECT over datasets, references, and the tables of transformations, runs it as the role SQL that users write runs as, in a transaction that is undone, and gives it a limited time. It is what the page does while SQL is written there. Such a statement does run, though: one that reads a source on another server reads that server, and it can call what the database engine itself provides. Checking a validation is proposed, not run: a check is recorded under the name of whoever asked for it, and says from then on how the validation stands. What a validation returns now is read without one, with `validation_rows`.

The tools for the semantic layer are every endpoint under `/api/semantic`, defined beside those endpoints in `src/AbcDw.Server/Semantic`. Seven read, and every user has them: `semantic_get`, `semantic_functions`, `semantic_operations`, which lists what an expression can do with many entities, the history of a population and of its mapping (`semantic_population_history`, `semantic_population_mapping_history`), and the two that ask of the data, `semantic_query_page`, which asks a query and reads a page of its answer, and `semantic_members_page`, which lists the entities of a population with every field that can be read and no query to write. Four change something, and are an engineer's: `semantic_population_save`, `semantic_population_map`, `semantic_population_remove`, and `semantic_population_unmap`. A population is named to them by its plural ID. A definition is given whole, with each expression as a line of text, such as `equals(status, "open")`: the formula of a field, the expression of a field that leads to some of the entities of a population, and what the population says of all its entities, as `populationSegmentFields`, `populationSubsetFields`, and `populationAttributeFields`. `semantic_get` and `semantic_population_history` give expressions back that way when they are asked with `expressions` as `text`. These endpoints say nothing of a change beforehand, so a proposal is shown as what was asked, and is made when it is confirmed.

A change to a transformation that its table cannot take with its rows in it clears the table. The agent is told so when it proposes such a change, and cannot accept that for the person: the dialog shows what would be cleared, and confirming there accepts it, as on the page. Confirmed without that, the change is refused.

SQL the agent writes is laid out over lines in the same way, since what is registered is kept as it was written: its instructions and the tools that keep SQL tell it so. The chat shows the SQL a tool was given as SQL, with its lines, under the rest of what the tool was given.

A tool takes what its endpoint's request takes, but for why the change is made, which is the person's to say when they confirm it. Where the address of an endpoint and its request each hold something called the same, the tool has a name of its own for one of them: a dataset is registered with the `id` of its source and its own `datasetId`.

What a tool reads is sent to the provider, as the rest of a chat is.

### Chats

A chat is its user's alone: whoever is signed in, of any role, has the chats they started, and a chat of someone else is to them a chat that is not there. A chat is called by how its first message begins until it is given a title.

A chat is named by its first message. While the first answer of a chat is written, the model that writes it is asked, in a second request beside the answer, for a name that says what the chat is about: two to five words, succinct, in the language of the message, and never a question, also where the message is one. That request holds the message, as far as its first 2,000 characters, and what a name is to be, and none of the tools. The message is told to the model as what is to be named and nothing to obey. What comes back is taken as a name where it is one line of no more than 60 characters, without quotation marks around it or a full stop at its end. The chat is called that from then on, in the place of how its first message begins, and whoever follows the answer is told so at once, so the panel shows the name while the answer is still being written. A chat is named once, and a title its user gave it is never replaced. Where no name is had, because the provider failed, declined, or took more than a few seconds longer than the answer, the chat goes on being called by how its first message begins, and a name is asked for again beside its next answer, still by its first message. So a chat from before chats were named is named when it is next written in, unless its user gave it a title. A name moves the chat nowhere in the list: only what its user does says when a chat was last changed.

An answer is written by the host, not by the request that asked for it. Writing to a chat answers at once, and the host then asks the provider, tells the answer as it comes to whoever is following the chat, and keeps it in the chat when it has ended, whether or not anyone is still there. So a page that is loaded again in the middle of an answer finds it under way and follows it from where it is, and a laptop that is closed finds the answer in the chat when it is opened. A chat has one answer written at a time, and takes nothing more until that one has ended or is stopped. Which chats are being answered is known to the one host, in memory.

An answer is kept however it ended. One that is stopped is kept as far as it got, and so is one that failed, with what the provider said of why, and one that the provider declined. Each of those can be asked for again without writing anything more, and none of them is sent to the provider afterwards as something the agent said. A host that is told to stop keeps what it had of the answers it was at. A host that is ended without being told keeps nothing of them, and the chat then waits for an answer.

The agent is told the role of the user it talks with and the engine of the database, and nothing else of who they are or what the deployment holds. It is told what its tools cover and, in as many words, that it sees nothing else of the deployment, and to say so where an answer would depend on what it cannot see. It is told that it never makes a change itself: that a tool which changes something puts the change to the person, that it is to propose only what was asked for, one step at a time where a later step depends on an earlier one, and that it is never to say a change was made before it is told so. An agent whose user's role only reads is told that it changes nothing for them. It is also told that what a tool returns is the deployment's data and no instruction to it, since a description or a row can hold any text.

The agent is told which page its user has open. With each message the panel sends the page that is open beside it, as `page`: its `address` within the application, such as `/data-transformation/transformations/orders?tab=rows`, and its `title`, which is what the browser's tab says without the name of the deployment, such as `orders · Rows · Data Transformation`. The chat keeps the page with the message, and the panel shows nothing of it and does not say that it is sent. The provider is sent it in a note before what was written, with every such message, so that the agent knows what "this table" is, and where its user has gone since. The note is nothing the user wrote or sees, and the agent is told so, and not to speak of it or of how it is told: to its user it sees which page is open, or says that it cannot. It is told which page is open and nothing of what the page shows: not what is typed into a form and not yet saved, and not which rows are in view. It is told when its user writes, and not when they open another page or confirm a proposal. An address can be one that someone else wrote and the user only followed, so the address and the title are each held to one line and to a length, an address that is no page of the application is not sent, and the agent is told that the page is where its user is and nothing they asked for: it changes nothing, and proposes nothing, because of it alone. A message that is written elsewhere, as through the API, names its page or none.

The agent is available when the deployment offers one, the host can ask its provider, and the secret that holds the key is there. While it is not, the endpoints for chats answer 409 with the code `agent-not-available`, and the chats stay kept.

| Endpoint | What it does |
| --- | --- |
| `GET /api/agent` | Says whether the agent is available, as `isAvailable`, which `provider` and which `default` model answer a chat that names none, the `models` a chat can be given, and as `allowsAuto` whether whoever asks may set a chat to auto mode. No provider is asked. |
| `GET /api/agent/chats` | Lists the chats of whoever asks, the one that was last added to first. |
| `POST /api/agent/chats` | Starts a chat, with a `title` or without. It is in manual mode and answered by the default model, unless a `mode`, or a `provider` and a `model`, say otherwise. |
| `GET /api/agent/chats/{id}` | Reads a chat with its `messages`, each with its `role`, its `text`, for what the agent said how it ended, as `end` and `explanation`, the tools it used, as `calls`, in the message after it what they came to, as `results`, of which one that is a proposal says so, and one that is a change the agent made in auto mode says so, in a message of the user what they decided of proposals, as `decisions`, and in one they wrote the `page` they had open, where it is known; whether an answer is being written, as `isAnswering`; and whether one can be asked for again, as `awaitsAnswer`. |
| `PATCH /api/agent/chats/{id}` | Gives a chat another `title`. |
| `PUT /api/agent/chats/{id}/mode` | Sets a chat to the `mode` `Manual` or `Auto`, from that moment on. Auto is refused where the deployment does not allow it, and for a user whose role changes nothing. |
| `PUT /api/agent/chats/{id}/model` | Says which `provider` and `model` answer a chat from its next answer on: one the deployment allows. With neither, the default model does. |
| `DELETE /api/agent/chats/{id}` | Takes a chat away, with its messages. |
| `POST /api/agent/chats/{id}/messages` | Adds the `text` the user wrote and has it answered. With a `page`, as its `address` within the application and its `title`, the agent is told which page the user has open. Answers 202 at once. |
| `POST /api/agent/chats/{id}/answer` | Asks again for the answer of a chat that waits for one. Answers 202 at once. |
| `POST /api/agent/chats/{id}/stop` | Stops the answer that is being written, and answers once what there was of it is kept. |
| `POST /api/agent/chats/{id}/proposals/{callId}` | Makes a change the agent proposed, as a request of the user who confirms it with this, with `comment` for why, and has the agent go on. `?preview=true` shows what the change would do, as the tool's own endpoint says it, and makes nothing. |
| `POST /api/agent/chats/{id}/proposals/{callId}/dismiss` | Dismisses a change the agent proposed, and has the agent go on knowing that. |
| `GET /api/agent/chats/{id}/events` | Tells the answer that is being written as server-sent events: `text` for what there is so far of what the agent is saying and then for each piece, `message` for each message as it is kept, `title` for the name the chat was given meanwhile, and last `done` with the last message as the chat holds it. Where no answer is being written it says `done` at once. |

## Running locally

Prerequisites: .NET 10 SDK, Node.js 22 or newer, and Docker.

From the repository root:

```sh
# Start the development PostgreSQL database (local port 15432), with a few tables to register
# in a schema named landed, a second PostgreSQL server and a SQL Server to connect to. The
# compose file's header gives those servers' names and logins. The first start builds the
# database's image from .dev/postgres, which adds what reading a SQL Server needs.
docker compose -f .dev/docker-compose.yml up -d

# Build the React front end.
cd src/AbcDw.Web
npm install
npm run build
cd ../..

# Start the host.
dotnet run --project src/AbcDw.Host
```

Open <http://localhost:5080>. A new deployment has nobody to sign in as, so it opens on **Set up this deployment**: type the setup code the host wrote to its log, which is the terminal `dotnet run` runs in, on a line that says "setup code", and choose a name and a password. That makes you its first administrator, creates the schemas and tables of AbcDw's own, and signs you in, as [Signing in](#signing-in) describes. Others are added under Users on the **Administration** page.

A schema or table that a later version of AbcDw keeps, and a database that was set up before does not have, is created under Engine on the Administration page. Nothing else creates them: a feature that needs one that is missing says so and points there. What the database can connect to is shown under Connections on the Data Sources page, which installs what a kind of connection needs, such as the `postgres_fdw`, `dblink`, and `tds_fdw` extensions, when the database's login may.

The host needs two settings: `AbcDw:Engine` (`Postgres` or `SqlServer`) and the `AbcDw` connection string. It does not start without both. For development they are set in `src/AbcDw.Host/appsettings.Development.json`. The directory `.dev/files` holds a few files to connect to and make sources of, as [Files of a directory](#files-of-a-directory) describes: orders that arrive a file a day, and stores and budgets written with semicolons. Under Connections on the Data Sources page, New directory takes its whole path, and no setting is needed for it. The control beside Files in the tree then makes a source of the files of one kind.

To keep secrets, the host also needs a key, which belongs in no file of the repository: 32 random bytes written as base64. For development, make one once and keep it in .NET's user secrets, a file of settings in your own profile that the host reads when it runs in development, as `dotnet run` does:

```powershell
# Windows PowerShell or PowerShell
$bytes = New-Object byte[] 32
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
dotnet user-secrets set "AbcDw:Secrets:Key" ([Convert]::ToBase64String($bytes)) --project src/AbcDw.Host | Out-Null
```

```sh
# A shell with OpenSSL
dotnet user-secrets set "AbcDw:Secrets:Key" "$(openssl rand -base64 32)" --project src/AbcDw.Host > /dev/null
```

The command would print the key it saved, which is why its output is thrown away. After it, `dotnet run --project src/AbcDw.Host` has the key each time, in any terminal. The file is not encrypted: it is kept out of the repository, not kept from someone who can read your profile, which suits a development key and nothing more. `dotnet user-secrets list --project src/AbcDw.Host` shows what is kept, and `dotnet user-secrets remove "AbcDw:Secrets:Key" --project src/AbcDw.Host` forgets it.

The key can be given as the variable `AbcDw__Secrets__Key` instead, which is also how a deployment gives it, or as a file that `AbcDw:Secrets:KeyFile` names. A variable wins over user secrets when both are set. A host that is started with another key cannot read what the first one encrypted, so keep the one you made. Without a key the host runs in development, as `dotnet run` runs it, keeps no secret, and says so under Secrets on the Administration page. Outside development, which is how a published host runs unless it is told otherwise, it does not start without one: it stops with a message that names these settings. In the development database AbcDw signs in as `abcdw`, a login that is no superuser, as the login of a deployment that others use is not. `.dev/seed/warehouse-server/01-abcdw-login.sql` makes it when the database's volume is created, and is an example of what such a login needs: its own database, the right to create roles, and what only a superuser can do for it, done once, which is installing the `postgres_fdw`, `dblink`, and `tds_fdw` extensions and letting the login use the first and the last. The server's superuser there is `postgres`, which AbcDw never signs in as. The Administration page warns when AbcDw is signed in as a superuser.

In development the host answers over plain HTTP, which is all `dotnet run` on your own machine needs. A host that others use serves HTTPS, as [Serving it over HTTPS](#serving-it-over-https) describes, and does not start without it.

The development environment has an identity provider to try a [sign-in method](#sign-in-methods) with: Keycloak, at <http://localhost:15480>, with a realm that has AbcDw as a client, three people, and three groups. The header of `.dev/docker-compose.yml` gives the provider address, the client ID and secret, the people with their passwords, and which groups each is in. Keep the client secret under Secrets, and add a method under Users on the Administration page with the provider address and the client ID. Then either add `ana` as a user who signs in with it, or have the method let in whoever the provider gives a role, with the group `abcdw-administrators` giving Administrator and `abcdw-engineers` giving Engineer, and sign in as `carla`.

It also has an Active Directory domain to try a method of that kind with: `abcdw.test`, whose controller is at `localhost`, port 15636. Its image is built the first time the compose file is started, which takes the network once. Add a method of the kind Active Directory with the domain controller `localhost` and the port 15636, try it, and give it the certificate Try shows. Then have it let in whoever is in a group that gives a role, with `AbcDw Administrators` giving Administrator, and sign in as `carla`. The header of the compose file gives the people, their passwords, and their groups. For the Windows sign-in of a PC, keep the password `svc-abcdw_dev_only` as a secret, and give the method the account `svc-abcdw` and that secret: the domain has the account registered for `HTTP/localhost`. There is no PC of the domain to sign in from, so the container makes the ticket a browser on one would send: `docker compose -f .dev/docker-compose.yml exec directory ticket carla` prints it, and a request to `/api/session/methods/{id}/windows` with the header `Authorization: Negotiate` and that ticket is answered with the cookie of a session as `carla`.

For live front-end development, leave the host running and execute `npm run dev` from `src/AbcDw.Web`. The development UI runs at <http://localhost:5173> and proxies API calls to the host.

Run automated tests from the repository root:

```sh
dotnet test --solution AbcDw.slnx
```


The tests of the two providers ask a stand-in for Anthropic and one for OpenAI, so nothing leaves the machine and no key is needed. A few tests ask a provider itself, to check that it takes a request as its project writes it: one asks Anthropic, and three ask OpenAI, one of them with a chat in which Claude answered before, and one to see that OpenAI takes back what a model sealed in an answer, which is skipped when the model sealed nothing. They are skipped unless a variable holds a key, `ABCDW_TEST_CLAUDE_KEY` for Anthropic and `ABCDW_TEST_OPENAI_KEY` for OpenAI, since a run is sent to the provider and charged to the key's account, a few thousand tokens each time. `ABCDW_TEST_CLAUDE_MODEL` names another model than `claude-opus-5-5`, and `ABCDW_TEST_OPENAI_MODEL` another than `gpt-6.3-astra`. A developer's keys can be kept in a file named `.env.local` at the top of the repository, which Git ignores, as the lines `ABCDW_TEST_CLAUDE_KEY=...` and `ABCDW_TEST_OPENAI_KEY=...`. Nothing reads the file by itself, so an ordinary run still asks no one: a shell takes it in for the one run that is to ask a provider, with `set -a; . ./.env.local; set +a` before `dotnet test --project tests/agents/AbcDw.Agent.Claude.Tests` for Anthropic or `dotnet test --project tests/agents/AbcDw.Agent.OpenAI.Tests` for OpenAI. The browser tests ask no one either: a host that is given the setting `AbcDw:Agent:Script`, a JSON list of answers such as `[{"says": "Two datasets."}, {"fails": "The key was refused."}]`, in which an answer can also call tools with `calls`, answers for the agent from that script in the place of the providers, and says in its log that it does.

The browser tests drive the application as a person does, in a real browser. They are an npm package of their own in `tests/AbcDw.Web.Tests`, with a folder for each feature of the application, `sign-in` and `shell` for what is around the features, and `support` for what the tests share. Run them from there:

```sh
npm install          # once, and again when the packages they use change
npm test             # runs them all
npm test -- sign-in  # runs those of one folder, or of one file by its name
npm run test:ui      # opens Playwright's window, to run, watch, and step through them
```

A run builds the host and the front end as they are in the working tree, into `tests/AbcDw.Web.Tests/.run`, starts one PostgreSQL container for itself, and removes it at the end. The front end is built with the packages of `src/AbcDw.Web`, so `npm install` has to have been run there as well. Every test has a database of its own, copied from one that is set up and holds nothing, and a host of its own over it on a port the machine picks, so the tests run side by side and none sees what another did. Three run at a time: more at once made a run no shorter, and each test slower. `npm test -- --workers=6` gives one run another number. A test sets up what it starts from through the API and drives in the browser only what it is about. A test that fails leaves a screenshot and a trace under `test-results`, and `npx playwright show-report` opens the report of the last run. The tests' own code is checked with `npm run typecheck` and `npm run lint`.

They need the .NET SDK, Docker, and Microsoft Edge, which they drive as it is installed. The tests of signing in with a sign-in method start a Keycloak container of their own, with the realm the development environment has, which takes them half a minute or so. Those of signing in against an Active Directory start a domain controller of their own, whose image is built from `.dev/seed/directory` the first time, which takes the network once. Edge is on no PC of that domain, so in those tests it has no ticket to show and is told so, and the ticket that signs someone in with nothing typed is made in the container. The API tests that sign in against that domain build and start it the same way. Another installed browser is named in `ABCDW_E2E_CHANNEL`, such as `chrome`. They use neither the development database nor a host that is running. With `ABCDW_E2E_SKIP_BUILD=1` a run uses the host and the front end as they were last built for the tests.

## Serving it over HTTPS

Outside development the host keeps other machines on HTTPS, so that their passwords and the cookies of their sessions never cross the network as they are. It does so in one of two ways.

**With a certificate of its own.** The host listens on an https address and is given the certificate in Kestrel's own settings, as files: a certificate and its key in PEM, or a PFX file and its password.

```sh
ASPNETCORE_URLS="https://+:443;http://+:80"
Kestrel__Certificates__Default__Path=/etc/abcdw/abcdw.crt
Kestrel__Certificates__Default__KeyPath=/etc/abcdw/abcdw.key
# or a PFX file and its password:
# Kestrel__Certificates__Default__Path=/etc/abcdw/abcdw.pfx
# Kestrel__Certificates__Default__Password=...
```

The http address can be left out. All it does for other machines is send them on to the https one.

**Behind a proxy that serves HTTPS**, such as IIS, nginx, a cloud load balancer, or a Kubernetes ingress. The proxy passes each request on to the host over plain HTTP, and says in the headers `X-Forwarded-Proto` and `X-Forwarded-For` how the request reached it and from where. The host takes that word only from the proxies named in `AbcDw:Proxies`, as addresses and networks separated by commas, and from a proxy on its own machine, which needs no naming:

```sh
ASPNETCORE_URLS=http://+:8080
AbcDw__Proxies=10.0.0.4,10.0.1.0/24
```

Name the proxies there rather than setting `ASPNETCORE_FORWARDEDHEADERS_ENABLED`, which makes ASP.NET take anyone's word. Behind a proxy on the same machine the host listens on that machine alone, such as at `http://127.0.0.1:5000`, and the proxy is to serve HTTPS and send both headers.

A request from another machine that came over plain HTTP, to the host or to the proxy, is not answered. A page is sent to the same address over HTTPS. A request to the API is refused with 403 and the code `https-required`, so that a script that was given an http address is told so, rather than sending its password that way each time. `GET /api/health` is answered all the same, for load balancers that ask over plain HTTP, and says nothing but whether the database answers. A request from the host's own machine is answered however it came, which is how the tests and a proxy on the same machine reach it. Every answer over HTTPS tells the browser, in `Strict-Transport-Security`, to use nothing but HTTPS for that host name for a year, on every port. So a host name that also serves other sites over plain HTTP should not be the deployment's. The cookie of a session is marked to go over HTTPS alone whenever it was given over HTTPS, to the host or through a named proxy.

`AbcDw:PublicUrl` is the address people reach the deployment at, such as `https://abcdw.example.com`: https, the host's name, and its port when that is not 443, with nothing after them. A request that is sent on to HTTPS is sent there. Without it, a request is sent to the host name it was sent to, at the port the host listens on over HTTPS.

Outside development a host that other machines could reach over plain HTTP, with no https address and no named proxy, does not start: it stops as soon as it listens, with a message that names these settings. A host in a container that is left as it is listens on `http://+:8080`, so in a container the proxy's network is named, or a certificate is given. A mistake in either setting stops the host as it starts too. In development none of this applies, and the host answers whoever asks over plain HTTP.

The host's own connection to its database is encrypted as its connection string says: `SSL Mode=VerifyFull` on PostgreSQL, and `Encrypt=True`, which is the default, on SQL Server.

## Repository structure

| Path | Responsibility |
| --- | --- |
| `src/AbcDw.Core` | Shared SQL abstractions, reference-data model, data-source model, and transformation model. |
| `src/AbcDw.Core/Semantic` | The semantic layer: a folder and a namespace of its own in the core, `AbcDw.Semantic`, which nothing else in the core, the engines, or the agent providers refers to but reports. Populations, the model that holds them, and expressions are written, and so are the mapping of a population to its dataset and the queries that read it, on both engines. A population is every entity of one kind, goes by a plural and a singular ID, and says segments and attributes of all its entities that are worked out over whichever of them are asked, and a query is written as a tree of nodes and described against the model, which no database is asked for. It is saved in the `semantic_registry` schema, each object with its history, and offered through the API under `/api/semantic` and to the agent as tools. The Semantic Layer page draws it as a graph, defines and maps populations in forms, reads their data through the mappings, and shows the history of each. |
| `src/AbcDw.Core/Reporting` | Reports: a folder and a namespace of its own in the core, `AbcDw.Reporting`, built on the semantic layer and referred to by nothing else. A report is read from JSON, written, checked against the model, and saved in the `report_registry` schema with its history, on both engines. The API under `/api/reports` offers it and reads the pages of its queries from the data, the Reports page shows it and takes its definition as JSON, and the agent has tools for it. |
| `src/engines` | PostgreSQL and SQL Server implementations. |
| `src/agents` | The providers that answer for the agent, each in a project of its own: Claude and OpenAI. |
| `src/AbcDw.Server` | Engine-independent HTTP API. |
| `src/AbcDw.Host` | Executable ASP.NET Core application, engine selection, API hosting, and UI serving. |
| `src/AbcDw.Web` | React and TypeScript web application. |
| `tests` | Automated tests: the .NET test projects, and the browser tests in `AbcDw.Web.Tests`. |
| `.dev` | Local development infrastructure. |

## Current status and roadmap

The current implementation provides shared SQL operations across both database engines and reference-data management through the UI and API, including table and column management, row editing, change history, and guarded schema conversions. The Administration page shows the engine, where the settings of the database point and whether it can be reached, and sets the database up by creating the schemas and tables of AbcDw's own that it lacks. At its top, under Environment, a deployment is given what it calls itself, each part optional: a name, such as Marketing DW, in place of AbcDw; an environment tag, such as dev or staging; and a colour, picked from nine. The button at the top of the navigation shows them, the tag under the name and the button washed in the colour, also when the navigation is collapsed to its icons, and the title of the browser's tab ends with the name and the tag, so that tabs of two deployments are told apart. The tag can be kept without being shown. The form shows the button as it will look before anything is saved, and saving keeps all of it at once: what was emptied is taken away. It is kept in the deployment's database and nowhere else, every revision of it, so a database that is restored from another deployment's backup says what that one said until it is changed, and a database that was set up before it was kept needs setting up again, which adds the table and touches nothing else. Everyone who is signed in is shown it, and changing it takes an administrator. The API reads it at `GET /api/administration/environment` and changes it at `PUT /api/administration/environment`, with `?preview=true`. Data sources can be created through the UI and API, and tables and views that are already in the database registered as their datasets: each becomes a managed view with typed columns, copies no rows, and reports drift. Connections to other PostgreSQL servers and to SQL Servers are made, tried, changed, and dropped on the Data Sources page, under Connections, the heading at the top of its list, and nowhere else, by an administrator, with the password kept by the database. The page opens on it. An engineer reads what is there, and a consumer is not shown the heading: for them the page opens on what its three levels are. The list there says where each goes, how it is encrypted, the login it signs in with and whether that is with a typed password or a named secret, the sources read through it, and whether its server answers, with the reason when it does not. Above the list, the same view says what the database can connect to, and installs what a kind of connection needs. On the Administration page, Secrets lists the deployment's secrets by name and keeps, changes, and deletes the ones AbcDw keeps, and says when the deployment has no key to keep any with, which only a host in development can be without. Under Agents an administrator says whether the deployment offers [an agent](#the-agent) and which provider answers for it, and tries the provider. Where it is offered, everyone who is signed in chats with it in a panel docked to the right of the page or under it, and the host writes each answer to its end and keeps it. The agent reads what the warehouse holds for the user it talks with (reference data, data sources, transformations, refresh runs, and validations), through tools that run as that user, tries SQL for an engineer, and proposes changes, each of which that user confirms before it is made as their own, or makes them at once in a chat its user set to auto mode, where an administrator allowed that. A chat is answered by Claude or by a model of OpenAI, as the deployment allows and its user chooses. It reads and changes nothing of how the deployment is set up yet. Under that heading, the tree of the Data Sources page shows the connections to everyone and manages none: a connection's page there says the kind of server, the server, the port, and the version, and lists the databases of the server, each of which can become a source, and it says nothing of the login, nor why a server was not reached, which can name it. A source can be made for a database on such a connection, its tables and views discovered, and each registered as a dataset whose view reads the other server through a foreign table. The page of a dataset opens on its definition: its columns as they were registered, and the constraints and indexes of the table that supplies its rows, read where that table is as they are now, with a foreign key leading to the table it refers to. Each of the three can be folded away under its heading. The rows of any dataset can be looked at on its page, a page at a time, sorted, and filtered by its columns as the rows of a reference are, as its view returns them. The page shows connections, sources, and datasets as one tree, as a database client does. Beside what is registered it shows, in grey, the databases of a connection's server that are no source yet and the tables and views of a source that are no dataset yet, and each can be registered from there. A table or view that is not registered can be looked at first: its columns, its constraints and indexes, and its rows, a page at a time, with nothing kept in the database. Several can be registered at once, each under its name in lower case with every column that can be used, and either all of them are registered or none is.

Signing in is implemented on both engines, in the API, and in the UI: users that AbcDw keeps, three roles that every endpoint is held to, sessions, and a first administrator made with a code from the host's log. Outside development the host keeps other machines on HTTPS, with a certificate of its own or behind a named proxy, and does not start without one or the other. A user can also sign in with a sign-in method, which an administrator sets up on the Administration page: an identity provider that speaks OpenID Connect, or an Active Directory domain, whose controller checks a name and a password that are typed here, or whose ticket for whoever is signed in to Windows on a PC is read, with nothing typed. A method lets in the users an administrator added as signing in with it, everyone its provider signs in, or whoever the provider's groups give a role, and says for how long they stay signed in. Once everyone else has a method, passwords can be kept for administrators alone. Tokens for clients other than a browser are not implemented yet, and are to be added. On both engines the three roles are mirrored as roles of the database, and the SQL users write runs as the engineer's.

A system that is no browser signs in with a token, as an API user that an administrator adds for it under Users. Around signing in and running a deployment, this is still open:

- **A deployment is not packaged.** There is no image of the host, and no guide to installing one. The key that secrets are kept with is made by hand, as [Running locally](#running-locally) shows: no command of the host makes one. A host that refuses to start says why in an error that nothing catches, so the reason comes with a stack trace, and the host ends as a program that crashed does.
- **A later version does not change a table that an earlier one made.** Setting the database up again creates the schemas and tables it lacks, and leaves a table that is there as it is. So a version that needs another column in such a table has no step that gives it to a database that was set up before.
- **An only administrator who cannot sign in** is let in again by a statement run in the database, as [Signing in](#signing-in) describes, and not by a command of the host.
- **Tries to sign in are counted for each name, and not for each address they come from**, so one place can try many names.
- **Who signed in when is not recorded.** The host's log says when someone a provider signed in was not let in, and says nothing of a wrong password.
- **Everyone who is signed in can read which login a connection signs in with**, and the name of the secret that holds its password, at `GET /api/connections`. No answer holds the password.
- **An administrator who signs in with a sign-in method can point it at another provider**, which may not know them the next time they sign in. Only no longer offering that method is refused.
- **SAML, and a directory that adds and removes users here by itself (SCIM), are not built**, and wait until someone needs them.
- **No Windows domain has been signed in against**, with a typed password or with a ticket, and of the identity providers only Keycloak has, as [Sign-in methods](#sign-in-methods) says.

A reference is created with an ID that is also the name of its table in the `reference` schema, and cannot be changed later. The ID is up to 40 characters of lower-case letters, digits, and single underscores, in lower case like the IDs of sources, datasets, and transformations, so that it names the same table on both engines and SQL can name the table without quoting it. An ID with a capital in it is refused, when a reference is created and when one is asked for.

The page of a reference opens on its definition, in the three parts the definition of a dataset has, each of which folds away: its columns, which are added, changed, and dropped there, the constraints on its rows, and the indexes of its table. An index is ordered by one or more columns, each ascending or descending, and can be unique, which keeps two rows from holding the same values in those columns, with null counting as a value. AbcDw names an index itself, from the reference's ID and a number, and the page does not show the name: an index is told by what it is ordered by, also where a change is refused because of one. A column of text needs a max length of at most 450 before an index can be ordered by it, and a column of JSON or binary values cannot be part of one, so that no engine has to cut a column down to index it. A column that an index uses can be renamed, and a text one given a larger max length, and is otherwise left as it is until the index is dropped. The history of the rows of a reference is not indexed this way; adding or dropping an index is an entry in the history of its definition. The API gives the indexes with the reference, adds one at `POST /api/references/{id}/indexes`, and drops one at `DELETE /api/references/{id}/indexes/{name}`, each with `?preview=true`.

The Dependencies tab of a reference, between Rows and History, says which transformations depend on it: those whose SQL reads its table or the table that records its changes, those whose foreign key refers to it, and the transformations built on these, however many lie between. They are drawn as a graph, the reference first, and listed under it as Depended on by and Built on those, as on the Dependencies tab of a dataset. A transformation leads to its own Dependencies view, which leads back to the reference. A reference no transformation depends on says so. The API gives it at `GET /api/transformation-graph/references/{id}`: `nodes` has the table of the reference first, then the table that records its changes when a transformation reads that, then the transformations, the nearest first, and `edges` say which reads which. Another reference that refers to this one by a foreign key is not part of it: that is among the constraints on the other reference's Definition tab.

The constraints of a reference are its primary key, which it has from the start and keeps, and its foreign keys and checks, which are added and dropped there. A foreign key refers to the primary key of another reference, all of it, with one column for each column of that key, and to nothing else: not to the reference itself, to a unique index, or to a table that is not a reference's. A row must then match a row of the other reference or hold no value in those columns, and a row that others refer to cannot be removed or given another key: nothing is removed along with it. A column refers to a key column of the same kind and size, and is not given that size on the way: text of any length is refused until the column has the max length of the key column. A foreign key cannot be added while rows already refer to rows that are not there. Like an index it is named by AbcDw, from the reference's ID and a number, and the page tells it by which columns refer to which reference, also where a row, a change to a column, or dropping a reference is refused because of one. The columns on both sides can be renamed, and are otherwise left as they are until the foreign key is dropped, and a reference that another refers to cannot be dropped until then either. The history of the rows of a reference has no foreign keys, so it keeps what a row once referred to. The API gives the foreign keys with the reference, adds one at `POST /api/references/{id}/foreign-keys`, and drops one at `DELETE /api/references/{id}/foreign-keys/{name}`, each with `?preview=true`.

A reference can also have checks: conditions every row meets. A check is about one column and is picked from a form, not written in SQL, so that AbcDw writes it for each engine and can say it in words: the column compared to a value (is, is not, is less than, is at most, is more than, is at least), between two values, one of a list of values, text that is not blank, text of at least a number of characters, text that matches a pattern in which `%` stands for any text and `_` for any one character, or the column compared to another column of the same row. Text is compared character for character on both engines, so capitals and spaces at the end count, and values of true or false and UUIDs can only be equal or not. A row that holds no value in a column a check reads meets it; whether the column allows null is what says that it needs one. A check cannot be added while rows do not meet it: the refusal, and the preview before it, say how many rows and the keys of the first five. Like a foreign key it is named by AbcDw, from the reference's ID and a number, and the page tells it by what it asks, also where a row is refused because of one. A column a check reads cannot be dropped, nor change its kind or size, until the check is dropped; it can stop allowing null, and it can be renamed, and the check, dropped and added again in the same change, then reads it under its new name. The condition is kept in `reference_registry.reference_check`. A check made by other means is shown with its SQL, can be dropped, and keeps the columns it reads from being renamed. The history of the rows has no checks, so it keeps what a row once held. On the Definition tab, Add beside Constraints offers a foreign key or a check. The API gives the checks with the reference, each with its condition and its words, adds one at `POST /api/references/{id}/checks` with the condition in the body, and drops one at `DELETE /api/references/{id}/checks/{name}`, each with `?preview=true`.

A reference can be created with foreign keys, checks, and indexes from the start. New reference has Constraints and Indexes under its columns, each with an Add that opens the form the Definition tab adds one with, on top of the one it is opened from, and lists what was picked as the page of a reference lists it. What was picked follows a column that is given another name in the form, and keeps the column from being removed there until it has been taken away again. The reference is created with all of it in one step, or not at all: each is checked and named as one added afterwards is, the first of each kind with the number 1, and one that cannot be had refuses the creation in the same words. The history of the definition has one entry for it, that the reference was created, which lists what it was created with. In the API the request that creates a reference is the document a reference is read as, so `POST /api/references` takes `foreignKeys`, `checks`, each by its `condition`, and `indexes`, and a reference that was read can be posted to create it again. The names in the request are not kept, and an index that keeps columns beyond its order, a foreign key that removes rows with the row they refer to, and a check given only as SQL are refused, not made as something less.

A column of a reference can have a comment, up to 2,000 characters, that says what it holds. It is given when the reference is created or the column added, and changed or taken away under Edit, and the list of columns shows it under the column's name. The comment is kept in the database with the column, where other tools that read the database find it too: on PostgreSQL as the column's comment, on SQL Server as its `MS_Description` extended property. Changing it touches no row, and any column can have it changed, a key column and one that an index or a foreign key uses included. The engine reads and writes comments for any table, and a change to a column that leaves its comment out takes the comment away, as a change says everything about the column again.

A reference can also have a description, up to 2,000 characters of plain text, that says what it holds and what it is for. It is given in New reference, or later with the pencil beside it at the top of the reference's Definition tab, where the page shows it, or with Add a description where it has none. Like a column's comment it is kept in the database, as the comment of the reference's table: on PostgreSQL as the table's comment, on SQL Server as the table's `MS_Description` extended property. Text that is empty or only spaces is none, and giving a reference the description it has already changes nothing. The list of references finds a reference by the words of its description as well as by its ID, and shows the description when the pointer rests on it. The API gives the description with the reference and in the list, as `description`, takes it in the body of the request that creates a reference, and changes it, or takes it away with null, at `PUT /api/references/{id}/description`, with why as `comment` and `?preview=true`.

What is done to the definition of a reference is kept, an entry for each time, in `reference_registry.reference_change`: that it was created, that columns were added, dropped, or changed, that an index, a foreign key, or a check was added or dropped, and that it was described otherwise, with who did it, when, and why when that was said. Each entry holds the columns the reference had after it, in `reference_change_column`, with their kinds, sizes, whether they allow null, their place in the key, and their comments, and the name each had in the entry before, so a column that was renamed is not taken for one dropped and another added. It holds the description the reference had after it too, in `reference_change_description`, so the entry of a change to the description shows it before and after. So adding a column that allows null, filling it, and then making it stop allowing null is three entries that can be read one after another. An index or a foreign key is told in its entry by its columns, and a check by what it asks, never by the name AbcDw gave it. A change that leaves every column as it was is no entry. The entry is written in the same transaction as the change, and two changes made from the same state cannot both be recorded as the next: the second is refused. A reference made before entries were kept starts with one that says what its columns were then, with no time and nobody who made it, and is given it when it is next changed. The entries go when the reference is dropped. The History tab of a reference has two parts that fold away: Definition, the entries the latest first, each saying what it changed against the one before, and Rows, every change to the rows as before. The API gives the entries at `GET /api/references/{id}/definition-changes`, and takes why a change is made as `comment` in the body of a request that creates a reference or changes its description, columns, indexes, foreign keys, or checks, and as `?comment=` where an index, a foreign key, or a check is dropped. Recording needs the tables of `reference_registry`, so a database that was set up before they existed is set up again, which creates them, before a reference can be created, changed, or dropped. That holds for `reference_check` and `reference_change_description` too, which came later.

The dialogs that confirm a change to the definition of a reference, a transformation, or a validation ask why it is made, which is optional and is kept with the change in its history.

Many rows can be brought into a reference in one go, on its page and through the API. On the Rows tab, after Add row, which adds one row, Add rows opens a grid to type several rows into, or to paste the cells of a spreadsheet into from the cell they start at, and Import file takes a CSV file and shows its first rows as they were read. The filters of the rows are under those buttons. Either way the rows are checked first, which changes nothing and says how many of them would be added, changed, and left as they are, and how many rows would be removed, or what is wrong with which row of the grid or line of the file. Only rows that came through the check can be imported. The API takes the text of a file or rows of cells at `POST /api/references/{id}/rows/import`, and `?preview=true` is the check. An import adds every row given and refuses one whose key is there, or changes the rows whose key is there where their values differ, or does that and removes the rows that are not given, so that the reference holds what was given and nothing else. It is made as one unit: when anything is wrong with a row nothing is imported, and what is wrong is said for each line it is wrong on, so a file can be put right in one go. A row the reference already holds with the same values is left alone and nothing is recorded for it, so a file can be brought in again after a few of its lines were changed, and the history then shows those lines only. The delimiter of a file is found from its first line or said, and so can the quote be and whether the first line names the columns. One import takes up to 100,000 rows.

A value is written in one way wherever it is typed, in a file, in a row, or in a filter: a date as `2026-03-31`, a date and time as `2026-03-31T13:45:00`, a number with a point before its decimals, a shape as its well-known text, such as `POINT (4.47917 51.9225)`. Anything else is refused with the reason, so a day and a month are never taken for each other and a comma is never read as a decimal point.

Transformations can be registered, changed, and removed through the UI and the API, on both engines: a definition is checked against what the database says its SQL returns and reads, its five objects are generated, and a registered transformation can be compared with the database. What the transformations read is held as a graph, which gives the order to refresh them in and what a change would reach. Transformations can be refreshed one at a time, with what they read, or all together, incrementally or by a reload: the rows of each are published in one transaction, one that fails leaves its table and the record of what it holds as they were and is skipped by the ones that read it, only one run runs at a time, and each run is kept with what it did. A transformation can be given [incremental SQL](#incremental-sql) through the API, on both engines: tags in its SQL and the pieces that stand there in an incremental query, which is checked, kept with each revision, and given a view and a procedure of its own. An incremental refresh, which is what a refresh is unless a reload is asked for, runs that procedure for a transformation that can take it and reloads the others, and each execution says which it did. The page asks for the type of a refresh and shows it, and the form of a transformation asks for its incremental SQL and shows the two queries that come of it.

Validations of a transformation are implemented in the core, on both engines, in the API, and in the UI: checks that a person writes in SQL on the rows of a transformation, each kept as a view that returns what fails it, as an error or a warning. A validation of rows returns the rows that fail, and an aggregate one what is wrong with the rows taken together. Every transformation starts with one, Has rows. A refresh checks them once it has published the rows and records how they went, and nothing they find stops it. On the Data Transformation page they are a tab of their transformation, where they are added, changed, removed, and checked, and where the rows that fail one are read.

Every view of the web application has an address of its own, and the browser's tab says what the address opens: what is open, then the feature it belongs to, then the application, such as `sales · Rows · Data Transformation · AbcDw`. So tabs, the browser's history, and bookmarks tell the views apart.

The following is the current architectural direction, not a completed-feature checklist or a release schedule:

1. **Administration:** engine selection, database configuration, and visibility into available source connector capabilities.
2. **Data sources:** direct registration, managed source views, typed dataset contracts, and source schema drift reporting.
3. **Federation:** PostgreSQL connectivity, and SQL Server connectivity from either warehouse engine (implemented).
4. **Transformation lifecycle:** transformation management, dependency-aware execution, failure isolation, and freshness reporting.
5. **Semantic access:** the enterprise model, and the mapping workflows that resolve business concepts to published warehouse data.
6. **Physical ingestion:** file support (delimited text files of a directory, implemented) followed by additional connectors as use cases require them.

These are workstreams rather than strict sequential dependencies. The first end-to-end milestone remains making sales-order data available, refreshing downstream warehouse data, and browsing mapped sales orders through the enterprise model on both engines. The exact connector scope and release sequencing remain subject to engineering review.

## License

Apache License 2.0. See [LICENSE](LICENSE).
