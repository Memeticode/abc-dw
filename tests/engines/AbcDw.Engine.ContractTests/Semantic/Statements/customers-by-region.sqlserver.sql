-- values: p0 String, p1 Int64, p2 Int64, p3 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY CASE WHEN g.g0 IS NULL THEN 1 ELSE 0 END, (g.g0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2) AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2,
           g.m2 AS c3,
           g.m3 AS c4
    FROM (
        SELECT MIN(t0.[area]) AS g0,
               COUNT_BIG(*) AS m0,
               SUM(r1.m0) AS m1,
               SUM(CAST(COALESCE(r1.m1, 0) AS decimal(38, 0))) AS m2,
               COUNT_BIG(CASE WHEN COALESCE(r1.m1, 0) > @p1 THEN 1 END) AS m3
        FROM [reference].[account] AS t0
            LEFT JOIN (
                SELECT r1.[account_ref],
                       SUM(r1.[net]) AS m0,
                       COUNT_BIG(*) AS m1
                FROM [reference].[sale] AS r1
                WHERE r1.[state] = @p0 AND (r1.[state] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
                GROUP BY r1.[account_ref]
            ) AS r1 ON r1.[account_ref] = t0.[account_no]
        GROUP BY (t0.[area] + NCHAR(0)) COLLATE Latin1_General_100_BIN2
    ) AS g
) AS r
WHERE r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
