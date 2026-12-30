-- values: p0 Int64, p1 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4, r.c5, r.c6, r.c7, r.c8
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n,
           p0.m0 AS c0,
           p0.m1 AS c1,
           p0.m2 AS c2,
           p0.m3 AS c3,
           p0.m4 AS c4,
           p0.m5 AS c5,
           p0.m6 AS c6,
           p0.m7 AS c7,
           p0.m8 AS c8
    FROM (
        SELECT COUNT_BIG(*) AS g0
        FROM [reference].[part] AS t0
    ) AS g
    CROSS JOIN (
        SELECT COUNT_BIG(*) AS m0,
               SUM(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10))) AS m1,
               SUM(CAST(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(t0.[cut] AS decimal(24, 10))) AS m2,
               SUM(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) - CAST(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(t0.[cut] AS decimal(24, 10))) AS m3,
               CAST(ROUND(CAST(SUM(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10))) AS decimal(26, 10)) / NULLIF(CAST(COUNT_BIG(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10))) AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS m4,
               MAX(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10))) AS m5,
               SUM(CAST(CAST(t0.[units] AS bigint) + t0.[units] AS decimal(38, 0))) AS m6,
               SUM(CAST(t0.[units] AS decimal(23, 10)) * CAST(j1.[list] AS decimal(24, 10))) AS m7,
               CAST(ROUND(CAST(SUM(CAST(ROUND(CAST(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS decimal(26, 10)) / NULLIF(CAST(t0.[units] AS decimal(38, 10)), 0), 10) AS decimal(38, 10))) AS decimal(26, 10)) / NULLIF(CAST(COUNT_BIG(CAST(ROUND(CAST(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS decimal(26, 10)) / NULLIF(CAST(t0.[units] AS decimal(38, 10)), 0), 10) AS decimal(38, 10))) AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS m8
        FROM [reference].[part] AS t0
            LEFT JOIN [reference].[goods] AS j1 ON j1.[goods_no] = t0.[goods_ref]
    ) AS p0
) AS r
WHERE r.n > @p0 AND r.n <= @p0 + @p1 + 1
ORDER BY r.n
