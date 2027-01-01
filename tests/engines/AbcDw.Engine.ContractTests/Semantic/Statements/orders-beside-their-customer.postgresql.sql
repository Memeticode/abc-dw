-- values: p0 Int64, p1 Int64, p2 Int64
SELECT r.n::bigint, r.c0::integer, r.c1::numeric(38, 10), r.c2::boolean, r.c3::bigint, r.c4::numeric
FROM (
    WITH page AS (
        SELECT ROW_NUMBER() OVER (ORDER BY t0."deal_no") AS n,
               t0."deal_no",
               t0."account_ref"
        FROM "reference"."deal" AS t0
        ORDER BY n
        LIMIT @p2 + 1 OFFSET @p1
    )
    SELECT t0.n,
           t0."deal_no" AS c0,
           r1.m0 - r1.m1 AS c1,
           (r1.m0 - r1.m1 > @p0) AS c2,
           CASE WHEN j1."account_no" IS NOT NULL THEN COALESCE(r2.m0, 0) END AS c3,
           round(r1.m1::numeric(26, 10) / NULLIF(r2.m1::numeric(38, 10), 0), 10) AS c4
    FROM page AS t0
        LEFT JOIN "reference"."account" AS j1 ON j1."account_no" = t0."account_ref"
        LEFT JOIN (
            SELECT r1."deal_ref",
                   sum(r1."units" * r1."each") AS m0,
                   sum(r1."units" * r1."each" - r1."units" * r1."each" * r1."cut") AS m1
            FROM "reference"."part" AS r1
            WHERE r1."deal_ref" IN (SELECT t0."deal_no" FROM page AS t0)
            GROUP BY r1."deal_ref"
        ) AS r1 ON r1."deal_ref" = t0."deal_no"
        LEFT JOIN (
            SELECT r2."account_ref",
                   count(*) AS m0,
                   sum(r2r1.m0) AS m1
            FROM "reference"."deal" AS r2
                LEFT JOIN (
                    SELECT r2r1."deal_ref",
                           sum(r2r1."units" * r2r1."each" - r2r1."units" * r2r1."each" * r2r1."cut") AS m0
                    FROM "reference"."part" AS r2r1
                    GROUP BY r2r1."deal_ref"
                ) AS r2r1 ON r2r1."deal_ref" = r2."deal_no"
            GROUP BY r2."account_ref"
        ) AS r2 ON r2."account_ref" = j1."account_no"
) AS r
ORDER BY r.n
