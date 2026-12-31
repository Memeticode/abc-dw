-- values: p0 String, p1 Int64, p2 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4, r.c5, r.c6, r.c7
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n,
           g.m0 AS c0,
           g.m1 AS c1,
           g.m2 AS c2,
           g.m3 AS c3,
           g.m4 AS c4,
           CAST(ROUND(CAST(g.m3 AS decimal(26, 10)) / NULLIF(CAST(g.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c5,
           CAST(ROUND(CAST(g.m3 AS decimal(26, 10)) / NULLIF(CAST(g.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c6,
           g.m5 AS c7
    FROM (
        SELECT COUNT_BIG(*) AS m0,
               SUM(t0.[net]) AS m1,
               CAST(ROUND(CAST(SUM(t0.[net]) AS decimal(26, 10)) / NULLIF(CAST(COUNT_BIG(t0.[net]) AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS m2,
               COUNT_BIG(CASE WHEN t0.[state] = @p0 AND (t0.[state] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 THEN 1 END) AS m3,
               SUM(CASE WHEN t0.[state] = @p0 AND (t0.[state] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 THEN t0.[net] END) AS m4,
               SUM(CASE WHEN t0.[state] = @p0 AND (t0.[state] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 AND t0.[late] = 1 THEN t0.[net] END) AS m5
        FROM [reference].[sale] AS t0
    ) AS g
) AS r
WHERE r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
