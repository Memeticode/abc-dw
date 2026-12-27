-- values: p0 String, p1 String, p2 Int64, p3 Int64
SELECT k.k0, k.k1, r.n, r.c0, r.c1, r.c2, r.c3, r.c4
FROM (
    SELECT (SELECT COUNT_BIG(*) FROM (SELECT 1 AS one FROM [source_crm].[party] AS k GROUP BY k.[party_key] HAVING COUNT_BIG(*) > 1 OR COUNT_BIG(k.[party_key]) < COUNT_BIG(*)) AS broken) AS k0,
           CASE WHEN EXISTS (SELECT 1 FROM [reference].[contact] AS t0 LEFT JOIN [source_crm].[party] AS j1 ON j1.[party_key] = t0.[callee_ref] WHERE j1.[nation] = @p1 AND (j1.[nation] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2) THEN 0 ELSE 1 END AS k1
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY CASE WHEN g.g0 IS NULL THEN 1 ELSE 0 END, (g.g0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2) AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2,
           CAST(ROUND(CAST(g.m1 AS decimal(26, 10)) / NULLIF(CAST(g.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c3,
           CAST(ROUND(CAST(g.m0 AS decimal(26, 10)) / NULLIF(CAST(p0.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c4
    FROM (
        SELECT MIN(j1.[region]) AS g0,
               COUNT_BIG(*) AS m0,
               COUNT_BIG(CASE WHEN t0.[outcome] = @p0 AND (t0.[outcome] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 THEN 1 END) AS m1
        FROM [reference].[contact] AS t0
            LEFT JOIN [source_crm].[party] AS j1 ON j1.[party_key] = t0.[callee_ref]
        WHERE j1.[nation] = @p1 AND (j1.[nation] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
        GROUP BY (j1.[region] + NCHAR(0)) COLLATE Latin1_General_100_BIN2
    ) AS g
    CROSS JOIN (
        SELECT COUNT_BIG(*) AS m0
        FROM [reference].[contact] AS t0
            LEFT JOIN [source_crm].[party] AS j1 ON j1.[party_key] = t0.[callee_ref]
        WHERE j1.[nation] = @p1 AND (j1.[nation] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
    ) AS p0
) AS r ON k.k0 = 0 AND k.k1 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
