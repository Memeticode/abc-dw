-- values: p0 Int64, p1 Int64, p2 Int64, p3 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4, r.c5, r.c6, r.c7, r.c8, r.c9
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY CASE WHEN CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) - CAST(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(t0.[cut] AS decimal(24, 10)) IS NULL THEN 1 ELSE 0 END, CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) - CAST(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(t0.[cut] AS decimal(24, 10)) DESC, t0.[part_no]) AS n,
           t0.[part_no] AS c0,
           CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS c1,
           CAST(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(t0.[cut] AS decimal(24, 10)) AS c2,
           CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) - CAST(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(t0.[cut] AS decimal(24, 10)) AS c3,
           CASE WHEN t0.[cut] > @p0 THEN CAST(1 AS bit) WHEN NOT (t0.[cut] > @p0) THEN CAST(0 AS bit) END AS c4,
           CASE WHEN CAST(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(t0.[cut] AS decimal(24, 10)) > @p0 THEN CAST(1 AS bit) WHEN NOT (CAST(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(t0.[cut] AS decimal(24, 10)) > @p0) THEN CAST(0 AS bit) END AS c5,
           CASE WHEN CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) > @p1 AND NOT (t0.[back] = 1) THEN CAST(1 AS bit) WHEN NOT (CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) > @p1 AND NOT (t0.[back] = 1)) THEN CAST(0 AS bit) END AS c6,
           CAST(t0.[units] AS decimal(23, 10)) * CAST(j1.[list] AS decimal(24, 10)) AS c7,
           CAST(ROUND(CAST(CAST(t0.[units] AS decimal(23, 10)) * CAST(t0.[each] AS decimal(24, 10)) AS decimal(26, 10)) / NULLIF(CAST(t0.[units] AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c8,
           CAST(t0.[units] AS bigint) + t0.[units] AS c9
    FROM [reference].[part] AS t0
        LEFT JOIN [reference].[goods] AS j1 ON j1.[goods_no] = t0.[goods_ref]
) AS r
WHERE r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
