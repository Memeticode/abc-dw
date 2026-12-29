-- values: p0 Int64, p1 Int64, p2 Int64
SELECT r.n::bigint, r.c0::text, r.c1::bigint, r.c2::numeric, r.c3::integer
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY r1.m0 DESC NULLS LAST, t0."account_no") AS n,
           t0."title" AS c0,
           COALESCE(r1.m1, 0) AS c1,
           r1.m0 AS c2,
           t0."account_no" AS c3
    FROM "reference"."account" AS t0
        LEFT JOIN (
            SELECT r1."account_ref",
                   sum(r1."net") AS m0,
                   count(*) AS m1
            FROM "reference"."sale" AS r1
            GROUP BY r1."account_ref"
        ) AS r1 ON r1."account_ref" = t0."account_no"
    WHERE r1.m0 >= @p0
) AS r
WHERE r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
