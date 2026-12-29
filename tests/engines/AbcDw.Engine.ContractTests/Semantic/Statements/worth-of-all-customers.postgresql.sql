-- values: p0 Int64, p1 Int64
SELECT r.n::bigint, r.c0::bigint, r.c1::numeric, r.c2::numeric, r.c3::bigint, r.c4::numeric
FROM (
    SELECT ROW_NUMBER() OVER () AS n,
           p0.m0 AS c0,
           p0.m1 AS c1,
           p0.m2 AS c2,
           p0.m3 AS c3,
           p0.m4 AS c4
    FROM (
        SELECT count(*) AS g0
        FROM "reference"."account" AS t0
    ) AS g
    CROSS JOIN (
        SELECT count(*) AS m0,
               sum(r1.m0) AS m1,
               round((sum(r1.m0))::numeric(26, 10) / NULLIF((count(r1.m0))::numeric(38, 10), 0), 10) AS m2,
               MAX(COALESCE(r1.m1, 0)) AS m3,
               sum(r1.m2) AS m4
        FROM "reference"."account" AS t0
            LEFT JOIN (
                SELECT r1."account_ref",
                       sum(r1."net") AS m0,
                       count(*) AS m1,
                       sum(r1r1.m0) AS m2
                FROM "reference"."sale" AS r1
                    LEFT JOIN (
                        SELECT r1r1."sale_ref",
                               sum(r1r1."item_net") AS m0
                        FROM "reference"."item" AS r1r1
                        GROUP BY r1r1."sale_ref"
                    ) AS r1r1 ON r1r1."sale_ref" = r1."sale_key"
                GROUP BY r1."account_ref"
            ) AS r1 ON r1."account_ref" = t0."account_no"
    ) AS p0
) AS r
WHERE r.n > @p0 AND r.n <= @p0 + @p1 + 1
ORDER BY r.n
