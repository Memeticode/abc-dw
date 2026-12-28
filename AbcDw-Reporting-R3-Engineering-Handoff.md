# AbcDw reporting • Engineering handoff for R2 corrections and R3

28 December 2026 · [Baseline 1fb5280](https://github.com/Memeticode/abc-dw/tree/1fb528074270384aaaecf6ce2033faa4edba83e0) · Core, Server, Web and tests

**Delivery goal** — Open Call Performance, select 2–6 March 2026 and see five calls. Expand US, then New Hampshire. Both NH calls are hot and account for half of US calls in the selected period. Clear the dates and see ten calls again. The saved document and its revision stay unchanged.

**Plan two independently reviewable changes.** First protect edits, page reads and displayed numbers. Then deliver one date range shared by a metric and a hierarchical table. The four corrections address findings in the baseline. The R3 wire format, version policy and interaction rules below are proposed defaults for implementation review.

## Starting point

The registry, revision history, API, browser viewer, JSON editor, preview and seven report agent tools are in place. Keep the existing project boundaries. Reports own presentation and query references. The semantic layer owns calculations, relationship traversal and execution. The server owns trusted context. The browser owns each running instance's selections and expansion state.

A report can outlive a change to the semantic model. Keep reporting diagnostics actionable and preserve the definition for repair. Continue to require a valid report on save. Retain the existing access rules and agent confirmation behavior.

## Review 1 • Correctness before interactivity

### 1. Bind an edit to the report that was opened

**Failure.** Open A at revision 3, paste B's definition and save. If B also has revision 3, the client builds the request address from the edited ID. Both address and body now say B. The server's existing ID check passes and the revision check can pass too.

**Change.** Carry the original ID and base revision together from [ReportDetail](https://github.com/Memeticode/abc-dw/blob/1fb5280/src/AbcDw.Web/src/features/reports/ReportDetail.tsx) through the editor, dialog and [save client](https://github.com/Memeticode/abc-dw/blob/1fb5280/src/AbcDw.Web/src/api/reports.ts). For an edit, build the PUT address from that original ID. If the body ID differs, show an error at `$.id` before sending. Keep server rejection of mismatched IDs. For creation use the new ID with no base revision. Do not turn an edit into a create automatically.

**Proof.** Reproduce with two reports at the same revision. Neither report nor history changes. Retain tests for valid edits, duplicate creation, stale saves and no-op saves. Check the agent's update path for the same target/base pairing.

### 2. Keep every saved page on the displayed report revision

**Failure.** The browser includes a revision in its cache key but sends the report ID alone. [ReportEndpoints](https://github.com/Memeticode/abc-dw/blob/1fb5280/src/AbcDw.Server/Reports/ReportEndpoints.cs) loads the latest definition. An old caption can appear over a newly edited calculation even on a first page with no ancestor version.

**Change.** Require `revision` with `report` on saved page requests. Load the saved report once, compare revisions and execute from that same loaded definition. Return HTTP 409 with a stable `ReportRevisionChanged` code, requested and latest revision on mismatch. Keep 404 for a missing report. Reject a missing or malformed revision with 400. Preview carries `definition` instead and must omit both saved-report fields. This tightens the API. Update the browser, agent tool schema and examples, tests and README in the same release. Document that older clients must first retrieve the revision.

| Value | What it protects |
| --- | --- |
| `schemaVersion` | How a definition is parsed |
| `basedOn` | Which saved revision an edit or removal starts from |
| `revision` | Which saved definition a read expects |
| `version` | Semantic page compatibility across dependent reads, including filters |

Send the revision on metrics, first pages, expansions, retries and pagination. Keep passing semantic versions on expansions. On conflict, stop appending rows, mark the view stale and offer to reload the definition and restart its reads. Preserve any dirty draft. A report revision cannot give independent database statements a shared data snapshot.

**Proof.** Open revision 1, then save revision 2 in a second session with the same query and output IDs but a different calculation. Both a new root request and an expansion from revision 1 must conflict. Reload must show revision 2. Repeat for delete and re-create under the same ID. Preview still works without saving.

### 3. Keep unsaved edits recoverable

[ReportEditor](https://github.com/Memeticode/abc-dw/blob/1fb5280/src/AbcDw.Web/src/features/reports/ReportEditor.tsx) owns the text and unmounts on tab change. The detail view also remounts when a newer revision arrives. Retain draft text, original ID, original base and dirty state above both boundaries, scoped to the open report. Preserve malformed JSON verbatim. Switching tabs must preserve text. A refresh or agent save must never silently advance a dirty draft's base. Offer explicit discard/reload and warn before leaving with unsaved work. Clear dirty state after successful save or confirmed discard. Keep drafts in memory for this review.

**Proof.** Enter unfinished JSON, visit History and return. Then save externally, refetch and return again. The draft remains intact. After correcting the JSON, saving against the old base conflicts. Explicit discard loads the latest revision.

### 4. Preserve exact decimal values through display

[QueryPageJson](https://github.com/Memeticode/abc-dw/blob/1fb5280/src/AbcDw.Server/Reports/QueryPageJson.cs) transports exact numbers as strings. [words.ts](https://github.com/Memeticode/abc-dw/blob/1fb5280/src/AbcDw.Web/src/features/reports/words.ts) converts them to JavaScript numbers before formatting. This changes `9007199254740993.25` to `9,007,199,254,740,994` in en-US.

Use a verified decimal-string formatting path for both ordinary numbers and percentages. Preserve locale grouping and existing display precision. If exact formatting is unavailable, use a lossless text fallback, with correct decimal scaling and a percent sign for shares. Do not change raw values or identity keys. Test the actual supported runtime, including the percentage path.

**Proof in en-US.** Expect `9,007,199,254,740,993.25` for that decimal, `9,007,199,254,740,993` for the large integer, `33.33%` for `0.3333333333`, and `0%` for zero. Include negative values, a large fractional percentage, a second locale and null. Null retains the missing-value marker.

## Review 2 • R3 shared date range

### What the author declares

Start with one optional date range per report. One parameter can explicitly target several named queries. Bind to a direct, scalar Date field on each target's root entity. This gives authors control over scope and avoids relying on matching field names. Restrict this first version to queries whose descendants stay on that entity through `parentMembers`. Defer related-entity filtering until its propagation rules are specified.

Proposed fragment for the [existing calls report](https://github.com/Memeticode/abc-dw/blob/1fb5280/tests/AbcDw.Core.Tests/Reporting/Fixtures/call-performance.report.json). Keep its ID, title, queries and root. Add the following properties, replacing the original schema version.

```json
{
  "schemaVersion": 2,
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
  ]
}
```

Use v2 because v1 readers reject unknown properties. Continue reading, writing and executing v1 unchanged. Preserve canonical v1 output so opening and saving an unchanged report creates no revision. Require the parameters array for v2, allow zero or one entry for R3 and reject unsupported versions with the existing single diagnostic. Do not rewrite stored reports or history. Deploy v2-capable readers throughout an installation before saving v2 documents.

**Core validation.** Keep structural errors in `ReportDocument.Read` and model checks in `Describe`. Reuse ID and label rules. Require at least one binding, unique target queries, resolvable query IDs, supported scope and a compatible field. Validate the field through the semantic model even when it is absent from displayed outputs. Return stable codes with paths such as `$.parameters[0].bindings[1].field`. Check constructed definitions as well as JSON. On later model drift, refuse an affected page whose binding no longer resolves. Never respond with silently unfiltered data.

### What the viewer supplies

Extend `POST /api/reports/pages` and `report_page` with optional `values`. The revision below is illustrative. Obtain it from the actual report read.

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

- Omitted `values` or an empty object means no selection. A supplied period requires both dates. Use exact ISO calendar dates, inclusive at both ends, with no time-zone conversion. Equal dates select one day. Null dates do not match an active range.
- Reject unknown or duplicate keys, null or partial ranges, times, invalid calendar dates and reversed bounds with 400, a stable code and a path under `$.values`. V1 accepts no named values. An unbound query ignores a valid declared selection. A caller may never supply a predicate, trusted restriction, field override or raw query context through values.
- Use the same validation and execution path for saved pages, previews and agent reads. Never store runtime values in the report or its revision history. Keep user access checks independent of the optional selection.

### How the selection reaches the data

1. **Core Reporting** resolves the target against the described query. Build typed semantic comparisons equivalent to `placed-on >= from AND placed-on <= through`. Derive the entity from the target. Use existing semantic expression nodes and stable condition IDs unique within the context. Generate no SQL in Reporting.
2. **Server** starts from the trusted context. The current report context helper returns null. Treat that as an empty starting context and preserve any supplied restrictions and filters. Append only validated report filters to [QueryContext.Filters](https://github.com/Memeticode/abc-dw/blob/1fb5280/src/AbcDw.Core/Semantic/Query/QueryContext.cs). Describe and execute using consistent context. Test with a supplied restriction even though no per-user rule store exists today.
3. **Semantic execution** calculates each measure from the filtered population. Keep the hot-leads numerator and all-calls denominator distinct. Parent and total scopes retain the selected dates. A state share uses the filtered country count even when only one state is visible. Continue using full typed ancestor identities.
4. **Web** renders two labeled date inputs with Apply and Clear above the responsive report in both viewer and preview. Separate edited inputs from applied values. Invalid input shows an inline error and leaves the last applied selection visible. Clear removes the range. No definition write, navigation or save is required.
5. **Page lifecycle** keys reads by saved ID and revision or distinct preview identity, query, node, ancestor path, effective normalized values, applicable semantic version and paging state. On Apply or Clear reset affected pagination and expansions, start at the root and discard late responses for earlier selections. Never mix old numbers with a newly applied caption. Keep independent instances isolated. Unaffected elements may stay visible.
6. **Agent** extends its existing describe and page tools with the same schema, an example and actionable errors. Demonstrate a draft → describe → filtered preview → proposed save. The proposal contains the parameter declaration only. Preserve existing confirmation policy.

### Acceptance data

Reuse the dates in [CallReport.cs](https://github.com/Memeticode/abc-dw/blob/1fb5280/tests/AbcDw.Server.Tests/Reports/CallReport.cs) and [reports.spec.ts](https://github.com/Memeticode/abc-dw/blob/1fb5280/tests/AbcDw.Web.Tests/reports/reports.spec.ts). Call ID equals the March day. Hot calls are 1, 4, 5 and 6.

| Applied period in March 2026 | Metric | Expected geography and detail |
| --- | ---: | --- |
| None or Clear | 10 | US 5 calls, 3 hot. Canada 5 calls, 1 hot. MA has 60% of US calls. |
| 2–6 inclusive | 5 | US 4 calls, 2 hot, 50% hot rate. Canada 1 call, 1 hot, 100% hot rate. |
| 2–6, expand US | 5 | MA has calls 2 and 3, 0% hot. NH has calls 4 and 5, 100% hot. Each state has 50% of US calls. |
| 6–6 | 1 | Only Canada, Ontario, call 6. |
| 11–12 | 0 | Successful empty country table. The metric displays zero. |
| 2–6 with trusted US restriction | 4 | US only. Clearing dates returns 5 US calls. No Canadian rows appear. |

For an additional scoped-total assertion, add a test-only calculation of state calls divided by all filtered calls. NH should be 2/5 globally and 2/4 within US for 2–6. Under the US restriction both shares are 2/4. Verify with page size one. Run the same semantics on PostgreSQL and SQL Server. Seed dates explicitly where an engine fixture differs.

### Review gate

- **Core** covers v1 canonical compatibility, v2 round trips, invalid bindings, invalid values, deterministic filter construction and preservation of trusted conditions.
- **Server and engines** cover saved, preview and agent parity, invalid contracts, concurrent revision changes, stale expansions after a date change, endpoint inclusion and the acceptance table. Verify rejected inputs cause no data read when validation fails before execution.
- **Browser** covers Apply, Clear, invalid input, expansion, pagination, two instances and a deliberately delayed earlier response. Confirm the definition and history are identical before and after interaction. Verify usable controls and readable results at narrow and wide widths.
- **Delivery** includes updated README and agent examples, the v2 fixture alongside v1, regression tests and actual results by suite and database. Record skipped suites explicitly. Capture request count and elapsed time for initial load, Apply and one expansion before proposing caching.

**Stop here.** Leave charting, arbitrary controls, cross-element events, embedding, per-user saved selections, publishing permissions, automatic semantic impact analysis and a visual designer for later decisions. The milestone is complete when a person and the agent can use the same declared range and obtain the same filtered results without rewriting the report.

