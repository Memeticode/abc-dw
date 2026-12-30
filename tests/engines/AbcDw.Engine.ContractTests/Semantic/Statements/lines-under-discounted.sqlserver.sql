-- values: p0 Int64, p1 Int64, p2 Int64
SELECT k.k0, r.n, r.c0
FROM (
    SELECT CASE WHEN EXISTS (SELECT 1 FROM [reference].[part] AS t0 WHERE t0.[cut] > @p0) THEN 0 ELSE 1 END AS k0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY t0.[part_no]) AS n,
           t0.[part_no] AS c0
    FROM [reference].[part] AS t0
    WHERE t0.[cut] > @p0
) AS r ON k.k0 = 0 AND r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
