# AbcDw

AbcDw is a self-hosted data warehouse platform that combines SQL-based data integration and transformation with a business ontology and a semantic mapping layer.

Its goal is to make enterprise data accessible and understandable to engineers, analysts, applications, and AI agents. A consumer should be able to start with a business concept such as **Sales Order**, understand its definition, discover the data that represents it, and determine when that data was refreshed.

AbcDw is designed around relational databases and native SQL rather than a proprietary transformation language. It targets PostgreSQL 17 or later and SQL Server 2025 or later.

> **Project status:** AbcDw is under active development. This README describes the intended architecture as well as the current implementation. Of the data source abstraction, direct registration and federation of PostgreSQL databases are implemented: a table or view of another PostgreSQL server is registered through a connection and read where it is. Of the transformation lifecycle, registering a transformation, changing it, removing it, comparing it with the database, the graph of what the transformations read, and refreshing them in the order they depend on each other, one run at a time, are implemented in the core, on both engines, in the API, and on the Data Transformation page. Of the business ontology, its definitions, registering, changing, and removing them with every revision kept, the graph of what they say of each other, and search are implemented in the core, on both engines, and in the API; its pages are next. SQL Server and file sources, ingestion, semantic mappings, and the semantic query workflow remain roadmap items unless otherwise noted.

## Architecture

A deployment uses one database on the selected engine, managed by an ASP.NET Core host that provides an API and web interface. The schemas of the database fall into two groups:

| Schema group | Responsibility |
| --- | --- |
| Warehouse | Source relations, transformation definitions, published warehouse data, and reference data. |
| Catalog | Business ontology, semantic mappings, source registration, and planned operational metadata. |

Both groups share one database so that a change touching both is a single transaction: registering a dataset, for example, records it in the catalog and creates its view in the warehouse, and either both happen or neither does. One backup also holds the catalog and the data it describes in the same state, and a SQL user can join the two on either engine. Access can still be granted separately for each group, schema by schema.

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
            Ontology["ontology — populations, relations, rules"]
            Mapping["mapping — semantic bindings"] --> Ontology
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

The `ontology` schema holds the business ontology: its populations, relations, and rules, what each says of the others, the knowledge domains and tags they are filed under, every revision of each, and the count of its changes, as described under [Business ontology and semantic mappings](#business-ontology-and-semantic-mappings). Population subset relationships form a directed acyclic graph (DAG), allowing concepts to have multiple parents.

The `mapping` schema is to bind these definitions to warehouse data, using transformation identifiers, member keys, relation endpoint keys, and rule-validation views. It holds no tables yet. The catalog describes what the data means; the warehouse stores the data that represents those meanings.

The `data_source_registry` schema records the connections, the sources, the database each linked source reads, their datasets, the columns of each dataset, every revision of the comments users gave those columns, and every revision of the descriptions of the sources and the datasets. A connection's password is not recorded there: the database keeps it with the connection's link.

The `transformation_registry` schema records the transformations: what each is called, the SQL of each revision of its definition, the columns of its table, what its input reads, and every time one was registered or changed, with what it was called from then on. It also records what refreshing them did: each run, the execution of each transformation in a run, and what the table of each transformation holds now.

The `validation_registry` schema records the validations: what each one checks the data of, its number, its level, how much it matters when it fails, and its SQL, and every time one was added, changed, or removed, with the validation as it was from then on. It also records what checking them found: the check of each validation that holds now, and every check that was made.

The `reference_registry` schema records what was done to the definition of each reference: an entry for each time, with who did it, when, and why, and the columns and the description the reference had after it. It also keeps the condition each check of a reference was given, so that the check can be told in words. A reference itself is its table in the `reference` schema and is read from the database as it is; what is recorded here is how it came to be so.

## Data source abstraction

**Normalize access to data before normalizing the data itself.**

AbcDw exposes heterogeneous source datasets through a consistent relational interface in the AbcDw database. A transformation should be able to name a registered source view without knowing whether its backing data is local, federated, or ingested. Direct registration of relations that are already in the database, and federation of the tables and views of another PostgreSQL server, are implemented; the other mechanisms described here are planned.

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
| Files | A folder, share, or bucket, and how to get in. | A folder in it. | A file, loaded into a table. |

Today a source reads this database or one database of a PostgreSQL server. The SQL Server and file kinds are planned.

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

### Constraints and indexes

The columns of a dataset are its contract, and are recorded. The constraints and indexes of the table that supplies its rows are not: they say what holds for the rows and what makes reading them fast as things are now, and the owner of the table changes them without a dataset changing. So they are read where the table is each time they are shown, and a change to them is no drift.

They are described, not modelled: every primary key, unique, foreign key, and check constraint, and on PostgreSQL every exclusion constraint, each with its columns and the whole rule in the SQL of the database that holds it, and every index that database keeps up, with what it is ordered by, what else it holds, its condition when it holds only some of the rows, how it is built, and the constraint it enforces. A constraint that was added without the rows being checked, or that is switched off, is marked as one the database does not vouch for. That a column must have a value is told with the column. Their columns are named as in that table, which is how the dataset names its columns too.

For a table in this database they come from the system catalog, on both engines. For a table on another PostgreSQL server the other database is asked in its own SQL, with the `dblink` extension, through the source's link and with the login and password the link keeps. That is the one way to have a check's condition in words: the function that writes it looks the constraint up in the catalog of the database it runs in, and through a foreign table it would run here. Rows are not read that way. A query sent with `dblink` is fixed text, so a filter, a sort, or a join would be applied here after every row had been fetched, where a foreign table lets the other server apply it and use its indexes.

A database that has `postgres_fdw` and not `dblink` makes connections and reads rows as before. The constraints and indexes of tables on another server are then not shown, with the reason, until `dblink` is installed on the Administration page.

### Column comments

A column of a dataset can have two comments. The source's is the one the database that supplies the rows keeps with the column: on PostgreSQL its comment, on SQL Server its `MS_Description` extended property, on the column of a view as of a table. Like the constraints and indexes, it is read where the table is each time it is shown, also on another PostgreSQL server, and AbcDw never writes it. The users' own comment, up to 2,000 characters, is kept in AbcDw, in `data_source_registry.dataset_column_comment`: every revision of it, with who made it, when, and why when that was said. Only a column the dataset has can be given one. Giving a column the comment it has already is no revision, and taking it away is one. Two changes made from the same revision cannot both be recorded as the next: the second is refused. The revisions go when the dataset is removed.

A source and a dataset can each have a description: what it is and what it holds, in plain text of up to 2,000 characters, with its line breaks. It is given when the source is created or the dataset registered, and changed later with the pencil at the top of its page, through the confirm step with a reason. It is kept in AbcDw only, every revision of it with who made it, when, and why, in `data_source_registry.data_source_description` and `data_source_registry.dataset_description`, and the History tab of the source or the dataset lists them. Giving the description there is already is no revision, and taking it away is one; the revisions go with the source or the dataset. A dataset also shows the comment the source keeps with the table or view behind it (its `COMMENT ON` on PostgreSQL, also on another PostgreSQL server, or its `MS_Description` on SQL Server), read there each time and never written. The tree of sources finds a source or a dataset by the words of its description.

The page of a dataset shows both comments under each column's name, marked Source and User, and the pencil beside a column changes the users' own. Below its columns come the columns of the table that the dataset does not have, as the table is now: one that was left out when it was registered, one that cannot be part of a dataset, such as a `point` column, and one added since. The History tab of the dataset has every revision of the users' comments, the latest first. The page of a table or view that is not registered shows the source's comments. The API gives both comments with each column of a dataset, as `comment` and `sourceComment`, and the columns it does not have as `otherColumns`. It takes the users' comment on a column at `PUT /api/data-sources/{id}/datasets/{datasetId}/columns/{column}/comment`, with the comment as `text`, why as `comment`, and `?preview=true`, and gives every revision at `GET /api/data-sources/{id}/datasets/{datasetId}/column-comments`. The table of comments came later than the other tables of the registry, so a database that was set up before it is set up again, which creates it, before its data sources and connections can be used.

### Access mechanisms

| Mechanism | How data is exposed | Additional source copy created by AbcDw? |
| --- | --- | --- |
| Direct registration | A managed view over an already-queryable relation. | No |
| Federation | A managed view over a remote-access object such as a foreign table or synonym. | No |
| Physical ingestion | A managed view over a locally stored copy populated by a connector. | Yes |

Direct registration is the first implementation. It works with both warehouse engines and allows organizations to use their own data acquisition and connectivity infrastructure. Federation is implemented from a PostgreSQL warehouse to PostgreSQL servers: rows are read through `postgres_fdw`, and the constraints and indexes of a table there are asked for with `dblink`.

For example, if `erp.customers` already exists and is accessible from the AbcDw database, registration provisions a view equivalent to:

```sql
CREATE VIEW source_erp.customers AS
SELECT
    customer_id,
    customer_name,
    created_at
FROM erp.customers;
```

A dataset has the columns of the relation that are chosen for it, each under the name it has there and with the data kind it has at that moment. A dataset gives a column no other name; a transformation that reads it can. A column whose name the model cannot write, such as one with a space in it, cannot be part of a dataset. Explicit type conversions that keep enforcing the contract when a backing column changes are planned; until then such a change is reported as drift. Registration stores metadata and creates a view, in one transaction; it does not duplicate the underlying rows. A subsequent transformation may separately persist its output in `warehouse`.

### Connector lifecycle and capabilities

The proposed minimum connector contract covers connection testing, dataset and column discovery, source relation provisioning, and removal of connector-managed objects. Direct registration requires no separate remote credentials. Ingesting connectors additionally support refresh operations.

Each connector declares its supported warehouse engines, access modes, and required database-side dependencies. Non-secret configuration belongs in the catalog. Federated credentials are provisioned to the database engine rather than duplicated in AbcDw's catalog; host-managed ingestion uses named secrets in deployment configuration. Removing a registration must not delete externally owned source data.

A connection's password is typed when the connection is made or changed. AbcDw passes it to the database and keeps no copy: it is in no table of AbcDw's own, no statement's text, no preview, no answer of the API, and no log of the host. On PostgreSQL the database keeps it in the user mapping of a foreign server. Its administrators can read it there, and a dump of the database includes it, so a dump is to be guarded as the passwords are. A link closes its connection to the other server when the transaction that used it ends, so a changed password or a withdrawn login is felt at once, and the database's pooled sessions do not each hold a connection open there. A server that is set to log the values sent with statements would log the password too. AbcDw turns that off for the statement that carries it when its login may, and refuses to make the connection when it may not.

The initial connector sequence is:

1. Direct registration of existing relations.
2. PostgreSQL federation using `postgres_fdw`.
3. SQL Server connectivity, including native linked-server access on SQL Server and evaluation of `tds_fdw` on PostgreSQL.
4. File-based ingestion and subsequent host-managed connectors for sources that cannot be queried live.

A custom PostgreSQL container image is anticipated for optional connector extensions and dependencies. It is not intended to be a prerequisite for direct registration or deployments that already provide the necessary capabilities. Connector availability depends on the actual database deployment.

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

A transformation can read registered source views, reference data, and upstream transformation outputs. The resulting data is materialized into a warehouse table rather than requiring every consumer query to reach the original source.

### Definition and registration

Registering a transformation is implemented in the core, on both engines, in the API, and on the Data Transformation page, where Preview asks the database what the SQL returns and reads before its columns are decided on. Preview can be asked again whenever the SQL is edited. The SQL is written in a box with numbered lines and coloured SQL, which offers the keywords and functions of the deployment's engine while typing, and the names of what an input may read: the schemas, their datasets, references and transformation tables, and the columns of each. SQL the database cannot read is underlined where the fault is: PostgreSQL says at which character, and SQL Server at which line and over which name.

A definition is the one thing an engineer writes: an ID, an optional name and description, one SELECT statement, the columns of the table, and the ID columns that tell one row from another. The five objects are generated from it and are never written by hand. The ID is in lower case, like the IDs of sources and datasets, so that it names the same objects on both engines.

The columns are the ones the SQL returns, in the same order and of the same kinds. How long text can be, how many digits a number has, and whether a column must have a value are the engineer's to say, because the database does not always know: PostgreSQL cannot tell whether a column that is read through a view can be null, and does not work out the size of a computed column. Before a transformation is registered, the database is asked what its SQL returns and what it reads, without running it for its rows, and the answer is what the columns start from.

An input may read registered datasets, references, and the tables of other transformations, and nothing else. What it reads is not worked out from the text of the SQL: the statement is made into a view inside a transaction that is then undone, and the database says what the view reads. A statement that reads anything else is refused with the list, and so is text that holds more than one statement, none of which is run. What the engine itself provides, such as its own functions and its catalog, is not recorded by the database as read and can be used.

Registration records the definition and what its input reads in `transformation_registry`, creates the five objects, and gives the transformation its first validation, Has rows, which is described under Validations, all in one transaction. It copies no rows: the table is empty until the transformation is refreshed. A definition has a revision number, which is 1 when it is registered and is to go up each time what produces its rows is changed, so that it can be told which definition produced the published data.

A definition can be checked before it is registered. Planning a registration makes every check that registering makes and creates nothing, and the plan can then be tried in a transaction that is undone, which shows what the database makes of each step. A definition that would make transformations read each other in a circle is refused there, and the transformations of the circle are named.

### The generated objects

| Object | What AbcDw generates |
| --- | --- |
| Create procedure | One statement that creates the table with the registered columns and the ID columns as its key. An ID column always has a value, and a text ID column holds at most 450 characters. |
| Load procedure | The whole load, in the database and as one unit, as described below. |
| Delete procedure | One statement that drops the table. |

The load procedure reads the input view once, into a temporary table that has the registered columns, so that the rows that are checked are the rows that are loaded. It refuses the rows, and leaves the table as it was, when one of them has no value in a column that needs one, or when two of them have the same ID. It then changes the rows whose ID is already in the table and whose values differ, and adds the others. A row whose ID the input no longer returns stays: the strategy is a keyed upsert, so the table is not always exactly what the input returns now. The procedure says how many rows it read, added, and changed. Each engine writes the procedure in its own SQL, and both refuse in the same words. On PostgreSQL it uses a statement that says of each row whether it was added or changed, which PostgreSQL has from version 17 on.

### Changing

A registered transformation can be given another name and description, other SQL, and columns after the ones it has. A change to the SQL or the columns makes a new revision, and the SQL of every revision is kept. A change to the name or the description alone makes none, and is kept all the same, as an entry in the record of what was done to the transformation. Like a registration, a change is checked and planned without anything being changed, and it is refused when transformations would then read each other in a circle.

The ID cannot be changed. It is what the table is called, and what the transformations that read the table name. A column the transformation has cannot be changed, moved, or taken away, and neither can its ID columns: for that it is removed and registered again. When columns are added, the views of the transformation's validations are made again from their SQL, so that one that selects every column of the table returns the new ones too.

The table keeps its rows through a change, with nothing in a column that was added. So a column that must have a value can only be added while the table holds no rows. What is recorded of the table goes on saying which revision produced its rows, and the first refresh after the change empties the table before it loads it, so that it then holds exactly what the new definition returns.

### Removing and comparing

A transformation cannot be removed while another transformation, a validation of another transformation, a view, or a foreign key reads its table. Removing one drops its five objects, its validations with their views, and its record, and leaves what it read as it is. A dataset or a reference that an input reads cannot be removed either, on an engine that would let it go as well as on one that would not.

A registered transformation can be compared with the database, which says in words what no longer agrees: an object that is missing, an input view that returns other columns, reads something else, or is not the view the registered SQL defines, a table whose columns or key are not the registered ones, and a procedure that is not the generated one. Its validations are not part of the comparison: one whose view is gone or no longer works says so when it is checked.

### The dependency graph

What each transformation reads is recorded when it is registered, and the graph is made of that record. A transformation is one thing in it, however many SQL objects it has. What it reads is a dataset, a table of a reference, or the table of another transformation. Datasets and references are only read there: nothing in the graph refreshes them.

The graph tells what a transformation is built on, directly or all the way up, and what is built on a dataset, a reference, or a transformation, which is what a change to it reaches. It gives the order to refresh in: each transformation after the ones it reads, and by ID where that leaves a choice, so the order is the same every time. It can also be asked how it would be with a transformation added or reading something else, which is how a circle is found before it is made.

The graph does not look at the database. Whether a transformation still reads what was recorded is what comparing it with the database tells.

The list of the Data Transformation page has three headings. Transformations opens and closes the list of them, each with a dot before its ID for how its last refresh went, which says it in words when it is pointed at, and after its ID what its validations come to. The list can be narrowed to the transformations whose last refresh went one way, or whose validations come to one thing. Graph opens the whole graph: every transformation with what it reads, which the API gives at `GET /api/transformation-graph`, each saying how its last refresh went and, beside that, whether its validations come to Healthy, Warnings, or Invalid. It can be laid out across, with what something reads to its left, or down, with what it reads above it, and the browser remembers which. A box that is pointed at stands out with the arrows to and from it, and an arrow with the two boxes it joins. Refresh opens the refresh runs, which is what the page opens on. Each run says which kind it is and how many transformations it covered. A run of several opens there to what it did to each of them, each that was not asked for marked as upstream or downstream, and a run of one names it and says what it did in its own row. From there a refresh is asked for as described under Refresh.

On the Data Transformation page a transformation has six views. Definition shows its name and its description, its SQL, its columns, and what it reads. Rows shows the rows its table holds, a page at a time, in an order that can be chosen, and filtered by its columns as the rows of a reference are, once there is more than one row. Validations lists its validations with how each stands, as described under Validations. Dependencies draws the chains it is part of, which is everything it is built on and every transformation built on it, with an arrow from what is read to what reads it, and lists what it depends on and what depends on it one step away. A transformation there leads to its own dependencies, so a chain can be followed. Refreshes lists what refreshing it did, run by run, with how many rows its table held before and after. History has two parts that fold away. Definition lists what was done to it, the latest first: that it was registered and each change, with who did it, when and why. A change that made a revision shows its SQL, set against the SQL before, and the columns it gave the table, and a change to the name or the description shows what it was called and what it is called. Validation lists the validations it has or had, each with what was done to it, as described under Validations. The API gives the chains at `GET /api/transformations/{id}/graph` and the revisions at `GET /api/transformations/{id}/revisions`.

Every revision is kept in `transformation_registry.transformation_revision`, and its columns in `transformation_revision_column`. What is done to a transformation is kept as well, an entry for each time, in `transformation_registry.transformation_change`: that it was registered, and each change to it, with who did it, when, and why when that was said. An entry holds what the transformation was called from then on, its name and its description, and the revision it was at, whose SQL and columns are with the revision. So a change to the name or the description is an entry that leaves the revision as it was, and what a change did is read by setting its entry against the one before it. Saving a transformation as it already is keeps nothing. The entries go when the transformation is removed, with everything else that is recorded of it, so that it was removed is no entry. A transformation that was registered before entries were kept starts with one that says what it was called then, which it is given when it is next changed; its revisions from before that are kept as they were, each with who made it, when, and why, and without what it was called at the time. The API gives the entries at `GET /api/transformations/{id}/changes`, the latest first.

### Refresh

Refreshing is implemented in the core, on both engines, and in the API: one transformation, several that are chosen, either of those with every transformation they read (upstream), every transformation that reads them (downstream), or both, or all of them. A transformation that is taken along downstream is loaded from what the other tables it reads hold at that moment: what it reads beside the chosen ones is not refreshed unless it is upstream of them and that was asked too. The Data Transformation page starts refreshes, follows a run while it goes on, and can cancel it.

The page asks for a refresh with one button, Refresh…, on the page of a transformation and on the refresh history. It opens a dialog that lists the transformations to choose from, with the one whose page it was opened on chosen, or, from the refresh history, every one of them. It has three options: Include upstream, Include downstream, and Reload (deletes existing rows), and it shows what the run will refresh, in the order it will take them, before it is started.

A refresh is recorded as a run, with one execution for each transformation it covers. Before anything is loaded, every execution is recorded as pending, in the order the dependency graph gives. The transformations are then refreshed one after another. One that reads a transformation that failed or was skipped in the same run is skipped, with the reason, and the ones that have nothing to do with it are refreshed all the same. A run failed when one of its transformations did.

The run is what was asked: what to refresh, whether to reload, by whom and why. Its executions are what came of it, one for each transformation, and each belongs to its run. A run is full, partial, or single. It is full when it covers every transformation there is: because everything was asked for, or because the several that were named, with what they read or what reads them where that was asked, are all of them. It is single when it covers one transformation that was asked for by name, also when no other is registered, and partial when it covers several but not all. That is worked out from what the run records of what was asked and from how many transformations it covers, and is recorded nowhere by itself. A request to the API has to say either that everything is to be refreshed or which transformations are, so that one that names nothing refreshes nothing.

A transformation is published in one transaction: its load procedure runs, and what the table holds now is recorded, with the execution as succeeded. So the rows and the record of them are there together or not at all. Once its rows are published, its validations are checked against them, as described under Validations. What they find is recorded with the execution and stops nothing.

When the load refuses its input, the database refuses a value, or a statement takes longer than it is given, the transaction is undone. The table holds what it held, the record of what it holds has not moved, and the execution is then recorded as failed, with the reason, in a write of its own. A transformation that no longer agrees with the database is not loaded at all: its execution fails and says what was found.

A refresh can be asked to reload. Each table of the run is then emptied, in the same transaction, before it is loaded, so that it holds exactly what its input returns. That is how rows that left the input are removed, since a refresh by itself keeps them, and when a reload fails the rows that were there are there again.

A run can be cancelled, from the process that runs it or from any other: a request to cancel is recorded in the database, and the process that runs the run looks for one every two seconds. The transformation that is being loaded is undone and recorded as cancelled, and so are the ones whose turn had not come. What the run published before that stays published.

The host answers a request for a refresh as soon as the run is recorded, with every execution still pending, and brings the run to its end afterwards. A host that is told to stop cancels the run it is at. Any other process that refreshes through the core, such as a command line, is held to the same lock and can be cancelled the same way.

One run runs at a time in a database, whichever host asks for it. A run holds a lock of the database's own for as long as it lasts, and a refresh that is asked for meanwhile is refused at once and told which run is in the way. Registering, changing, or removing a transformation shares that lock, so none of it can be done while a run is going on, and a preview says so. The database lets the lock go when the host that holds it stops. The run that was cut short is recorded as interrupted, with its executions that had not ended, when the next run starts and when a host starts.

For each transformation it is recorded which revision of its definition and which execution produced what its table holds, when, and how many rows that is. Its executions, whatever came of them, are its history, and each says how many rows it read, added, and changed. Each also says how many rows the table held before anything was done to it and how many when its rows were published, both counted in the transaction that loads the table, and whether the table was emptied in between. A load takes no rows away, so only a reload leaves a table with fewer rows than it had, and a table is reloaded without being asked when it holds what another revision of its definition produced. An execution that did not publish says what its table held when it looked, which is what it still holds, and nothing when it did not get that far. A run and its executions stay when a transformation is removed.

One statement of a refresh is given an hour unless the caller says otherwise, where other statements are given half a minute. What a refresh establishes is that each table agrees with what its input returned while it was read. It is no snapshot of several systems at one moment. Scheduling is not built: a refresh runs when it is asked for.

A separate ingestion engine is not an initial requirement: a transformation reading a federated source can already materialize the result into a warehouse table. When ingestion is needed, its refresh operations should participate in the same execution graph and failure model.

Source freshness should be reported as live access or as of the most recent successful copy, as applicable. Published transformation freshness is tracked separately. No stronger cross-source consistency or historical reproducibility guarantees are assumed at this stage.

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

A validation reads the table of its transformation. One of rows also returns that table's ID columns, so that each row that fails can be told from the others, and whatever else it returns is shown with the row. An aggregate one returns what it likes, such as the number it found wanting and what it grouped by. Whether its SQL aggregates is not looked at: the level decides only that the ID columns need not be returned. Beside the table a validation may read what an input may read: registered datasets, references, and the tables of other transformations. Before it is saved, the database is asked what the SQL returns and what it reads, as it is of an input.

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

A validation can be compared with the database, like a transformation: it says in words when its view is missing, no longer reads the transformation's table, reads something a validation cannot read, or, for a validation of rows, no longer returns the ID columns. Saving a validation again makes its view again.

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

## Business ontology and semantic mappings

AbcDw separates the business meaning of data from its physical representation.

For example, a **Sales Order** population can be mapped to the `sales_orders` transformation with `order_id` as its member key. A consumer can discover the population's definition and resolve that mapping to the published table `warehouse.sales_orders` without knowing the original ERP system or how its data was acquired.

This is intended to support both human and machine consumers. An AI agent, for example, should be able to discover business concepts, inspect their mappings, determine freshness, and query authorized warehouse data without inventing relationships from physical table names alone.

The ontology is implemented in the core, on both engines, in the API, and in the UI: its definitions, the tables that hold them, registering, changing, and removing them with a record of every revision, the graph of what they say of each other, and search, and the pages where all of that is written, read, and drawn. Mappings to warehouse data are the next piece. The ontology says what the business talks about and stands by itself: nothing in it names a table, and a definition is of use before any data represents it.

### The three kinds of object

| Object | What it is |
| --- | --- |
| Population | A collection of things, such as parties, customers, sales orders, or products. |
| Relation | How the members of one population relate to the members of another, in one direction: a customer places a sales order. |
| Rule | A statement, in the words of the business, that holds for the members of a population or for what a relation relates. |

There is no other kind. What is called an entity, a class, or an entity type elsewhere is a population here. Every object has an ID, a name, documentation written in Markdown, the knowledge domains it is filed under, tags, and a record of every revision.

For example:

```text
party                            population
customer                         population, a subset of party, exact
sales-order                      population
customer--places--sales-order    relation, from customer to sales-order
sales-order-requires-customer    rule about customer--places--sales-order
                                 "Every sales order must be associated with a customer."
```

### IDs

An ID of the ontology is no SQL name. A population and a rule have a plain ID: lower-case words of ASCII letters and digits, joined by single hyphens and starting with a letter, such as `sales-order`. The ID of a relation is the ID of its source, what it says of the source, and the ID of its target, joined by two hyphens: `customer--places--sales-order`. So an ID tells by itself whether it is one of a relation, and what a relation runs between is said by its ID and nowhere else.

An ID names one object, whatever its kind: `customer` cannot be a population and a rule. It is set when the object is registered and is never changed. Nothing is put right on the way: `Sales_Order` is refused. A plain ID has at most 72 characters, which is as long as it can be for two IDs of relations, of 220 characters each, to be the key of one row on every engine.

### Populations

A population has two names. Its name is its own, in the plural, as the collection it is: **Sales Orders**. Its singular name says what one of its members is called: **Sales Order**. Both are written, and neither is worked out from the other: **People** are each a **Person**, and the two may be the same word, as they are for **Aircraft**. A population is listed and drawn by its name, and where one member is spoken of, as in the name of a relation, by its singular name: Customer places Sales Order.

A population can be a subset of others, and of several at once: an employee who buys is an employee and a customer. Populations can overlap, and nothing makes them exclude each other. Only what a population is a direct subset of is written. What it is a subset of through others is worked out. No population can be a subset of itself through others: a definition that would close such a circle is refused, and the circle is named.

A population says how its parents and its rules bear on its members, in one of two ways:

| Membership | What it says |
| --- | --- |
| Constrained | Every member is a member of each parent and meets each rule of the population. There is more to being a member than is written. |
| Exact | The members are exactly the things that are members of each parent and meet each rule of the population. |

Both are declarations: nobody works out who the members are from them. A population is exact only as far as its parents are, so under a constrained parent it is told apart within that parent and no further. An exact population with no parent and no rule has nothing to be exact about, and one with one parent and no rule is its parent under another name. Both are saved, since a rule can only be registered once its population is, and the graph notes them, as it notes a parent that follows from another parent. Parents and rules are joined by "and" alone: that every party is a person or an organization, or that two populations share no member, is said in a rule.

### Relations

A relation runs from one population to another, or to the same one, as when an employee manages employees. Both have to be there. Relations may run in circles: only the subsets may not. What a relation runs between is its ID, so it cannot be changed, and a relation between other populations is another relation. Nothing is worked out from a relation: not the one that runs back, and not how many members relate to how many.

### Rules

A rule is an object of its own, with its statement, its documentation, and its history. It is about one thing, a population or a relation, and that is the one place where it is said which rules something has: a population lists none. What a rule is about tells which kind of rule it is, a membership rule when it is about a population and a relation constraint when it is about a relation, and it cannot be changed afterwards. A rule can refer to other objects of any kind, also to other rules, which makes neither depend on the other. A rule is words: nothing runs it, and which data breaks it is for a later piece to say.

### Knowledge domains and tags

A knowledge domain is a subject the objects are filed under, such as sales, accounting, or procurement. It is not a part of the organization: a department is something the business talks about, and so a population. A domain has an ID, a name, and a description. It has to be there before an object is filed under it, and cannot be removed while one is. A tag is a word of its own, such as `master-data`, that is there while an object has it. An object can have several of each, or none. Neither says anything of what the objects mean, and the graph does not read them.

### Registering, changing, and removing

The ontology is kept in the database, and that is the one place where a definition is changed. A change is checked first: that the definition is written as its kind asks, that what it names is there and of the right kind, and that no circle of subsets comes of it. It is then made as one unit, and can be previewed like every other change.

An object is removed only when no other definition names it: a population when nothing is a subset of it, no relation runs from or to it, and no rule is about it or refers to it. What stands in the way is named, and nothing is removed along with something else. An object that is removed keeps its record and its ID. No other object can take the ID, and registering it again, as the kind of object it was, brings the same object back with its history going on.

A change can say which revision of the object it was made from. It is then refused when someone else changed the object since, so that nothing is undone unseen.

The changes to the ontology are counted, and every change moves the count on from what it was when the change was checked. So of two changes that were checked against the same state only one is made, which is what keeps two people from making two populations subsets of each other at the same moment. What takes several reads, such as the graph, is read again when a change was made in between, so it never holds half of a change.

### Revisions

What is done to an object is kept, an entry for each time: that it was registered, each change, that it was removed, and that it was registered again, with who did it, when, and why when that was said. Every entry holds the whole definition as it was from then on, so what a change did is read by setting its entry against the one before it. The number of an object's latest entry is the revision the object is at. A change to the knowledge domains or the tags is an entry like any other, and a definition that is saved as it already is makes none. A rule that is added to a population is an entry of the rule, and the revision of the population stays where it was. What was done to the rules about an object is read from the entries of those rules, also of the ones that were removed since: of a rule that came back about something else, the entries up to its removal.

An entry holds its definition as a document: JSON text with its properties always in the same order, written the same way on every machine, so that two definitions that say the same are the same text. An old entry names other objects by their IDs, and an ID is never given to another object, so what it says can still be followed after what it names was changed or removed. The same document is the form in which definitions can later be handed out and taken in again. The database stays the one place where they are changed.

### The graph

What the definitions say of each other is read as a graph, with an edge for each thing that is said, of one of four kinds:

| Edge | Meaning |
| --- | --- |
| Subset | A population is a subset of another. |
| Relation | A relation runs from one population to another, or to the same one. |
| Rule subject | A rule is about a population or a relation. |
| Rule reference | A rule refers to another object. |

The graph tells what a population is a subset of, directly or all the way up, and what is a subset of it, which relations run from and to it, which rules are about an object and which refer to it, what stands in the way of removing an object, and what a change to an object reaches, which is everything whose meaning rests on it. It is a graph of its own and not the one of the transformations, which has one kind of edge and no circle anywhere. The two share how steps are followed from one thing to the next, and nothing else.

### Search

Objects are found by words: in their IDs, their names, the singular names of populations, the statements of rules, their tags, the knowledge domains they are filed under, and their documentation. A word is found where a text holds it, whatever its capitals and also in the middle of another word, and an object is found when it says every word somewhere. Nothing is guessed: no word is taken for one that sounds or means alike.

What is found comes in the order of how plainly it says the words: the object whose ID is what was asked for first, then the ones with the words in their ID, in their name, in their singular name, in their statement, in a tag, in a knowledge domain, and last the ones that say them only in their documentation. An object is placed by the word it says least plainly. A find in a statement or in documentation shows the text around the word. A search can be narrowed to a kind of object, a knowledge domain, and a tag, and without words it lists what is left. The words are compared by AbcDw and not by the database, so both engines find the same objects in the same order.

### The pages

The Ontology page has the populations, the relations, and the rules in three lists, each with a way to define a new one, and under them the way to the knowledge domains and to the graph. A field above the lists searches all of it as the API does, and a find that the ID does not show says where the words were found: the name, the singular name, or the text around them in a statement or the documentation. Two choices narrow the lists to a knowledge domain and to a tag, and a box brings back what was removed.

The page of an object shows what its definition says and, worked out from the other definitions, what they say of it: the rules about it with their statements, the relations from and to a population, its subsets and what it is a subset of through its parents, and the rules that refer to it. What is worth a second look, such as an exact population with nothing to be exact about, stands above that. Documentation is written in Markdown, in a box that tells its parts apart, and shown as a page: headings, lists, tables, links, and emphasis. HTML in it is shown as it was typed.

An object is defined and changed in a form. The ID of a population follows its singular name until one is typed, and the ID of a rule or a knowledge domain its name, and one that is not written as an ID is refused with an offer of one that is. A relation is defined by choosing the two populations and typing what it says of the first, and its ID follows, and its name, in what one member of each population is called. Other objects are chosen by typing part of an ID or a name. Nothing is registered until its steps were shown and confirmed, with what is worth a second look. The form for a change says what the change reaches, sends the revision it was opened on, so that a change made by someone else meanwhile is not undone unseen, and says when there is nothing to change. Removing first shows what names the object, each with the way to it, and offers the removal only when nothing does. An object that was removed keeps its page, from which it is registered again.

The History of an object lists its entries, the latest first. A change shows what it changed: a name as what it was and what it is, a list as what stayed, came, and went, and a statement or documentation set against the text before, word by word. Every entry can also be read as its document. The rules of a population or a relation are objects of their own, so its own entries say nothing of them: what was done to the rules about it stands among its entries, in the order it all happened in, also for the rules that were removed since.

The graph draws a box for each population and each rule, a small box on its line for each relation, and a line for each thing a definition says: a subset to what it is a subset of, a relation from the population it runs from and on to the one it runs to, and a rule to what it is about and to what it refers to. It draws all of it, with the rules left out until they are asked for, or the part within one, two, or three steps of one object, which is how a large ontology is looked at: a box leads to the part around it, the box in the middle to its page, and any object can be put in the middle by typing its name. Populations stand in layers by what they are subsets of, laid out down or across. The layout is the one the graph of the transformations uses.

### The API

The API has the ontology under `/api/ontology`. An object of any kind is under `/objects`, since an ID names one object whatever its kind:

| Request | What it does |
| --- | --- |
| `GET /api/ontology` | Says what the ontology holds, in numbers, and how many changes were made to it. |
| `GET /objects` | Lists the objects, or finds them: `search` for words, `kind`, `domain`, and `tag` to narrow it, `removed=true` for the removed ones as well, and `limit` and `offset` for a part of what was found. |
| `POST /objects` | Registers a population, a relation, or a rule, as the `kind` of the request says. A relation is registered by its ID, which says what it runs between. `?preview=true` shows what that would do, and what is worth a second look. |
| `GET /objects/{id}` | Reads an object: its definition, the revision it is at, what other objects say of it, and what is worth a second look. One that was removed is read with what it said when it went. |
| `PUT /objects/{id}`, `DELETE /objects/{id}` | Changes or removes an object. `fromRevision` says which revision was looked at, and `comment` why. `?preview=true` shows what that would do. |
| `GET /objects/{id}/revisions` | Reads what was done to it, the latest first, each time with the whole definition, also as the text of its document. |
| `GET /objects/{id}/rule-revisions` | Reads what was done to the rules about it, the latest first, also to the rules that were removed since. |
| `GET /objects/{id}/dependents`, `GET /objects/{id}/impact` | Reads what other definitions say of it, which is what stands in the way of removing it, and every object a change to it reaches. |
| `GET /graph` | Reads what the definitions say of each other: all of it, or with `focus` the part within `steps` steps of one object. |
| `GET /domains`, `POST /domains`, `GET`, `PUT`, and `DELETE /domains/{id}` | Lists, adds, reads, changes, and removes knowledge domains, each with how many objects are filed under it. |
| `GET /tags` | Lists the tags, each with how many objects have it. |

A request says what its kind of object can say, and nothing else: a population says both its names, `name` and `singularName`. What the ontology as it is refuses is answered 409 with the reason: an object that others name and that is to be removed, a parent that is not there, a circle of subsets, or a change that another change got in before. Who registered, changed, or removed is the user of the request as the server knows it, never something the request says.

### The tables

| Table | Holds |
| --- | --- |
| `ontology.object` | Every object that is or was: its kind, name, documentation, and revision, and who registered, changed, and removed it. |
| `ontology.population`, `ontology.population_parent` | What one member of a population is called and what the population says of its members, and what it is a direct subset of. |
| `ontology.relation` | The two populations each relation runs between. |
| `ontology.rule`, `ontology.rule_reference` | What each rule is about, its statement, and what it refers to. |
| `ontology.domain`, `ontology.object_domain`, `ontology.object_tag` | The knowledge domains, what is filed under each, and the tags. |
| `ontology.object_revision` | Every entry of every object, with the definition as a document. |
| `ontology.state` | The count of the changes. |

A table for each kind of object lets the database itself hold that a parent is a population and that a relation runs between populations. The tables are AbcDw's own: setting the database up creates them, so a database that was set up before they existed needs setting up once more. Setting up adds the tables that are missing and changes none that are there, so a database whose ontology tables were made before populations had singular names needs those tables dropped and set up again, which loses what they held.

## Users

| Role | Responsibility |
| --- | --- |
| System Administrator | Configure the database engine, the database connection, available source types, and access controls. |
| System Engineer | Register datasets, author transformations and ontology definitions, maintain semantic mappings, and inspect refresh failures. |
| Consumer | Explore business definitions, lineage, and freshness; access authorized warehouse data through the UI, API, SQL, or BI tools. |

These roles describe the intended product; authentication and authorization are not yet implemented in the development host.

## Running locally

Prerequisites: .NET 10 SDK, Node.js 22 or newer, and Docker.

From the repository root:

```sh
# Start the development PostgreSQL database (local port 15432), with a few tables to register
# in a schema named landed, and a second PostgreSQL server to connect to. The compose file's
# header gives that server's name and logins.
docker compose -f .dev/docker-compose.yml up -d

# Build the React front end.
cd src/AbcDw.Web
npm install
npm run build
cd ../..

# Start the host.
dotnet run --project src/AbcDw.Host
```

Open <http://localhost:5080>. On a new database, open **Administration** and set up the database, which creates the schemas and tables of AbcDw's own. Nothing else creates them: a feature that needs one that is missing says so and points there. The same page shows what the database can connect to, and installs what a kind of connection needs, such as the `postgres_fdw` and `dblink` extensions, when the database's login may.

The host needs two settings: `AbcDw:Engine` (`Postgres` or `SqlServer`) and the `AbcDw` connection string. It does not start without both. For development they are set in `src/AbcDw.Host/appsettings.Development.json`.

The development setup comes with a starter ontology that fits its data: parties, customers, products, sales orders with their lines, shipments, and returns, and the accounts, contacts, and activities of a sales team, with the rules that hold for them. It is written in `.dev/seed/ontology/starter-ontology.mjs`. Once the database is set up and the host is running, register it from the repository root:

```sh
node .dev/seed/ontology/seed.mjs
```

The script registers it through the API, as the Ontology page would, so every definition has its history. It adds what is missing and changes nothing that is there: a knowledge domain or an object the ontology has already is left as it is, also one that was changed or removed since, so it can be run again at any time.

**Development only:** the application does not yet provide sign-in and records changes as `test_user_no_auth`. Do not expose this development deployment to other machines.

For live front-end development, leave the host running and execute `npm run dev` from `src/AbcDw.Web`. The development UI runs at <http://localhost:5173> and proxies API calls to the host.

Run automated tests from the repository root:

```sh
dotnet test --solution AbcDw.slnx
```

The integration tests use Docker-hosted database instances.

The browser tests drive the application as a person does, in a real browser. Run them from `src/AbcDw.Web`:

```sh
npm run test:e2e       # runs them all
npm run test:e2e:ui    # opens Playwright's window, to run, watch, and step through them
```

A run builds the host and the front end as they are in the working tree, into `src/AbcDw.Web/e2e/.run`, starts one PostgreSQL container for itself, and removes it at the end. Every test has a database of its own, copied from one that is set up and holds nothing, and a host of its own over it on a port the machine picks, so the tests run side by side and none sees what another did. A test sets up what it starts from through the API and drives in the browser only what it is about. A test that fails leaves a screenshot and a trace under `test-results`, and `npx playwright show-report` opens the report of the last run.

They need the .NET SDK, Docker, and Microsoft Edge, which they drive as it is installed. Another installed browser is named in `ABCDW_E2E_CHANNEL`, such as `chrome`. They use neither the development database nor a host that is running. With `ABCDW_E2E_SKIP_BUILD=1` a run uses the host and the front end as they were last built for the tests.

## Repository structure

| Path | Responsibility |
| --- | --- |
| `src/AbcDw.Core` | Shared SQL abstractions, reference-data model, data-source model, transformation model, the business ontology, and mapping definitions. |
| `src/engines` | PostgreSQL and SQL Server implementations. |
| `src/AbcDw.Server` | Engine-independent HTTP API. |
| `src/AbcDw.Host` | Executable ASP.NET Core application, engine selection, API hosting, and UI serving. |
| `src/AbcDw.Web` | React and TypeScript web application, with its browser tests in `e2e`. |
| `tests` | Automated tests. |
| `.dev` | Local development infrastructure. |

## Current status and roadmap

The current implementation provides shared SQL operations across both database engines and reference-data management through the UI and API, including table and column management, row editing, change history, and guarded schema conversions. The Administration page shows the engine, where the settings of the database point and whether it can be reached, and sets the database up by creating the schemas and tables of AbcDw's own that it lacks. Data sources can be created through the UI and API, and tables and views that are already in the database registered as their datasets: each becomes a managed view with typed columns, copies no rows, and reports drift. Connections to other PostgreSQL servers can be made, tried, changed, and dropped on the same page, with the password kept by the database. A source can be made for a database on such a connection, its tables and views discovered, and each registered as a dataset whose view reads the other server through a foreign table. The page of a dataset opens on its definition: its columns as they were registered, and the constraints and indexes of the table that supplies its rows, read where that table is as they are now, with a foreign key leading to the table it refers to. Each of the three can be folded away under its heading. The rows of any dataset can be looked at on its page, a page at a time, sorted, and filtered by its columns as the rows of a reference are, as its view returns them. The page shows connections, sources, and datasets as one tree, as a database client does. Beside what is registered it shows, in grey, the databases of a connection's server that are no source yet and the tables and views of a source that are no dataset yet, and each can be registered from there. A table or view that is not registered can be looked at first: its columns, its constraints and indexes, and its rows, a page at a time, with nothing kept in the database. Several can be registered at once, each under its name in lower case with every column that can be used, and either all of them are registered or none is.

The page of a reference opens on its definition, in the three parts the definition of a dataset has, each of which folds away: its columns, which are added, changed, and dropped there, the constraints on its rows, and the indexes of its table. An index is ordered by one or more columns, each ascending or descending, and can be unique, which keeps two rows from holding the same values in those columns, with null counting as a value. AbcDw names an index itself, from the reference's ID and a number, and the page does not show the name: an index is told by what it is ordered by, also where a change is refused because of one. A column of text needs a max length of at most 450 before an index can be ordered by it, and a column of JSON or binary values cannot be part of one, so that no engine has to cut a column down to index it. A column that an index uses can be renamed, and a text one given a larger max length, and is otherwise left as it is until the index is dropped. The history of the rows of a reference is not indexed this way; adding or dropping an index is an entry in the history of its definition. The API gives the indexes with the reference, adds one at `POST /api/references/{id}/indexes`, and drops one at `DELETE /api/references/{id}/indexes/{name}`, each with `?preview=true`.

The constraints of a reference are its primary key, which it has from the start and keeps, and its foreign keys and checks, which are added and dropped there. A foreign key refers to the primary key of another reference, all of it, with one column for each column of that key, and to nothing else: not to the reference itself, to a unique index, or to a table that is not a reference's. A row must then match a row of the other reference or hold no value in those columns, and a row that others refer to cannot be removed or given another key: nothing is removed along with it. A column refers to a key column of the same kind and size, and is not given that size on the way: text of any length is refused until the column has the max length of the key column. A foreign key cannot be added while rows already refer to rows that are not there. Like an index it is named by AbcDw, from the reference's ID and a number, and the page tells it by which columns refer to which reference, also where a row, a change to a column, or dropping a reference is refused because of one. The columns on both sides can be renamed, and are otherwise left as they are until the foreign key is dropped, and a reference that another refers to cannot be dropped until then either. The history of the rows of a reference has no foreign keys, so it keeps what a row once referred to. The API gives the foreign keys with the reference, adds one at `POST /api/references/{id}/foreign-keys`, and drops one at `DELETE /api/references/{id}/foreign-keys/{name}`, each with `?preview=true`.

A reference can also have checks: conditions every row meets. A check is about one column and is picked from a form, not written in SQL, so that AbcDw writes it for each engine and can say it in words: the column compared to a value (is, is not, is less than, is at most, is more than, is at least), between two values, one of a list of values, text that is not blank, text of at least a number of characters, text that matches a pattern in which `%` stands for any text and `_` for any one character, or the column compared to another column of the same row. Text is compared character for character on both engines, so capitals and spaces at the end count, and values of true or false and UUIDs can only be equal or not. A row that holds no value in a column a check reads meets it; whether the column allows null is what says that it needs one. A check cannot be added while rows do not meet it: the refusal, and the preview before it, say how many rows and the keys of the first five. Like a foreign key it is named by AbcDw, from the reference's ID and a number, and the page tells it by what it asks, also where a row is refused because of one. A column a check reads cannot be dropped, nor change its kind or size, until the check is dropped; it can stop allowing null, and it can be renamed, and the check, dropped and added again in the same change, then reads it under its new name. The condition is kept in `reference_registry.reference_check`. A check made by other means is shown with its SQL, can be dropped, and keeps the columns it reads from being renamed. The history of the rows has no checks, so it keeps what a row once held. On the Definition tab, Add beside Constraints offers a foreign key or a check. The API gives the checks with the reference, each with its condition and its words, adds one at `POST /api/references/{id}/checks` with the condition in the body, and drops one at `DELETE /api/references/{id}/checks/{name}`, each with `?preview=true`.

A column of a reference can have a comment, up to 2,000 characters, that says what it holds. It is given when the reference is created or the column added, and changed or taken away under Edit, and the list of columns shows it under the column's name. The comment is kept in the database with the column, where other tools that read the database find it too: on PostgreSQL as the column's comment, on SQL Server as its `MS_Description` extended property. Changing it touches no row, and any column can have it changed, a key column and one that an index or a foreign key uses included. The engine reads and writes comments for any table, and a change to a column that leaves its comment out takes the comment away, as a change says everything about the column again.

A reference can also have a description, up to 2,000 characters of plain text, that says what it holds and what it is for. It is given in New reference, or later with the pencil beside it at the top of the reference's Definition tab, where the page shows it, or with Add a description where it has none. Like a column's comment it is kept in the database, as the comment of the reference's table: on PostgreSQL as the table's comment, on SQL Server as the table's `MS_Description` extended property. Text that is empty or only spaces is none, and giving a reference the description it has already changes nothing. The list of references finds a reference by the words of its description as well as by its ID, and shows the description when the pointer rests on it. The API gives the description with the reference and in the list, as `description`, takes it in the body of the request that creates a reference, and changes it, or takes it away with null, at `PUT /api/references/{id}/description`, with why as `comment` and `?preview=true`.

What is done to the definition of a reference is kept, an entry for each time, in `reference_registry.reference_change`: that it was created, that columns were added, dropped, or changed, that an index, a foreign key, or a check was added or dropped, and that it was described otherwise, with who did it, when, and why when that was said. Each entry holds the columns the reference had after it, in `reference_change_column`, with their kinds, sizes, whether they allow null, their place in the key, and their comments, and the name each had in the entry before, so a column that was renamed is not taken for one dropped and another added. It holds the description the reference had after it too, in `reference_change_description`, so the entry of a change to the description shows it before and after. So adding a column that allows null, filling it, and then making it stop allowing null is three entries that can be read one after another. An index or a foreign key is told in its entry by its columns, and a check by what it asks, never by the name AbcDw gave it. A change that leaves every column as it was is no entry. The entry is written in the same transaction as the change, and two changes made from the same state cannot both be recorded as the next: the second is refused. A reference made before entries were kept starts with one that says what its columns were then, with no time and nobody who made it, and is given it when it is next changed. The entries go when the reference is dropped. The History tab of a reference has two parts that fold away: Definition, the entries the latest first, each saying what it changed against the one before, and Rows, every change to the rows as before. The API gives the entries at `GET /api/references/{id}/definition-changes`, and takes why a change is made as `comment` in the body of a request that creates a reference or changes its description, columns, indexes, foreign keys, or checks, and as `?comment=` where an index, a foreign key, or a check is dropped. Recording needs the tables of `reference_registry`, so a database that was set up before they existed is set up again, which creates them, before a reference can be created, changed, or dropped. That holds for `reference_check` and `reference_change_description` too, which came later.

The dialogs that confirm a change to the definition of a reference, a transformation, or a validation ask why it is made, which is optional and is kept with the change in its history.

Many rows can be brought into a reference in one go, on its page and through the API. On the Rows tab, after Add row, which adds one row, Add rows opens a grid to type several rows into, or to paste the cells of a spreadsheet into from the cell they start at, and Import file takes a CSV file and shows its first rows as they were read. The filters of the rows are under those buttons. Either way the rows are checked first, which changes nothing and says how many of them would be added, changed, and left as they are, and how many rows would be removed, or what is wrong with which row of the grid or line of the file. Only rows that came through the check can be imported. The API takes the text of a file or rows of cells at `POST /api/references/{id}/rows/import`, and `?preview=true` is the check. An import adds every row given and refuses one whose key is there, or changes the rows whose key is there where their values differ, or does that and removes the rows that are not given, so that the reference holds what was given and nothing else. It is made as one unit: when anything is wrong with a row nothing is imported, and what is wrong is said for each line it is wrong on, so a file can be put right in one go. A row the reference already holds with the same values is left alone and nothing is recorded for it, so a file can be brought in again after a few of its lines were changed, and the history then shows those lines only. The delimiter of a file is found from its first line or said, and so can the quote be and whether the first line names the columns. One import takes up to 100,000 rows.

A value is written in one way wherever it is typed, in a file, in a row, or in a filter: a date as `2026-03-31`, a date and time as `2026-03-31T13:45:00`, a number with a point before its decimals. Anything else is refused with the reason, so a day and a month are never taken for each other and a comma is never read as a decimal point.

Transformations can be registered, changed, and removed through the UI and the API, on both engines: a definition is checked against what the database says its SQL returns and reads, its five objects are generated, and a registered transformation can be compared with the database. What the transformations read is held as a graph, which gives the order to refresh them in and what a change would reach. Transformations can be refreshed one at a time, with what they read, or all together, also by emptying each table first: the rows of each are published in one transaction, one that fails leaves its table and the record of what it holds as they were and is skipped by the ones that read it, only one run runs at a time, and each run is kept with what it did.

Validations of a transformation are implemented in the core, on both engines, in the API, and in the UI: checks that a person writes in SQL on the rows of a transformation, each kept as a view that returns what fails it, as an error or a warning. A validation of rows returns the rows that fail, and an aggregate one what is wrong with the rows taken together. Every transformation starts with one, Has rows. A refresh checks them once it has published the rows and records how they went, and nothing they find stops it. On the Data Transformation page they are a tab of their transformation, where they are added, changed, removed, and checked, and where the rows that fail one are read.

The business ontology is implemented in the core, on both engines: populations, relations, and rules are registered, changed, and removed, filed under knowledge domains and tagged, with every revision of each kept, and what they say of each other is read as a graph that tells what a population is a subset of, what stands in the way of removing an object, and what a change reaches. Objects are found by words in what was written of them, and the API has all of it under `/api/ontology`. On the Ontology page the objects are defined, changed, and removed in forms that show what a change would do before it is made, read with what the others say of them and with their history, searched, filed under knowledge domains, and drawn as a graph, all of it or the part around one object. Nothing ties the ontology to the data of the warehouse yet: mappings are the next piece.

Every view of the web application has an address of its own, and the browser's tab says what the address opens: what is open, then the feature it belongs to, then the application, such as `sales · Rows · Data Transformation · AbcDw`. So tabs, the browser's history, and bookmarks tell the views apart.

The following is the current architectural direction, not a completed-feature checklist or a release schedule:

1. **Administration:** engine selection, database configuration, and visibility into available source connector capabilities.
2. **Data sources:** direct registration, managed source views, typed dataset contracts, and source schema drift reporting.
3. **Federation:** PostgreSQL connectivity (implemented) followed by SQL Server connectivity, including packaging required optional extensions.
4. **Transformation lifecycle:** transformation management, dependency-aware execution, failure isolation, and freshness reporting.
5. **Semantic access:** ontology and mapping workflows that resolve business concepts to published warehouse data.
6. **Physical ingestion:** file support followed by additional connectors as use cases require them.

These are workstreams rather than strict sequential dependencies. The first end-to-end milestone remains making sales-order data available, refreshing downstream warehouse data, and browsing the mapped Sales Order population on both engines. The exact connector scope and release sequencing remain subject to engineering review.

## License

Apache License 2.0. See [LICENSE](LICENSE).
