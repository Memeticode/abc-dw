-- values: p0 String, p1 String, p2 Int64, p3 Int64
SELECT k.k0, r.n, r.c0, r.c1
FROM (
    SELECT (SELECT COUNT_BIG(*) FROM (SELECT 1 AS one FROM [source_crm].[party] AS [k] GROUP BY [k].[party_key] HAVING COUNT_BIG(*) > 1 OR COUNT_BIG([k].[party_key]) < COUNT_BIG(*)) AS broken) AS k0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY CASE WHEN [t0].[contact_key] IS NULL THEN 1 ELSE 0 END, [t0].[contact_key] ASC) AS n,
           [t0].[contact_key] AS c0,
           [j1].[full_name] AS c1
    FROM [reference].[contact] AS [t0]
        LEFT JOIN [source_crm].[party] AS [j1] ON [j1].[party_key] = [t0].[callee_ref]
    WHERE ([t0].[outcome] = @p0 AND ([t0].[outcome] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2) AND ([j1].[nation] = @p1 AND ([j1].[nation] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2)
) AS r ON k.k0 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
