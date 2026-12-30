-- values: p0 Int64, p1 Int64, p2 Int64
SELECT r.n, r.c0, r.c1, r.c2
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY CASE WHEN g.g0 IS NULL THEN 1 ELSE 0 END, g.g0) AS n,
           g.g0 AS c0,
           g.m0 AS c1,
           g.m1 AS c2
    FROM (
        SELECT CASE WHEN t0.[cut] > @p0 THEN CAST(1 AS bit) WHEN NOT (t0.[cut] > @p0) THEN CAST(0 AS bit) END AS g0,
               COUNT_BIG(*) AS m0,
               SUM(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10))) AS m1
        FROM [reference].[part] AS t0
        GROUP BY CASE WHEN t0.[cut] > @p0 THEN CAST(1 AS bit) WHEN NOT (t0.[cut] > @p0) THEN CAST(0 AS bit) END
    ) AS g
) AS r
WHERE r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
