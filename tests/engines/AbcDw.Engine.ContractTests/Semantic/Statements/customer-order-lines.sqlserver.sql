-- values: p0 Int64, p1 Int64, p2 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4, r.c5, r.c6, r.c7, r.c8, r.c9
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY t0.[account_no]) AS n,
           t0.[title] AS c0,
           COALESCE(r1.m0, 0) AS c1,
           r1.m1 AS c2,
           r1.m2 AS c3,
           r1.m2 AS c4,
           r1.m3 AS c5,
           r1.m4 AS c6,
           COALESCE(r2.m0, 0) AS c7,
           r2.m1 AS c8,
           t0.[account_no] AS c9
    FROM [reference].[account] AS t0
        LEFT JOIN (
            SELECT r1.[account_ref],
                   COUNT_BIG(*) AS m0,
                   SUM(r1.[net]) AS m1,
                   SUM(r1r1.m0) AS m2,
                   MAX(COALESCE(r1r1.m1, 0)) AS m3,
                   CAST(ROUND(CAST(SUM(CAST(COALESCE(r1r1.m1, 0) AS decimal(38, 0))) AS decimal(26, 10)) / NULLIF(CAST(COUNT_BIG(COALESCE(r1r1.m1, 0)) AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS m4
            FROM [reference].[sale] AS r1
                LEFT JOIN (
                    SELECT r1r1.[sale_ref],
                           SUM(r1r1.[item_net]) AS m0,
                           COUNT_BIG(*) AS m1
                    FROM [reference].[item] AS r1r1
                    GROUP BY r1r1.[sale_ref]
                ) AS r1r1 ON r1r1.[sale_ref] = r1.[sale_key]
            GROUP BY r1.[account_ref]
        ) AS r1 ON r1.[account_ref] = t0.[account_no]
        LEFT JOIN (
            SELECT r2.[account_ref],
                   COUNT_BIG(*) AS m0,
                   SUM(r2.[net]) AS m1
            FROM [reference].[sale] AS r2
                LEFT JOIN (
                    SELECT r2r1.[sale_ref],
                           COUNT_BIG(*) AS m0
                    FROM [reference].[item] AS r2r1
                    GROUP BY r2r1.[sale_ref]
                ) AS r2r1 ON r2r1.[sale_ref] = r2.[sale_key]
            WHERE COALESCE(r2r1.m0, 0) > @p0
            GROUP BY r2.[account_ref]
        ) AS r2 ON r2.[account_ref] = t0.[account_no]
) AS r
WHERE r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
