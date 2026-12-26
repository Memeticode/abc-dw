# Semantic layer, Milestone D: proposal

Milestone D turns one node of a bound semantic query into one read of the database, on PostgreSQL and on SQL Server, and returns one typed page of rows. This document is the proposal for it. It is written to be reviewed before any of D's code exists.

**Status on 2026-12-26.** Nothing of D is built. Milestone C (binding and planning) is committed as `6057750`. The two statements in this document were run by hand on PostgreSQL 17 and SQL Server 2025 against the ten calls of the fixture, and returned the expected numbers. Two decisions are open, under [Decisions needed](#decisions-needed), and a third is recommended there.

## Contents

1. [What is already decided](#what-is-already-decided)
2. [The way of one request](#the-way-of-one-request)
3. [The read contract under Core/Sql](#the-read-contract-under-coresql)
4. [The states page, as SQL](#the-states-page-as-sql)
5. [Parent and total measures](#parent-and-total-measures)
6. [Exact text](#exact-text)
7. [Key verification](#key-verification)
8. [Reading as the consumer](#reading-as-the-consumer)
9. [What was tried, and what was not](#what-was-tried-and-what-was-not)
10. [Decisions needed](#decisions-needed)
11. [Delivery](#delivery)

## What is already decided

These come from the brief and from the answers given on 2026-12-26. The proposal builds on them and does not reopen them.

| Subject | Decision |
| --- | --- |
| Database role | Reads run as `abcdw_consumer`, through a routine of its own, `up_run_as_consumer`, made by set-up in the pattern of the engineer's routine. An existing database runs Set up once more. Where the routine is missing, the read is refused; a stronger role is never used in its place. The old cube lookups keep reading as they do today. |
| Restrictions | Come from trusted calling code, never from the query. An empty list is valid. Restrictions, filters and population conditions stay three things. No measure is without the restrictions, whatever its scope. |
| Text | Compared exactly on both engines: case counts, spaces at either end count, and empty text is not nothing. This holds for filters, groups, joins on relations, key checks and expansion keys. If SQL Server makes that expensive, the measurements come back before anything is given up. Fixed-width columns are tested on purpose. |
| Key proof | A primary key, or a unique constraint over columns that cannot be empty, proves a key. Anything else is checked as the node is read. The check is its own element of the plan, so another strategy can replace it later without a new compiler. The check and the read must see the same rows; where that cannot be held, a diagnostic is returned. |
| Scope of a request | One request returns one page of one node. Children are read when a row is opened. |
| Surface | A Core entry point and contract tests on both engines. No HTTP route, agent tool or page. |
| Cubes | An attribute that only a cube holds gets a diagnostic. Cube rows are never summed to answer a query. |

## The way of one request

```text
request (node, rows above, offset, limit)
   │
   ▼
restrictions are rebuilt from the caller                    AbcDw.Semantic
   │
   ▼
catalog is read from the database ──► SemanticQuery.Bind    AbcDw.Semantic (Milestone C)
   │                                   plan, or diagnostics
   ▼
the planned node is compiled to a ReadQuery                 AbcDw.Semantic
   │      names relations, columns, joins, conditions,
   │      aggregates, key checks, parameters; no SQL
   ▼
the engine writes one statement and runs it                 engines, through Core/Sql
   │      through up_run_as_consumer
   ▼
typed rows, or the key check that failed
   │
   ▼
QueryPage (columns, rows, identities, children, hasMore)    AbcDw.Semantic
```

Every semantic decision is made before the `ReadQuery` exists: which relation, which joins, what goes into each condition, which measure is worked out once per row and which once per page. An engine sees relations, columns and expressions. It never sees a population, a node or a scope.

The entry point is the one the brief suggests:

```csharp
Task<QueryPage> ExecuteAsync(
    SemanticQuery query,
    QueryContext context,
    QueryPageRequest request,
    SqlContext caller,
    CancellationToken cancellationToken);
```

`QueryPageRequest` holds the node's ID, the identities of the rows above it in order (each with its node's ID and typed key values), an offset and a limit. The root takes an empty list. The states page under US takes one identity, `countries: country = "US"`.

The catalog that binding reads is filled from the database by an adapter, which comes first in D:

- **Relations:** what `DataTransformationController.GetReadableAsync` lists today, which is the tables of transformations, references, and datasets of sources.
- **Keys:** from `GetRelationKeysQuery` and `GetRelationConstraintsQuery`.
- **Readable:** asked with `GetReadRefusalQuery` as the consumer, so a relation the consumer may not read is `DatasetNotReadable` at binding and not an error from the database later.
- **Can be checked:** see [Key verification](#key-verification).

## The read contract under Core/Sql

One new query. The names are proposals.

```csharp
/// Reads one page of rows worked out from a relation and what is joined to it.
public sealed record ReadQuery : ISqlQuery<SqlReadResult>
{
    public required SqlRead Read { get; init; }

    /// What has to hold for the rows to count each thing once. Rows are returned only when all hold.
    public IReadOnlyList<SqlKeyCheck> KeyChecks { get; init; } = [];

    /// Every value the read names, with its kind. No value is written into the statement.
    public IReadOnlyList<SqlParameterValue> Parameters { get; init; } = [];

    public long Offset { get; init; }
    public int Limit { get; init; }          // 1 to GetRowsQuery.MaxLimit; one row more is fetched

    /// Required. Nothing is read as the login AbcDw connects with.
    public required SqlRunAs RunAs { get; init; }
}

public sealed record SqlRead
{
    public required SqlReadSource From { get; init; }         // relation and alias
    public IReadOnlyList<SqlReadJoin> Joins { get; init; }    // keeps every row; relation, alias, pairs of columns
    public SqlReadExpression? Where { get; init; }

    /// Null: a row for each row read. Empty: one row for all of them. Otherwise a row for each group.
    public IReadOnlyList<SqlReadExpression>? GroupBy { get; init; }
    public IReadOnlyList<SqlReadExpression> Aggregates { get; init; }

    /// Other reads that give one row each, whose aggregates the outputs may use.
    public IReadOnlyList<SqlRead> Once { get; init; }

    /// What a row returns, in order. Named by position: c0, c1, ...
    public IReadOnlyList<SqlReadExpression> Outputs { get; init; }
    public IReadOnlyList<SqlReadOrder> OrderBy { get; init; } // an output and a direction; nothing is always last
}

public sealed record SqlKeyCheck(SqlObjectName Relation, IReadOnlyList<SqlColumnName> Columns);

public sealed record SqlReadResult
{
    public IReadOnlyList<SqlReadRow> Rows { get; init; }      // typed values by position
    public bool HasMore { get; init; }
    public SqlKeyCheck? BrokenKey { get; init; }              // set: no rows are returned
}
```

`SqlReadExpression` is a small closed set, each a record of its own:

| Expression | For |
| --- | --- |
| A column of an alias | Fields, join columns, keys |
| A parameter | Stated values, restriction and filter values, the values of the rows above |
| A comparison: equals, not equals, less, less or equal, greater, greater or equal | Conditions. Over text it is exact |
| "Same as": equal, or both nothing | The values of the rows above, where nothing is a value |
| And, or, not | Conditions |
| An aggregate: count, sum, average, minimum, maximum, with an optional condition | Measures. The condition is how a named population narrows a measure without losing the group |
| A division | Calculations. Nothing where the divisor is nothing or zero |
| A group key, an aggregate, or an aggregate of a once-read, by position | Outputs of a grouped read |

That is exactly what a plan of Milestone C can hold (the table under "Finding a query in the data" in the README), and nothing more. There is no way to hand an engine a piece of SQL.

**What an engine decides:** quoting, parameter markers, how text is compared exactly, how "same as" is written, how a conditional aggregate is written, 64-bit counts, the type a division is done in, where nothing sorts, how a page is cut, how the key checks are folded into the statement, and how the statement goes through the routine.

**What it does not decide:** anything about which rows count for what.

## The states page, as SQL

The request: the `states` node of `calls-by-country.query.json`, opened under the row `country = "US"`, with a date filter in the context. The plan for it is in `tests/AbcDw.Core.Tests/Semantic/Binding/Fixtures/calls-by-country.plan.txt`. Calls are mapped to `warehouse.fact_contact` (which has a primary key) and people to `crm.party` (a view, so its key is checked as the node is read).

The brief's recipe, and where each line lands in the statement:

| Recipe | In the statement |
| --- | --- |
| `parent` = authorized calls in the date range and US | The `WHERE` of the read `p` |
| `current` = parent, and any conditions of the state node | The `WHERE` of the read `g` |
| `groups` = current by state, a null state included | `GROUP BY` in `g` |
| `calls` = count of each group | `m0` in `g` |
| `hot` = count of the group's members that are hot leads | `m1` in `g`, a count with a condition |
| `rate` = hot / calls, safely | `c3`, outermost |
| `share` = calls / count(parent), safely | `c4`, outermost, from `g.m0` and `p.m0` |

Parameters, in both statements: 1 the start date of the filter, 2 the country of the row above, 3 the status that makes a hot lead, 4 the limit, 5 the offset.

### PostgreSQL

```sql
SELECT k.k1, r.n, r.c0, r.c1, r.c2, r.c3, r.c4
FROM (
    -- the key check: how many keys of crm.party have more than one row, or are empty
    SELECT (SELECT count(*) FROM (
                SELECT 1 FROM crm.party GROUP BY party_key HAVING count(*) > 1 OR party_key IS NULL
            ) AS broken) AS k1
) AS k
LEFT JOIN (
    SELECT row_number() OVER (ORDER BY g.g0 ASC NULLS LAST) AS n,
           g.g0 AS c0, g.m0 AS c1, g.m1 AS c2,
           g.m1::float8 / NULLIF(g.m0, 0)::float8 AS c3,
           g.m0::float8 / NULLIF(p.m0, 0)::float8 AS c4
    FROM (
        -- current: a row for each state
        SELECT j1.region AS g0,
               count(*) AS m0,
               count(*) FILTER (WHERE t0.outcome = $3) AS m1
        FROM warehouse.fact_contact AS t0
        LEFT JOIN crm.party AS j1 ON j1.party_key = t0.callee_ref
        WHERE t0.made_on >= $1 AND j1.nation IS NOT DISTINCT FROM $2
        GROUP BY j1.region
    ) AS g
    CROSS JOIN (
        -- parent: one row, for the row above
        SELECT count(*) AS m0
        FROM warehouse.fact_contact AS t0
        LEFT JOIN crm.party AS j1 ON j1.party_key = t0.callee_ref
        WHERE t0.made_on >= $1 AND j1.nation IS NOT DISTINCT FROM $2
    ) AS p
) AS r ON k.k1 = 0 AND r.n > $5 AND r.n <= $5 + $4 + 1
ORDER BY r.n;
```

### SQL Server

```sql
SELECT k.k1, r.n, r.c0, r.c1, r.c2, r.c3, r.c4
FROM (
    SELECT (SELECT COUNT_BIG(*) FROM (
                SELECT 1 AS one FROM crm.party GROUP BY party_key HAVING COUNT_BIG(*) > 1 OR party_key IS NULL
            ) AS broken) AS k1
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY CASE WHEN g.g0 IS NULL THEN 1 ELSE 0 END,
                                       g.g0 COLLATE Latin1_General_100_BIN2 ASC) AS n,
           g.g0 AS c0, g.m0 AS c1, g.m1 AS c2,
           CAST(g.m1 AS float) / NULLIF(CAST(g.m0 AS float), 0) AS c3,
           CAST(g.m0 AS float) / NULLIF(CAST(p.m0 AS float), 0) AS c4
    FROM (
        SELECT MIN(j1.region) AS g0,
               COUNT_BIG(*) AS m0,
               COUNT_BIG(CASE WHEN t0.outcome = @p3 COLLATE Latin1_General_100_BIN2
                               AND LEN(t0.outcome + N'.') = LEN(@p3 + N'.') THEN 1 END) AS m1
        FROM warehouse.fact_contact AS t0
        LEFT JOIN crm.party AS j1 ON j1.party_key = t0.callee_ref
        WHERE t0.made_on >= @p1
          AND ((j1.nation IS NULL AND @p2 IS NULL)
               OR (j1.nation = @p2 COLLATE Latin1_General_100_BIN2 AND LEN(j1.nation + N'.') = LEN(@p2 + N'.')))
        GROUP BY j1.region COLLATE Latin1_General_100_BIN2, LEN(j1.region + N'.')
    ) AS g
    CROSS JOIN (
        SELECT COUNT_BIG(*) AS m0
        FROM warehouse.fact_contact AS t0
        LEFT JOIN crm.party AS j1 ON j1.party_key = t0.callee_ref
        WHERE t0.made_on >= @p1
          AND ((j1.nation IS NULL AND @p2 IS NULL)
               OR (j1.nation = @p2 COLLATE Latin1_General_100_BIN2 AND LEN(j1.nation + N'.') = LEN(@p2 + N'.')))
    ) AS p
) AS r ON k.k1 = 0 AND r.n > @p5 AND r.n <= @p5 + @p4 + 1
ORDER BY r.n;
```

### How to read either one

- **`k` is one row, always.** It holds one count for each key check. The page `r` is joined to it only where every count is zero. So a broken key gives back the row of `k` with nothing beside it, and a sound key over an empty page gives back the same row with `k1 = 0`. The two cannot be mistaken for each other.
- **`g` is the node's rows.** A named population is a condition inside the count, so a state with no hot leads keeps its row and shows zero.
- **`p` is one row, with its own `WHERE`.** It does not reuse `g`. Here the two conditions happen to be the same, because the state node has no filter of its own; with one, it would be in `g` and not in `p`.
- **`r` numbers the rows after grouping** and the page is cut on that number, so every denominator is worked out over all rows and never over a page.
- **One row more than the limit is asked for.** If it comes, there is more, and it is dropped.
- **A join keeps every row.** A call with no person has a null country and a null state, and is a group of its own.
- **Columns are named by position.** `c0`… are mapped back to output IDs by the compiler; no output ID or semantic name is in the statement.

### What the two returned

Both engines, same seed (the ten calls of `calls-by-country.rows.json`):

| Request | Returned |
| --- | --- |
| States under US | MA 3 / 1 / 0.3333 / 0.6 and NH 2 / 2 / 1 / 0.4 (calls / hot / rate / share of parent) |
| States under CA | ON 5 / 1 / 0.2 / 1 |
| States under US, limit 1, offset 1 | NH alone, share still 0.4 |
| The same, after a second row for person 1 was put into `crm.party` | The row of `k` with `k1 = 1`, and no data |

These match the brief's acceptance table.

## Parent and total measures

A measure in a plan says whether it is worked out once for each row of the node or once for all of them (`PlannedMeasure.IsPerRow`), and carries its own members. The compiler follows that and nothing else.

| Scope | Members (from Milestone B) | Where it goes |
| --- | --- | --- |
| `current` | The row's own members | An aggregate in `g` |
| `current`, of a named population | The row's members that meet the population's condition | An aggregate in `g` with that condition |
| `parent` | The members of the row above: the values of every row above are kept, and this node's population, filter and segments are left out | A once-read, with its own `WHERE` |
| `total` | The node's members with every row-above value cleared; start, populations, restrictions, filters and the node's filter kept | A once-read, with its own `WHERE` |

Rules that follow:

- **Each once-read states its whole condition.** A total is never made by dropping a `GROUP BY` from a read that is already narrowed to US: Canada would be gone. It reads from the source again, without the row-above values.
- **Restrictions are in every `WHERE`**, of `g` and of every once-read. The compiler takes them from the plan's membership, where their origin is marked, and has no path that leaves them out.
- **Once-reads with the same members are one read.** Two measures over the parent become two aggregates of one `p`.
- **Averages are recomputed.** `average(duration)` over the parent is `avg` over the parent's calls, never an average of the states' averages.
- **A division is done last**, in double precision on both engines, with `NULLIF` on the divisor. Counts are 64-bit (`COUNT_BIG` on SQL Server). Integers are widened before they are averaged or divided, since SQL Server would otherwise give back an integer.
- **A summary over no members** is `GroupBy` empty: one row, count zero, the rest nothing. A grouped read over no members is no rows, and the row of `k` alone comes back.

The brief's two other share tests fall out of this: MA's share of the total is 3 of 10 with no root filter, 3 of 5 with a root filter on US (the filter is kept, the row-above value is cleared), and with only the state node filtered to MA, the parent share stays 3 of 5 while the total share is 3 of 3, since the node's filter is kept in a total and left out of a parent.

## Exact text

**PostgreSQL.** Over `text` and `varchar` under an ordinary (deterministic) collation, `=`, `GROUP BY` and `IS NOT DISTINCT FROM` already compare every character, so the statement above is exact as written. Two things are not covered by that and are not yet tried:

- A column under a nondeterministic collation (an ICU collation made to ignore case) would compare loosely. The engine would compare under `COLLATE "C"` to rule that out, as reference checks already do (`PostgresSqlDbController.Checks.cs`).
- Text order would use `COLLATE "C"` as well, so both engines order by the number of each character.

**SQL Server.** `=` ignores case under most collations and always ignores spaces at the end. The statement above compares under the binary collation `Latin1_General_100_BIN2` and compares lengths with a character put at the end (`LEN` alone drops trailing spaces). A group is told by the same two things. Run against rows made for it:

| Tried | Returned |
| --- | --- |
| Country `us`, and country `US ` (a space at the end) | No rows |
| Status `HOT` as the hot-lead value | Zero hot leads |
| States `MA`, `MA ` and `ma` | Three rows |
| A call with no person, under a null country | One row with a null state |

AbcDw's SQL Server engine already has an idiom for the same need, in the checks of references: `(x + NCHAR(0)) COLLATE Latin1_General_100_BIN2` (`SqlServerSqlDbController.Checks.cs`, with the collation named once in `SqlServerSqlDbController.Rows.cs`). It is one expression where the statement above uses two, and it also orders `MA` before `MA `, which the statement above does not yet settle. I would write D's SQL Server text with that idiom unless the measurement below says otherwise. It was not the form run for this proposal.

**Cost.** Either form compares an expression, so an index on the column cannot be sought by it. A plain `=` on the column beside the exact one would let SQL Server seek first and compare exactly after, since everything exactly equal is also loosely equal. None of this is measured. The first slice measures filter, group and join on about a million rows, with and without an index, in three forms (plain `=`, exact alone, plain and exact together), and the numbers come back before the second slice.

**Fixed-width columns.** `character(n)` on PostgreSQL and `char(n)`/`nchar(n)` on SQL Server pad a value with spaces, and the two engines disagree about whether the padding is there when the value is read. See the third decision below.

## Key verification

A planned node lists a key check for each relation it reads (`PlannedKeyCheck`), each with how it is known (`KeyProof`):

| Proof | What the compiler does |
| --- | --- |
| `EnforcedByDatabase` | Nothing. `warehouse.fact_contact` above has no check in the statement. |
| `CheckedAtExecution` | Adds a `SqlKeyCheck` to the `ReadQuery`. The engine folds it into the statement as one count in `k`. |

So the check and the read are one statement, and the page is withheld by the statement itself when a check fails. There is no window between "checked" and "read", and no code path where rows arrive before the check has been looked at. A failed check comes back as `BrokenKey`, and the caller gets a diagnostic that names the entity; table and column names stay in the diagnostic's `Physical` part, as in Milestone C.

**Cost, as flagged.** The check reads every key of the relation on every page. For the view `crm.party` that is a full read of the view each time a row is opened. Correctness comes first for now. Because the check is a `ReadQuery` element chosen from a `KeyProof`, each later strategy is a new proof value and a branch in one place of the compiler: a managed view that hands a proven key on, a key validated at refresh, a result kept for a published revision of a dataset. Neither the plan nor the engines change shape for those.

**Seeing the same rows.** One statement is one snapshot on PostgreSQL. It is not on SQL Server as AbcDw sets a database up today; that is the first decision below. A relation whose rows come from another server is the second.

## Reading as the consumer

`up_run_as_consumer` is made by set-up with the existing `CreateRunAsRoutineCommand`, given a new `SqlRunAs` for `abcdw_consumer` beside `AbcDwRoles.UserSql`. Each engine already knows how to make and use such a routine:

| | PostgreSQL | SQL Server |
| --- | --- | --- |
| The routine | A function owned by the role, which runs a statement handed to it as text | A procedure that runs as a user nobody signs in as, which has the role and nothing else |
| Values | Sent as an array of text; each `$n` of the statement reads its element back as its kind | Handed over in a temporary table and taken back as variables of their own types |
| Result | `SETOF record`, with the columns named by the caller | The statement's own result |

What D adds on top:

- **The routine is required.** `RunAs` on a `ReadQuery` cannot be null. Before the first read, `RunAsRoutineExistsQuery` is asked; where the routine is missing the answer is a refusal that says to run Set up, and nothing is read.
- **No fallback.** If the consumer may not read a relation, the read fails. The catalog adapter asks that question at binding (`GetReadRefusalQuery`), so the usual answer is the diagnostic `DatasetNotReadable`.
- **Who asked is kept apart from whose rights are used.** The `SqlContext` of the caller says who asked. The database only ever sees the consumer's rights.
- **Old lookups are untouched.** Entity and cube lookups keep reading as they do. Moving them behind the same routine is noted as wanted, and is not in D.

The statements above were run directly, as the administrator login of each throwaway container, to look at their shape and their answers. They have not yet been run through a consumer routine, since none exists. The engineer's routine runs statements of the same kind today on both engines, so I expect no surprise, and the first slice proves it.

## What was tried, and what was not

Tried, on throwaway containers (PostgreSQL 17, SQL Server 2025), since removed:

- The states page on both engines: the values, paging, and a broken key.
- Exact text on SQL Server: filter, conditional count, group, and a null group.

Not tried:

- Either statement through a run-as routine.
- Exact text on PostgreSQL beyond what the fixture shows, and nondeterministic collations.
- Fixed-width columns on either engine.
- The cost of exact text on SQL Server.
- Whether a key check and a read through `postgres_fdw` share one snapshot on the far server.
- Member nodes, an ungrouped summary, totals, a related child (Customer → Orders), and composite keys as SQL. Their shape follows from the contract, and they are slices 1, 3 and 4.
- Cancellation, timeouts, and stale paths.

## Decisions needed

### 1. SQL Server: one snapshot for one statement

On SQL Server a statement sees one snapshot only when the database has `READ_COMMITTED_SNAPSHOT` on. Nothing in AbcDw turns it on. Without it, the key check and the read inside one statement can see different committed rows while a load is running.

| Option | What it means |
| --- | --- |
| **A. Set up turns it on (recommended)** | One `ALTER DATABASE` at set-up, for AbcDw's own database. Readers stop blocking writers and the other way round, which also helps every other read. Turning it on needs a moment with no other connection to the database, and from then on the server keeps earlier versions of changed rows for as long as a read needs them. D refuses a read that needs a runtime key check while the setting is off, and says to run Set up. |
| B. Leave the database alone | Reads that need a runtime key check are refused on SQL Server, always. Only relations with a key the database holds can be asked. |
| C. Wrap each read in a snapshot transaction | Needs `ALLOW_SNAPSHOT_ISOLATION`, which is also a database setting, so it saves nothing over A and adds a transaction to every read. |

It changes a setting of the whole database, so it is yours to decide.

### 2. Relations whose rows come from another server

A snapshot here does not reach a server over there. A dataset read through `tds_fdw`, or through a linked server on SQL Server, is read twice by the statement (once for the check, once for the rows), and the far server may have changed in between.

Recommended: the catalog adapter marks those `CanCheckKeys = false`. An entity mapped to one then binds to `UnprovenKey`, with a message that says why, until one of the later strategies gives it a proof. For `postgres_fdw` I expect both reads of one statement to share a snapshot on the far server; I would prove that by experiment in the first slice and allow it only if it holds.

The cost of this recommendation is real: on a PostgreSQL warehouse, entities mapped straight to SQL Server source datasets cannot be queried in D. An entity mapped to a transformation's table, which has a key, can.

### 3. Fixed-width text columns (recommended, for your confirmation)

A `char(5)` column that was given `MA` holds `MA` and three spaces. SQL Server returns the spaces. PostgreSQL treats them as not there when comparing and drops them when the value becomes `text`.

Recommended: padding is not data. On both engines a fixed-width column is read with the spaces at its end removed, so `MA` in a `char(5)` equals the value `MA`, groups with it, and joins to it. Nothing is lost, since a fixed-width column cannot tell a value that ends in spaces from padding anyway. This needs the catalog to say that a column is fixed-width, which `CatalogColumn` does not say today.

The other way is to refuse a fixed-width column for a text field with a diagnostic. It is simpler and stricter, and keys in source systems are often `char(n)`.

## Delivery

The brief's four slices, each on both engines, each a review of its own. Contract tests go under `tests/engines/AbcDw.Engine.ContractTests/Semantic/` and are registered in both engine test projects. They seed the fixture's calls and people, install the mappings, and read through `ExecuteAsync`.

| Slice | Holds | Proves |
| --- | --- | --- |
| 1 | `up_run_as_consumer` in set-up. The catalog adapter. `ReadQuery` with columns, conditions, joins, order, page, key checks. `ExecuteAsync` for member nodes. | `hot-leads.query.json` returns the four hot calls. Refusal without the routine. A broken key withholds rows. Exact text, fixed-width columns, and the SQL Server measurements. The `postgres_fdw` experiment. |
| 2 | Grouping and per-row aggregates, with conditions. | Countries: US 5 / 3 / 0.6 and CA 5 / 1 / 0.2. A group with no hot leads shows zero. A null group. |
| 3 | Once-reads, divisions, grouped filters, the summary row. | All calls: 10 / 4 / 0.4. Total share 0.3, then 0.6 under a root filter. State node filtered to MA: parent share 0.6, total share 1. A summary over nothing. Averages recomputed. |
| 4 | Opening a row: rows-above values, forged and stale paths, related children. | US → states, CA → states, US → MA → calls 1, 2, 3. Customer → Orders. Paging states one at a time. Restrictions hold in every scope. Parity of both engines. |

Each review comes with the commands run, the engine versions, the results and skips, and the generated SQL for that slice's requests with parameter kinds and no values.

**Not in D:** HTTP routes, agent tools, pages, choosing a cube, caching, moving the old lookups behind the consumer routine, and the two fixes the brief tracks apart (the mapping dialog dropping inherited fields on save; definition edits that leave stored column types stale).
