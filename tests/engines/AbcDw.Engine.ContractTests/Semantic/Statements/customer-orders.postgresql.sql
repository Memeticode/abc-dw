-- values: p0 String, p1 Int64, p2 Int64
SELECT r.n::bigint, r.c0::text, r.c1::bigint, r.c2::numeric, r.c3::numeric, r.c4::bigint, r.c5::numeric, r.c6::integer
FROM (
    WITH page AS (
        SELECT ROW_NUMBER() OVER (ORDER BY t0."account_no") AS n,
               t0."title",
               t0."account_no"
        FROM "reference"."account" AS t0
        ORDER BY n
        LIMIT @p2 + 1 OFFSET @p1
    )
    SELECT t0.n,
           t0."title" AS c0,
           COALESCE(r1.m0, 0) AS c1,
           r1.m1 AS c2,
           r1.m1 AS c3,
           COALESCE(r1.m2, 0) AS c4,
           r1.m3 AS c5,
           t0."account_no" AS c6
    FROM page AS t0
        LEFT JOIN (
            SELECT r1."account_ref",
                   count(*) AS m0,
                   sum(r1."net") AS m1,
                   count(CASE WHEN r1."state" = @p0 THEN 1 END) AS m2,
                   sum(CASE WHEN r1."state" = @p0 THEN r1."net" END) AS m3
            FROM "reference"."sale" AS r1
            WHERE r1."account_ref" IN (SELECT t0."account_no" FROM page AS t0)
            GROUP BY r1."account_ref"
        ) AS r1 ON r1."account_ref" = t0."account_no"
) AS r
ORDER BY r.n
