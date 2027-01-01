-- values: p0 String, p1 Int64, p2 Int64
SELECT r.n, r.c0
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n,
           g.m0 AS c0
    FROM (
        SELECT COUNT_BIG(*) AS m0
        FROM [reference].[customer] AS t0
            JOIN (
                SELECT r1.[customer_ref]
                FROM [reference].[sale] AS r1
                    JOIN (
                        SELECT r1r1.[sale_ref]
                        FROM [reference].[sale_item] AS r1r1
                            LEFT JOIN [reference].[product] AS r1r1j1 ON r1r1j1.[code] = r1r1.[product_ref] AND (r1r1j1.[code] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (r1r1.[product_ref] + NCHAR(0)) COLLATE Latin1_General_100_BIN2
                        WHERE r1r1j1.[code] = @p0 AND (r1r1j1.[code] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
                        GROUP BY r1r1.[sale_ref]
                    ) AS r1r1 ON r1r1.[sale_ref] = r1.[sale_no]
                GROUP BY r1.[customer_ref]
            ) AS r1 ON r1.[customer_ref] = t0.[customer_no]
    ) AS g
) AS r
WHERE r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
