-- values: p0 String, p1 String, p2 Int64, p3 Int64
SELECT k.k0, k.k1, r.n, r.c0, r.c1, r.c2
FROM (
    SELECT (SELECT COUNT_BIG(*) FROM (SELECT 1 AS one FROM [source_crm].[party] AS k GROUP BY k.[party_key] HAVING COUNT_BIG(*) > 1 OR COUNT_BIG(k.[party_key]) < COUNT_BIG(*)) AS broken) AS k0,
           CASE WHEN EXISTS (SELECT 1 FROM [reference].[contact] AS t0 LEFT JOIN [source_crm].[party] AS j1 ON j1.[party_key] = t0.[callee_ref] WHERE j1.[nation] = @p0 AND (j1.[nation] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 AND j1.[region] = @p1 AND (j1.[region] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2) THEN 0 ELSE 1 END AS k1
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY t0.[contact_key]) AS n,
           t0.[contact_key] AS c0,
           j1.[full_name] AS c1,
           t0.[outcome] AS c2
    FROM [reference].[contact] AS t0
        LEFT JOIN [source_crm].[party] AS j1 ON j1.[party_key] = t0.[callee_ref]
    WHERE j1.[nation] = @p0 AND (j1.[nation] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 AND j1.[region] = @p1 AND (j1.[region] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
) AS r ON k.k0 = 0 AND k.k1 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
