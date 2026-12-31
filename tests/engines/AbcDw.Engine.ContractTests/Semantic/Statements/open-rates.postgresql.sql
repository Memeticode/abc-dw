-- values: p0 String, p1 Int64, p2 Int64
SELECT r.n::bigint, r.c0::bigint, r.c1::numeric, r.c2::numeric, r.c3::bigint, r.c4::numeric, r.c5::numeric, r.c6::numeric, r.c7::numeric
FROM (
    SELECT ROW_NUMBER() OVER () AS n,
           g.m0 AS c0,
           g.m1 AS c1,
           g.m2 AS c2,
           g.m3 AS c3,
           g.m4 AS c4,
           round(g.m3::numeric(26, 10) / NULLIF(g.m0::numeric(38, 10), 0), 10) AS c5,
           round(g.m3::numeric(26, 10) / NULLIF(g.m0::numeric(38, 10), 0), 10) AS c6,
           g.m5 AS c7
    FROM (
        SELECT count(*) AS m0,
               sum(t0."net") AS m1,
               round((sum(t0."net"))::numeric(26, 10) / NULLIF((count(t0."net"))::numeric(38, 10), 0), 10) AS m2,
               count(CASE WHEN t0."state" = @p0 THEN 1 END) AS m3,
               sum(CASE WHEN t0."state" = @p0 THEN t0."net" END) AS m4,
               sum(CASE WHEN t0."state" = @p0 AND t0."late" THEN t0."net" END) AS m5
        FROM "reference"."sale" AS t0
    ) AS g
) AS r
WHERE r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
