# Semantic layer, Milestone D

Milestone D turns one node of a bound semantic query into one read of the database, on PostgreSQL and on SQL Server, and returns one typed page of rows. This document began as the proposal for it, written to be reviewed before any of D's code existed. It now also records what was decided and what each slice built.

**Status on 2026-12-26.** The proposal was approved with amendments, which are under [Decisions](#decisions). All four slices are built and verified on both engines: see [D1 as built](#d1-as-built), [D2 as built](#d2-as-built), [D3 as built](#d3-as-built) and [D4 as built](#d4-as-built). The statements shown in those sections are the ones the engines write now, after they were [made shorter](#shorter-statements) on 2026-12-27. The [numeric policy](#numeric-policy) was agreed before D2 and tried on both engines as its first step.

| Slice | Holds | State |
| --- | --- | --- |
| D1 | Reading as the consumer, one view of the data, the catalog read from the database, member queries, key verification, text benchmarks | Built |
| D2 | Grouping, conditional aggregation, current measures, division between current measures | Built |
| D3 | Total measures, division across scopes, summaries, averages. Parent measures have no row to stand under until D4. | Built |
| D4 | Opening a row, following relationships, paging, parity of both engines | Built |

Sections 2 to 9 are the proposal as it was reviewed. Where D1 came out differently, the section says so and [D1 as built](#d1-as-built) has what is there.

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
10. [Decisions](#decisions)
11. [Delivery](#delivery)
12. [D1 as built](#d1-as-built)
13. [Numeric policy](#numeric-policy)
14. [D2 as built](#d2-as-built)
15. [D3 as built](#d3-as-built)
16. [Shorter statements](#shorter-statements)
17. [D4 as built](#d4-as-built)

## What is already decided

These come from the brief and from the answers given on 2026-12-26. The proposal builds on them and does not reopen them.

| Subject | Decision |
| --- | --- |
| Database role | Reads run as `abcdw_consumer`, through a routine of its own, `up_run_as_consumer`, made by set-up in the pattern of the engineer's routine. An existing database runs Set up once more. Where the routine is missing, the read is refused; a stronger role is never used in its place. The old cube lookups keep reading as they do today. |
| Restrictions | Come from trusted calling code, never from the query. An empty list is valid. Restrictions, filters and population conditions stay three things. No measure is without the restrictions, whatever its scope. |
| Text | Compared exactly on both engines: case counts, spaces at either end count, and empty text is not nothing. This holds for filters, groups, joins on relations, key checks and expansion keys. If SQL Server makes that expensive, the measurements come back before anything is given up. Fixed-width columns are tested on purpose. |
| Key proof | A primary key or a unique constraint over columns of the key proves it, where every column of the key is one that cannot be empty: a key on `id` alone is no proof for `[id, secondary_id]` while `secondary_id` may be empty. Anything else is checked as the node is read. The check is its own element of the plan, so another strategy can replace it later without a new compiler. The check and the read must see the same rows; where that cannot be held, a diagnostic is returned. |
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

One new query. The block below is the contract as it is built so far: D1's `Read`, `KeyChecks`, `Values`, `Limit`, `Offset` and `RunAs`, and D2's `GroupBy` with the aggregates and the division among the expressions. D3's values worked out once, each from rows of its own, are the last two records.

```csharp
/// Reads one page of rows worked out from a relation and what is joined to it, as a role,
/// after making sure of the keys the rows are counted by.
public sealed record ReadQuery : ISqlQuery<SqlReadResult>
{
    public required SqlRead Read { get; init; }

    /// What has to hold for the rows to count each thing once. Rows are returned only when all hold.
    public IReadOnlyList<SqlKeyCheck> KeyChecks { get; init; } = [];

    /// Every value the read names, with its kind. No value is written into the statement.
    public IReadOnlyList<SqlReadValue> Values { get; init; } = [];

    public required int Limit { get; init; }     // 1 to GetRowsQuery.MaxLimit; one row more is fetched
    public long Offset { get; init; }

    /// Required. Nothing is read as the login AbcDw connects with.
    public required SqlRunAs RunAs { get; init; }
}

public sealed record SqlRead
{
    public required SqlReadSource From { get; init; }               // relation and alias
    public IReadOnlyList<SqlReadJoin> Joins { get; init; } = [];    // keeps every row; relation, alias, condition
    public SqlReadExpression? Where { get; init; }

    /// Null: a row for each row read. Empty: one row for all of them. Otherwise a row for each group.
    public IReadOnlyList<SqlReadExpression>? GroupBy { get; init; }

    /// What a row returns, in order: what is shown, then what tells a row apart and is not shown.
    /// In a grouped read: one of GroupBy, a SqlReadAggregate, or a SqlReadDivision of two.
    public required IReadOnlyList<SqlReadExpression> Outputs { get; init; }
    public IReadOnlyList<SqlReadOrder> OrderBy { get; init; } = []; // an output by its place, and a direction; nothing is always last

}

public sealed record SqlReadAggregate(SqlReadAggregateFunction Function, SqlReadExpression? Of = null, SqlReadExpression? When = null);
public sealed record SqlReadDivision(SqlReadExpression Numerator, SqlReadExpression Denominator);

/// The rows a value is worked out from once, and the value: read by themselves, under their own condition.
public sealed record SqlReadRows(SqlReadSource From, IReadOnlyList<SqlReadJoin> Joins, SqlReadExpression? Where);
public sealed record SqlReadOnce(SqlReadRows Over, SqlReadAggregate Aggregate);

public sealed record SqlKeyCheck(SqlReadSource Relation, IReadOnlyList<SqlReadColumn> Columns);
public sealed record SqlReadValue(string Name, SqlDataKind Kind, object? Value);

public sealed record SqlReadResult
{
    public required IReadOnlyList<IReadOnlyList<object?>> Rows { get; init; }  // typed values by place
    public bool HasMore { get; init; }
    public int? BrokenKeyCheck { get; init; }                                  // set: no rows are returned
}

/// The statement a read would run, as text, with the kinds of its values and no value.
public sealed record GetReadStatementQuery(ReadQuery Read) : ISqlQuery<SqlReadStatementText>;
```

`SqlReadExpression` is a small closed set, each a record of its own:

| Expression | For |
| --- | --- |
| A column of an alias, which says whether it is of a fixed width | Fields, join columns, keys |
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

> **As built in D1, and made shorter since.** SQL Server compares, groups and orders text through the idiom of the reference checks. PostgreSQL compares and groups it as it is, which is exact there, and orders it under `COLLATE "C"`: see [Shorter statements](#shorter-statements). Equality with a value is asked both ways, after the measurements. Fixed-width columns were decided and are read without their filling. See [D1 as built](#d1-as-built).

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

> **As built in D1.** As proposed: one count for each check in the one row of `k`, in the statement that reads the rows. A dataset of another PostgreSQL can be checked, by experiment. One of a SQL Server cannot, and is not read.

A planned node lists a key check for each relation it reads (`PlannedKeyCheck`), each with how it is known (`KeyProof`):

| Proof | What the compiler does |
| --- | --- |
| `EnforcedByDatabase` | Nothing. `warehouse.fact_contact` above has no check in the statement. |
| `CheckedAtExecution` | Adds a `SqlKeyCheck` to the `ReadQuery`. The engine folds it into the statement as one count in `k`. |

So the check and the read are one statement, and the page is withheld by the statement itself when a check fails. There is no window between "checked" and "read", and no code path where rows arrive before the check has been looked at. A failed check comes back as `BrokenKey`, and the caller gets a diagnostic that names the entity; table and column names stay in the diagnostic's `Physical` part, as in Milestone C.

**Cost, as flagged.** The check reads every key of the relation on every page. For the view `crm.party` that is a full read of the view each time a row is opened. Correctness comes first for now. Because the check is a `ReadQuery` element chosen from a `KeyProof`, each later strategy is a new proof value and a branch in one place of the compiler: a managed view that hands a proven key on, a key validated at refresh, a result kept for a published revision of a dataset. Neither the plan nor the engines change shape for those.

**Seeing the same rows.** One statement is one snapshot on PostgreSQL. It is not on SQL Server as AbcDw sets a database up today; that is the first decision below. A relation whose rows come from another server is the second.

## Reading as the consumer

> **As built in D1.** As proposed, and the statements have now run through the consumer's routine on both engines. On PostgreSQL the consumer is let to make objects in `transform` only for the moment the function is made its own, since PostgreSQL gives a function to a role only where the role may make one.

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

> **Since D1.** Of what this section lists as not tried, these now are: both engines through the consumer's routine, exact text on PostgreSQL, fixed-width columns on both, the cost of exact text on SQL Server, the experiment with `postgres_fdw`, and member nodes. What is still open is at the end of [D1 as built](#d1-as-built).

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

## Decisions

The proposal put three things for a decision. All three were decided on 2026-12-26, with amendments, and the verdict was: approve Milestone D with the amendments, proceed with D1, and add no further abstraction at this stage.

### 1. SQL Server: one view of the data for one statement

Approved: AbcDw turns `READ_COMMITTED_SNAPSHOT` on, with these rules.

| Database | What happens |
| --- | --- |
| New to AbcDw | Turned on when it is set up. |
| Set up before, already on | Nothing. |
| Set up before, off | The change is shown on its own on the Administration page, and an administrator confirms it. |
| Cannot be turned on | A read that needs it says so, with what to do. |

No connection is ended to turn it on. And it is a prerequisite of the whole new SQL Server read path, not only of a runtime key check: a share's numerator and its denominator are read twice from the same rows even where every key is the database's own.

### 2. Datasets whose rows come from another server

Approved.

| Source | Queries |
| --- | --- |
| A transformation's table or a reference, with a key the database holds | Read |
| A view of this database | Read, with its key checked as it is read |
| Another PostgreSQL, through `postgres_fdw` | Read, with its key checked, after the experiment through AbcDw's own connection, which D1 did |
| A SQL Server, through `tds_fdw` or a linked server | Not read at first: the diagnostic says to load the dataset into a table with a transformation and to map the entity to that table |

### 3. Fixed-width text columns

Approved: the spaces a fixed-width column is filled with are no part of its value.

| In the database | Value |
| --- | --- |
| `CHAR(5)` holding `MA` and three spaces | `MA` |
| `VARCHAR(5)` holding `MA` and three spaces | `MA` and three spaces |
| `VARCHAR(5)` holding `MA` | `MA` |

It holds for what is shown, for filters, groups, joins, the order of rows, the identities a row is opened by, and key checks. The catalog says which columns are of a fixed width.

### Amendments

| | Amendment | Where it lands |
| --- | --- | --- |
| A | Text that differs only in capitals or in spaces at the end has one order, proven by paging `MA`, `MA `, `MA  `, `ma` one at a time and getting each once. | D1 for the order of member rows and at the level of the read. D2 for rows of segment values. |
| B | An explicit numeric policy before division is built: exact decimal arithmetic for integers and decimals where practical, floating point for approximate inputs. | [Agreed](#numeric-policy), and built with D2. |
| C | What tells a row apart travels to the page whether or not it is shown, and is no column of the report. | D1. |
| D | Knowing the key of a row above gives no leave to open it. Each row above is established to be in its authorized members before rows below it are returned, and an empty page is told from a path that is not valid. | The contract tells the two apart from D1 on (`InvalidPath` is a failure, an empty page is a page). Establishing each row above comes with opening a row, in D4. Until then no page under a row is read at all. |
| | Division between measures of the row itself comes with D2, and across scopes with D3. | D2, D3. |

## Delivery

The brief's four slices, each on both engines, each a review of its own. D2 gets division between measures of the row itself, so that it can prove the hot rates it lists, and D3 division across scopes. Contract tests go under `tests/engines/AbcDw.Engine.ContractTests/Semantic/` and are registered in both engine test projects. They seed the fixture's calls and people, install the mappings, and read through `ExecuteAsync`.

| Slice | Holds | Proves |
| --- | --- | --- |
| 1 | `up_run_as_consumer` in set-up. The catalog adapter. `ReadQuery` with columns, conditions, joins, order, page, key checks. `ExecuteAsync` for member nodes. | `hot-leads.query.json` returns the four hot calls. Refusal without the routine. A broken key withholds rows. Exact text, fixed-width columns, and the SQL Server measurements. The `postgres_fdw` experiment. |
| 2 | Grouping and per-row aggregates, with conditions. Division between measures of the row itself. | Countries: US 5 / 3 / 0.6 and CA 5 / 1 / 0.2. A group with no hot leads shows zero. A null group. |
| 3 | Once-reads, division across scopes, grouped filters, the summary row. | All calls: 10 / 4 / 0.4. Total share 0.3, then 0.6 under a root filter. State node filtered to MA: parent share 0.6, total share 1. A summary over nothing. Averages recomputed. |
| 4 | Opening a row: rows-above values, forged and stale paths, related children. | US → states, CA → states, US → MA → calls 1, 2, 3. Customer → Orders. Paging states one at a time. Restrictions hold in every scope. Parity of both engines. |

Each review comes with the commands run, the engine versions, the results and skips, and the generated SQL for that slice's requests with parameter kinds and no values.

**Not in D:** HTTP routes, agent tools, pages, choosing a cube, caching, moving the old lookups behind the consumer routine, and the two fixes the brief tracks apart (the mapping dialog dropping inherited fields on save; definition edits that leave stored column types stale).

## D1 as built

D1 reads the members of the root node of a query, on both engines, through the Core entry point, as the consumer. Everything else of a query is still found in the data and planned, and is answered with the failure `NotReadYet` until its slice.

### What is there

| Part | What it does |
| --- | --- |
| The consumer's routine | `transform.up_run_as_consumer`, made by set-up as the engineer's is. A database set up before lacks only it, says so as a missing `abcdw_consumer` on the Administration page, and setting up again makes it and nothing else. Without it nothing is read. |
| One view of the data | `GetSnapshotReadsQuery` and `EnableSnapshotReadsCommand` in Core/Sql. Set-up turns it on for a database new to AbcDw. For one set up before, the Database card of the Administration page shows it as its own change with a confirmation, through `POST /api/administration/database/snapshot-reads/enable`. A `ReadQuery` is refused while it is off. |
| `ReadQuery` | The contract [above](#the-read-contract-under-coresql), written by one writer in the core with a handful of pieces from each engine. `GetReadStatementQuery` gives its statement as text. |
| The catalog | Read from the database for each page: what a query may read as AbcDw has it registered, the columns as they are now, with which are of a fixed width, the keys the database holds, whether the consumer can read each relation, and whether a key can be checked there. |
| The compiler | One planned node to one `ReadQuery`. It takes every condition of the plan's membership as it stands. |
| `SemanticController.ExecuteAsync` | Describes, binds, compiles, reads, and gives a `QueryPage` or the page that says why not. `GetStatementAsync` gives the statement it would run. |

### The hot-leads page, as each engine writes it

The fixture `hot-leads.query.json`, with a restriction on the country that the calling code requires. Calls are in `reference.contact`, which has a primary key. People are the dataset `source_crm.party`, a view, so their key is checked in the statement. The values are parameters, named and never written: `p0` the status that makes a hot lead, `p1` the country the application requires, `p2` how many rows to skip, `p3` the most rows to return.

PostgreSQL:

```sql
-- values: p0 String, p1 String, p2 Int64, p3 Int64
SELECT k.k0::bigint, r.n::bigint, r.c0::bigint, r.c1::text
FROM (
    SELECT (SELECT count(*) FROM (SELECT 1 AS one FROM "source_crm"."party" AS k GROUP BY k."party_key" HAVING count(*) > 1 OR count(k."party_key") < count(*)) AS broken) AS k0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY t0."contact_key") AS n,
           t0."contact_key" AS c0,
           j1."full_name" AS c1
    FROM "reference"."contact" AS t0
        LEFT JOIN "source_crm"."party" AS j1 ON j1."party_key" = t0."callee_ref"
    WHERE t0."outcome" = @p0 AND j1."nation" = @p1
) AS r ON k.k0 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
```

SQL Server:

```sql
-- values: p0 String, p1 String, p2 Int64, p3 Int64
SELECT k.k0, r.n, r.c0, r.c1
FROM (
    SELECT (SELECT COUNT_BIG(*) FROM (SELECT 1 AS one FROM [source_crm].[party] AS k GROUP BY k.[party_key] HAVING COUNT_BIG(*) > 1 OR COUNT_BIG(k.[party_key]) < COUNT_BIG(*)) AS broken) AS k0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY t0.[contact_key]) AS n,
           t0.[contact_key] AS c0,
           j1.[full_name] AS c1
    FROM [reference].[contact] AS t0
        LEFT JOIN [source_crm].[party] AS j1 ON j1.[party_key] = t0.[callee_ref]
    WHERE t0.[outcome] = @p0 AND (t0.[outcome] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 AND j1.[nation] = @p1 AND (j1.[nation] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
) AS r ON k.k0 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
```

Both are kept under `tests/engines/AbcDw.Engine.ContractTests/Semantic/Statements` and compared with what the engine writes each time the tests run. Before a statement runs, it is handed to the consumer's routine: on PostgreSQL each `@pN` becomes an element of the routine's arguments read back as its kind, and on SQL Server the values arrive as variables of their own types.

How to read it, where it differs from the proposal's statement:

- **Text is exact in the shortest way each engine allows.** PostgreSQL compares text character for character by itself, so its conditions are plain. SQL Server puts a character that comes before every other at the end of both sides and compares under the binary collation `Latin1_General_100_BIN2`, which is what AbcDw's checks of references already did. It makes spaces at the end count and orders `MA` before `MA `, which the proposal's two-part form did not settle.
- **On SQL Server, equality with a value is asked twice**, once as the column itself compares and once exactly. What is exactly equal is also equal the first way, so the rows are the same, and the first is what an index on the column answers. The measurements below are why. It is the one place where a statement is longer than being right needs.
- **The key check counts a group that has a row with nothing in a key column** by setting the count of filled values against the count of rows, since a column that is grouped by an expression cannot be named by itself.
- **What tells a row apart is an output like any other**, after what is shown. Here the call's ID is shown, so nothing is added. A query that shows only the person and the status gets the ID as a third output, which the page gives as the row's identity and not as a column.

### What was run

Engines: PostgreSQL 17 and SQL Server 2025 (RTM-CU11), in the containers the engine tests start.

| Request | Returned, on both engines |
| --- | --- |
| The hot leads | Calls 1, 4, 5, 6, each with the person called, and the call's ID as the row's identity |
| The same, three rows at a time | 1, 4, 5 with more to come, then 6 with none |
| All calls, showing the person and the status and not the ID | Twelve rows in the order of the ID, the ID in each row's identity and in no column; one at a time, each call on one page |
| Ordered by the person, the largest first | A call to nobody and a call to someone who is not among the people come last, and keep their rows |
| With a restriction to US, with a filter from the fifth, with both | 1, 4, 5; then 5, 6; then 5 |
| A status `HOT`, `hot ` or ` hot` | No hot lead |
| A country `us` or `US ` | Nobody |
| The status in a `char(8)` column | The same four hot leads, read as `hot` |
| A second row for a person, or a person with no key | `KeyDoesNotHold`, naming the entity, no rows; a query that does not read the people is still read |
| The consumer's routine dropped | `ConsumerReadsNotSetUp`, no rows, and nothing read as the login |
| On SQL Server, with `READ_COMMITTED_SNAPSHOT` off | `SnapshotReadsOff`, no rows, until it is turned on |
| Rows above the root, a row above too few, a value of another kind | `InvalidPath`, which is another thing than the page with no rows a filter on a country nobody is in gives |

At the level of the read, on both engines: `MA`, `MA `, `MA  ` and `ma` are four values in filters and in order, and paging them one at a time, either way, gives each once with nothing last; a `char(5)` column joins, filters, orders and passes a key check as what was put in; a repeated key and a missing key each withhold every row and say which check failed.

### The experiment with another PostgreSQL

Through a connection and a dataset made as AbcDw makes them, and through the consumer's routine: one statement counted the rows of the dataset, waited two seconds, and counted them again, while a row was added at the other server after 0.7 seconds. It returned `2,2`. The next statement returned `3,3`. So one statement here is one moment over there, and a key of such a dataset can be checked. An entity mapped to a dataset of the other server was then read with its key checked there, and a second row for a key at the other server withheld the rows.

For a SQL Server reached through `tds_fdw` or a linked server, the engines say that what a statement reads twice is not of one moment, and the catalog then says the key cannot be checked. That an entity mapped to such a dataset gets `UnprovenKey` is tested in the core, against a catalog that says so. It is not tested end to end against a second SQL Server.

### SQL Server at a million rows

One million calls and one hundred thousand people in SQL Server 2025 in a container with twelve cores and 12 GB, warm, one caller. Each case ran six times, the first set aside. Median of the rest, in milliseconds.

| Case | No index | With indexes |
| --- | --- | --- |
| Filter a text column for a value 0.1 % of rows have: as the column compares | 37 | 4 |
| The same, exactly | 72 | 138 |
| The same, both ways together, as D1 writes it | 50 | 4 |
| Filter for a value 20 % of rows have: as the column compares | 42 | 23 |
| The same, exactly | 51 | 143 |
| The same, both ways together | 58 | 38 |
| Group by status: as the column compares (three groups, which is wrong) | 46 | 193 |
| Group by status, exactly (five groups) | 61 | 50 |
| Join calls to people on an integer key | 70 | 45 |
| Join on a text key: as the column compares | 150 | 88 |
| Join on a text key, exactly | 151 | 130 |
| Key check, integer key, 100,000 rows | 84 | 29 |
| Key check, text key exactly, 100,000 rows | 101 | 84 |
| Key check, integer key, 1,000,000 rows | 53 | 155 |
| First page of the hot leads, the status compared exactly, with the person and the people's key checked | 137 | 289 |
| Page 1,000 of the same | 148 | 426 |
| First page for the rare status, both ways together | 134 | 47 |

What they say:

- **Everything is under half a second.** Exact text and a key check on every page are practical at this size for someone waiting at a screen.
- **Exact comparison on a scan costs between a fifth more and about twice as much**, on times of 40 to 70 ms, and it is what gives the right groups: the column's own comparison folds `vip`, `VIP` and `vip ` into one.
- **Exact comparison alone cannot use an index on the column.** Asked both ways, the index finds the rows and the exact comparison keeps the right ones: 4 ms against 138. So D1 writes equality with a value both ways. PostgreSQL showed the same on a million rows: 56 ms reading every row, 4.5 ms with both.
- **A `varchar` column is not helped**, since the value arrives as `nvarchar` and SQL Server then reads every row whichever way it is asked: about 155 ms with an index. Sending the value as the column's own type would mend it, and is not built.
- **The key check is what was feared, at a smaller scale than feared**: 30 to 100 ms for 100,000 keys on every page. It grows with the relation, not with the page.
- **A page costs the same whichever page it is**, since the rows are numbered before the page is cut.
- **Some cases are slower with indexes than without**, where SQL Server chose a plan through an index over reading the table in parallel. These are single runs on one machine, and say what order of time to expect, not which plan is right.

### What D1 does not do, and what was not tried

- Rows of segment values, measures, and the rows under a row: D2 to D4.
- No end-to-end test of a dataset of a SQL Server being refused, as said above.
- The order of text is the same on both engines for every character in the first 55,296 of Unicode and for all beyond the first 65,536 among themselves. For one of each the engines are expected to differ, by how each keeps such characters. That is reasoned, not tested.
- The catalog is read for every page, with several questions to the database before the one that reads the rows. No timing of that was taken.
- A read has the time any statement has, half a minute. Nothing is logged, since the core has no log: the host would log a read once a route exists.
- No measurement on PostgreSQL beyond the one on indexes, and none of member paging deep into a large table on either engine beyond the two page cases above.
- A consumer's login is a member of the role that owns the routine on PostgreSQL, as an engineer's is of the engineer's routine, so it could drop or alter the routine. AbcDw then reads nothing or is refused. A routine owned by a role nobody is given would close that, and is not built.

## Numeric policy

Agreed on 2026-12-26, before D2, and tried on both engines as the first step of D2.

**The rule:** what goes in exact comes out exact. Floating point is used only where an input is floating point.

| Operation | Integer and decimal inputs | An input that is floating point |
| --- | --- | --- |
| Count | A 64-bit integer | The same |
| Sum | Exact. An integer sum is worked out as a decimal so that it cannot run out of 64 bits. A decimal sum keeps the scale of its column. | Double |
| Average | Its sum over the count of the rows that have a value, as any division: exact decimal, rounded to ten places | Double |
| Smallest, largest | The column's own type | The same |
| Division | Exact decimal, rounded to **ten decimal places**, half away from zero. Nothing where the divisor is nothing or zero. | Double |

- **What is returned.** A decimal as a .NET `decimal` and a double as a `double`. A page says which by the value itself.
- **Overflow.** A result that does not fit fails with `NumberOutOfRange`, which names the outputs that add up or divide. It is not turned into floating point without saying.
- **Mixed inputs.** A division of an exact value by a floating-point one is floating point.
- **For comparing with fixtures**, a ratio is rounded to four places in the test. The result keeps its ten.

### What the trial showed

The same twelve rows and fourteen divisions on PostgreSQL 17 and SQL Server 2025, by hand, before anything was written.

| Tried | PostgreSQL | SQL Server |
| --- | --- | --- |
| Count, and a count of the rows that meet a condition | Same | Same |
| Sum of `int`, of `bigint` past 64 bits (18,446,744,073,709,551,614), of `decimal(12,2)` | Same digits, same scale | Same |
| Smallest, largest | Same | Same |
| 1/3, 2/3, -2/3 | `0.3333333333`, `0.6666666667`, `-0.6666666667` | Same |
| 499 / 10,000,000,000,000 (just under a half in the eleventh place) | `0.0000000000` | Same |
| 5 / 100,000,000,000 and its negative (a half exactly) | `0.0000000001`, `-0.0000000001` | Same |
| A divisor of zero, a numerator or a divisor of nothing | Nothing | Nothing |
| 1,234,567,890,123,456 / 7 | `176366841446208.0000000000` | Same |
| A numerator of 10,000,000,000,000,000 | An error | An error |
| Floating-point 2/3 | `0.6666666666666666` | Same |
| Average of 1, 1, 0 with the engine's own `AVG` | `0.666667` | `0.666666` |

Three things follow:

- **How an exact division is written.** Each side is taken to ten decimal places first, the numerator with up to sixteen digits before them, and the quotient is rounded to ten. PostgreSQL divides to the place the result needs and rounds there. SQL Server works the places of a quotient out from the types of its two sides: with these it gives twelve, cut off and not rounded, which rounding to ten then makes right. Left to itself, with wider types, SQL Server falls back to six places.
- **The limits.** An exact division takes a numerator below ten quadrillion. A sum takes 28 digits, which is what a .NET `decimal` holds. Beyond either, both engines fail and the page says `NumberOutOfRange`.
- **Averages cannot use SQL Server's `AVG`**, which cuts off where PostgreSQL rounds. So an average is written as its sum over its count, through the same exact division, on both engines.

**One change from what was first agreed.** The table first gave an average "six decimal places or the scale of the column, whichever is more". The catalog does not know a column's scale for a view, and the choice was left to me on 2026-12-26. An average is a sum over a count, so it is divided as every other ratio is and has ten places. That needed nothing new, and the digits were already shown to agree.

## D2 as built

D2 reads the root node where it has a row for each combination of segment values: the segments, the measures of the row itself, and a division of two such measures. An average, a measure over the row above or over all rows, a node of one row, and the rows under a row still answer `NotReadYet`.

### What is there

| Part | What it does |
| --- | --- |
| `SqlRead.GroupBy` | What the rows read are grouped by. Text is grouped character for character, and a fixed-width column by what was put in. |
| `SqlReadAggregate` | A count, a sum, the smallest, or the largest over the rows of a group, with an optional condition a row meets to be taken. |
| `SqlReadDivision` | One aggregate divided by another, exact where both are. |
| `SqlNumberOutOfRangeException` | What a read fails with where a number does not fit. |
| The compiler | An aggregate node to a grouped read. The node's own conditions narrow the rows before they are grouped. What a measure asks beyond them, such as a named population, is the condition of its aggregate. |

A measure is checked before it is written: it has to be of the row itself, and it has to count among the node's own members. A measure that left a condition of the node out is refused, not read.

### The countries page, as each engine writes it

The root of `calls-by-country.query.json`, with a restriction on the country that the calling code requires. `p0` is the country, `p1` the status that makes a hot lead, `p2` and `p3` the page.

PostgreSQL:

```sql
-- values: p0 String, p1 String, p2 Int64, p3 Int64
SELECT k.k0::bigint, r.n::bigint, r.c0::text, r.c1::bigint, r.c2::bigint, r.c3::numeric
FROM (
    SELECT (SELECT count(*) FROM (SELECT 1 AS one FROM "source_crm"."party" AS k GROUP BY k."party_key" HAVING count(*) > 1 OR count(k."party_key") < count(*)) AS broken) AS k0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY (g.g0) COLLATE "C") AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2,
           round(g.m1::numeric(26, 10) / NULLIF(g.m0::numeric(38, 10), 0), 10) AS c3
    FROM (
        SELECT j1."nation" AS g0,
               count(*) AS m0,
               count(CASE WHEN t0."outcome" = @p1 THEN 1 END) AS m1
        FROM "reference"."contact" AS t0
            LEFT JOIN "source_crm"."party" AS j1 ON j1."party_key" = t0."callee_ref"
        WHERE j1."nation" = @p0
        GROUP BY j1."nation"
    ) AS g
) AS r ON k.k0 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
```

SQL Server:

```sql
-- values: p0 String, p1 String, p2 Int64, p3 Int64
SELECT k.k0, r.n, r.c0, r.c1, r.c2, r.c3
FROM (
    SELECT (SELECT COUNT_BIG(*) FROM (SELECT 1 AS one FROM [source_crm].[party] AS k GROUP BY k.[party_key] HAVING COUNT_BIG(*) > 1 OR COUNT_BIG(k.[party_key]) < COUNT_BIG(*)) AS broken) AS k0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY CASE WHEN g.g0 IS NULL THEN 1 ELSE 0 END, (g.g0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2) AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2,
           CAST(ROUND(CAST(g.m1 AS decimal(26, 10)) / NULLIF(CAST(g.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c3
    FROM (
        SELECT MIN(j1.[nation]) AS g0,
               COUNT_BIG(*) AS m0,
               COUNT_BIG(CASE WHEN t0.[outcome] = @p1 AND (t0.[outcome] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 THEN 1 END) AS m1
        FROM [reference].[contact] AS t0
            LEFT JOIN [source_crm].[party] AS j1 ON j1.[party_key] = t0.[callee_ref]
        WHERE j1.[nation] = @p0 AND (j1.[nation] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
        GROUP BY (j1.[nation] + NCHAR(0)) COLLATE Latin1_General_100_BIN2
    ) AS g
) AS r ON k.k0 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
```

How to read it:

- **`g` groups the members** and works out each measure once. The count of hot leads is `m1`, used for the output `hot` and again under the rate: the same value stated twice in the plan is sent once, so the two read as one aggregate.
- **The restriction is in the `WHERE` of `g`**, before anything is grouped, so it holds for every measure of every row.
- **The population is a condition inside the count**, so a country with no hot lead keeps its row.
- **Text is grouped by what it is compared as**, and the group is given its text as it is written, which every row of the group shares.
- **The rate is worked out last**, from the two counts, to ten places.
- **The rows are numbered after grouping**, so a page is cut from the rows of the answer.

### What was run

On both engines, through the Core entry point:

| Request | Returned |
| --- | --- |
| The countries of the fixture | CA 5 / 1 / 0.2 and US 5 / 3 / 0.6, compared with the rows the fixture keeps; the rates written `0.2000000000` and `0.6000000000`; each row told by its country and opening into the states |
| With a country whose calls are all cold, a call to nobody, and a call to someone not among the people | MX 2 / 0 / 0 keeps its row; the calls that lead to no person are one row with no country, last, 2 / 1 / 0.5 |
| Ordered by the rate, the largest first, three rows at a time | US, the row with no country, CA, with more to come; then MX |
| With the node filtered to cold calls | CA 4, MX 2, US 2, no country 1, and no hot lead in any |
| With a restriction from the fifth of March | CA 5 / 1 / 0.2 and US 1 / 1 / 1: the count, the hot leads, and both sides of the rate are of the calls that are left |
| With a restriction to Canada | CA alone |
| Countries `MA`, `MA `, `MA  ` and `ma` beside CA and US, one row at a time, both ways | Six rows, each once, in one order |
| A sum, the largest, the smallest of a date, a sum of a named population, a sum over a count | CA 400.00 / 100.00 / 6 March / 60.00 / 80, US 150.00 / 50.00 / 1 March / 100.00 / 30, the last written `80.0000000000` |
| The same with one call of ten quadrillion seconds | `NumberOutOfRange`, naming the three outputs that add up or divide, and no rows |
| An average, a node of one row, the states under US | `NotReadYet` |

At the level of the read, on both engines: counts with and without a condition, sums of integers, decimals and floating-point numbers, the smallest of a date, the largest of a decimal, exact and floating-point divisions, in one grouped read, with the same digits and the same scale; a group no row counts for keeps its row; ordering by a share with ties broken; one row for all rows, also over no rows (a count of zero and no sum); five groups of text that differ in capitals or spaces, paged one at a time both ways; a `char(5)` column grouped by what was put in; the ten divisions of the trial; a sum past 64 bits; and the refusal of a numerator that is too large.

### What D2 does not do, and what was seen

- An average, measures over the row above or all rows, the node of one row, and rows under a row: D3 and D4.
- A segment worked out by an expression of its own, and the smallest or largest of text, are refused as not read yet.
- No timing of grouped reads beyond the group-by cases of the D1 benchmark.
- **Seen and not looked into:** on SQL Server, a decimal with eleven decimal places that a test added through the row commands arrived with ten, so a division of it gave another last digit than on PostgreSQL. Seeded as SQL, both engines agree. That is in how rows are added, not in reading them. A value sent with a read is not affected: one with eleven places finds its row on both engines.

## D3 as built

D3 reads, at the root: a node of one row for all its members, averages, and measures over all rows, alone or under a division. What is left answers `NotReadYet`: the rows under a row, and with them a measure over the row above, which the description already refuses at a root.

### What is there

| Part | What it does |
| --- | --- |
| `SqlReadAggregateFunction.Average` | The sum over the count of the rows that have a value, written with the engine's exact division. |
| `SqlReadRows`, `SqlReadOnce` | A value worked out once for all rows, from rows of its own. Values over the very same rows are read together. |
| A grouped read by nothing | One row, also where no row is read. |
| The compiler | A measure the plan marks as worked out once becomes a `SqlReadOnce` over the members the plan gives it, every condition among them. Measures with the same members share one set of rows. Each read is given only the joins it needs. |

### The states with their share of all calls, as each engine writes it

Calls by state at the root, each with its share of all calls, the count of all calls, and its share of all hot leads, with a filter on the country that the person set. `p0` is the country, `p1` the status that makes a hot lead.

PostgreSQL:

```sql
-- values: p0 String, p1 String, p2 Int64, p3 Int64
SELECT k.k0::bigint, r.n::bigint, r.c0::text, r.c1::bigint, r.c2::numeric, r.c3::bigint, r.c4::numeric
FROM (
    SELECT (SELECT count(*) FROM (SELECT 1 AS one FROM "source_crm"."party" AS k GROUP BY k."party_key" HAVING count(*) > 1 OR count(k."party_key") < count(*)) AS broken) AS k0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY (g.g0) COLLATE "C") AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           round(g.m0::numeric(26, 10) / NULLIF(p0.m0::numeric(38, 10), 0), 10) AS c2,
           p0.m0 AS c3,
           round(g.m1::numeric(26, 10) / NULLIF(p1.m0::numeric(38, 10), 0), 10) AS c4
    FROM (
        SELECT j1."region" AS g0,
               count(*) AS m0,
               count(CASE WHEN t0."outcome" = @p1 THEN 1 END) AS m1
        FROM "reference"."contact" AS t0
            LEFT JOIN "source_crm"."party" AS j1 ON j1."party_key" = t0."callee_ref"
        WHERE j1."nation" = @p0
        GROUP BY j1."region"
    ) AS g
    CROSS JOIN (
        SELECT count(*) AS m0
        FROM "reference"."contact" AS t0
            LEFT JOIN "source_crm"."party" AS j1 ON j1."party_key" = t0."callee_ref"
        WHERE j1."nation" = @p0
    ) AS p0
    CROSS JOIN (
        SELECT count(*) AS m0
        FROM "reference"."contact" AS t0
            LEFT JOIN "source_crm"."party" AS j1 ON j1."party_key" = t0."callee_ref"
        WHERE t0."outcome" = @p1 AND j1."nation" = @p0
    ) AS p1
) AS r ON k.k0 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
```

SQL Server:

```sql
-- values: p0 String, p1 String, p2 Int64, p3 Int64
SELECT k.k0, r.n, r.c0, r.c1, r.c2, r.c3, r.c4
FROM (
    SELECT (SELECT COUNT_BIG(*) FROM (SELECT 1 AS one FROM [source_crm].[party] AS k GROUP BY k.[party_key] HAVING COUNT_BIG(*) > 1 OR COUNT_BIG(k.[party_key]) < COUNT_BIG(*)) AS broken) AS k0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY CASE WHEN g.g0 IS NULL THEN 1 ELSE 0 END, (g.g0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2) AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           CAST(ROUND(CAST(g.m0 AS decimal(26, 10)) / NULLIF(CAST(p0.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c2,
           p0.m0 AS c3,
           CAST(ROUND(CAST(g.m1 AS decimal(26, 10)) / NULLIF(CAST(p1.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c4
    FROM (
        SELECT MIN(j1.[region]) AS g0,
               COUNT_BIG(*) AS m0,
               COUNT_BIG(CASE WHEN t0.[outcome] = @p1 AND (t0.[outcome] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 THEN 1 END) AS m1
        FROM [reference].[contact] AS t0
            LEFT JOIN [source_crm].[party] AS j1 ON j1.[party_key] = t0.[callee_ref]
        WHERE j1.[nation] = @p0 AND (j1.[nation] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
        GROUP BY (j1.[region] + NCHAR(0)) COLLATE Latin1_General_100_BIN2
    ) AS g
    CROSS JOIN (
        SELECT COUNT_BIG(*) AS m0
        FROM [reference].[contact] AS t0
            LEFT JOIN [source_crm].[party] AS j1 ON j1.[party_key] = t0.[callee_ref]
        WHERE j1.[nation] = @p0 AND (j1.[nation] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
    ) AS p0
    CROSS JOIN (
        SELECT COUNT_BIG(*) AS m0
        FROM [reference].[contact] AS t0
            LEFT JOIN [source_crm].[party] AS j1 ON j1.[party_key] = t0.[callee_ref]
        WHERE t0.[outcome] = @p1 AND (t0.[outcome] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 AND j1.[nation] = @p0 AND (j1.[nation] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
    ) AS p1
) AS r ON k.k0 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
```

How to read it, against the proposal's statement for the states page:

- **`p0` and `p1` are the one-row reads the proposal called `p`**, each with its whole `WHERE`. Nothing is taken from `g`: a total is not `g` with its `GROUP BY` dropped.
- **The person's filter is in all three.** A measure over all rows keeps every filter and every restriction. Only what belongs to a row is left out.
- **`p0` is used twice**, for the share and for the count of all calls that is shown, and read once.
- **`p1` has the population's condition in its `WHERE`**, since its members are the hot leads. In `g` the same condition is inside a count, so that a state with no hot lead keeps its row.
- **Divisions come last**, to ten places.

### What was run

On both engines, through the Core entry point:

| Request | Returned |
| --- | --- |
| All calls, as one row | 10 calls, 4 hot, a rate of 0.4, compared with what the fixture keeps, and an average of 55 seconds; told apart by nothing |
| The same where a restriction leaves no call | One row: no calls, no hot leads, and no rate and no average |
| States with their share of all calls | MA 3, 0.3 of 10; NH 2, 0.2; ON 5, 0.5; and of the four hot leads 0.25, 0.5, 0.25 |
| With the person's filter on the States | MA 0.6 of 5, NH 0.4 |
| With the node filtered to Massachusetts, with and without that filter | MA 3, a share of 1, of 3 |
| With a restriction from the fifth of March | NH 1 of 6, ON 5 of 6, each half of the two hot leads that are left |
| One state at a time | NH on the second page with the same shares as on the page of all |
| Averages by country, with a sixth, long call to Canada and a call of unknown length to the States | CA 100, US 30 (the call of unknown length is no part of it); of the hot leads 60 and 33.3333333333; over all rows 68.1818181818 on both rows, and not the 65 the two averages average to; each set against it 1.4666666667 and 0.44 |
| A measure over the row above, at the root | `InvalidQuery`: there is no row above |

At the level of the read: averages of integers, decimals and floating-point numbers, with a condition, and where no row has a value; a count of the rows that have a value; values worked out once over all rows and over rows with a condition of their own, shown and under a division; the rows the groups are made from narrowed without what is worked out once changing; two sets of rows giving two reads beside the groups and no third; and an answer of one row made only of what is worked out once.

### Parent measures

The brief's acceptance row "filter only the state node to MA: the parent share stays 0.6, the total share becomes 1" is half shown: the total share is, at the root. The parent share needs the states read under a country, which is opening a row, D4. The compiler already writes a measure from whatever members the plan gives it, so D4 adds the values of the rows above to those members and does not change how a measure is read.

### What D3 does not do

- The rows under a row, and measures over the row above: D4.
- A segment worked out by an expression of its own, and the smallest or largest of text, are still refused as not read yet.
- No timing of reads with values worked out once. Each is one more read of the relation in the same statement.

## Shorter statements

On 2026-12-27 the instruction was that generated SQL be as simple as possible. The statements were read again with that in mind, and the writer now leaves out whatever the case at hand does not need. Every statement in the "as built" sections is as it is written now.

| Before | Now | Why it is still right |
| --- | --- | --- |
| On PostgreSQL every text comparison went through `COLLATE "C"`, and an equality was asked twice | `t0."outcome" = @p0` | PostgreSQL compares text character for character unless a column has a collation made not to. The catalog says which columns those are, and only they keep the expression. |
| On PostgreSQL a text group was `MIN(x)` grouped by `(x) COLLATE "C"` | `x` grouped by `x` | The same. |
| Aliases were quoted: `"t0"."outcome"` | `t0."outcome"` | An alias is written by AbcDw and is small letters and digits. |
| Every statement had the row of checks, `k`, joined to the rows | With no check, the rows are numbered and the page is cut: no `k`, no join | There is nothing to check. |
| `ORDER BY x ASC NULLS LAST`, and on SQL Server a term that puts nothing last for every column | `ORDER BY x`, and the term only where a row can have nothing there | Ascending is what an order is unless said. PostgreSQL puts nothing last that way by itself. A key and a count are never nothing. |
| A condition in brackets wherever conditions were combined | Brackets only where `AND` and `OR` meet | |

SQL Server's statements are longer than PostgreSQL's and stay so: it does not compare text exactly by itself, so each comparison of text carries the expression that does. One thing there is longer than it has to be for the answer to be right: an equality with a value is asked both as the column compares and exactly, because that is what lets an index on the column find the rows (4 ms against 138 ms at a million rows). Asked only exactly, the statement would be shorter and every such filter would read the whole table.

## D4 as built

D4 reads a node under the rows above it: the members of a row, with measures over the row above, and what a row leads to through a field.

### What is there

| Part | What it does |
| --- | --- |
| `ReadQuery.RowsRequired`, `SqlReadResult.MissingRows` | Sets of rows that each have to hold a row for any row to be given, in the same statement, and which one did not. |
| `SqlReadAmong` | The condition that a value is among the values a column has in other rows: the thing a row leads to is found by it. |
| The compiler | Takes the rows above from the request and writes them into the node's members as the plan says: a value for each part of each row above, the row a branch starts from, and the members of a measure over the row above. It adds the rows that have to be there. |
| `QueryPage.Version`, `QueryPageRequest.Version` | A mark of what a page was read from, which a request for a page below can carry. |
| `PathNotFound`, `StaleRequest` | The two new ways a page says it was not read. |

### Which rows above are asked about

A row that is opened is established to be a row of its node for whoever asks, under every condition that node's members meet, restrictions included, before anything under it is given. Not every row above needs asking:

| Row above | Asked about | Why |
| --- | --- | --- |
| The one directly above | Always | It is what tells a page with no rows from a row that is not there. |
| Further up, where each node's members are among those of the row above it | No | A row that has a member stands in a row that has one. The members of a state under a country are calls of that country. |
| The row a node is reached from through a field | Always, however far up | What a thing leads to says nothing of whether the thing may be read. A customer's orders do not carry the restriction on customers. |
| A node of one row | No, the row above it instead | It has its row whenever the row above is there. |

A row that was never there, one a load took away, and one outside what the caller may read get the same answer in the same words.

### The states under a country, as each engine writes it

The `states` node of `calls-by-country.query.json` under the row `country = US`. `p0` is the status that makes a hot lead, `p1` the country of the row above.

PostgreSQL:

```sql
-- values: p0 String, p1 String, p2 Int64, p3 Int64
SELECT k.k0::bigint, k.k1::bigint, r.n::bigint, r.c0::text, r.c1::bigint, r.c2::bigint, r.c3::numeric, r.c4::numeric
FROM (
    SELECT (SELECT count(*) FROM (SELECT 1 AS one FROM "source_crm"."party" AS k GROUP BY k."party_key" HAVING count(*) > 1 OR count(k."party_key") < count(*)) AS broken) AS k0,
           CASE WHEN EXISTS (SELECT 1 FROM "reference"."contact" AS t0 LEFT JOIN "source_crm"."party" AS j1 ON j1."party_key" = t0."callee_ref" WHERE j1."nation" = @p1) THEN 0 ELSE 1 END AS k1
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY (g.g0) COLLATE "C") AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2,
           round(g.m1::numeric(26, 10) / NULLIF(g.m0::numeric(38, 10), 0), 10) AS c3,
           round(g.m0::numeric(26, 10) / NULLIF(p0.m0::numeric(38, 10), 0), 10) AS c4
    FROM (
        SELECT j1."region" AS g0,
               count(*) AS m0,
               count(CASE WHEN t0."outcome" = @p0 THEN 1 END) AS m1
        FROM "reference"."contact" AS t0
            LEFT JOIN "source_crm"."party" AS j1 ON j1."party_key" = t0."callee_ref"
        WHERE j1."nation" = @p1
        GROUP BY j1."region"
    ) AS g
    CROSS JOIN (
        SELECT count(*) AS m0
        FROM "reference"."contact" AS t0
            LEFT JOIN "source_crm"."party" AS j1 ON j1."party_key" = t0."callee_ref"
        WHERE j1."nation" = @p1
    ) AS p0
) AS r ON k.k0 = 0 AND k.k1 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
```

SQL Server:

```sql
-- values: p0 String, p1 String, p2 Int64, p3 Int64
SELECT k.k0, k.k1, r.n, r.c0, r.c1, r.c2, r.c3, r.c4
FROM (
    SELECT (SELECT COUNT_BIG(*) FROM (SELECT 1 AS one FROM [source_crm].[party] AS k GROUP BY k.[party_key] HAVING COUNT_BIG(*) > 1 OR COUNT_BIG(k.[party_key]) < COUNT_BIG(*)) AS broken) AS k0,
           CASE WHEN EXISTS (SELECT 1 FROM [reference].[contact] AS t0 LEFT JOIN [source_crm].[party] AS j1 ON j1.[party_key] = t0.[callee_ref] WHERE j1.[nation] = @p1 AND (j1.[nation] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2) THEN 0 ELSE 1 END AS k1
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY CASE WHEN g.g0 IS NULL THEN 1 ELSE 0 END, (g.g0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2) AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2,
           CAST(ROUND(CAST(g.m1 AS decimal(26, 10)) / NULLIF(CAST(g.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c3,
           CAST(ROUND(CAST(g.m0 AS decimal(26, 10)) / NULLIF(CAST(p0.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c4
    FROM (
        SELECT MIN(j1.[region]) AS g0,
               COUNT_BIG(*) AS m0,
               COUNT_BIG(CASE WHEN t0.[outcome] = @p0 AND (t0.[outcome] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 THEN 1 END) AS m1
        FROM [reference].[contact] AS t0
            LEFT JOIN [source_crm].[party] AS j1 ON j1.[party_key] = t0.[callee_ref]
        WHERE j1.[nation] = @p1 AND (j1.[nation] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
        GROUP BY (j1.[region] + NCHAR(0)) COLLATE Latin1_General_100_BIN2
    ) AS g
    CROSS JOIN (
        SELECT COUNT_BIG(*) AS m0
        FROM [reference].[contact] AS t0
            LEFT JOIN [source_crm].[party] AS j1 ON j1.[party_key] = t0.[callee_ref]
        WHERE j1.[nation] = @p1 AND (j1.[nation] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
    ) AS p0
) AS r ON k.k0 = 0 AND k.k1 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
```

- **`k1` is the row above**: whether any call is in the country, under the same conditions the countries node has.
- **`g` is the states**, narrowed to the country.
- **`p0` is the row above as a measure**: the country's calls, which each state is a share of. It has the country and not the state node's own filter, where it has one.

### A customer's orders, and an order's customer

Customers at the root, each opening into its orders by status, with each status's share of the customer's orders. On PostgreSQL:

```sql
-- values: p0 Int64, p1 Int64, p2 Int64
SELECT k.k0::bigint, r.n::bigint, r.c0::text, r.c1::bigint, r.c2::numeric, r.c3::numeric
FROM (
    SELECT CASE WHEN EXISTS (SELECT 1 FROM "reference"."account" AS t0 WHERE t0."account_no" = @p0) THEN 0 ELSE 1 END AS k0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY (g.g0) COLLATE "C") AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2,
           round(g.m1::numeric(26, 10) / NULLIF(p0.m0::numeric(38, 10), 0), 10) AS c3
    FROM (
        SELECT t0."state" AS g0,
               count(*) AS m0,
               sum(t0."net") AS m1
        FROM "reference"."sale" AS t0
        WHERE t0."account_ref" = @p0
        GROUP BY t0."state"
    ) AS g
    CROSS JOIN (
        SELECT sum(t0."net") AS m0
        FROM "reference"."sale" AS t0
        WHERE t0."account_ref" = @p0
    ) AS p0
) AS r ON k.k0 = 0 AND r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
```

- **The branch starts from the customer**: the orders whose customer is the row's key.
- **`k0` asks whether the customer is there** for whoever asks. With a restriction on customers, it would carry that restriction, which the orders do not.
- **Over all rows of the branch is over the customer's orders.**

The other way, an order's customer is looked up from the order, on PostgreSQL:

```sql
-- values: p0 Int64, p1 Int64, p2 Int64
SELECT k.k0::bigint, r.n::bigint, r.c0::text, r.c1::integer
FROM (
    SELECT CASE WHEN EXISTS (SELECT 1 FROM "reference"."sale" AS t0 WHERE t0."sale_key" = @p0) THEN 0 ELSE 1 END AS k0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY t0."account_no") AS n,
           t0."title" AS c0,
           t0."account_no" AS c1
    FROM "reference"."account" AS t0
    WHERE t0."account_no" IN (SELECT s."account_ref" FROM "reference"."sale" AS s WHERE s."sale_key" = @p0)
) AS r ON k.k0 = 0 AND r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
```

### What was run

On both engines, through the Core entry point:

| Request | Returned |
| --- | --- |
| The states under US and under CA, opened by the identity the countries page gave, with its version | What the fixture keeps: MA 3 / 1 / 0.3333 with 0.6 of the country, NH 2 / 2 / 1 with 0.4; ON 5 / 1 / 0.2 with 1 |
| The states under US, one at a time | NH on the second page with its 0.4 |
| The calls under US, MA | Calls 1, 2, 3 with the person and the status |
| A state of the same name under another country | Its own calls, and not the other's |
| Calls that lead to no person | One row with no country, opened with nothing, with one row with no state, opened with nothing, with the call |
| The states under US where the state node is filtered to MA | MA 3, 0.6 of the country's 5, and 1 of what the node has over all rows |
| The same under CA, where the filter leaves no state | A page with no rows, which was read |
| The states under a country that was never there | `PathNotFound` |
| The states under US, for a caller restricted to Canada | `PathNotFound`, in the same words |
| The calls under CA, NH, and under a country that is not there | `PathNotFound`, naming the node of the row that is not there |
| The states under US with the version of a page read before the person set a filter | `StaleRequest`; read again under the filter, the versions agree and the page is read |
| The calls under US, NH after a load took NH's calls away | `PathNotFound`, and the states under US are then MA alone |
| A customer's orders by status | open 2 / 30.00 / 0.6 and shipped 1 / 20.00 / 0.4, of that customer's orders |
| The orders under one of those rows | The two open orders, each told by its key |
| A customer with no order | A page with no rows, which was read |
| Another customer's orders, asked for by key by a caller restricted to one customer, at the first level and one below | `PathNotFound`, as for a customer that was never there |
| An order's customer; that of an order with none; that of an order that is not there | The customer; a page with no rows; `PathNotFound` |
| A line of an order, told by the order's number and its own: opened by both; by a pair no line has; by one part alone | What is under that line alone; `PathNotFound`, also where the order's number differs only in a capital or a space; `InvalidPath` |

### What was seen

- **On SQL Server a key the database holds on a text column is held as the column compares**, which under the usual collations ignores capitals: a table keyed on an order's number cannot hold both `A` and `a`. That is stricter than a query needs, so such a key is proof all the same. A query still tells `A` from `a`: asked for under `a`, a line kept under `A` is not found.

### What D4 does not do, and what was not tried

- A branch that starts from a row told apart by more than one value, where the field leads to many, is refused as not read yet.
- A segment worked out by an expression of its own, the smallest or largest of text, and an output that holds JSON are still refused as not read yet.
- No timing of pages under a row. Each asks one more question in the same statement, which stops at the first row it finds.
- Logging, a time limit of a read's own, and reading the catalog once for several pages are as they were: not built.
