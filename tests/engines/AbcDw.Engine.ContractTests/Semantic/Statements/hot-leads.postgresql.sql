-- values: p0 String, p1 String, p2 Int64, p3 Int64
SELECT k.k0::bigint, r.n::bigint, r.c0::bigint, r.c1::text
FROM (
    SELECT (SELECT count(*) FROM (SELECT 1 AS one FROM "source_crm"."party" AS "k" GROUP BY "k"."party_key" HAVING count(*) > 1 OR count("k"."party_key") < count(*)) AS broken) AS k0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY "t0"."contact_key" ASC NULLS LAST) AS n,
           "t0"."contact_key" AS c0,
           "j1"."full_name" AS c1
    FROM "reference"."contact" AS "t0"
        LEFT JOIN "source_crm"."party" AS "j1" ON "j1"."party_key" = "t0"."callee_ref"
    WHERE ("t0"."outcome" = @p0 AND ("t0"."outcome") COLLATE "C" = (@p0) COLLATE "C") AND ("j1"."nation" = @p1 AND ("j1"."nation") COLLATE "C" = (@p1) COLLATE "C")
) AS r ON k.k0 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
