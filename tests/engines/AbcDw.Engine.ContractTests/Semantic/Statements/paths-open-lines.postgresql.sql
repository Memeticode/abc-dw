-- values: p0 String, p1 String, p2 Int64, p3 Int64, p4 Int64, p5 Int64
SELECT k.k0::bigint, k.k1::bigint, r.n::bigint, r.c0::integer, r.c1::text, r.c2::numeric
FROM (
    SELECT CASE WHEN EXISTS (SELECT 1 FROM "reference"."sale" AS t0 JOIN (SELECT r1."sale_ref" FROM "reference"."sale_item" AS r1 LEFT JOIN "reference"."product" AS r1j1 ON r1j1."code" = r1."product_ref" WHERE r1j1."code" = @p0 GROUP BY r1."sale_ref") AS r1 ON r1."sale_ref" = t0."sale_no" WHERE t0."state" = @p1 AND t0."customer_ref" = @p2 AND t0."sale_no" = @p3) THEN 0 ELSE 1 END AS k0,
           CASE WHEN EXISTS (SELECT 1 FROM "reference"."customer" AS t0 WHERE t0."customer_no" = @p2) THEN 0 ELSE 1 END AS k1
    OFFSET 0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY t0."item_no") AS n,
           t0."item_no" AS c0,
           t0."product_ref" AS c1,
           t0."net" AS c2
    FROM "reference"."sale_item" AS t0
        LEFT JOIN "reference"."product" AS j1 ON j1."code" = t0."product_ref"
    WHERE j1."code" = @p0 AND t0."sale_ref" = @p3
) AS r ON k.k0 = 0 AND k.k1 = 0 AND r.n > @p4 AND r.n <= @p4 + @p5 + 1
ORDER BY r.n
