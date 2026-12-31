-- values: p0 String, p1 Int64, p2 Int64, p3 Int64
SELECT k.k0, r.n, r.c0, r.c1, r.c2
FROM (
    SELECT CASE WHEN EXISTS (SELECT 1 FROM [reference].[account] AS t0 WHERE t0.[account_no] = @p1) THEN 0 ELSE 1 END AS k0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY t0.[sale_no]) AS n,
           t0.[sale_no] AS c0,
           t0.[state] AS c1,
           t0.[net] AS c2
    FROM [reference].[sale] AS t0
    WHERE t0.[state] = @p0 AND (t0.[state] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 AND t0.[account_ref] = @p1
) AS r ON k.k0 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
