-- values: p0 Int64, p1 Decimal, p2 Int64, p3 Int64
SELECT r.n::bigint, r.c0::boolean, r.c1::numeric(38, 10), r.c2::numeric, r.c3::numeric, r.c4::boolean, r.c5::numeric(38, 10), r.c6::numeric(38, 10), r.c7::numeric, r.c8::numeric, r.c9::numeric
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY round(g.m1::numeric(26, 10) / NULLIF(g.m0::numeric(38, 10), 0), 10) DESC NULLS LAST, g.g0) AS n,
           g.g0 AS c0,
           g.m0 - g.m1 AS c1,
           round(g.m1::numeric(26, 10) / NULLIF(g.m0::numeric(38, 10), 0), 10) AS c2,
           round(g.m0::numeric(26, 10) / NULLIF(g.m2::numeric(38, 10), 0), 10) AS c3,
           (round(g.m1::numeric(26, 10) / NULLIF(g.m0::numeric(38, 10), 0), 10) > @p1) AS c4,
           g.m3 + g.m2 AS c5,
           g.m4 - g.m5 AS c6,
           round(g.m6::numeric(26, 10) / NULLIF(g.m7::numeric(38, 10), 0), 10) AS c7,
           round(p0.m0::numeric(26, 10) / NULLIF(p0.m1::numeric(38, 10), 0), 10) AS c8,
           round((g.m0 - g.m1)::numeric(26, 10) / NULLIF((p0.m1 - p0.m0)::numeric(38, 10), 0), 10) AS c9
    FROM (
        SELECT (t0."cut" > @p0) AS g0,
               sum(t0."units" * t0."each") AS m0,
               sum(t0."units" * t0."each" * t0."cut") AS m1,
               count(*) AS m2,
               sum((t0."units"::bigint + t0."units")::numeric) AS m3,
               MAX(t0."units" * t0."each") AS m4,
               MIN(t0."units" * t0."each") AS m5,
               sum(CASE WHEN NOT (t0."back") THEN t0."units" * t0."each" * t0."cut" END) AS m6,
               sum(CASE WHEN NOT (t0."back") THEN t0."units" * t0."each" END) AS m7
        FROM "reference"."part" AS t0
        GROUP BY (t0."cut" > @p0)
    ) AS g
    CROSS JOIN (
        SELECT sum(t0."units" * t0."each" * t0."cut") AS m0,
               sum(t0."units" * t0."each") AS m1
        FROM "reference"."part" AS t0
    ) AS p0
) AS r
WHERE r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
