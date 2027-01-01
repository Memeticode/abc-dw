-- values: p0 Date, p1 Date, p2 String, p3 String, p4 Int64, p5 Int64, p6 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4, r.c5, r.c6, r.c7, r.c8
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY t0.[customer_no]) AS n,
           t0.[customer_no] AS c0,
           r1.m0 AS c1,
           r1.m1 AS c2,
           r1.m2 AS c3,
           r1.m3 AS c4,
           r1.m4 AS c5,
           r1.m5 AS c6,
           r1.m6 AS c7,
           r1.m4 AS c8
    FROM [reference].[customer] AS t0
        JOIN (
            SELECT r1.[customer_ref],
                   COUNT_BIG(*) AS m0,
                   SUM(r1r1.m1) AS m1,
                   SUM(r1.[header_net]) AS m2,
                   COUNT_BIG(CASE WHEN r1.[state] = @p3 AND (r1.[state] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p3 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 THEN 1 END) AS m3,
                   SUM(CASE WHEN r1.[state] = @p3 AND (r1.[state] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p3 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 THEN r1r1.m1 END) AS m4,
                   COUNT_BIG(CASE WHEN r1r1.m0 > @p4 THEN 1 END) AS m5,
                   SUM(CASE WHEN r1r1.m0 > @p4 THEN r1r1.m1 END) AS m6
            FROM [reference].[sale] AS r1
                JOIN (
                    SELECT r1r1.[sale_ref],
                           COUNT_BIG(*) AS m0,
                           SUM(r1r1.[net]) AS m1
                    FROM [reference].[sale_item] AS r1r1
                        LEFT JOIN [reference].[product] AS r1r1j1 ON r1r1j1.[code] = r1r1.[product_ref] AND (r1r1j1.[code] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (r1r1.[product_ref] + NCHAR(0)) COLLATE Latin1_General_100_BIN2
                    WHERE r1r1j1.[code] = @p2 AND (r1r1j1.[code] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p2 + NCHAR(0)) COLLATE Latin1_General_100_BIN2
                    GROUP BY r1r1.[sale_ref]
                ) AS r1r1 ON r1r1.[sale_ref] = r1.[sale_no]
            WHERE r1.[placed] >= @p0 AND r1.[placed] <= @p1
            GROUP BY r1.[customer_ref]
        ) AS r1 ON r1.[customer_ref] = t0.[customer_no]
) AS r
WHERE r.n > @p5 AND r.n <= @p5 + @p6 + 1
ORDER BY r.n
