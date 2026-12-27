# AbcDw reporting • Engineering handoff

**Decision record and first milestone R1**  
Baseline [Memeticode/abc-dw at b7b9b27](https://github.com/Memeticode/abc-dw/tree/b7b9b27) · Semantic engine through D4

**Goal** — Give someone who knows their business a way to describe an interactive report, inspect the result, and keep refining it. The saved report should remain understandable and editable whether a person or the existing agent authored it.

**First review** — Add `AbcDw.Core/Reporting` and prove that a single document can describe a total and a nested table over the existing calls model. Read, validate and write it without a database or browser. Persistence follows in a separate review.

## 1. What we decided and why

### A report is a first-class definition in Core

Put the subsystem in `src/AbcDw.Core/Reporting/`, namespace `AbcDw.Reporting`. Keep the existing solution and project boundaries. A report has identity, semantic dependencies and a history of authored changes, just like other durable definitions. Keeping it near the semantic model lets validation use the existing contracts directly. A separate assembly could also support persistence. We have no current need to distribute one independently.

| Owner | Responsibilities |
| --- | --- |
| Core / Semantic | Define entities, populations, measures and query semantics. Describe, bind, plan and execute queries. |
| Core / Reporting | Define the composition, name the semantic queries, map their outputs to elements and validate that the pieces fit. Later own the registry and the rules for inputs and interactions. |
| Server | Later authorize operations, construct trusted query context, expose report operations and connect the existing agent. |
| Web | Later render responsive elements, handle user input, maintain per-instance state and provide preview and editing. |

Dependencies run from Reporting to Semantic. A semantic query must continue to work without a report. Core must remain independent of HTTP, rendering libraries, browser APIs and provider-specific model tools.

### Let users compose elements while the renderer handles screen size

Authors choose content, order, grouping and relationships. A report is a tree with one root. Containers own ordered children. A data element identifies which part of a semantic result fills each of its roles. For example, a chart might bind a category and a value, while a table binds different columns at each level. Give each element a stable ID so moving it or changing a caption preserves references.

Use responsive flow. The same definition should work on a phone, a wide screen and inside a narrower parent report. Leave wrapping, breakpoints and column sizing to the renderer. Exclude canvas coordinates, arbitrary HTML, CSS and executable scripts. Start with a few well-defined element kinds. Later, custom elements can declare typed inputs, outputs, events and child slots. Avoid committing to a plugin system before there is a second implementation to compare.

### Keep the semantic question separate from its presentation

A report owns named semantic queries. Elements refer to a query and bind to node and output IDs within it. Several elements may reuse one query without copying it. The layout tree and query tree can differ. A single table can present three query nodes, while two sibling elements can use unrelated queries.

Every entity has a universal population. Start from all calls, then use the named hot-leads population for the numerator. Starting the whole report from hot leads would also narrow the denominator. Let Core compute grouping, population membership, ratios and scoped totals. No new cube is required for each audience or filter combination.

A percentage is a number with presentation metadata. The distinction between hot rate, share of parent and share of total belongs in the semantic calculation. A parent denominator uses its parent scope. A total lifts row constraints while retaining applicable filters, populations and trusted restrictions. Never compute a denominator by summing the visible page. Preserve nulls, including undefined ratios, so a renderer can distinguish an absent value from zero.

### Keep the saved definition separate from a running report

| Concept | Examples | Lifetime |
| --- | --- | --- |
| ReportDefinition | Title, queries, layout, bindings, later input declarations and defaults | Durable, versioned as one document |
| ReportState | Current date selection, active tab, expanded row paths, page offsets | One running instance, initially transient |
| ReportResult | Returned pages, diagnostics, loading and failure information | Transient, refreshed as needed |

Only the first belongs in R1. Use the existing `QueryPage` when execution arrives. There is no reason to introduce a second row format now. Preserve the difference between a successful empty page and a failed read. Use the full ancestor identities for expansion, never the displayed label or row number.

### Make reports reusable

A report should eventually run alone or appear inside another report. A tabbed overview can switch between saved reports without copying their definitions. An embedded report should accept explicitly mapped inputs and keep its own state. Two instances of the same report can have different filters and expanded rows. When references arrive, resolve them by report ID, validate missing references and cycles, and authorize each read independently. Decide revision pinning then.

### Use the existing agent as a design partner

The user might ask “Show total calls and the hot-lead rate by country. Let me expand a country to states and a state to the individual calls.” The agent should inspect available definitions, propose a report, validate it, preview it with the user's permissions and revise the same document after feedback. A human editor should be able to continue from that document. Once saved, ordinary report viewing must work without a model call.

The model participates in authoring. It has no special privileges and is never the authority for calculations. Keep SQL, physical mappings, credentials, trusted restrictions and generated code out of report documents. The server must construct restrictions independently of user filters. An agent proposal goes through the same validation and save rules as a human edit.

## 2. The example that should guide the design

Use the [calls model](https://github.com/Memeticode/abc-dw/blob/b7b9b27/tests/AbcDw.Core.Tests/Semantic/CallFixture.cs) and the existing [country query](https://github.com/Memeticode/abc-dw/blob/b7b9b27/tests/AbcDw.Core.Tests/Semantic/Query/Fixtures/calls-by-country.query.json). The companion `call-performance.report.json` is a proposed R1 fixture. It embeds that query unchanged and adds an ungrouped count. The expected values below come from the [engine contract scenarios](https://github.com/Memeticode/abc-dw/blob/b7b9b27/tests/engines/AbcDw.Engine.ContractTests/Semantic/SemanticQueryContractTests.cs). R1 validates their shape only.

| Element or level | Expected presentation | What this proves |
| --- | --- | --- |
| Total calls | 10 | A single metric uses an ungrouped aggregate. |
| United States | 5 calls, 3 hot, 60% hot rate | A group shows several measures together. |
| Massachusetts under US | 3 calls, 1 hot, 33.33% hot rate, 60% of US calls | Two percentages can have different denominators on one row. |
| New Hampshire under US | 2 calls, 2 hot, 100% hot rate, 40% of US calls | Paging to this state alone must still give 40%. |
| Calls under US / MA | Call ID, person and status for each of three calls | A leaf can switch to entity-level columns. |

Future design checks include a bar chart of hot leads by state, a shared date filter on `call.placed-on`, selecting a bar to narrow the table, and tabs containing other reports. Specify how a state selection identifies the country as well when labels repeat. Keep these as design checks until the relevant contracts are implemented.

## 3. Milestone R1 — Define, read and validate one report

**Scope boundary** — The product decisions above are settled direction. The following names, JSON conventions and three initial element kinds are proposed implementation defaults for this review. Keep the work small enough to review the entire public contract together.

### Step 1 · Establish the model

Add source under `src/AbcDw.Core/Reporting/` and tests under `tests/AbcDw.Core.Tests/Reporting/`. Use existing project conventions, nullable annotations, init-only properties and ordered read-only collections. No new project, package, solution entry or database setup work. Split files by responsibility as they grow.

| Proposed type | Required content and invariants |
| --- | --- |
| ReportDefinition | Schema version 1, stable report ID, required title, ordered named queries and one root element. |
| ReportQuery | Unique local ID and a Core `SemanticQuery` object. Embed its document as JSON, never as an escaped string or file path. |
| ReportElement | Stable ID unique across the whole report and a concrete kind. Use typed variants so each kind owns only its supported properties. |
| FlowElement | Ordered, nonempty children. Permit nesting. Default to vertical document order. No title or direction property. |
| MetricElement | Required title, query ID, root node ID, numeric output ID and optional format. Require `QueryRows.One`. |
| TableElement | Required title, query ID and a nonempty ordered list of levels. A single level is a flat table. |
| TableLevel | Node ID and nonempty ordered columns. First level targets the root. Each next level targets a direct child of the previous one. |
| TableColumn | Output ID, required display label and optional format. Require distinct output IDs within a level. |

Use exact, case-sensitive matching for references. Report, query and element IDs follow the semantic layer's identifier rule, reusing `DefinitionRules.CheckId`: 1 to 100 characters, starting with a lower-case ASCII letter or an underscore, followed by lower-case ASCII letters, digits, underscores and hyphens. As for semantic IDs, `true` and `false` are refused. Keep the three namespaces independent. An element and a query may share an ID. Preserve the semantic engine's own identifier rules inside queries.

Report, metric and table titles and column labels are required and nonblank. They follow the semantic layer's name rule, reusing `DefinitionRules.CheckName`: at most 200 characters on a single line. Longer explanatory content should eventually have its own representation through descriptions, annotations or text elements. Labels can change freely. Allow the same output ID in different nodes. For R1 each table follows one path and may end before its query tree does. Reject skipped levels, reversed paths and a metric aimed at a child with no ancestor context.

Allow omitted format for the default display of a scalar. Support `integer` for Integer and `percent` for Number or Integer. Percent means display 0.6 as 60% without changing the stored result. Reject incompatible formats, entity-valued outputs and collection-valued columns in this first set of elements. Nullable scalar columns are valid. Choose a table or a metric as a root if no container is necessary.

### Step 2 · Define the document contract

Follow [SemanticQueryDocument](https://github.com/Memeticode/abc-dw/blob/b7b9b27/src/AbcDw.Core/Semantic/Query/SemanticQueryDocument.cs). A suggested public surface is shown below. Names can follow nearby conventions.

```csharp
// ReportDocument
public static ReportDefinition? Read(string text, out IReadOnlyList<ReportError> errors);
public static string Write(ReportDefinition report);

// ReportDefinition
public ReportDescription Describe(SemanticModel model);
```

- Use camelCase property names, an integer `schemaVersion` and explicit `kind` values of `flow`, `metric` and `table`. Use the companion fixture as the complete example.
- Delegate nested query parsing and writing to `SemanticQueryDocument.ReadQuery` and `Write`. Do not maintain a parallel query grammar. A report cannot supply `QueryContext`.
- Reject malformed JSON, missing required values, invalid types, duplicate properties, unknown properties, unsupported versions, unknown kinds and properties belonging to a different kind. Never silently erase an unknown field during an edit.
- Write deterministically in a fixed property order. Preserve author ordering for arrays. Omit absent optional properties. Canonical output must stabilize after one read/write cycle. Indentation of the proposed fixture is illustrative.
- Keep document schema version, later registry revision and execution page version separate. They answer different questions about compatibility, edit history and read freshness.

### Step 3 · Describe and validate without executing

Reading checks document shape. Description checks the meaning of a well-formed definition against a supplied `SemanticModel`. Apply the same structural invariants to programmatically constructed objects. Return useful errors for invalid author input.

1. Index queries and elements, report duplicate IDs, and check required values and collection sizes.
2. Describe each declared query once with `SemanticQuery.Describe(model)`. Retain its [QueryDescription](https://github.com/Memeticode/abc-dw/blob/b7b9b27/src/AbcDw.Core/Semantic/Query/QueryDescription.cs). Check unused declarations too. Preserve Core error codes and prefix their paths with the report query location.
3. Resolve each binding in its own query tree. Check node ancestry, row cardinality, selected columns and formats. Use `QueryNodeDescription.Columns` for visible bindings. An identity component alone does not make an output available.
4. Return validity, errors and the query descriptions needed to inspect a valid report. Do not persist descriptions. A successful description makes no promise about physical mappings, permissions or engine support.
5. Collect independent errors in stable order. Skip dependent checks where the target could not be resolved. Each error needs a stable code, a precise path, a useful message and the element ID when available.

For example, if the author selects `hot-rate` on individual calls, return `UnknownOutput` at `$.root.children[1].levels[2].columns[2].output` for `breakdown` and identify the `calls` node. A human or agent should be able to repair the specific binding without guessing which level failed.

### Step 4 · Prove the contract

Add the companion fixture under the Reporting test tree. Use `CallFixture.CallModel()` from the same test assembly. Compare the embedded geography query with the existing Core fixture through the canonical query writer so schema drift is visible. Do not change the semantic fixture to accommodate Reporting.

| Test group | Required assertions |
| --- | --- |
| Happy path | Read the full report, describe both queries, resolve the count and all three table levels, and preserve captions, order and formats. |
| Independence | Bind two elements to the same query, change a caption, reorder children and verify the bindings still resolve. Accept nested flow and a standalone metric. |
| Round trip | Read → write → read → write yields identical canonical text. The query remains an object. No execution state, result data or context appears. |
| Strict input | Reject malformed text, unsupported versions, duplicate JSON keys, unknown kinds, foreign properties and a nested malformed query. |
| Reference failures | Reject duplicate element or query IDs, missing queries, wrong nodes, missing outputs, empty levels and skipped ancestors. |
| Shape failures | Reject grouped metrics, text formatted as a percentage and collection-valued bindings. Accept nullable detail text. |
| Model changes | Remove or rename a referenced semantic attribute in a test model. The existing report still parses and description identifies the broken dependency. |
| Diagnostics | Two independent mistakes yield two actionable paths. A missing query does not generate one error per column. |

Run from the repository root using the existing .NET 10 toolchain.

```bash
dotnet build src/AbcDw.Core/AbcDw.Core.csproj
dotnet test tests/AbcDw.Core.Tests/AbcDw.Core.Tests.csproj
```

**Review gate** — Submit the model, document reader/writer, description and errors, fixture, tests and a short contract note in one review. Include test results and one invalid-document diagnostic. A reviewer should be able to trace every displayed field to a semantic output and confirm that editing presentation leaves the semantic question intact. No running database, model provider or web application should be needed.

**Leave out of R1** — Registry tables, migrations, endpoints, agent tools, query execution, runtime state, charts, shared controls, events, report references, tabs, visual editing and rendering. Do not add placeholder types for deferred features.

## 4. What follows R1

The next review should make the definition durable. Follow [SemanticRegistry](https://github.com/Memeticode/abc-dw/blob/b7b9b27/src/AbcDw.Core/Semantic/Registry/SemanticRegistry.cs) and [SemanticController](https://github.com/Memeticode/abc-dw/blob/b7b9b27/src/AbcDw.Core/Semantic/Registry/SemanticController.cs). Store the canonical document as a whole. Track current state and revision history, including who changed it, when and why. Avoid revisions for unchanged content. Keep removal history. Integrate with database setup and test both engines.

Before implementing storage, settle the physical table names, concurrent edit handling, and how semantic edits affect dependent reports. In particular, decide whether a breaking semantic change must be refused or may leave a report visibly invalid. Coordinate checks across registries so a concurrent save cannot bypass the chosen rule. These choices remain open.

After persistence, demonstrate a real preview using the same calls report. Fetch child pages on expansion. Preserve full row identities, keep restrictions server-owned, and handle stale paths by refreshing the relevant ancestor. Measure repeated catalog reads and key checks before optimizing. A page version does not freeze a whole dashboard in time. Use that working preview to guide the next authoring and interaction contracts.

