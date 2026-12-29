-- values: p0 Int64, p1 Int64, p2 Int64
SELECT k.k0::bigint, r.n::bigint, r.c0::bigint, r.c1::bigint, r.c2::bigint, r.c3::bigint
FROM (
    SELECT CASE WHEN EXISTS (SELECT 1 FROM (SELECT CASE WHEN t0."seconds" IS NOT NULL THEN NTILE(4) OVER (PARTITION BY CASE WHEN t0."seconds" IS NULL THEN 1 ELSE 0 END ORDER BY t0."seconds", t0."contact_key") END AS w0 FROM "reference"."contact" AS t0) AS t0 WHERE t0.w0 = @p0) THEN 0 ELSE 1 END AS k0
    OFFSET 0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY g.g0) AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           p0.m0 AS c2,
           p1.m0 AS c3
    FROM (
        SELECT t0.w0 AS g0,
               count(*) AS m0
        FROM (
            SELECT CASE WHEN t0."seconds" IS NOT NULL THEN NTILE(3) OVER (PARTITION BY CASE WHEN t0."seconds" IS NULL THEN 1 ELSE 0 END ORDER BY t0."seconds", t0."contact_key") END AS w0
            FROM (
                SELECT t0."contact_key",
                       t0."seconds",
                       CASE WHEN t0."seconds" IS NOT NULL THEN NTILE(4) OVER (PARTITION BY CASE WHEN t0."seconds" IS NULL THEN 1 ELSE 0 END ORDER BY t0."seconds", t0."contact_key") END AS w0
                FROM "reference"."contact" AS t0
            ) AS t0
            WHERE t0.w0 = @p0
        ) AS t0
        GROUP BY t0.w0
    ) AS g
    CROSS JOIN (
        SELECT count(*) AS m0
        FROM (
            SELECT CASE WHEN t0."seconds" IS NOT NULL THEN NTILE(4) OVER (PARTITION BY CASE WHEN t0."seconds" IS NULL THEN 1 ELSE 0 END ORDER BY t0."seconds", t0."contact_key") END AS w0
            FROM "reference"."contact" AS t0
        ) AS t0
        WHERE t0.w0 = @p0
    ) AS p0
    CROSS JOIN (
        SELECT count(*) AS m0
        FROM "reference"."contact" AS t0
    ) AS p1
) AS r ON k.k0 = 0 AND r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
