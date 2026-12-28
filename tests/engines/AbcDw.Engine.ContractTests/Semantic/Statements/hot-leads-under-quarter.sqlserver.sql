-- values: p0 String, p1 Int64, p2 Int64, p3 Int64
SELECT k.k0, r.n, r.c0
FROM (
    SELECT CASE WHEN EXISTS (SELECT 1 FROM (SELECT CASE WHEN t0.[seconds] IS NOT NULL THEN NTILE(4) OVER (PARTITION BY CASE WHEN t0.[seconds] IS NULL THEN 1 ELSE 0 END ORDER BY t0.[seconds], t0.[contact_key]) END AS w0 FROM [reference].[contact] AS t0) AS t0 WHERE t0.w0 = @p1) THEN 0 ELSE 1 END AS k0
) AS k
LEFT JOIN (
    SELECT ROW_NUMBER() OVER (ORDER BY t0.[contact_key]) AS n,
           t0.[contact_key] AS c0
    FROM (
        SELECT t0.[contact_key],
               t0.[outcome],
               CASE WHEN t0.[seconds] IS NOT NULL THEN NTILE(4) OVER (PARTITION BY CASE WHEN t0.[seconds] IS NULL THEN 1 ELSE 0 END ORDER BY t0.[seconds], t0.[contact_key]) END AS w0
        FROM [reference].[contact] AS t0
    ) AS t0
    WHERE t0.[outcome] = @p0 AND (t0.[outcome] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 AND t0.w0 = @p1
) AS r ON k.k0 = 0 AND r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
