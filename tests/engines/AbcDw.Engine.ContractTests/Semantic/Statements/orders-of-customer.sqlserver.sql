-- values: p0 Int64, p1 Int64, p2 Int64
SELECT k.k0, r.n, r.c0, r.c1, r.c2, r.c3
FROM (
    SELECT CASE WHEN EXISTS (SELECT 1 FROM [reference].[account] AS t0 WHERE t0.[account_no] = @p0) THEN 0 ELSE 1 END AS k0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY CASE WHEN g.g0 IS NULL THEN 1 ELSE 0 END, (g.g0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2) AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2,
           CAST(ROUND(CAST(g.m1 AS decimal(26, 10)) / NULLIF(CAST(p0.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c3
    FROM (
        SELECT MIN(t0.[state]) AS g0,
               COUNT_BIG(*) AS m0,
               SUM(t0.[net]) AS m1
        FROM [reference].[sale] AS t0
        WHERE t0.[account_ref] = @p0
        GROUP BY (t0.[state] + NCHAR(0)) COLLATE Latin1_General_100_BIN2
    ) AS g
    CROSS JOIN (
        SELECT SUM(t0.[net]) AS m0
        FROM [reference].[sale] AS t0
        WHERE t0.[account_ref] = @p0
    ) AS p0
) AS r ON k.k0 = 0 AND r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
