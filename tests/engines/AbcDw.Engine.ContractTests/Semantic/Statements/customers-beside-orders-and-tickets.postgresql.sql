-- values: p0 Int64, p1 Int64
SELECT r.n::bigint, r.c0::text, r.c1::numeric(38, 10), r.c2::numeric, r.c3::numeric, r.c4::numeric, r.c5::bigint, r.c6::integer
FROM (
    WITH page AS (
        SELECT ROW_NUMBER() OVER (ORDER BY t0."account_no") AS n,
               t0."title",
               t0."account_no"
        FROM "reference"."account" AS t0
        ORDER BY n
        LIMIT @p1 + 1 OFFSET @p0
    )
    SELECT t0.n,
           t0."title" AS c0,
           r1.m0 - r1.m1 AS c1,
           round(r1.m1::numeric(26, 10) / NULLIF((COALESCE(r1.m2, 0))::numeric(38, 10), 0), 10) AS c2,
           round(r1.m3::numeric(26, 10) / NULLIF(r1.m0::numeric(38, 10), 0), 10) AS c3,
           round(r1.m1::numeric(26, 10) / NULLIF(r2.m0::numeric(38, 10), 0), 10) AS c4,
           COALESCE(r1.m2, 0) + COALESCE(r2.m1, 0) AS c5,
           t0."account_no" AS c6
    FROM page AS t0
        LEFT JOIN (
            SELECT r1."account_ref",
                   sum(r1r1.m0) AS m0,
                   sum(r1r1.m1) AS m1,
                   count(*) AS m2,
                   sum(r1r1.m0 - r1r1.m2) AS m3
            FROM "reference"."deal" AS r1
                LEFT JOIN (
                    SELECT r1r1."deal_ref",
                           sum(r1r1."units" * r1r1."each") AS m0,
                           sum(r1r1."units" * r1r1."each" - r1r1."units" * r1r1."each" * r1r1."cut") AS m1,
                           sum(r1r1."units" * r1r1."each" * r1r1."cut") AS m2
                    FROM "reference"."part" AS r1r1
                    WHERE r1r1."deal_ref" IN (SELECT r1."deal_no" FROM "reference"."deal" AS r1 WHERE r1."account_ref" IN (SELECT t0."account_no" FROM page AS t0))
                    GROUP BY r1r1."deal_ref"
                ) AS r1r1 ON r1r1."deal_ref" = r1."deal_no"
            WHERE r1."account_ref" IN (SELECT t0."account_no" FROM page AS t0)
            GROUP BY r1."account_ref"
        ) AS r1 ON r1."account_ref" = t0."account_no"
        LEFT JOIN (
            SELECT r2."account_ref",
                   sum(r2."spent") AS m0,
                   count(*) AS m1
            FROM "reference"."call" AS r2
            WHERE r2."account_ref" IN (SELECT t0."account_no" FROM page AS t0)
            GROUP BY r2."account_ref"
        ) AS r2 ON r2."account_ref" = t0."account_no"
) AS r
ORDER BY r.n
