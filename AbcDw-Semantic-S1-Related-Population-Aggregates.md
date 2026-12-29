# AbcDw semantic layer · S1 engineering handoff
## Related population aggregates

**Baseline** [Memeticode/abc-dw at aee4b68](https://github.com/Memeticode/abc-dw/tree/aee4b68f2f4cb04ff8d55dc235ef40b19d4f34ef) · 28 December 2026

**Outcome** — A customer query returns one row per customer with order count, total spend and last order date. The same values can drive filtering, sorting and segmentation. Opening a customer shows the orders that contributed. Customers without orders remain visible. No summary table or new cube is required.

**First review** — Show the scoped plan and expected results in §4 before changing SQL generation. The filter policy below is a recommended default for review. The implementation names and physical SQL shape are suggestions. The results, authorization boundaries and failure behavior are the acceptance criteria.

## 1. Preserve the model

Use entities, fields and populations. An association with its own data can already be an entity. For example, Employment has employee and company references, dates and salary. A field on Employee can lead to a population of Employment rows through the employee reference. The same mechanism works for Customer and Order. Keep the existing field definitions and mappings. Do not add an independent relationship registry.

The key distinction is **which row owns the result**. Order amount is a value on one order. Total amount is an aggregate on a population of orders. Following a customer's orders field scopes that aggregate to the orders of one customer. The result is now a scalar on that customer and can be used wherever the supported customer-level expressions allow it.

| Definition | Expression or configuration | Meaning |
| --- | --- | --- |
| Order universal attribute `order-count` | `count()` | Number of matching order rows |
| Order universal attribute `total-amount` | `sum(amount)` | Sum of matching non-null amounts |
| Order universal attribute `average-amount` | `average(amount)` | Average over non-null amounts |
| Order universal attributes `first-order`, `last-order` | `minimum(placed-on)`, `maximum(placed-on)` | Earliest and latest matching dates |
| Customer population field `orders` | Target named population `orders`, reverse relation `customer` | Orders whose customer key matches this customer |
| Customer attribute `spend` | `orders.total-amount` | One nullable number per customer |
| Customer attribute `purchases` | `orders.order-count` | One non-null integer per customer |
| Customer universal segment `spend-band` | `quartile(spend)` | Rank the selected customers by their computed spend |

Retain a named, unconditional `orders` population. Its inherited attributes come from Order's universal population. A population-valued field currently names a target by ID. Changing that saved shape is outside S1. Use the existing expression grammar. The aggregate is declared once on the target population.

## 2. Decide what a filter means

**Proposed S1 rule** — The population field names the membership used by the measure. Root conditions select customers. They do not implicitly rewrite the target population. Always enforce applicable trusted restrictions. “Lifetime” means all qualifying orders visible to the caller.

For a customer with $10,000 of visible orders and $500 in March, expose both values explicitly.

| Field on Customer | Target population | Expected value |
| --- | --- | ---: |
| `orders.total-amount` | All orders | $10,000 |
| `march-orders.total-amount` | Orders dated 1–31 March 2026 | $500 |

Define the second field with the same reverse relation and a different named target. Use a Date condition equivalent to `placed-on >= 2026-03-01 AND placed-on < 2026-04-01`. Use this fixed period as a test fixture. A named population for every calendar month would be a poor authoring workflow.

**Important boundary.** [QueryDescriber](https://github.com/Memeticode/abc-dw/blob/aee4b68/src/AbcDw.Core/Semantic/Query/QueryDescriber.cs#L250-L298) currently refuses an Order condition in the external context of a Customer-rooted query. R3 date bindings also target the root. Preserve that diagnostic for both filters and restrictions. A request carrying an unsupported child restriction must fail before execution. Never drop it and return a wider result. A valid root restriction may refer to a supported customer scalar such as `purchases`.

A March selection on a separate Order query has no effect on this Customer query. A filter on customer signup date selects customers and leaves each selected customer's visible lifetime orders intact. Dynamic selection of the order period within a Customer query needs an explicit binding to a population path. Defer that contract. If dynamic March filtering is required for the first release, review its scope and authorization semantics before expanding S1.

## 3. What exists and where execution stops

| Repository anchor | Current behavior and required change |
| --- | --- |
| [SemanticModel](https://github.com/Memeticode/abc-dw/blob/aee4b68/src/AbcDw.Core/Semantic/Model/SemanticModel.cs#L225-L260) | Resolves the target population and effective attribute, including inherited definitions. Reuse its member-level type rules. |
| [Entity formula tests](https://github.com/Memeticode/abc-dw/blob/aee4b68/tests/AbcDw.Core.Tests/Semantic/Expressions/EntityFormulaTests.cs#L70-L90) | Already validate an entity formula reading a population total. Preserve model validation and cycle checks. |
| [QueryBinder](https://github.com/Memeticode/abc-dw/blob/aee4b68/src/AbcDw.Core/Semantic/Binding/QueryBinder.cs#L305-L392) | The physical path resolver returns a column. It rejects both calculated entity fields and population traversal. Introduce an expression-valued resolution path for these cases. Keep physical column resolution strict. |
| [Related child binding](https://github.com/Memeticode/abc-dw/blob/aee4b68/src/AbcDw.Core/Semantic/Binding/QueryBinder.cs#L1038-L1056) | Reuse the reverse relation and key checks. For S1 the parent key is an outer row expression instead of the identity supplied by a drill-down request. |
| [QueryCompiler](https://github.com/Memeticode/abc-dw/blob/aee4b68/src/AbcDw.Core/Semantic/Execution/QueryCompiler.cs) | Extend supported scalar evaluation and dependency collection. Make the value available before parent filtering, ranking and paging. |
| [Shop fixture](https://github.com/Memeticode/abc-dw/blob/aee4b68/tests/engines/AbcDw.Engine.ContractTests/Semantic/SemanticQueryContractTests.cs#L1105-L1181) | Reuse the existing Ada, Grace and Edsger data, mappings and related child query as the reference result. |

Check every consumer of the resolved value. In particular, a model that passes `Check()` may still fail member projection, description, binding or SQL generation. The feature is complete when an ordinary semantic query can read it through the existing API.

## 4. Review A · Description, binding and plan

Start with this member query against the augmented shop fixture. It is a target for implementation. Both paths to the total must give identical results.

```json
{
  "root": {
    "id": "customers",
    "kind": "members",
    "source": { "universalOf": "customer" },
    "fields": [
      { "id": "name", "path": "name" },
      { "id": "orders", "path": "orders.order-count" },
      { "id": "direct", "path": "orders.total-amount" },
      { "id": "spend", "path": "spend" }
    ]
  }
}
```

Expected rows, shown in customer key order for comparison.

| Customer | Orders | Direct | Spend | Open orders | Open amount |
| --- | ---: | ---: | ---: | ---: | ---: |
| Ada | 3 | 50.00 | 50.00 | 2 | 30.00 |
| Grace | 1 | 5.00 | 5.00 | 1 | 5.00 |
| Edsger | 0 | null | null | 0 | null |

The final two columns belong to a second test that adds `open-orders` with condition `equals(status, "open")` and a corresponding customer population field. Order 105 has a null customer and contributes to none of these customers. The base fixture lacks an order date. Add dates to a dedicated variation for date tests, preserving existing SQL snapshots.

**Planning requirements**

1. Resolve a direct two-part path, or a customer attribute whose formula resolves to that path. Reuse typed scalar expressions and existing supported comparisons. Preserve the original output ID, scalar type, nullable metadata and hidden customer identity. Never ask for a mapped column for `spend`.
2. Carry a typed description of the owner key, target relation, reverse key, named population and its membership, effective attribute and declaring population, aggregate function, operand, result kind and empty-set behavior. Keep inner and outer aliases distinct. A physical mapping may use entirely different names from the semantic fields.
3. For the first implementation support one population hop, a single scalar owner key, a matching direct reverse relation and expression-backed count, sum, average, minimum and maximum over supported scalar operands. Apply existing engine type limits. Keep unsupported fields explicit. Reject a bare population, unknown target, continuing past a scalar, multi-hop population traversal and unsupported composite correlations. Never silently take the first part of a composite key.
4. Resolve dependencies transitively. Include the parent, target entity, named population, inherited or overridden measure source, mappings, predicates, column types and key proofs. Changing the child mapping or membership must invalidate a dependent page version even if the root definition stays identical.
5. Retain existing diagnostics and source paths where possible. Return the relevant query, node and field path for failures. A missing mapping, denied read, unsupported expression or failed key proof is an error. None may become a zero count or a null sum.

**Review gate A** — Submit the request, described columns, a readable plan for all-orders plus open-orders, dependency assertions and negative Core tests. Show where correlation is represented and where the named population condition is applied. No engine SQL is needed to evaluate this first review.

## 5. Review B · Execution on both engines

Use the typed Core SQL read contract. Keep SQL generation in the engine adapters. A useful starting shape is one grouped child input per distinct scope, joined back to the parent by key. A correlated scalar subquery is also acceptable if it satisfies the same tests and measured cost is reasonable.

1. Build the visible set of orders for each scope using the mapped reverse key and the target population's conditions. Exclude unattached rows from correlation. Preserve exact text-key semantics, typed parameters, consumer-role reads, snapshot prerequisites and key checks for every participating relation.
2. Reduce each child input to at most one row per customer before combining it with other inputs. Keep customers with no match. Convert missing count to zero. Preserve null for sum, average, minimum and maximum with no qualifying value. For an order with a null amount, count the order but exclude the amount from numeric aggregates. Apply existing decimal and overflow policies.
3. Evaluate owner-level predicates against the resulting scalars. Then calculate ranks over the remaining customers, group as requested, sort with stable key tie-breakers and page last. Avoid multiplying rows when one customer has several orders and several other related records. Never fetch one page per customer or aggregate visible client rows.
4. Preserve one data statement per page, including existing key checks. A shared calculation may be reused only when correlation, membership, input expression and restrictions match. Keep all-orders and open-orders separate even though both read the same table. Defer general optimizer and cache work.
5. Verify the existing semantic page endpoint and member grid can request and display the calculated fields. Update field selection if it currently excludes supported formulas. Verify one report preview consuming the same query without new report syntax. Update agent guidance only where it describes supported paths.

**Ranking semantics.** Quartiles of customer spend rank customers after filtering. Null spend stays unranked. Existing NTILE semantics split ties by stable member key. With fewer members than buckets, only the first buckets are populated. Correct any UI or agent wording promising that the largest of three values always lands in decile 10.

## 6. Acceptance matrix

Run shared execution cases against PostgreSQL and SQL Server. Compare values by identity, with explicit sort assertions where order matters.

| Scenario | Required evidence |
| --- | --- |
| Direct and calculated paths | Both give Ada 50, Grace 5 and Edsger null. Counts are 3, 1 and 0. Opening orders reconciles with each count. |
| Independent scopes | All and open values match §4 in one request. Ada still appears once. Add a second independent child collection and verify neither total is multiplied. |
| Dates and averages | Give Ada's orders 101–103 dates 1 Feb, 2 Mar and 3 Apr 2026. Minimum is 1 Feb, maximum 3 Apr, average is 50/3 at existing engine precision. March alone is 20. |
| Lifetime and period | In a separate fixture give one customer 9,500 outside March and 500 inside. Return 10,000 and 500 on the same row. Test both date boundaries. |
| Empty and all-null | Edsger has count 0. A separate customer with one null-amount order has count 1. Both have null sum and average. |
| Owner calculations | Filter `greater-than(spend, 10)` to Ada. Filter `equals(purchases, 0)` to Edsger. A named customer population using the same predicate agrees. |
| Sorting and paging | Sort by spend with ties and page size one. No skipped or duplicated customers. A requested row count reflects the parent filter. |
| Ranking | Use eight customers with distinct positive spend plus one with no orders. Four quartiles of two and one null group. Restrict to four paying customers and expect one per quartile. Drill-down identities agree. |
| Access and integrity | A root restriction to Grace returns only Grace. An unsupported Order restriction fails closed. Denied child access and invalid target keys produce diagnostics. Test case and trailing-space distinctions on text keys. |
| Drift and cycles | Change a target condition or mapping after a page read. The old version is rejected on a dependent request. Cyclic definitions are diagnosed without recursion. |
| API and presentation | Read the same fixture through Core and the semantic page API. Verify zero versus null, exact decimal transport, report preview and unchanged stored definitions. |

## 7. Completion and follow-up

Ship the two reviews with the supported-expression table, updated README, Core plan fixtures, representative SQL snapshots for each engine, API tests and browser evidence. Record actual suite results and skipped suites. Measure one page of 50 customers and one of 500 against the same dataset. Record data-statement count, elapsed time, row counts and a plan summary. Distinguish metadata reads from data reads. Do not claim results for an engine that was not run.

**Keep out of S1** — General aggregation over parent scalars such as `sum(orders.total-amount)`, nested population hops, arbitrary formula compilation, dynamically scoped child date filters, distinct counts, new relationship objects, materialized aggregates and cube selection. Existing model validation of a wider expression may remain valid while execution returns a precise unsupported diagnostic.

The next decision after S1 is how to target a runtime filter at one related population path while leaving another path to the same entity untouched. Use the lifetime and March example as the regression test for that design.

