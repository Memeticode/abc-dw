-- values: p0 String, p1 String, p2 Int64, p3 Int64, p4 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4, r.c5, r.c6, r.c7, r.c8
FROM (
    SELECT t0.n,
           t0.[customer_no] AS c0,
           COALESCE(r1.m0, 0) AS c1,
           r1.m1 AS c2,
           r1.m2 AS c3,
           COALESCE(r2.m0, 0) AS c4,
           r2.m1 AS c5,
           COALESCE(r1.m3, 0) AS c6,
           r1.m4 AS c7,
           r1.m5 AS c8
    FROM (
        SELECT ROW_NUMBER() OVER (ORDER BY t0.[customer_no]) AS n,
               t0.[customer_no]
        FROM [reference].[customer] AS t0
        ORDER BY n
        OFFSET @p3 ROWS FETCH NEXT @p4 + 1 ROWS ONLY
    ) AS t0
        OUTER APPLY (
            SELECT r1.[customer_ref],
                   COUNT_BIG(*) AS m0,
                   SUM(r1r1.m0) AS m1,
                   SUM(r1.[header_net]) AS m2,
                   COUNT_BIG(CASE WHEN COALESCE(r1r1.m1, 0) > @p2 THEN 1 END) AS m3,
                   SUM(CASE WHEN COALESCE(r1r1.m1, 0) > @p2 THEN r1r1.m0 END) AS m4,
                   SUM(CASE WHEN r1.[state] = @p1 AND (r1.[state] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 THEN r1r1.m0 END) AS m5
            FROM [reference].[sale] AS r1
                OUTER APPLY (
                    SELECT r1r1.[sale_ref],
                           SUM(r1r1.[net]) AS m0,
                           COUNT_BIG(*) AS m1
                    FROM [reference].[sale_item] AS r1r1
                    WHERE r1r1.[sale_ref] = r1.[sale_no]
                    GROUP BY r1r1.[sale_ref]
                ) AS r1r1
            WHERE r1.[customer_ref] = t0.[customer_no]
            GROUP BY r1.[customer_ref]
        ) AS r1
        OUTER APPLY (
            SELECT r2.[customer_ref],
                   COUNT_BIG(*) AS m0,
                   SUM(r2r1.m0) AS m1
            FROM [reference].[sale] AS r2
                CROSS APPLY (
                    SELECT r2r1.[sale_ref],
                           SUM(r2r1.[net]) AS m0
                    FROM [reference].[sale_item] AS r2r1
                        LEFT JOIN [reference].[product] AS r2r1j1 ON r2r1j1.[code] = r2r1.[product_ref] AND (r2r1j1.[code] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (r2r1.[product_ref] + NCHAR(0)) COLLATE Latin1_General_100_BIN2
                    WHERE r2r1.[sale_ref] = r2.[sale_no] AND r2r1j1.[code] = @p0 AND (r2r1j1.[code] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
                    GROUP BY r2r1.[sale_ref]
                ) AS r2r1
            WHERE r2.[customer_ref] = t0.[customer_no] AND r2.[state] = @p1 AND (r2.[state] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p1 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
            GROUP BY r2.[customer_ref]
        ) AS r2
) AS r
ORDER BY r.n
