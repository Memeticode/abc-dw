# AbcDw S6 · Query-local semantic extensions

**Engineering handoff** · 1 January 2027 · [S5 baseline `4607226`](https://github.com/Memeticode/abc-dw/commit/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a)

**Start with S6A.** Let a semantic query define two fields that both lead to a customer's orders. Read the same saved Orders attribute through each field. Prove in Core that a filter on one field leaves the other free to read a different period. Then execute that query on both engines and connect it to a report.

The first user-visible outcome is a year-over-year sales report. A reader chooses a product and a date range once. They can compare revenue, see customers who contributed in either period and open the orders and lines behind each figure. An engineer can change the shared revenue definition once and see both periods update.

| Review | Deliverable | Evidence for review |
| --- | --- | --- |
| S6A · Core | Query-local declarations, description, resolution and binding | One query, two independently filtered paths, one shared attribute, no database needed |
| S6B · Execution | Consistent totals, rows, sorting and drill-downs on PostgreSQL and SQL Server | Expected results for both engines, comparable SQL and plan examples |
| S6C · Reports | One period control feeding both paths, through preview, save, API, browser and agent | Working example and report compatibility tests |

Use [customer-sales-yoy.v4.report.json](customer-sales-yoy.v4.report.json) as the **proposed** report contract and [AbcDw-S6-Comparison-Cases.json](AbcDw-S6-Comparison-Cases.json) as test data. The S5 reader cannot open the proposed format. The case file is test notation only. Its 15 expected results were independently checked with SQLite. Native engine results and the six rejected requests are implementation gates.

## 1. The calculation to preserve

In the [existing sales model](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/tests/AbcDw.Core.Tests/Semantic/PathFilterFixture.cs#L78), an order's revenue comes from its lines. The Orders population defines how to add up the revenue of the orders at hand.

| Owner | Existing field | Existing expression |
| --- | --- | --- |
| Order | `revenue` | `lines.sum(amount)` |
| Orders | `total-revenue` | `members().sum(revenue)` |
| Customer | `revenue` | `orders.total-revenue` |

**An attribute uses the members of the collection through which it is read.** For `prior-orders.total-revenue`, `members()` means this customer's eligible prior orders. The same attribute read through `current-orders` sees this customer's eligible current orders. Keep both references to the saved attribute. Copying its formula into a report would let the definitions diverge.

The query introduces two names on Customer. Both start from `orders`. A name gives the report a place to apply its own filter. It creates no new population, mapping, stored field or physical view.

| Query-local field on Customer | Expression |
| --- | --- |
| `current-orders` | `orders` |
| `prior-orders` | `orders` |
| `current-count` | `current-orders.count()` |
| `prior-count` | `prior-orders.count()` |
| `current-revenue` | `current-orders.total-revenue` |
| `prior-revenue` | `prior-orders.total-revenue` |
| `revenue-change` | `subtract(current-revenue, prior-revenue)` |
| `revenue-growth` | `divide(revenue-change, prior-revenue)` |

### Where the filters go

| Reader input | Binding path | Effective condition for December 2026 and Widget |
| --- | --- | --- |
| Product | `orders.lines.product` | Product key `W`, inherited by both collections |
| Order date | `current-orders.placed-on` | 1–31 December 2026 inclusive |
| Same order date | `prior-orders.placed-on` | 1–31 December 2025 inclusive |

Keep `orders` free of the report's date condition. A date on `orders` would propagate to both collections under S5. Adding a second date on the prior branch would then intersect two disjoint periods. Preserve all independently authored source filters and trusted restrictions. An order must satisfy its branch date and contain a matching line when Product is set.

Set `requireMatch` to `false` on the three bindings in this report. Require participation explicitly in the root node's existing `filter`.

```text
or(greater-than(current-count, 0), greater-than(prior-count, 0))
```

Two required date branches would demand a purchase in **both** periods. Two optional branches by themselves would keep even a customer who bought in neither. The explicit predicate selects either period by order existence. It works for zero and null amounts. Keep the ordinary S5 rules available to other authors.

### The first acceptance example

Use the case named `widget`. A dash below means a null value. Amounts are in whole monetary units. The API returns growth as a ratio.

| Customer | Current orders | Prior orders | Current revenue | Prior revenue | Change | YoY |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Alice | 2 | 2 | 100 | 80 | +20 | +25.00% |
| Bob | 1 | 0 | 150 | — | — | — |
| Charlie | 0 | 1 | — | 200 | — | — |
| **All three** | **3** | **3** | **250** | **280** | **−30** | **−10.71%** |

Alice grew, yet overall sales fell. Bob's current sales and Charlie's prior sales both matter. Compute the two totals first, then subtract and divide. Summing the visible customer differences would incorrectly give +20.

| Query-local attribute on Customers | Expression |
| --- | --- |
| `total-current` | `members().sum(current-revenue)` |
| `total-prior` | `members().sum(prior-revenue)` |
| `total-change` | `subtract(total-current, total-prior)` |
| `total-growth` | `divide(total-change, total-prior)` |

These sums take the customer values once per customer. They work because revenue is additive across customers. For a rate, aggregate its underlying quantities at the requested level and recompute the rate. The persisted `customers.total-revenue` continues to mean what its definition says. A reference to `orders` inside an existing formula always denotes that source.

### Defaults proposed for this milestone

- Include customers with matching orders in either period in this example. The author controls participation through the query.
- Preserve S5 arithmetic. An empty count is zero. Empty and all-null sums are null. A missing operand makes change and growth null. An actual prior zero permits an absolute change and yields null growth. A current zero against a positive prior value yields −100%. Never silently fill unknown revenue with zero.
- A query using a shifted binding needs a selected period. With no period, prompt for one and leave unrelated queries usable. This avoids comparing two identical all-time collections.
- Use version 4 for reports that opt into these features. The new declarations are optional in standalone semantic queries. Preserve earlier reports in their original versions.

## 2. S6A · Describe and bind the local fields

### Proposed document contract

Add an optional `locals` object beside `root` on [SemanticQuery](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Semantic/Query/SemanticQuery.cs#L27). Its owner is the population named by `root.source`. Here is the smallest useful query. It should also work directly with an ordinary S5 `QueryContext`.

```json
{
  "locals": {
    "entityPopulationFields": [
      { "id": "current-orders", "target": "orders", "expression": "orders" },
      { "id": "prior-orders", "target": "orders", "expression": "orders" }
    ],
    "entityAttributeFields": [
      { "id": "current-revenue", "kind": "number", "expression": "current-orders.total-revenue" },
      { "id": "prior-revenue", "kind": "number", "expression": "prior-orders.total-revenue" }
    ]
  },
  "root": {
    "id": "customers",
    "kind": "members",
    "source": { "population": "customers" },
    "fields": [
      { "id": "id", "path": "id" },
      { "id": "now", "path": "current-revenue" },
      { "id": "then", "path": "prior-revenue" }
    ]
  }
}
```

In the first test, supply only this external condition.

```json
{
  "pathFilters": [
    {
      "id": "only-current",
      "through": ["current-orders"],
      "condition": "equals(status, \"open\")",
      "requireMatch": false
    }
  ]
}
```

In S6A, inspect the two logical inputs in the plan. In S6B, execute this test against the companion data without product or date filters. Alice's `now` must be 180 and `then` must be 865. Remove the condition and both must be 865. Reverse the output order and retain the values. This test isolates alias resolution from report parameters, date arithmetic and customer participation.

### Declarations and scope

| Collection in `locals` | Required properties | Meaning |
| --- | --- | --- |
| `entityPopulationFields` | `id`, `target`, `expression` | A calculated collection per root entity. Its result must lead to the stated plural population. |
| `entityAttributeFields` | `id`, `kind`, `expression` | A scalar per root entity. Use the existing scalar kinds and compatibility rules. |
| `populationAttributeFields` | `id`, `kind`, `expression` | An attribute over the members at hand. Keep `members()` explicit and allow other attributes by name. |

1. Each collection is optional and defaults to empty. Omit empty lists and an empty `locals` on write. Accept existing expression text and tree forms. Follow [the query reader and writer](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Semantic/Query/SemanticQueryDocument.cs#L217) for strict properties, duplicates, required properties, types and canonical output. Keep old query documents unchanged.
2. Resolve the saved root population first. Collect all local declarations before resolving expressions. Resolve forward references and local-to-local dependencies using the existing [expression checks](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Semantic/Model/SemanticModel.cs#L890). Reject self-reference and indirect cycles with the dependency chain. Check unused declarations too.
3. Use semantic ID rules. Give local declarations unique IDs across their three lists. Reject shadowing of any saved field on the owner, including relations, collections, segments, subsets and attributes. Output IDs remain a separate namespace. An output label or alias is never an expression variable.
4. Make a query-scoped, read-only view of the model. An effective root population with the additional calculated fields and unchanged references to the other populations is a reasonable first implementation. Resolve local names against their owner throughout this query, including `parentMembers` nodes. Inside an Orders expression, names belong to Orders. Keep the saved model and its mappings untouched. Two queries in one report may reuse the same names with different formulas.
5. Keep saved definitions valid against the saved model alone. A query cannot repair a broken stored formula or change its meaning. Only the query document, including when embedded in a saved report, retains these declarations. Exclude locals from the model registry, mappings, options queries, Entities tab and other requests.
6. Preserve the existing expression and traversal limits. Reject a local relation, key, mapped column, raw SQL, implicit aggregate receiver, wrong target or unsupported expression shape. A collection can serve as a path or a `through` step. A scalar column must resolve to one value.

### Share one resolution path

Use the same effective definitions for [description](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Semantic/Query/QueryDescriber.cs#L39), [binding](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Semantic/Binding/QueryBinder.cs#L33), report path checks and execution. Keep a reference to the base model for authorization and catalog checks. Avoid appending the locals twice when the binder calls `Describe`.

- Preserve the derivation chain through [SemanticModel.ChainOf](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Semantic/Model/SemanticModel.cs#L705) and [QueryPaths.Through](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Semantic/Query/QueryPaths.cs#L63). The two `orders` expressions have different field identities. A third field `current-open = current-orders.open-orders` inherits the current date and the product selection. The saved `open-orders` field sees the product selection alone.
- Identify each requested field before reducing it to its base relation in [QueryBinder](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Semantic/Binding/QueryBinder.cs#L821). Reuse a physical read only when its owner, source and effective conditions permit it. In particular, sharing by target population or expression text alone would collapse these branches. Retain existing sharing for equivalent reads.
- Keep [trusted restrictions](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Semantic/Binding/QueryBinder.cs#L2004) on the saved model with the original data scope. Refuse a restriction that references a local. A reader filter can use the selected results. Keep the existing separation between restrictions and reader paths throughout binding.
- Return typed outputs and correct nullability. Report malformed documents at read time and semantic problems in `Describe`, including for constructed objects. Give a stable diagnostic, exact property path such as `$.locals.entityAttributeFields[1].expression`, field ID, expression span when available and the enclosing query path in a report. A failed local must never fall back to a similarly named column.

**Review gate.** Show the small query and context above, its typed description and the plan with two independently scoped values. Include tests for a forward reference, a cycle, a shadowed saved field, an unknown reference, an incompatible kind, a wrong collection target and an invalid unused local. Run two different queries with the same local IDs concurrently. Assert that a third query without locals cannot resolve either alias and that the original definitions serialize identically before and after.

## 3. S6B · Execute the same query on both engines

Use the `query` inside the example before building the new report reader. For this review, supply the effective dates directly as typed conditions in the ordinary S5 context. Reuse [the S5 test model](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/tests/AbcDw.Core.Tests/Semantic/PathFilterFixture.cs#L141) and [the existing engine mappings](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/tests/engines/AbcDw.Engine.ContractTests/Semantic/SalesContractBase.cs#L121) with the companion rows. Keep the S5 cases and definitions intact.

### One customer, two contributions

1. Begin with eligible customers. Apply trusted restrictions independently of the reader's product and dates. Preserve the consumer role, source eligibility, key proofs and transaction rules.
2. Apply the product to the lines of each selected order. Compute each order's revenue over those lines. Apply the correct date to each branch. Keep an order with no lines when Product is clear, as S5 does.
3. Aggregate each branch at its owner's key before combining branch results. A conditional aggregate or separate grouped reads can both work. A raw join of Alice's two current orders to her two prior orders would produce four combinations and duplicate amounts. Check the plan and generated SQL for this case.
4. Evaluate the root participation predicate, then compute grouping, ranks, totals, ordering and pages under the existing rules. Resolve `total` and `parent` against their intended row scopes while keeping the applicable date and product conditions. Use [the existing compiler](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Semantic/Execution/QueryCompiler.cs#L800) and parameterized SQL. Keep one data statement per requested page and no per-customer reads.
5. In the example the `summary` node is an unsegmented Customers aggregate. Its `parentMembers` child lists those same customers. Each customer has independent `related` children through `current-orders` and `prior-orders`. Each order leads to `lines`. Recheck the parent and the selected branch on every expansion, even if the caller supplies a valid order ID from the other branch.
6. Include the canonical local declarations and their saved dependencies in the [plan dependencies](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Semantic/Binding/QueryBinder.cs#L141) used by [VersionOf](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Semantic/Execution/SemanticController.Queries.cs#L393). Include the effective typed path filters as today. Changes to expressions, sources, relevant mappings, dates, products, participation or routes must invalidate old expansion requests. Keep literal values out of plan and SQL text. Maintain deterministic output under reordered declarations.

### Proof that the formula is shared

Run `widget` first. Change only the **saved** `orders.total-revenue` expression to `members().sum(header-amount)` in an isolated copy of the fixture. Rerun the identical report and input as `source-changed`. Restore the original definition after the test.

| Measurement | Original attribute | Replacement attribute |
| --- | ---: | ---: |
| Alice, current | 100 | 125 |
| Alice, prior | 80 | 115 |
| All customers, current | 250 | 325 |
| All customers, prior | 280 | 315 |
| Total change | −30 | +10 |
| Total growth | −10.71% | +3.17% |

The saved per-order `revenue` still sums lines. Order 101 still shows 60 of Widget revenue even though its header contributes 85 to the changed attribute. An open expansion from before the change must return `StaleRequest`. This test catches a copied formula even when its original results looked correct.

### Execution checks

- Run all 15 result cases on both engines. Compare exact identities, totals and order rows under each customer. Check the line pages one row at a time, including the second Widget line of order 101. Treat `null` and zero distinctly. Compare raw growth within the tolerance in the file.
- Try opening order 103 under Alice's current branch in `widget`. Expect `PathNotFound`. Try changing a local expression and reusing an old version. Expect `StaleRequest`. Test a denied source and a hidden filter dependency.
- Confirm the `trusted-root` case excludes Alice based on all-time revenue of 865 even though her selected current revenue is 100. An ordinary query predicate on `current-revenue` sees 100. Exercise a restriction referencing a local and require a diagnostic.
- Reverse output order, sort by a local result with a stable key tie-breaker and page through the customers. Add a derived `current-open` field and verify branch inheritance. Cover a sibling query with identical local names and different date paths. No plan or context state can leak between them.

**Review gate.** Follow [PathFilterContractTests](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/tests/engines/AbcDw.Engine.ContractTests/Semantic/PathFilterContractTests.cs#L38) and [its edge cases](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/tests/engines/AbcDw.Engine.ContractTests/Semantic/PathFilterEdgeContractTests.cs#L264). Submit actual results for both providers, a readable plan and representative SQL for summary, customer and expanded line pages. Measure one period and two periods on the same indexed data. Record data sizes, returned rows, statement count, median data-statement time and full-page time separately. A root predicate on related counts can disable [the existing page-first optimization](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/README.md#L1246).

## 4. S6C · Bind one report period twice

Add version 4 to [ReportDefinition](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Reporting/ReportDefinition.cs#L39) and [ReportDocument](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Reporting/ReportDocument.cs#L196). Keep the v3 parameter model and add one optional transform on a `dateRange` binding. Validate a saved definition and a constructed object the same way. Reject the new properties in versions 1–3. Continue to open, execute and round-trip every earlier valid report without a migration or automatic version change.

```json
{
  "id": "period",
  "kind": "dateRange",
  "label": "Order date",
  "bindings": [
    { "query": "sales", "path": "current-orders.placed-on", "requireMatch": false },
    {
      "query": "sales",
      "path": "prior-orders.placed-on",
      "requireMatch": false,
      "transform": { "function": "add-years", "value": -1 }
    }
  ]
}
```

The browser or agent supplies only the declared selections.

```json
{
  "values": {
    "period": { "from": "2026-12-01", "through": "2026-12-31" },
    "product": ["W"]
  }
}
```

### Binding rules

- Resolve every binding through the effective model of **its named query** in [ReportDescriber.Paths](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Reporting/ReportDescriber.cs#L208). Looking up the saved Customer alone would reject both aliases. Validate even when the control is clear. Preserve S5's one binding per parameter, query and path. Different transforms do not make duplicate paths legal.
- In [ReportDefinition.ContextOf](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Reporting/ReportDefinition.cs#L181), validate the input once. Derive each binding's own immutable range from the original. Without a transform, use the original dates. With `add-years`, call `DateOnly.AddYears(value)` on each endpoint independently. Apply inclusive bounds after shifting. For 29 February 2024, the prior date is 28 February 2023. Overlapping periods may both include the same order once. Do not chain shifts or mutate the reader's range.
- Accept only the exact `add-years` shape with a signed 32-bit integer year offset. Reject unknown functions, wrong types, extra properties and transforms on selections. A transform is authored in the report. A reader cannot submit a transform, an arbitrary prior range, a path or a restriction through `values`.
- Generate distinct stable condition IDs for each binding. For v4 use the declared parameter and binding indices, for example `report-p2-b1` and `report-p2-b2` using one-based positions in the full definition. Check collisions against the supplied context. Never overwrite an existing condition. Cover `product` with two paths and a separate `product-2` parameter, which collide under [the v3 naming convention](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Reporting/ReportParameter.cs#L57).
- Preserve the trusted context in full. Compose effective filters in Core once for all clients. Retain the existing handling of malformed input and unknown parameters. Validate affected bindings before deciding that an omitted period prevents execution.

| Situation | Required behavior for the affected query |
| --- | --- |
| Broken alias or binding, even if cleared | Return `ParameterNotBound` with the binding path. Unaffected queries still work. |
| Missing period with a transformed binding | Permit describe and save. Prompt for dates in the UI. A direct page request returns HTTP 400 with `PeriodRequired` in the value errors. |
| Reversed input or shifted date outside the calendar | Return HTTP 400 with `ReversedRange` or `DateShiftOutOfRange`. Never issue an unfiltered read. |
| Unshifted optional period or product cleared | Remove only its own conditions as in S5. |
| No eligible orders in either period | One summary row with zero customers and null sums, no customer rows. |

### Render and verify

Reuse the existing metric, flow and table elements. Four metrics share the summary. Each of the two tables follows one valid level path, starting from that same summary. One opens current orders and one opens prior orders. Both show the comparison at customer level. This fits [the current table contract](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Core/Reporting/ReportDescriber.cs#L733) and avoids introducing a branching table editor.

Update [browser contracts](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Web/src/api/reports.ts#L55), the JSON editor and [agent descriptions and schemas](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/src/AbcDw.Server/Reports/ReportAgentTools.cs#L131) so a user or agent can author, preview, save and reopen the example. Keep selected values out of the definition. The browser formats the returned ratio as a percentage and shows a dash for null. It never computes financial results or merges result pages. On changes, discard affected pages, expansions and late responses. Clearing the period must immediately remove the obsolete comparison and present the date prompt.

**Review gate.** Run the example through the [engine report contracts](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/tests/engines/AbcDw.Engine.ContractTests/Reporting/ReportSelectionContractTests.cs), [preview, saved and agent page reads](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/tests/AbcDw.Server.Tests/Reports/ReportSelectionApiTests.cs) and [browser tests](https://github.com/Memeticode/abc-dw/blob/460722617a7d7cd2a7ad4b3ba46e6a85ef60dc7a/tests/AbcDw.Web.Tests/reports/report-selection.spec.ts). Exercise the 15 result cases wherever the caller supports their setup, plus the six invalid requests. Run `trusted-root` in Core and both engines while the host supplies no per-user restriction. Keep restrictions out of client payloads. Test invalid transforms, obsolete field references, report revision conflicts and unchanged versions 1–3.

## 5. Completion and scope

Demonstrate the December Widget result, expand both of Alice's order branches, switch to Gadget, clear Product, then clear the period. Reapply the dates and select Widget again. Show the same results after saving and reopening. Finish by changing the shared attribute once and showing both results change without a report edit.

Include the reviewed commit, commands, pass/fail counts and any skipped checks with the implementation. Keep S5 regression coverage. Document the new syntax and the date behavior alongside the existing semantic and report examples.

Defer arbitrary context removal, fiscal calendars, automatic path discovery, reusable locals shared across queries, promotion into the model, new visual elements and a general-purpose transformation language. S6 is complete when the existing semantic engine can answer and explain this comparison through a single query definition.
