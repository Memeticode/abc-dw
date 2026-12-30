-- values: p0 Decimal, p1 Decimal, p2 Int64, p3 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4, r.c5, r.c6, r.c7, r.c8
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n,
           p0.m0 AS c0,
           p0.m1 AS c1,
           p0.m1 - p0.m2 AS c2,
           CAST(ROUND(CAST(p0.m2 AS decimal(26, 10)) / NULLIF(CAST(p0.m1 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c3,
           CAST(ROUND(CAST(p0.m1 AS decimal(26, 10)) / NULLIF(CAST(p0.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c4,
           CASE WHEN CAST(ROUND(CAST(p0.m2 AS decimal(26, 10)) / NULLIF(CAST(p0.m1 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) > @p0 THEN CAST(1 AS bit) WHEN NOT (CAST(ROUND(CAST(p0.m2 AS decimal(26, 10)) / NULLIF(CAST(p0.m1 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) > @p0) THEN CAST(0 AS bit) END AS c5,
           CAST(p0.m3 AS decimal(38, 10)) + CAST(p0.m0 AS decimal(38, 10)) AS c6,
           CAST(p0.m1 - p0.m2 AS decimal(23, 10)) * CAST(@p1 AS decimal(24, 10)) AS c7,
           p0.m4 - p0.m5 AS c8
    FROM (
        SELECT COUNT_BIG(*) AS g0
        FROM [reference].[part] AS t0
    ) AS g
    CROSS JOIN (
        SELECT COUNT_BIG(*) AS m0,
               SUM(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10))) AS m1,
               SUM(CAST(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(t0.[cut] AS decimal(24, 10))) AS m2,
               SUM(CAST(CAST(t0.[units] AS bigint) + t0.[units] AS decimal(38, 0))) AS m3,
               MAX(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10))) AS m4,
               MIN(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10))) AS m5
        FROM [reference].[part] AS t0
    ) AS p0
) AS r
WHERE r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
