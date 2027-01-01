# AbcDw S5 · Contextual filtering

**Engineering handoff · 31 December 2026**  
Baseline [fd58534](https://github.com/Memeticode/abc-dw/tree/fd58534480c31e09f6c49e0d0e0c58ff047d7056) · Builds on [S4 population expressions](https://github.com/Memeticode/abc-dw/blob/fd58534480c31e09f6c49e0d0e0c58ff047d7056/AbcDw-Semantic-S4-Population-Expressions.md)

## Outcome

A sales report shows customers, their orders and each order’s lines. Selecting Widget can narrow the entire hierarchy or only the open orders column and its drill-down. The report author decides by naming the path. One saved definition of revenue works in either case.

**Start with S5A in Core.** Implement path resolution and prove the membership rules in tests. S5B executes them on PostgreSQL and SQL Server. S5C connects report parameters to that engine. The companion `AbcDw-S5-Filter-Cases.json` supplies the data and expected answers for all three reviews.

**Agreed behavior.** Use explicit paths, allow paths through calculated fields and reevaluate membership under the selection. **Proposed defaults.** Apply a local filter before evaluating that field’s predicates, use the root participation rule below and keep display labels separate from keys. The C# and JSON examples give the team a starting contract. Preserve the observable results if the implementation uses a different shape.

## 1. The first example to make work

Alice has two orders. Order 101 is open and contains a $100 Widget and a $200 Gadget. Order 102 is paid and contains a $300 Gadget. Her order headers store $300 each.

| Widget selection | Revenue | Open revenue | Large order revenue | Lines shown for 101 through open orders |
| --- | ---: | ---: | ---: | --- |
| Cleared | $600 | $300 | $300 | Widget and Gadget |
| `orders.lines.product` | $100 | $100 | null | Widget |
| `open-orders.lines.product`, keep all customers | $600 | $100 | $300 | Widget |
| `large-orders.lines.product`, keep all customers | $600 | $300 | null | Widget and Gadget |

In the third row, opening 101 through `orders` still shows both lines. The same order has the same identity in both places. The path determines which lines contribute to its displayed revenue.

### Definitions used in the example

| Declared on | Field | Expression or source |
| --- | --- | --- |
| Customer | `orders` | Reverse of `Order.customer` |
| Order | `lines` | Reverse of `Line.order` |
| Order | `line-count` | `lines.count()` |
| Order | `revenue` | `lines.sum(amount)` |
| Order | `header-amount` | Mapped column |
| Order | `is-open` | `equals(status, "open")` |
| Orders | `open-orders` | `members().where(is-open)` |
| Orders | `total-revenue` | `members().sum(revenue)` |
| Customer | `open-orders` | `orders.open-orders` |
| Customer | `large-orders` | `orders.where(greater-than(line-count, 1))` |
| Customer | `open-revenue` | `open-orders.total-revenue` |

## 2. Semantics to preserve

1. **The author chooses a path.** Resolve field IDs from the query root. A path through `orders` has no effect on an independent `returns` field even when both reach Products. Use the same rules when the table is collapsed, the filtered field is hidden or the query asks for a single metric.
2. **Evaluate calculated fields in the active context.** Filter the lines of each order first. Recompute its line count and revenue, then decide if it is large. An order with one surviving line ceases to be large. Two surviving Widget lines still make a large order. A stored header amount keeps its value for each surviving order.
3. **A calculated collection inherits filters from its source.** A filter on `orders` applies to `open-orders`, `large-orders` and fields derived from them. Intersect inherited and local conditions. A local Gadget selection cannot bring back a line excluded by a Widget selection on the source.
4. **A direct filter stays on its named branch.** For `open-orders.lines.product`, apply the line filter while evaluating the named field, then apply the open predicate. Leave `orders` and `large-orders` alone. Further fields derived from `open-orders` inherit it. An independently written `orders.where(is-open)` or `orders.open-orders` still reads `orders`. The author must reference `open-orders` to opt into its local selection.
5. **Use the same contributing rows everywhere.** A displayed value, a measure, a segment, a sort, an ancestor check and a related page reached by the same path must agree. A child node’s own saved filter can further narrow that page under its existing rules. It never silently changes an ancestor’s measure.

The fourth rule determines where a filter enters a calculated field. Applying it after the field has already decided membership would leave a one-line order in `large-orders`. Applying it to a shared input globally would change unrelated totals. Keep the local context attached to the named field as its definition is evaluated.

### Matching customers and matching children

Use `requireMatch` to control participation at the **query root**. This choice is independent of whether the path starts at a calculated field.

| Value | Customer membership | Orders and lines on that path |
| --- | --- | --- |
| `true` (default) | Require at least one surviving member of the first collection after its own definition and all applicable conditions | Keep matching lines and the orders that contain them |
| `false` | This branch adds no independent requirement on the customer | Apply the same narrowing, including removal of orders without matching lines |

Use `false` for side-by-side comparisons that should keep the same customers. With `true` on `open-orders`, other branches still use their own data for each surviving customer, but their grand totals can change because the query includes fewer customers.

A match means a row exists. A line worth zero or with an unknown amount still matches its product. Keep S4 empty-set semantics. Count returns zero, sum returns null, and division by zero returns null. Clearing a selection removes its condition and participation requirement entirely. Customers without orders and orders without lines must then be eligible again.

### Conditions that share part of a path

Combine conditions at the member where their paths meet. December on `orders.placed-on` and Widget on `orders.lines.product` require one December order with a Widget line. Alice’s November Widget and December Gadget do not qualify. A product and amount condition on lines must both hold for the same line.

Apply AND across bindings. Within a single multi-value selection, match any selected key. For independent required branches, the customer must satisfy each branch. The proposed rule for mixed flags on the same first field is to construct one filtered collection and require it to be nonempty if any binding there requires a match. The `mixed-requirements` case fixes this choice for review. Use a separately named derived field when two views need different membership.

## 3. S5A · Resolve and describe the paths in Core

Extend [QueryContext](https://github.com/Memeticode/abc-dw/blob/fd58534480c31e09f6c49e0d0e0c58ff047d7056/src/AbcDw.Core/Semantic/Query/QueryContext.cs#L17) alongside its existing `Restrictions` and `Filters`. Keep existing root conditions intact. The following C# names are proposed.

```csharp
public sealed record QueryPathFilter(
    string Id,
    IReadOnlyList<string> Through,
    Expression Condition,
    bool RequireMatch = true);

// Add to QueryContext.
public IReadOnlyList<QueryPathFilter> PathFilters { get; init; } = [];
```

`Through` names the collections to traverse. Bind `Condition` on one member of the last collection using the existing expression model. The author’s path `open-orders.lines.product` becomes the following Core input in the test fixture.

```csharp
var selection = new QueryPathFilter(
    Id: "widget-open",
    Through: ["open-orders", "lines"],
    Condition: ExpressionText.Read("equals(product.code, \"W\")"),
    RequireMatch: false);
```

The literal above is test data. In production build typed expression nodes from validated keys and dates. In this fixture `code` is Product’s declared key. Never assume the key is called `id` or compare display labels. A date condition on `placed-on` uses `Through = ["orders"]`. A root date condition keeps the existing root contract.

**Keep paths separate from formula syntax.** `orders.lines.product` describes how to route a selection. [Scalar field lookup](https://github.com/Memeticode/abc-dw/blob/fd58534480c31e09f6c49e0d0e0c58ff047d7056/src/AbcDw.Core/Semantic/Model/SemanticModel.cs#L502) correctly refuses to flatten a collection into a single value. Preserve that behavior, explicit `members()` and the existing saved semantic documents.

### Resolution and validation

- Resolve each step as an `EntityPopulationField` on the current entity, including expression-backed fields. Follow its declared and checked target. For this milestone, use named collection steps with a scalar condition at the end. A terminal condition may follow a to-one relation such as `product.code`. A collective subset can be exposed through a named entity field as in `Customer.open-orders`.
- Require nonempty paths and IDs unique across the context. Reject unknown steps, invalid targets, a scalar in place of a collection, and an ill-typed, ranking or non-Boolean predicate. Start with row-local terminal comparisons and Boolean combinations. Reject terminal dependencies that traverse another collection, including through a calculated scalar, until their scope is explicitly supported.
- Return a stable diagnostic with the filter ID, failing step and owner, for example `$context.pathFilters[0].through[1]`. Validate the whole context before reading data. Keep rejecting an ordinary `QueryCondition` targeting a non-root entity without a path. Never infer a route or drop a failed filter.
- Build a tree of resolved paths for this request. Preserve each authored field and its source chain. Share common prefixes so date and product bind to the same order. Carry the applicable subtree through `parentMembers` unchanged and advance it when following a `related` field. A calculated field inherits the applicable subtree of its source along with its own.

### Planning

Today [Led and RelatedFor](https://github.com/Memeticode/abc-dw/blob/fd58534480c31e09f6c49e0d0e0c58ff047d7056/src/AbcDw.Core/Semantic/Binding/QueryBinder.cs#L606) can reduce a calculated field to its underlying reverse relation and reuse the same input. [BaseOf](https://github.com/Memeticode/abc-dw/blob/fd58534480c31e09f6c49e0d0e0c58ff047d7056/src/AbcDw.Core/Semantic/Binding/QueryBinder.cs#L1583) collects its predicates. [BindMembers](https://github.com/Memeticode/abc-dw/blob/fd58534480c31e09f6c49e0d0e0c58ff047d7056/src/AbcDw.Core/Semantic/Binding/QueryBinder.cs#L1842) resolves related pages separately. Make both reads use one resolution of the effective membership.

1. Bind each field with an immutable context for that occurrence. Pass the intersected descendant conditions into the field’s own `where` predicates, reducers and referenced measures before evaluating them. Preserve the authored route for explanations and expansions.
2. Keep separate inputs where child rows, correlations or applicable conditions differ. Reuse the existing S4 conditional aggregates when inputs genuinely agree. An initial implementation may keep different contexts separate. Test both projection orders so adding a column cannot change an earlier result.
3. Represent required matches even for a query that only counts customers. A shared product and date must compile to one correlated order test. Keep unrelated collections independent and retain the source dependencies introduced by selection alone.
4. Preserve the existing meaning of `current`, `parent` and `total`. [Removing row constraints](https://github.com/Memeticode/abc-dw/blob/fd58534480c31e09f6c49e0d0e0c58ff047d7056/src/AbcDw.Core/Semantic/Query/QueryDescription.cs#L253) leaves the path conditions, restrictions, applicable filters and starting relationship intact. Keep the existing refusal of `parent` across a relationship.

**First review deliverable.** Submit the Core contract, diagnostics, description and plan tests. Show the resolved route, contributing filter IDs, declaring fields, remaining steps and root match requirements in the description or plan, without any selected values. Include readable plans for `base-required` and `local-open` plus a root-only count with no visible orders. Show where the two reads of order 101 diverge, and how expansion reaches the same membership. Keep execution of a path-filtered request explicitly refused until S5B can enforce it.

## 4. S5B · Execute and reconcile both engines

Extend [QueryCompiler](https://github.com/Memeticode/abc-dw/blob/fd58534480c31e09f6c49e0d0e0c58ff047d7056/src/AbcDw.Core/Semantic/Execution/QueryCompiler.cs#L837) and its typed reads. Run the same contracts on PostgreSQL and SQL Server.

- Filter lines at their source and aggregate them once per order in each effective context. Use the surviving lines to test order membership and calculate order values. Then apply the order conditions and aggregate per customer. Use existence or a grouped match count for participation. A customer retained without matching orders receives zero counts and null sums.
- Preserve one data statement per requested page, deterministic ordering, parameterized values, consumer permissions, source eligibility, key checks and snapshot behavior. Avoid fetching all rows into the application or issuing a query per parent. A second collection such as tickets must never multiply line revenue.
- Decide which rows qualify before ranking, grouping, totals, sorting and paging. Preserve the Entities tab’s existing post-ranking column filter behavior. Recheck ancestors under the same restrictions and path context on every expansion, even if an ancestor key is supplied directly.
- Keep authorization independent of reader selections. Evaluate trusted root restrictions against the data available before the reader’s path filters. A trusted rule such as `less-than(revenue, 500)` must still exclude Alice after Widget reduces her displayed revenue to $100. Ordinary reader predicates on revenue use the selected values. Keep path filters out of the trusted restrictions channel.
- Extend [VersionOf](https://github.com/Memeticode/abc-dw/blob/fd58534480c31e09f6c49e0d0e0c58ff047d7056/src/AbcDw.Core/Semantic/Execution/SemanticController.Queries.cs#L355) with the filter identity, path, typed condition and values, and `requireMatch`, plus all dependencies used to resolve them. Use an unambiguous representation. A changed selection, route, participation flag, subset definition or relevant mapping must invalidate earlier expansions with `StaleRequest`.

### Two existing issues to cover in these tests

- [Plan formatting](https://github.com/Memeticode/abc-dw/blob/fd58534480c31e09f6c49e0d0e0c58ff047d7056/src/AbcDw.Core/Semantic/Planning/QueryPlanText.cs#L81) currently prints a condition’s original text alongside its parameterized expression. The [existing fixture](https://github.com/Memeticode/abc-dw/blob/fd58534480c31e09f6c49e0d0e0c58ff047d7056/tests/AbcDw.Core.Tests/Semantic/Binding/Fixtures/customer-orders.plan.txt#L14) shows the literal. Keep comparison identity internal and print a safe, parameterized description everywhere, including related measures and `Taken` predicates. Assert a distinctive test value never occurs in plan text or SQL text.
- [Count detection](https://github.com/Memeticode/abc-dw/blob/fd58534480c31e09f6c49e0d0e0c58ff047d7056/src/AbcDw.Core/Semantic/Query/QueryDescriber.cs#L506) misses some member formulas such as `orders.count()`. Describe direct counts and filtered counts on the current owner as non-nullable. Preserve nullability when an optional to-one step might leave no owner. Test the metadata as well as the values.

**Execution review deliverable.** Include both engines’ SQL fixtures for the shared-order case and the side-by-side comparison, the common contract suite results and one paged expansion per branch. Benchmark unfiltered, base-filtered and branch-filtered reads on the same data. Report row counts, number of database requests and median elapsed time for the data statement and full page separately. State the indexes and data sizes used.

## 5. S5C · Connect reports after the engine works

Keep this in a separate review. The proposed report format is version 3. Preserve the existing v1 and v2 read and write behavior. [ReportDescriber](https://github.com/Memeticode/abc-dw/blob/fd58534480c31e09f6c49e0d0e0c58ff047d7056/src/AbcDw.Core/Reporting/ReportDescriber.cs#L124) currently limits a binding to a root field and refuses related branches. [ContextOf](https://github.com/Memeticode/abc-dw/blob/fd58534480c31e09f6c49e0d0e0c58ff047d7056/src/AbcDw.Core/Reporting/ReportDefinition.cs#L100) is where validated reader values become semantic filters.

A proposed fragment for a side-by-side report follows. Both queries start at Customers. One control filters the full hierarchy in `sales` and only the open branch in `comparison`.

```json
{
  "schemaVersion": 3,
  "parameters": [
    {
      "id": "product",
      "label": "Product",
      "kind": "selection",
      "population": "products",
      "bindings": [
        { "query": "sales", "path": "orders.lines.product", "requireMatch": true },
        { "query": "comparison", "path": "open-orders.lines.product", "requireMatch": false }
      ]
    },
    {
      "id": "period",
      "label": "Order date",
      "kind": "dateRange",
      "bindings": [
        { "query": "sales", "path": "orders.placed-on", "requireMatch": true }
      ]
    }
  ]
}
```

- Resolve each declared binding even when the control is clear. Require an existing query, an exact path, and a compatible terminal type. For selection, require a relation to the declared population with a supported single scalar key. For `dateRange`, require a scalar Date and include both endpoints. Allow different paths for the same parameter and query. Reject duplicate parameter IDs and duplicate bindings by parameter, query and path.
- Keep selections outside saved definitions. For example, the page request can carry `{"values":{"product":["W"],"period":{"from":"2026-12-01","through":"2026-12-31"}}}`. Omission clears a control. For this version, reject an explicit empty selection, invalid key types and reversed dates. A well-typed key with no visible match selects no rows. Deduplicate keys using semantic equality. Give each active binding a distinct stable context ID.
- Preserve trusted context in full. Accept only declared values from clients. A broken binding blocks every affected query even when cleared. Unbound queries still work. A reader cannot submit paths, expressions or restrictions through the values endpoint.
- Use the existing report preview, saved report, page endpoint and agent tools. Read keys and labels for the product control from a paged, authorized Products query. Preserve exact type and text comparisons across engines. Send the keys with every affected request. On change, discard affected pages, expansion state and obsolete in-flight responses. The browser renders the engine’s totals.

## 6. Acceptance and completion

Use the companion JSON as test vectors. Its expressions and paths are compact test inputs. Build normal definitions, mappings and queries with the existing helpers. The file introduces no production serialization format. Give Customers, Orders and Lines integer IDs, Products a Text key `code`, money fields the Number kind, and `placed-on` the Date kind. Follow [the S4 contract tests](https://github.com/Memeticode/abc-dw/blob/fd58534480c31e09f6c49e0d0e0c58ff047d7056/tests/engines/AbcDw.Engine.ContractTests/Semantic/PopulationExpressionContractTests.cs#L148) for related pages.

| Case | Customers retained | Revenue | Stored header sum | Open revenue | Large revenue |
| --- | --- | ---: | ---: | ---: | ---: |
| `baseline` | All four | 1,400 | 1,400 | 700 | 700 |
| `base-required` | Alice, Bob | 250 | 700 | 100 | null |
| `base-optional` | All four | 250 | 700 | 100 | null |
| `local-open` | All four | 1,400 | 1,400 | 100 | 700 |
| `local-open-required` | Alice | 600 | 600 | 100 | 300 |
| `local-large-required` | None | null | null | null | null |
| `same-order` | Bob | 150 | 400 | null | null |

Run all 15 cases. Compare the exact customer rows, order and line identities for each of the three branches, and an unsegmented totals query. In `local-open` Alice’s named open revenue is 100 and her inline open revenue is 300. In `base-required` their values agree. Page the expansions one line at a time. In `base-required`, add a segment on Customer ID and divide each group’s revenue by the same measure at `total` scope. Expect 40% for Alice and 60% for Bob. The denominator is 250.

Add focused tests outside the fixture for invalid paths, optional relations, two matching lines of the same product, an order with no lines, an independent returns branch, hidden required paths, reversed output order, changed selections, permission denial and stale ancestor keys. Prove the same answers through report preview, a saved report and the agent. Record actual suite results and any skipped checks.

**Completion test.** Switch between `orders.lines.product` and `open-orders.lines.product` by changing the binding alone. Clear and reapply the selection. Verify each displayed calculation against the rows reached on its path.

**Defer** automatic path discovery, generic graph traversal, new formula syntax, composite-key selectors, new report elements, materialized subsets and caching. Keep file ingestion outside this milestone.
