-- values: p0 String, p1 Int64, p2 Int64
SELECT r.n::bigint, r.c0::text, r.c1::bigint, r.c2::numeric, r.c3::numeric, r.c4::bigint, r.c5::numeric, r.c6::integer
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY t0."account_no") AS n,
           t0."title" AS c0,
           COALESCE(r1.m0, 0) AS c1,
           r1.m1 AS c2,
           r1.m1 AS c3,
           COALESCE(r2.m0, 0) AS c4,
           r2.m1 AS c5,
           t0."account_no" AS c6
    FROM "reference"."account" AS t0
        LEFT JOIN (
            SELECT r1."account_ref",
                   count(*) AS m0,
                   sum(r1."net") AS m1
            FROM "reference"."sale" AS r1
            GROUP BY r1."account_ref"
        ) AS r1 ON r1."account_ref" = t0."account_no"
        LEFT JOIN (
            SELECT r2."account_ref",
                   count(*) AS m0,
                   sum(r2."net") AS m1
            FROM "reference"."sale" AS r2
            WHERE r2."state" = @p0
            GROUP BY r2."account_ref"
        ) AS r2 ON r2."account_ref" = t0."account_no"
) AS r
WHERE r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
