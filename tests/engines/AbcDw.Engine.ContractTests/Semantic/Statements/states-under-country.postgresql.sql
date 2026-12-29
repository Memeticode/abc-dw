-- values: p0 String, p1 String, p2 Int64, p3 Int64
SELECT k.k0::bigint, k.k1::bigint, r.n::bigint, r.c0::text, r.c1::bigint, r.c2::bigint, r.c3::numeric, r.c4::numeric
FROM (
    SELECT (SELECT count(*) FROM (SELECT 1 AS one FROM "source_crm"."party" AS k GROUP BY k."party_key" HAVING count(*) > 1 OR count(k."party_key") < count(*)) AS broken) AS k0,
           CASE WHEN EXISTS (SELECT 1 FROM "reference"."contact" AS t0 LEFT JOIN "source_crm"."party" AS j1 ON j1."party_key" = t0."callee_ref" WHERE j1."nation" = @p1) THEN 0 ELSE 1 END AS k1
    OFFSET 0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY (g.g0) COLLATE "C") AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2,
           round(g.m1::numeric(26, 10) / NULLIF(g.m0::numeric(38, 10), 0), 10) AS c3,
           round(g.m0::numeric(26, 10) / NULLIF(p0.m0::numeric(38, 10), 0), 10) AS c4
    FROM (
        SELECT j1."region" AS g0,
               count(*) AS m0,
               count(CASE WHEN t0."outcome" = @p0 THEN 1 END) AS m1
        FROM "reference"."contact" AS t0
            LEFT JOIN "source_crm"."party" AS j1 ON j1."party_key" = t0."callee_ref"
        WHERE j1."nation" = @p1
        GROUP BY j1."region"
    ) AS g
    CROSS JOIN (
        SELECT count(*) AS m0
        FROM "reference"."contact" AS t0
            LEFT JOIN "source_crm"."party" AS j1 ON j1."party_key" = t0."callee_ref"
        WHERE j1."nation" = @p1
    ) AS p0
) AS r ON k.k0 = 0 AND k.k1 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
