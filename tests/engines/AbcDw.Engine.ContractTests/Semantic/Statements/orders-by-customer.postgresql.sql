-- values: p0 String, p1 Int64, p2 Int64
SELECT r.n::bigint, r.c0::integer, r.c1::bigint, r.c2::bigint, r.c3::numeric, r.c4::bigint, r.c5::numeric, r.c6::text
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY (g.g1) COLLATE "C") AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2,
           round(g.m0::numeric(26, 10) / NULLIF(g.m1::numeric(38, 10), 0), 10) AS c3,
           p0.m0 AS c4,
           round(g.m0::numeric(26, 10) / NULLIF(p0.m0::numeric(38, 10), 0), 10) AS c5,
           g.g1 AS c6
    FROM (
        SELECT t0."account_ref" AS g0,
               j1."title" AS g1,
               count(CASE WHEN t0."state" = @p0 THEN 1 END) AS m0,
               count(*) AS m1
        FROM "reference"."sale" AS t0
            LEFT JOIN "reference"."account" AS j1 ON j1."account_no" = t0."account_ref"
        GROUP BY t0."account_ref", j1."title"
    ) AS g
    CROSS JOIN (
        SELECT count(*) AS m0
        FROM "reference"."sale" AS t0
        WHERE t0."state" = @p0
    ) AS p0
) AS r
WHERE r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
