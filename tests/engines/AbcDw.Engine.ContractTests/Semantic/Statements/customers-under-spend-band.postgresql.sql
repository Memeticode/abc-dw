-- values: p0 Int64, p1 Int64, p2 Int64
SELECT k.k0::bigint, r.n::bigint, r.c0::text, r.c1::numeric, r.c2::integer
FROM (
    SELECT CASE WHEN EXISTS (SELECT 1 FROM (SELECT CASE WHEN r1.m0 IS NOT NULL THEN NTILE(4) OVER (PARTITION BY CASE WHEN r1.m0 IS NULL THEN 1 ELSE 0 END ORDER BY r1.m0, t0."account_no") END AS w0 FROM "reference"."account" AS t0 LEFT JOIN (SELECT r1."account_ref", sum(r1."net") AS m0 FROM "reference"."sale" AS r1 GROUP BY r1."account_ref") AS r1 ON r1."account_ref" = t0."account_no") AS t0 WHERE t0.w0 = @p0) THEN 0 ELSE 1 END AS k0
    OFFSET 0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY t0."account_no") AS n,
           t0."title" AS c0,
           t0.h0 AS c1,
           t0."account_no" AS c2
    FROM (
        SELECT t0."account_no",
               t0."title",
               CASE WHEN r1.m0 IS NOT NULL THEN NTILE(4) OVER (PARTITION BY CASE WHEN r1.m0 IS NULL THEN 1 ELSE 0 END ORDER BY r1.m0, t0."account_no") END AS w0,
               r1.m0 AS h0
        FROM "reference"."account" AS t0
            LEFT JOIN (
                SELECT r1."account_ref",
                       sum(r1."net") AS m0
                FROM "reference"."sale" AS r1
                GROUP BY r1."account_ref"
            ) AS r1 ON r1."account_ref" = t0."account_no"
    ) AS t0
    WHERE t0.w0 = @p0
) AS r ON k.k0 = 0 AND r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
