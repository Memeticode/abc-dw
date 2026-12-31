-- values: p0 String, p1 Int64, p2 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4, r.c5, r.c6
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY CASE WHEN g.g1 IS NULL THEN 1 ELSE 0 END, (g.g1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2) AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2,
           CAST(ROUND(CAST(g.m0 AS decimal(26, 10)) / NULLIF(CAST(g.m1 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c3,
           p0.m0 AS c4,
           CAST(ROUND(CAST(g.m0 AS decimal(26, 10)) / NULLIF(CAST(p0.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c5,
           g.g1 AS c6
    FROM (
        SELECT t0.[account_ref] AS g0,
               MIN(j1.[title]) AS g1,
               COUNT_BIG(CASE WHEN t0.[state] = @p0 AND (t0.[state] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 THEN 1 END) AS m0,
               COUNT_BIG(*) AS m1
        FROM [reference].[sale] AS t0
            LEFT JOIN [reference].[account] AS j1 ON j1.[account_no] = t0.[account_ref]
        GROUP BY t0.[account_ref], (j1.[title] + NCHAR(0)) COLLATE Latin1_General_100_BIN2
    ) AS g
    CROSS JOIN (
        SELECT COUNT_BIG(*) AS m0
        FROM [reference].[sale] AS t0
        WHERE t0.[state] = @p0 AND (t0.[state] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
    ) AS p0
) AS r
WHERE r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
