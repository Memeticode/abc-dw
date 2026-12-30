-- values: p0 Decimal, p1 Decimal, p2 Int64, p3 Int64
SELECT r.n::bigint, r.c0::bigint, r.c1::numeric(38, 10), r.c2::numeric(38, 10), r.c3::numeric, r.c4::numeric, r.c5::boolean, r.c6::numeric(38, 10), r.c7::numeric(38, 10), r.c8::numeric(38, 10)
FROM (
    SELECT ROW_NUMBER() OVER () AS n,
           p0.m0 AS c0,
           p0.m1 AS c1,
           p0.m1 - p0.m2 AS c2,
           round(p0.m2::numeric(26, 10) / NULLIF(p0.m1::numeric(38, 10), 0), 10) AS c3,
           round(p0.m1::numeric(26, 10) / NULLIF(p0.m0::numeric(38, 10), 0), 10) AS c4,
           (round(p0.m2::numeric(26, 10) / NULLIF(p0.m1::numeric(38, 10), 0), 10) > @p0) AS c5,
           p0.m3 + p0.m0 AS c6,
           (p0.m1 - p0.m2) * @p1 AS c7,
           p0.m4 - p0.m5 AS c8
    FROM (
        SELECT count(*) AS g0
        FROM "reference"."part" AS t0
    ) AS g
    CROSS JOIN (
        SELECT count(*) AS m0,
               sum(t0."units" * t0."each") AS m1,
               sum(t0."units" * t0."each" * t0."cut") AS m2,
               sum((t0."units"::bigint + t0."units")::numeric) AS m3,
               MAX(t0."units" * t0."each") AS m4,
               MIN(t0."units" * t0."each") AS m5
        FROM "reference"."part" AS t0
    ) AS p0
) AS r
WHERE r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
