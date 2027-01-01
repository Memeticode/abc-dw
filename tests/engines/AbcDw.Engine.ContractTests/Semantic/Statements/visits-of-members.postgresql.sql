-- values: p0 Int64, p1 Int64
SELECT k.k0::bigint, r.n::bigint, r.c0::text, r.c1::text, r.c2::bigint
FROM (
    SELECT (SELECT count(*) FROM (SELECT 1 AS one FROM "reference"."member" AS k GROUP BY k."code" HAVING count(*) > 1 OR count(k."code") < count(*)) AS broken) AS k0
    OFFSET 0
) AS k
LEFT JOIN (
    WITH page AS (
        SELECT ROW_NUMBER() OVER (ORDER BY (t0."code") COLLATE "C") AS n,
               t0."code",
               t0."title"
        FROM "reference"."member" AS t0
        ORDER BY n
        LIMIT @p1 + 1 OFFSET @p0
    )
    SELECT t0.n,
           t0."code" AS c0,
           t0."title" AS c1,
           COALESCE(r1.m0, 0) AS c2
    FROM page AS t0
        LEFT JOIN (
            SELECT r1."member_ref",
                   count(*) AS m0
            FROM "reference"."visit" AS r1
            WHERE r1."member_ref" IN (SELECT t0."code" FROM page AS t0)
            GROUP BY r1."member_ref"
        ) AS r1 ON r1."member_ref" = t0."code"
) AS r ON k.k0 = 0
ORDER BY r.n
