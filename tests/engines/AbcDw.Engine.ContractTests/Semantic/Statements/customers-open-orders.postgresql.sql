-- values: p0 String, p1 Int64, p2 Int64
SELECT r.n::bigint, r.c0::text, r.c1::bigint, r.c2::numeric, r.c3::numeric, r.c4::bigint, r.c5::numeric, r.c6::numeric, r.c7::numeric, r.c8::numeric, r.c9::numeric, r.c10::bigint, r.c11::bigint, r.c12::integer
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
           COALESCE(r1.m3, 0) AS c4,
           r1.m4 AS c5,
           r1.m4 AS c6,
           round((COALESCE(r1.m3, 0))::numeric(26, 10) / NULLIF((COALESCE(r1.m0, 0))::numeric(38, 10), 0), 10) AS c7,
           round((COALESCE(r1.m3, 0))::numeric(26, 10) / NULLIF((COALESCE(r1.m3, 0))::numeric(38, 10), 0), 10) AS c8,
           r1.m5 AS c9,
           COALESCE(r2.m0, 0) AS c10,
           COALESCE(r2.m1, 0) AS c11,
           t0."account_no" AS c12
    FROM page AS t0
        LEFT JOIN (
            SELECT r1."account_ref",
                   count(*) AS m0,
                   sum(r1."net") AS m1,
                   round((sum(r1."net"))::numeric(26, 10) / NULLIF((count(r1."net"))::numeric(38, 10), 0), 10) AS m2,
                   count(CASE WHEN r1."state" = @p0 THEN 1 END) AS m3,
                   sum(CASE WHEN r1."state" = @p0 THEN r1."net" END) AS m4,
                   sum(CASE WHEN r1."state" = @p0 AND r1."late" THEN r1."net" END) AS m5
            FROM "reference"."sale" AS r1
            WHERE r1."account_ref" IN (SELECT t0."account_no" FROM page AS t0)
            GROUP BY r1."account_ref"
        ) AS r1 ON r1."account_ref" = t0."account_no"
        LEFT JOIN (
            SELECT r2."account_ref",
                   count(*) AS m0,
                   count(CASE WHEN r2."urgent" THEN 1 END) AS m1
            FROM "reference"."ticket" AS r2
            WHERE r2."account_ref" IN (SELECT t0."account_no" FROM page AS t0)
            GROUP BY r2."account_ref"
        ) AS r2 ON r2."account_ref" = t0."account_no"
) AS r
ORDER BY r.n
