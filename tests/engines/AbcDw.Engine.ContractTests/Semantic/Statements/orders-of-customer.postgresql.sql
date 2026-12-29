-- values: p0 Int64, p1 Int64, p2 Int64
SELECT k.k0::bigint, r.n::bigint, r.c0::text, r.c1::bigint, r.c2::numeric, r.c3::numeric
FROM (
    SELECT CASE WHEN EXISTS (SELECT 1 FROM "reference"."account" AS t0 WHERE t0."account_no" = @p0) THEN 0 ELSE 1 END AS k0
    OFFSET 0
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
