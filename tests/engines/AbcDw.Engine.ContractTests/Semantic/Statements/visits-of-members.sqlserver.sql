-- values: p0 Int64, p1 Int64
SELECT k.k0, r.n, r.c0, r.c1, r.c2
FROM (
    SELECT (SELECT COUNT_BIG(*) FROM (SELECT 1 AS one FROM [reference].[member] AS k GROUP BY (k.[code] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 HAVING COUNT_BIG(*) > 1 OR COUNT_BIG(k.[code]) < COUNT_BIG(*)) AS broken) AS k0
) AS k
LEFT JOIN (
    SELECT t0.n,
           t0.[code] AS c0,
           t0.[title] AS c1,
           COALESCE(r1.m0, 0) AS c2
    FROM (
        SELECT ROW_NUMBER() OVER (ORDER BY (t0.[code] + NCHAR(0)) COLLATE Latin1_General_100_BIN2) AS n,
               t0.[code],
               t0.[title]
        FROM [reference].[member] AS t0
        ORDER BY n
        OFFSET @p0 ROWS FETCH NEXT @p1 + 1 ROWS ONLY
    ) AS t0
        OUTER APPLY (
            SELECT MIN(r1.[member_ref]) AS [member_ref],
                   COUNT_BIG(*) AS m0
            FROM [reference].[visit] AS r1
            WHERE r1.[member_ref] = t0.[code] AND (r1.[member_ref] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (t0.[code] + NCHAR(0)) COLLATE Latin1_General_100_BIN2
            GROUP BY (r1.[member_ref] + NCHAR(0)) COLLATE Latin1_General_100_BIN2
        ) AS r1
) AS r ON k.k0 = 0
ORDER BY r.n
