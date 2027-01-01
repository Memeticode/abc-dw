-- values: p0 Int64, p1 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4, r.c5, r.c6
FROM (
    SELECT t0.n,
           t0.[title] AS c0,
           r1.m0 - r1.m1 AS c1,
           CAST(ROUND(CAST(r1.m1 AS decimal(26, 10)) / NULLIF(CAST(COALESCE(r1.m2, 0) AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c2,
           CAST(ROUND(CAST(r1.m3 AS decimal(26, 10)) / NULLIF(CAST(r1.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c3,
           CAST(ROUND(CAST(r1.m1 AS decimal(26, 10)) / NULLIF(CAST(r2.m0 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c4,
           COALESCE(r1.m2, 0) + COALESCE(r2.m1, 0) AS c5,
           t0.[account_no] AS c6
    FROM (
        SELECT ROW_NUMBER() OVER (ORDER BY t0.[account_no]) AS n,
               t0.[title],
               t0.[account_no]
        FROM [reference].[account] AS t0
        ORDER BY n
        OFFSET @p0 ROWS FETCH NEXT @p1 + 1 ROWS ONLY
    ) AS t0
        OUTER APPLY (
            SELECT r1.[account_ref],
                   SUM(r1r1.m0) AS m0,
                   SUM(r1r1.m1) AS m1,
                   COUNT_BIG(*) AS m2,
                   SUM(r1r1.m0 - r1r1.m2) AS m3
            FROM [reference].[deal] AS r1
                OUTER APPLY (
                    SELECT r1r1.[deal_ref],
                           SUM(CAST(r1r1.[units] AS decimal(23, 10)) * CAST(r1r1.[each] AS decimal(24, 10))) AS m0,
                           SUM(CAST(r1r1.[units] AS decimal(23, 10)) * CAST(r1r1.[each] AS decimal(24, 10)) - CAST(CAST(r1r1.[units] AS decimal(23, 10)) * CAST(r1r1.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(r1r1.[cut] AS decimal(24, 10))) AS m1,
                           SUM(CAST(CAST(r1r1.[units] AS decimal(23, 10)) * CAST(r1r1.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(r1r1.[cut] AS decimal(24, 10))) AS m2
                    FROM [reference].[part] AS r1r1
                    WHERE r1r1.[deal_ref] = r1.[deal_no]
                    GROUP BY r1r1.[deal_ref]
                ) AS r1r1
            WHERE r1.[account_ref] = t0.[account_no]
            GROUP BY r1.[account_ref]
        ) AS r1
        OUTER APPLY (
            SELECT r2.[account_ref],
                   SUM(r2.[spent]) AS m0,
                   COUNT_BIG(*) AS m1
            FROM [reference].[call] AS r2
            WHERE r2.[account_ref] = t0.[account_no]
            GROUP BY r2.[account_ref]
        ) AS r2
) AS r
ORDER BY r.n
