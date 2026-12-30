-- values: p0 Int64, p1 Int64, p2 Int64, p3 Int64
SELECT r.n::bigint, r.c0::integer, r.c1::numeric(38, 10), r.c2::numeric(38, 10), r.c3::bigint, r.c4::numeric(38, 10)
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY t0."deal_no") AS n,
           t0."deal_no" AS c0,
           r1.m0 AS c1,
           r1.m1 AS c2,
           COALESCE(r2.m0, 0) AS c3,
           r3.m0 AS c4
    FROM "reference"."deal" AS t0
        LEFT JOIN (
            SELECT r1."deal_ref",
                   sum(r1."units" * r1."each") AS m0,
                   sum(r1."units" * r1."each" - r1."units" * r1."each" * r1."cut") AS m1
            FROM "reference"."part" AS r1
            GROUP BY r1."deal_ref"
        ) AS r1 ON r1."deal_ref" = t0."deal_no"
        LEFT JOIN (
            SELECT r2."deal_ref",
                   count(*) AS m0
            FROM "reference"."part" AS r2
            WHERE r2."cut" > @p0
            GROUP BY r2."deal_ref"
        ) AS r2 ON r2."deal_ref" = t0."deal_no"
        LEFT JOIN (
            SELECT r3."deal_ref",
                   sum(r3."units" * r3."each") AS m0
            FROM "reference"."part" AS r3
            WHERE r3."units" * r3."each" > @p1
            GROUP BY r3."deal_ref"
        ) AS r3 ON r3."deal_ref" = t0."deal_no"
) AS r
WHERE r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
