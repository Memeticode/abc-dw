-- values: p0 Int64, p1 Int64
SELECT r.n::bigint, r.c0::bigint, r.c1::bigint
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY g.g0) AS n,
           g.g0 AS c0,
           g.m0 AS c1
    FROM (
        SELECT t0.w0 AS g0,
               count(*) AS m0
        FROM (
            SELECT CASE WHEN t0."seconds" IS NOT NULL THEN NTILE(4) OVER (PARTITION BY CASE WHEN t0."seconds" IS NULL THEN 1 ELSE 0 END ORDER BY t0."seconds", t0."contact_key") END AS w0
            FROM "reference"."contact" AS t0
        ) AS t0
        GROUP BY t0.w0
    ) AS g
) AS r
WHERE r.n > @p0 AND r.n <= @p0 + @p1 + 1
ORDER BY r.n
