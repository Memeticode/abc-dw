-- values: p0 Int64, p1 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4, r.c5
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY CASE WHEN g.g0 IS NULL THEN 1 ELSE 0 END, g.g0) AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2,
           g.m2 AS c3,
           g.m3 AS c4,
           CAST(ROUND(CAST(g.m1 AS decimal(26, 10)) / NULLIF(CAST(p0.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c5
    FROM (
        SELECT t0.w0 AS g0,
               COUNT_BIG(*) AS m0,
               SUM(t0.h0) AS m1,
               CAST(ROUND(CAST(SUM(t0.h0) AS decimal(26, 10)) / NULLIF(CAST(COUNT_BIG(t0.h0) AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS m2,
               MAX(t0.h1) AS m3
        FROM (
            SELECT CASE WHEN r1.m0 IS NOT NULL THEN NTILE(4) OVER (PARTITION BY CASE WHEN r1.m0 IS NULL THEN 1 ELSE 0 END ORDER BY r1.m0, t0.[account_no]) END AS w0,
                   r1.m0 AS h0,
                   COALESCE(r1.m1, 0) AS h1
            FROM [reference].[account] AS t0
                LEFT JOIN (
                    SELECT r1.[account_ref],
                           SUM(r1.[net]) AS m0,
                           COUNT_BIG(*) AS m1
                    FROM [reference].[sale] AS r1
                    GROUP BY r1.[account_ref]
                ) AS r1 ON r1.[account_ref] = t0.[account_no]
        ) AS t0
        GROUP BY t0.w0
    ) AS g
    CROSS JOIN (
        SELECT SUM(r1.m0) AS m0
        FROM [reference].[account] AS t0
            LEFT JOIN (
                SELECT r1.[account_ref],
                       SUM(r1.[net]) AS m0
                FROM [reference].[sale] AS r1
                GROUP BY r1.[account_ref]
            ) AS r1 ON r1.[account_ref] = t0.[account_no]
    ) AS p0
) AS r
WHERE r.n > @p0 AND r.n <= @p0 + @p1 + 1
ORDER BY r.n
