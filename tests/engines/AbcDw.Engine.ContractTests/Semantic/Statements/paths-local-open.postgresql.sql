-- values: p0 String, p1 String, p2 Int64, p3 Int64, p4 Int64
SELECT r.n::bigint, r.c0::integer, r.c1::bigint, r.c2::numeric, r.c3::numeric, r.c4::bigint, r.c5::numeric, r.c6::bigint, r.c7::numeric, r.c8::numeric
FROM (
    WITH page AS (
        SELECT ROW_NUMBER() OVER (ORDER BY t0."customer_no") AS n,
               t0."customer_no"
        FROM "reference"."customer" AS t0
        ORDER BY n
        LIMIT @p4 + 1 OFFSET @p3
    )
    SELECT t0.n,
           t0."customer_no" AS c0,
           COALESCE(r1.m0, 0) AS c1,
           r1.m1 AS c2,
           r1.m2 AS c3,
           COALESCE(r2.m0, 0) AS c4,
           r2.m1 AS c5,
           COALESCE(r1.m3, 0) AS c6,
           r1.m4 AS c7,
           r1.m5 AS c8
    FROM page AS t0
        LEFT JOIN (
            SELECT r1."customer_ref",
                   count(*) AS m0,
                   sum(r1r1.m0) AS m1,
                   sum(r1."header_net") AS m2,
                   count(CASE WHEN COALESCE(r1r1.m1, 0) > @p2 THEN 1 END) AS m3,
                   sum(CASE WHEN COALESCE(r1r1.m1, 0) > @p2 THEN r1r1.m0 END) AS m4,
                   sum(CASE WHEN r1."state" = @p1 THEN r1r1.m0 END) AS m5
            FROM "reference"."sale" AS r1
                LEFT JOIN (
                    SELECT r1r1."sale_ref",
                           sum(r1r1."net") AS m0,
                           count(*) AS m1
                    FROM "reference"."sale_item" AS r1r1
                    WHERE r1r1."sale_ref" IN (SELECT r1."sale_no" FROM "reference"."sale" AS r1 WHERE r1."customer_ref" IN (SELECT t0."customer_no" FROM page AS t0))
                    GROUP BY r1r1."sale_ref"
                ) AS r1r1 ON r1r1."sale_ref" = r1."sale_no"
            WHERE r1."customer_ref" IN (SELECT t0."customer_no" FROM page AS t0)
            GROUP BY r1."customer_ref"
        ) AS r1 ON r1."customer_ref" = t0."customer_no"
        LEFT JOIN (
            SELECT r2."customer_ref",
                   count(*) AS m0,
                   sum(r2r1.m0) AS m1
            FROM "reference"."sale" AS r2
                JOIN (
                    SELECT r2r1."sale_ref",
                           sum(r2r1."net") AS m0
                    FROM "reference"."sale_item" AS r2r1
                        LEFT JOIN "reference"."product" AS r2r1j1 ON r2r1j1."code" = r2r1."product_ref"
                    WHERE r2r1."sale_ref" IN (SELECT r2."sale_no" FROM "reference"."sale" AS r2 WHERE r2."customer_ref" IN (SELECT t0."customer_no" FROM page AS t0)) AND r2r1j1."code" = @p0
                    GROUP BY r2r1."sale_ref"
                ) AS r2r1 ON r2r1."sale_ref" = r2."sale_no"
            WHERE r2."customer_ref" IN (SELECT t0."customer_no" FROM page AS t0) AND r2."state" = @p1
            GROUP BY r2."customer_ref"
        ) AS r2 ON r2."customer_ref" = t0."customer_no"
) AS r
ORDER BY r.n
