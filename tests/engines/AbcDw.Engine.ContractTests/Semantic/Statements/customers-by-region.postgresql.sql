-- values: p0 String, p1 Int64, p2 Int64, p3 Int64
SELECT r.n::bigint, r.c0::text, r.c1::bigint, r.c2::numeric, r.c3::numeric, r.c4::bigint
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY (g.g0) COLLATE "C") AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2,
           g.m2 AS c3,
           g.m3 AS c4
    FROM (
        SELECT t0."area" AS g0,
               count(*) AS m0,
               sum(r1.m0) AS m1,
               sum((COALESCE(r1.m1, 0))::numeric) AS m2,
               count(CASE WHEN COALESCE(r1.m1, 0) > @p1 THEN 1 END) AS m3
        FROM "reference"."account" AS t0
            LEFT JOIN (
                SELECT r1."account_ref",
                       sum(r1."net") AS m0,
                       count(*) AS m1
                FROM "reference"."sale" AS r1
                WHERE r1."state" = @p0
                GROUP BY r1."account_ref"
            ) AS r1 ON r1."account_ref" = t0."account_no"
        GROUP BY t0."area"
    ) AS g
) AS r
WHERE r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
