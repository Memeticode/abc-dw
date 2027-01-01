-- values: p0 Int64, p1 Int64, p2 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4
FROM (
    SELECT t0.n,
           t0.[deal_no] AS c0,
           r1.m0 - r1.m1 AS c1,
           CASE WHEN r1.m0 - r1.m1 > @p0 THEN CAST(1 AS bit) WHEN NOT (r1.m0 - r1.m1 > @p0) THEN CAST(0 AS bit) END AS c2,
           CASE WHEN j1.[account_no] IS NOT NULL THEN COALESCE(r2.m0, 0) END AS c3,
           CAST(ROUND(CAST(r1.m1 AS decimal(26, 10)) / NULLIF(CAST(r2.m1 AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS c4
    FROM (
        SELECT ROW_NUMBER() OVER (ORDER BY t0.[deal_no]) AS n,
               t0.[deal_no],
               t0.[account_ref]
        FROM [reference].[deal] AS t0
        ORDER BY n
        OFFSET @p1 ROWS FETCH NEXT @p2 + 1 ROWS ONLY
    ) AS t0
        LEFT JOIN [reference].[account] AS j1 ON j1.[account_no] = t0.[account_ref]
        OUTER APPLY (
            SELECT r1.[deal_ref],
                   SUM(CAST(r1.[units] AS decimal(23, 10)) * CAST(r1.[each] AS decimal(24, 10))) AS m0,
                   SUM(CAST(r1.[units] AS decimal(23, 10)) * CAST(r1.[each] AS decimal(24, 10)) - CAST(CAST(r1.[units] AS decimal(23, 10)) * CAST(r1.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(r1.[cut] AS decimal(24, 10))) AS m1
            FROM [reference].[part] AS r1
            WHERE r1.[deal_ref] = t0.[deal_no]
            GROUP BY r1.[deal_ref]
        ) AS r1
        OUTER APPLY (
            SELECT r2.[account_ref],
                   COUNT_BIG(*) AS m0,
                   SUM(r2r1.m0) AS m1
            FROM [reference].[deal] AS r2
                OUTER APPLY (
                    SELECT r2r1.[deal_ref],
                           SUM(CAST(r2r1.[units] AS decimal(23, 10)) * CAST(r2r1.[each] AS decimal(24, 10)) - CAST(CAST(r2r1.[units] AS decimal(23, 10)) * CAST(r2r1.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(r2r1.[cut] AS decimal(24, 10))) AS m0
                    FROM [reference].[part] AS r2r1
                    WHERE r2r1.[deal_ref] = r2.[deal_no]
                    GROUP BY r2r1.[deal_ref]
                ) AS r2r1
            WHERE r2.[account_ref] = j1.[account_no]
            GROUP BY r2.[account_ref]
        ) AS r2
) AS r
ORDER BY r.n
