-- values: p0 Int64, p1 Decimal, p2 Int64, p3 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4, r.c5, r.c6, r.c7, r.c8, r.c9
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY CASE WHEN CAST(ROUND(CAST(g.m1 AS decimal(26, 10)) / NULLIF(CAST(g.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) IS NULL THEN 1 ELSE 0 END, CAST(ROUND(CAST(g.m1 AS decimal(26, 10)) / NULLIF(CAST(g.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) DESC, CASE WHEN g.g0 IS NULL THEN 1 ELSE 0 END, g.g0) AS n,
           g.g0 AS c0,
           g.m0 - g.m1 AS c1,
           CAST(ROUND(CAST(g.m1 AS decimal(26, 10)) / NULLIF(CAST(g.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c2,
           CAST(ROUND(CAST(g.m0 AS decimal(26, 10)) / NULLIF(CAST(g.m2 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c3,
           CASE WHEN CAST(ROUND(CAST(g.m1 AS decimal(26, 10)) / NULLIF(CAST(g.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) > @p1 THEN CAST(1 AS bit) WHEN NOT (CAST(ROUND(CAST(g.m1 AS decimal(26, 10)) / NULLIF(CAST(g.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) > @p1) THEN CAST(0 AS bit) END AS c4,
           CAST(g.m3 AS decimal(38, 10)) + CAST(g.m2 AS decimal(38, 10)) AS c5,
           g.m4 - g.m5 AS c6,
           CAST(ROUND(CAST(g.m6 AS decimal(26, 10)) / NULLIF(CAST(g.m7 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c7,
           CAST(ROUND(CAST(p0.m0 AS decimal(26, 10)) / NULLIF(CAST(p0.m1 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c8,
           CAST(ROUND(CAST(g.m0 - g.m1 AS decimal(26, 10)) / NULLIF(CAST(p0.m1 - p0.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c9
    FROM (
        SELECT CASE WHEN t0.[cut] > @p0 THEN CAST(1 AS bit) WHEN NOT (t0.[cut] > @p0) THEN CAST(0 AS bit) END AS g0,
               SUM(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10))) AS m0,
               SUM(CAST(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(t0.[cut] AS decimal(24, 10))) AS m1,
               COUNT_BIG(*) AS m2,
               SUM(CAST(CAST(t0.[units] AS bigint) + t0.[units] AS decimal(38, 0))) AS m3,
               MAX(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10))) AS m4,
               MIN(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10))) AS m5,
               SUM(CASE WHEN NOT (t0.[back] = 1) THEN CAST(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(t0.[cut] AS decimal(24, 10)) END) AS m6,
               SUM(CASE WHEN NOT (t0.[back] = 1) THEN CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) END) AS m7
        FROM [reference].[part] AS t0
        GROUP BY CASE WHEN t0.[cut] > @p0 THEN CAST(1 AS bit) WHEN NOT (t0.[cut] > @p0) THEN CAST(0 AS bit) END
    ) AS g
    CROSS JOIN (
        SELECT SUM(CAST(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(t0.[cut] AS decimal(24, 10))) AS m0,
               SUM(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10))) AS m1
        FROM [reference].[part] AS t0
    ) AS p0
) AS r
WHERE r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
