# AbcDw S4 · Population expressions

**Engineering handoff · 30 December 2026**  
Baseline [460c8d3](https://github.com/Memeticode/abc-dw/tree/460c8d3d2857ebcca560578898385b5f2a76435d) · Core, SQL adapters, Server, Web and agent tools

## The outcome

Define “open orders” once on Orders. Ask for the total of those orders across the business, for each customer, or within a selected group. Each use must respect the collection it starts from. A user can also open the contributing orders and reconcile the total.

**The current population is explicit.** Write `members().where(is-open)`, `members().count()` and `members().sum(amount)`. S4 has one form for each of these operations. Do not add implicit-current-population shorthand.

The first review delivers a typed expression model, parser, writer and scope tests. Use the later sections to guide that design. Submit implementation in four reviews, with each review keeping the build and existing tests green.

## 1. Decisions and rationale

1. **A population is a first-class expression result.** A formula can return a collection, name it as a field, filter it again or aggregate it. The compiler represents membership logically. No intermediate list of rows needs to travel through the application.
2. **Keep one population definition.** Orders describes both one order and all orders. A reusable subset lives on that definition. It requires no separate registry record, mapping or inheritance mechanism.
3. **Keep three result categories.** Distinguish scalar, single entity and population of a known entity type. Keep the evaluation level separate. A collection can belong to one customer or to the current set of orders. Keep segments distinct because grouping and ranking require their own evaluation rules. Defer functions selecting an entity from a collection.
4. **Evaluate a field on the collection that received it.** If a customer has five orders, `orders.open-orders` starts from those five. It cannot restore unrelated orders excluded by the relationship, caller or current selection.
5. **Use ordinary scalar functions around explicit population operations.** Keep `divide(a, b)`, comparisons, Boolean logic and other S3 scalar syntax. Chaining applies to population receivers. Every population operation must have a visible receiver.
6. **Preserve pre-alpha freedom to change the contract.** Update the repo's fixtures, examples and clients together. Document any required reset before running against older development databases. No production migration utility is requested. Never silently reinterpret or discard stored definitions.

## 2. Expression contract

| Author writes | Interpretation |
| --- | --- |
| `members()` | The collection on which this population field is being evaluated |
| `members().where(is-open)` | A collection of the same type containing only matching members |
| `members().open-orders` | Invoke the named subset on the current collection |
| `members().open-orders.total-amount` | Reevaluate the named measure on that subset |
| `orders.where(is-open).sum(amount)` | Sum the amounts of this customer's open orders |
| `orders.open-orders.where(is-overdue).count()` | Count this customer's orders satisfying both criteria |
| `members().sum(orders.total-amount)` | Sum each selected customer's order total across the selected customers |
| `divide(open-count, order-count)` | Compose two already declared scalar population attributes in the existing S3 scope |

**Explicitness boundary.** When the current collection is the starting value, require `members()`. When a collection-valued field is already the receiver, start with that field. A Customer formula uses `orders.count()`. Writing `members().orders` there would incorrectly introduce a collection scope on one customer. Ordinary scalar references such as `amount` and existing references between scalar measures do not acquire a prefix.

**Proposed strict rule for subset names.** Inside an Orders population formula use `members().open-orders.count()`. Reserve the bare head of a population chain in member scope for entity population fields. This avoids ambiguous lookup when an entity field and a population field share a spelling. Reject implicit subset heads in population scope with a suggested explicit spelling.

| Legacy or invalid form | Required form or diagnostic |
| --- | --- |
| `count()` | `members().count()` |
| `sum(amount)` | `members().sum(amount)` |
| `average(multiply(quantity, unit-price))` | `members().average(multiply(quantity, unit-price))` |
| `where(is-open)` | `members().where(is-open)` |
| `orders.where(is-open).amount` | A collection has many amounts. Select a population attribute or use `.sum(amount)` or another valid reducer. |
| `members().where(amount)` | Expected a Boolean condition on one member |
| `members().count().where(is-open)` | A count is a scalar and cannot receive a population operation |

Existing aggregate overloads on scalar lists or maps, if retained by the model, have an explicit value operand. Keep their current validation and execution limits. The change targets operations that currently imply the surrounding population.

## 3. Authoring example

The following fragments illustrate the proposed authoring contract. They omit unrelated fields, keys and mappings. The proposed JSON name `populationSubsetFields` makes the subset's owner and meaning visible. The name can be adjusted in review A.

### Orders

Assume a scalar `amount`, text `status`, a Boolean `is-overdue`, and the existing `customer` relation. Define `is-open` as `equals(status, "open")`.

```json
{
  "populationSubsetFields": [
    {
      "id": "open-orders",
      "target": "orders",
      "expression": "members().where(is-open)"
    },
    {
      "id": "overdue-open-orders",
      "target": "orders",
      "expression": "members().open-orders.where(is-overdue)"
    }
  ],
  "populationAttributeFields": [
    { "id": "order-count", "kind": "integer", "expression": "members().count()" },
    { "id": "total-amount", "kind": "number", "expression": "members().sum(amount)" },
    { "id": "open-count", "kind": "integer", "expression": "members().open-orders.count()" },
    { "id": "open-rate", "kind": "number", "expression": "divide(open-count, order-count)" }
  ]
}
```

### Customers

```json
{
  "entityPopulationFields": [
    { "id": "orders", "target": "orders", "relation": "customer" },
    { "id": "open-orders", "target": "orders", "expression": "orders.open-orders" }
  ],
  "entityAttributeFields": [
    { "id": "spend", "kind": "number", "expression": "orders.total-amount" },
    { "id": "open-spend", "kind": "number", "expression": "open-orders.total-amount" },
    { "id": "open-count", "kind": "integer", "expression": "orders.open-orders.count()" }
  ]
}
```

The Customer alias `open-orders` is optional. It gives the user a named field to open in a related child query. Both `open-orders.total-amount` and `orders.open-orders.total-amount` must agree. The latter references the Orders subset directly.

## 4. Evaluation rules

**Binding.** Resolve the receiver first. Within `where` and reducer arguments bind unqualified fields on one member of that receiver. In `orders.where(is-open).sum(amount)`, both `is-open` and `amount` belong to Order, even when Customer has fields of those names. After a dot, a field name without parentheses resolves against the receiving population's collective fields. A method name with parentheses selects an operation. Avoid implicit outer-row capture. Keep ordinary to-one paths working.

**Current membership.** Start `members()` from the evaluation scope selected by the query. Preserve the source population, trusted restrictions, applicable context filters, node predicates, related-field correlation, any measure filter and applicable row constraints. Use the existing parent and total semantics before applying the expression. An expression cannot broaden membership. Nested `where` operations intersect. Inside a population field called on a subset, `members()` denotes that subset.

**Independent branches.** Evaluating one operand must leave its siblings' scope intact. For `divide(members().where(is-open).count(), members().count())`, only the numerator gets the open condition. When the entire attribute is accessed through an already filtered receiver, both operands inherit that receiver. Keep the distinction between the number of orders and the number of customers with orders.

**Scope limits.** Permit `members()` in population attribute and subset formulas. Reject it in ordinary entity formulas and inside an unqualified per-member predicate. The latter can still use that member's own related collection. Leave segment ranking and the Entities tab's post-ranking column filters as implemented. Continue refusing unsupported child context restrictions. An Order date control does not automatically flow into Customer aggregates.

**Types and empty sets.** Implement `where`, `count`, `sum`, `average`, `minimum` and `maximum` for the scalar operand types the engines already support. Only true passes a filter. False and unknown are excluded. An empty collection returns zero for count and null for the other aggregates. A null amount contributes to the member count but not to the sum or average. Preserve S3 numeric promotion, exactness, zero-division and overflow behavior. Return a typed diagnostic for unsupported shapes.

**Field sources.** A to-many entity field has exactly one source, either a reverse relation or an expression. Its declared target must equal the inferred population. A population subset has an expression and stays within its owning population in S4. Computed collections have no dataset column. Keep stable IDs and field order. A population subset shares its collective namespace with attributes and segments. Keep the existing separate entity namespace.

**Cycles.** Follow transitive dependencies through receivers, predicates, reducers, named subsets and scalar attributes. Reject self-reference and indirect formula cycles with the path that closes the cycle. An ordinary bidirectional relationship without a formula cycle remains valid. Validate programmatically constructed definitions as well as parsed documents.

## 5. Implementation sequence

### S4A · Typed expressions and syntax

Start with [SemanticModel](https://github.com/Memeticode/abc-dw/blob/460c8d3/src/AbcDw.Core/Semantic/Model/SemanticModel.cs) and the existing expression parser, writer, result descriptors and function catalog. Extend the canonical tree to represent current membership and operations with an explicit receiver. Preserve the difference between a bare field reference and a method call. A population result needs a target type and evaluation level independent of scalar collection forms.

Bring a short contract proposal to review showing the trees for `members().where(is-open)`, `orders.open-orders.total-amount` and `members().sum(orders.total-amount)`. Show the active member type at each step. Include a rejected expression with source location and a suggested correction.

Add round-trip and type tests. Keep the current reader usable internally while the repo is being converted. Switch public syntax, persisted examples and writers together by S4D. The final grammar must reject implicit population aggregates and standalone `where`. Do not retain two public spellings.

### S4B · Authored fields and dependencies

Extend [Population](https://github.com/Memeticode/abc-dw/blob/460c8d3/src/AbcDw.Core/Semantic/Model/Population.cs), entity population fields, document serialization and model checking. Validate source exclusivity, target compatibility, namespace collisions and cycles. Include expressions in canonical definitions and dependency signatures. Support computed subsets in related child traversal through a named entity field.

Replace the old filtered reverse field with a base relation plus a derived collection. If a filtered field was the only reverse field, add an explicit base field in the converted fixture and preserve the filtered field's original ID. Remove the entity population field's standalone `filter` property at cutover. Keep node filters, query measure filters, report bindings and trusted restrictions. They have separate responsibilities.

### S4C · Planning, execution and parity

Extend [QueryBinder](https://github.com/Memeticode/abc-dw/blob/460c8d3/src/AbcDw.Core/Semantic/Binding/QueryBinder.cs) and [QueryCompiler](https://github.com/Memeticode/abc-dw/blob/460c8d3/src/AbcDw.Core/Semantic/Execution/QueryCompiler.cs). Lower a population expression into the existing representation of membership, predicates and correlation. Keep the current scope immutable across sibling expressions. Track every definition and physical dependency that can alter a page.

Make a direct reduction and a named measure see the same exact subset. When grouping, a filtered measure must preserve groups with zero matching members. Apply the same collection definition to aggregate reads and drill-down. Maintain one data statement per page, consumer permissions, key checks, stable ordering and parameterized values. Combine aggregates only when their membership is equivalent. Preserve preaggregation at each entity level so independent child collections cannot multiply each other's rows.

Run shared contracts on PostgreSQL and SQL Server. Include plan text and SQL fixtures for a filtered ratio, a grouped zero-match case and a customer with two independent collections. Show that changing a subset invalidates a dependent expansion. A logical population result need not be returned as a nested JSON array or materialized in memory.

### S4D · Authoring and cutover

Update population forms, ordering, formula help, graph labels, API and agent examples. The editor must let a user choose a reverse relation or a population formula and preserve it through an unrelated edit. Make the selected receiver's fields available in formula help. Keep report calculations in the semantic engine.

Update all examples, seed definitions, test builders and stored expression trees that encode implicit population operations. Include the README and instructions for older development databases. Reject obsolete forms with actionable diagnostics. Retain scalar-only expressions, report parameter behavior and existing report element types. Demonstrate the same calculation through the member list, query API, report preview and agent tools.

## 6. Acceptance fixture

Use this dedicated fixture so that zero, null and an unattached order are independently observable. Set Ada and Grace in East, Edsger in West. All amounts are exact decimals.

| Order | Customer | Status | Amount | Overdue |
| --- | --- | --- | ---: | --- |
| 101 | Ada | open | 10 | true |
| 102 | Ada | open | 20 | false |
| 103 | Ada | paid | 20 | false |
| 104 | Grace | paid | 5 | false |
| 105 | Unattached | open | 7 | true |
| 106 | Ada | unknown (null) | null | false |

| Evaluation | Required result |
| --- | --- |
| All Orders | 6 members, total 62, 3 open, open amount 37, open rate 50% |
| Ada's Orders | 4 members, total 50, 2 open, open amount 30, open rate 50%, average amount 50/3 |
| Ada's overdue open orders | Only 101, amount 10 |
| Grace's Orders | 1 member, open count 0, open amount null, open rate 0% |
| Edsger's Orders | Empty, open count 0, open amount null, open rate null |
| Sum of customer open amounts | 30. Order 105 is counted only at the Orders root. |
| Open rate evaluated on the open subset | 100% for Ada. The denominator inherits that subset. |
| Orders root restricted to 102 and 103 | Open count 1, open amount 20, open rate 50%. Further filtering cannot restore 101. |
| Related expansion of Ada's open orders | IDs 101 and 102, including when paged one at a time. |
| Grouped customer query | East and West both remain. West's sum of customer open counts is 0. |

Add a query grouping orders by customer with an open-count measure. Grace must retain her group with zero matches. Add two tickets for Ada and verify that neither the spend nor the open count changes when ticket measures appear alongside them. Test renamed predicates, mixed target populations, cycles, malformed chains, unknown Boolean conditions and unsupported child restrictions.

## 7. Definition of done

A reviewer can change one Orders subset definition and observe consistent results in direct formulas, customer attributes, aggregate queries, related rows and report previews. The old spelling fails with a useful correction. Report the actual Core, Server, Web and engine suite results, including skipped suites. Capture request count and elapsed time for one unfiltered and one filtered page on the same data.

**Defer** union, intersection, difference, complement, existence, entity selection, arbitrary population roots, flattening collections, outer-scope variable syntax, dynamic child parameters, conditional scalar functions, new reporting elements and materialization. No new persistence subsystem is needed for S4.

