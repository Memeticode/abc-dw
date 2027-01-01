-- values: p0 Int64, p1 Int64, p2 Int64, p3 Int64
SELECT r.n::bigint, r.c0::integer, r.c1::numeric(38, 10), r.c2::numeric(38, 10), r.c3::bigint, r.c4::numeric(38, 10)
FROM (
    WITH page AS (
        SELECT ROW_NUMBER() OVER (ORDER BY t0."deal_no") AS n,
               t0."deal_no"
        FROM "reference"."deal" AS t0
        ORDER BY n
        LIMIT @p3 + 1 OFFSET @p2
    )
    SELECT t0.n,
           t0."deal_no" AS c0,
           r1.m0 AS c1,
           r1.m1 AS c2,
           COALESCE(r1.m2, 0) AS c3,
           r1.m3 AS c4
    FROM page AS t0
        LEFT JOIN (
            SELECT r1."deal_ref",
                   sum(r1."units" * r1."each") AS m0,
                   sum(r1."units" * r1."each" - r1."units" * r1."each" * r1."cut") AS m1,
                   count(CASE WHEN r1."cut" > @p0 THEN 1 END) AS m2,
                   sum(CASE WHEN r1."units" * r1."each" > @p1 THEN r1."units" * r1."each" END) AS m3
            FROM "reference"."part" AS r1
            WHERE r1."deal_ref" IN (SELECT t0."deal_no" FROM page AS t0)
            GROUP BY r1."deal_ref"
        ) AS r1 ON r1."deal_ref" = t0."deal_no"
) AS r
ORDER BY r.n
