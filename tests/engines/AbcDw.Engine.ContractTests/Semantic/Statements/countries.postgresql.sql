-- values: p0 String, p1 String, p2 Int64, p3 Int64
SELECT k.k0::bigint, r.n::bigint, r.c0::text, r.c1::bigint, r.c2::bigint, r.c3::numeric
FROM (
    SELECT (SELECT count(*) FROM (SELECT 1 AS one FROM "source_crm"."party" AS "k" GROUP BY "k"."party_key" HAVING count(*) > 1 OR count("k"."party_key") < count(*)) AS broken) AS k0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY (g.g0) COLLATE "C" ASC NULLS LAST) AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2,
           round((g.m1)::numeric(26, 10) / NULLIF((g.m0)::numeric(38, 10), 0), 10) AS c3
    FROM (
        SELECT MIN("j1"."nation") AS g0,
               count(*) AS m0,
               count(CASE WHEN "t0"."outcome" = @p1 AND ("t0"."outcome") COLLATE "C" = (@p1) COLLATE "C" THEN 1 END) AS m1
        FROM "reference"."contact" AS "t0"
            LEFT JOIN "source_crm"."party" AS "j1" ON "j1"."party_key" = "t0"."callee_ref"
        WHERE "j1"."nation" = @p0 AND ("j1"."nation") COLLATE "C" = (@p0) COLLATE "C"
        GROUP BY ("j1"."nation") COLLATE "C"
    ) AS g
) AS r ON k.k0 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
