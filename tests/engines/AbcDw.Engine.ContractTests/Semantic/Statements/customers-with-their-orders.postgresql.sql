-- values: p0 Int64, p1 Int64, p2 Int64
SELECT r.n::bigint, r.c0::text, r.c1::numeric(38, 10), r.c2::numeric(38, 10), r.c3::numeric(38, 10), r.c4::bigint, r.c5::bigint, r.c6::numeric(38, 10), r.c7::numeric, r.c8::integer
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY t0."account_no") AS n,
           t0."title" AS c0,
           r1.m0 AS c1,
           r1.m1 AS c2,
           r1.m0 - r1.m1 AS c3,
           COALESCE(r1.m2, 0) AS c4,
           COALESCE(r2.m0, 0) AS c5,
           r2.m1 AS c6,
           round(r1.m1::numeric(26, 10) / NULLIF((COALESCE(r1.m2, 0))::numeric(38, 10), 0), 10) AS c7,
           t0."account_no" AS c8
    FROM "reference"."account" AS t0
        LEFT JOIN (
            SELECT r1."account_ref",
                   sum(r1r1.m0) AS m0,
                   sum(r1r1.m1) AS m1,
                   count(*) AS m2
            FROM "reference"."deal" AS r1
                LEFT JOIN (
                    SELECT r1r1."deal_ref",
                           sum(r1r1."units" * r1r1."each") AS m0,
                           sum(r1r1."units" * r1r1."each" - r1r1."units" * r1r1."each" * r1r1."cut") AS m1
                    FROM "reference"."part" AS r1r1
                    GROUP BY r1r1."deal_ref"
                ) AS r1r1 ON r1r1."deal_ref" = r1."deal_no"
            GROUP BY r1."account_ref"
        ) AS r1 ON r1."account_ref" = t0."account_no"
        LEFT JOIN (
            SELECT r2."account_ref",
                   count(*) AS m0,
                   sum(r2r1.m1) AS m1
            FROM "reference"."deal" AS r2
                LEFT JOIN (
                    SELECT r2r1."deal_ref",
                           sum(r2r1."units" * r2r1."each") AS m0,
                           sum(r2r1."units" * r2r1."each" - r2r1."units" * r2r1."each" * r2r1."cut") AS m1
                    FROM "reference"."part" AS r2r1
                    GROUP BY r2r1."deal_ref"
                ) AS r2r1 ON r2r1."deal_ref" = r2."deal_no"
            WHERE r2r1.m0 - r2r1.m1 > @p0
            GROUP BY r2."account_ref"
        ) AS r2 ON r2."account_ref" = t0."account_no"
) AS r
WHERE r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
