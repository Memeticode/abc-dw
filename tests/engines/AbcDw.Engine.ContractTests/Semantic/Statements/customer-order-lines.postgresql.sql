-- values: p0 Int64, p1 Int64, p2 Int64
SELECT r.n::bigint, r.c0::text, r.c1::bigint, r.c2::numeric, r.c3::numeric, r.c4::numeric, r.c5::bigint, r.c6::numeric, r.c7::bigint, r.c8::numeric, r.c9::integer
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY t0."account_no") AS n,
           t0."title" AS c0,
           COALESCE(r1.m0, 0) AS c1,
           r1.m1 AS c2,
           r1.m2 AS c3,
           r1.m2 AS c4,
           r1.m3 AS c5,
           r1.m4 AS c6,
           COALESCE(r2.m0, 0) AS c7,
           r2.m1 AS c8,
           t0."account_no" AS c9
    FROM "reference"."account" AS t0
        LEFT JOIN (
            SELECT r1."account_ref",
                   count(*) AS m0,
                   sum(r1."net") AS m1,
                   sum(r1r1.m0) AS m2,
                   MAX(COALESCE(r1r1.m1, 0)) AS m3,
                   round((sum((COALESCE(r1r1.m1, 0))::numeric))::numeric(26, 10) / NULLIF((count(COALESCE(r1r1.m1, 0)))::numeric(38, 10), 0), 10) AS m4
            FROM "reference"."sale" AS r1
                LEFT JOIN (
                    SELECT r1r1."sale_ref",
                           sum(r1r1."item_net") AS m0,
                           count(*) AS m1
                    FROM "reference"."item" AS r1r1
                    GROUP BY r1r1."sale_ref"
                ) AS r1r1 ON r1r1."sale_ref" = r1."sale_key"
            GROUP BY r1."account_ref"
        ) AS r1 ON r1."account_ref" = t0."account_no"
        LEFT JOIN (
            SELECT r2."account_ref",
                   count(*) AS m0,
                   sum(r2."net") AS m1
            FROM "reference"."sale" AS r2
                LEFT JOIN (
                    SELECT r2r1."sale_ref",
                           count(*) AS m0
                    FROM "reference"."item" AS r2r1
                    GROUP BY r2r1."sale_ref"
                ) AS r2r1 ON r2r1."sale_ref" = r2."sale_key"
            WHERE COALESCE(r2r1.m0, 0) > @p0
            GROUP BY r2."account_ref"
        ) AS r2 ON r2."account_ref" = t0."account_no"
) AS r
WHERE r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
