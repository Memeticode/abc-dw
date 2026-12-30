-- values: p0 Int64, p1 Int64, p2 Int64
SELECT r.n::bigint, r.c0::boolean, r.c1::bigint, r.c2::numeric(38, 10)
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY g.g0) AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2
    FROM (
        SELECT (t0."cut" > @p0) AS g0,
               count(*) AS m0,
               sum(t0."units" * t0."each") AS m1
        FROM "reference"."part" AS t0
        GROUP BY (t0."cut" > @p0)
    ) AS g
) AS r
WHERE r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
