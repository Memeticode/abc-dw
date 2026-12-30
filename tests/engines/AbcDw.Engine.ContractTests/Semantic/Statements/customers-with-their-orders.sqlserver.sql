-- values: p0 Int64, p1 Int64, p2 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4, r.c5, r.c6, r.c7, r.c8
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY t0.[account_no]) AS n,
           t0.[title] AS c0,
           r1.m0 AS c1,
           r1.m1 AS c2,
           r1.m0 - r1.m1 AS c3,
           COALESCE(r1.m2, 0) AS c4,
           COALESCE(r2.m0, 0) AS c5,
           r2.m1 AS c6,
           CAST(ROUND(CAST(r1.m1 AS decimal(26, 10)) / NULLIF(CAST(COALESCE(r1.m2, 0) AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c7,
           t0.[account_no] AS c8
    FROM [reference].[account] AS t0
        LEFT JOIN (
            SELECT r1.[account_ref],
                   SUM(r1r1.m0) AS m0,
                   SUM(r1r1.m1) AS m1,
                   COUNT_BIG(*) AS m2
            FROM [reference].[deal] AS r1
                LEFT JOIN (
                    SELECT r1r1.[deal_ref],
                           SUM(CAST(r1r1.[units] AS decimal(23, 10)) * CAST(r1r1.[each] AS decimal(24, 10))) AS m0,
                           SUM(CAST(r1r1.[units] AS decimal(23, 10)) * CAST(r1r1.[each] AS decimal(24, 10)) - CAST(CAST(r1r1.[units] AS decimal(23, 10)) * CAST(r1r1.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(r1r1.[cut] AS decimal(24, 10))) AS m1
                    FROM [reference].[part] AS r1r1
                    GROUP BY r1r1.[deal_ref]
                ) AS r1r1 ON r1r1.[deal_ref] = r1.[deal_no]
            GROUP BY r1.[account_ref]
        ) AS r1 ON r1.[account_ref] = t0.[account_no]
        LEFT JOIN (
            SELECT r2.[account_ref],
                   COUNT_BIG(*) AS m0,
                   SUM(r2r1.m1) AS m1
            FROM [reference].[deal] AS r2
                LEFT JOIN (
                    SELECT r2r1.[deal_ref],
                           SUM(CAST(r2r1.[units] AS decimal(23, 10)) * CAST(r2r1.[each] AS decimal(24, 10))) AS m0,
                           SUM(CAST(r2r1.[units] AS decimal(23, 10)) * CAST(r2r1.[each] AS decimal(24, 10)) - CAST(CAST(r2r1.[units] AS decimal(23, 10)) * CAST(r2r1.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(r2r1.[cut] AS decimal(24, 10))) AS m1
                    FROM [reference].[part] AS r2r1
                    GROUP BY r2r1.[deal_ref]
                ) AS r2r1 ON r2r1.[deal_ref] = r2.[deal_no]
            WHERE r2r1.m0 - r2r1.m1 > @p0
            GROUP BY r2.[account_ref]
        ) AS r2 ON r2.[account_ref] = t0.[account_no]
) AS r
WHERE r.n > @p1 AND r.n <= @p1 + @p2 + 1
ORDER BY r.n
