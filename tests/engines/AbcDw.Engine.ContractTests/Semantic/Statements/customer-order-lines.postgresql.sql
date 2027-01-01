-- values: p0 Int64, p1 Int64, p2 Int64
SELECT r.n::bigint, r.c0::text, r.c1::bigint, r.c2::numeric, r.c3::numeric, r.c4::numeric, r.c5::bigint, r.c6::numeric, r.c7::bigint, r.c8::numeric, r.c9::integer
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
           r1.m2 AS c3,
           r1.m2 AS c4,
           r1.m3 AS c5,
           r1.m4 AS c6,
           COALESCE(r1.m5, 0) AS c7,
           r1.m6 AS c8,
           t0."account_no" AS c9
    FROM page AS t0
        LEFT JOIN (
            SELECT r1."account_ref",
                   count(*) AS m0,
                   sum(r1."net") AS m1,
                   sum(r1r1.m0) AS m2,
                   MAX(COALESCE(r1r1.m1, 0)) AS m3,
                   round((sum((COALESCE(r1r1.m1, 0))::numeric))::numeric(26, 10) / NULLIF((count(COALESCE(r1r1.m1, 0)))::numeric(38, 10), 0), 10) AS m4,
                   count(CASE WHEN COALESCE(r1r1.m1, 0) > @p0 THEN 1 END) AS m5,
                   sum(CASE WHEN COALESCE(r1r1.m1, 0) > @p0 THEN r1."net" END) AS m6
            FROM "reference"."sale" AS r1
                LEFT JOIN (
                    SELECT r1r1."sale_ref",
                           sum(r1r1."item_net") AS m0,
                           count(*) AS m1
                    FROM "reference"."item" AS r1r1
                    WHERE r1r1."sale_ref" IN (SELECT r1."sale_key" FROM "reference"."sale" AS r1 WHERE r1."account_ref" IN (SELECT t0."account_no" FROM page AS t0))
                    GROUP BY r1r1."sale_ref"
                ) AS r1r1 ON r1r1."sale_ref" = r1."sale_key"
            WHERE r1."account_ref" IN (SELECT t0."account_no" FROM page AS t0)
            GROUP BY r1."account_ref"
        ) AS r1 ON r1."account_ref" = t0."account_no"
) AS r
ORDER BY r.n
