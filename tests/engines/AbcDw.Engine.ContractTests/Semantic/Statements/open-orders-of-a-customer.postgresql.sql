-- values: p0 String, p1 Int64, p2 Int64, p3 Int64
SELECT k.k0::bigint, r.n::bigint, r.c0::integer, r.c1::text, r.c2::numeric
FROM (
    SELECT CASE WHEN EXISTS (SELECT 1 FROM "reference"."account" AS t0 WHERE t0."account_no" = @p1) THEN 0 ELSE 1 END AS k0
    OFFSET 0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY t0."sale_no") AS n,
           t0."sale_no" AS c0,
           t0."state" AS c1,
           t0."net" AS c2
    FROM "reference"."sale" AS t0
    WHERE t0."state" = @p0 AND t0."account_ref" = @p1
) AS r ON k.k0 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
