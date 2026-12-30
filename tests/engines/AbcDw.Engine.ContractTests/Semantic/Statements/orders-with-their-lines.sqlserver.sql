-- values: p0 Int64, p1 Int64, p2 Int64, p3 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY t0.[deal_no]) AS n,
           t0.[deal_no] AS c0,
           r1.m0 AS c1,
           r1.m1 AS c2,
           COALESCE(r2.m0, 0) AS c3,
           r3.m0 AS c4
    FROM [reference].[deal] AS t0
        LEFT JOIN (
            SELECT r1.[deal_ref],
                   SUM(CAST(r1.[units] AS decimal(23, 10)) * CAST(r1.[each] AS decimal(24, 10))) AS m0,
                   SUM(CAST(r1.[units] AS decimal(23, 10)) * CAST(r1.[each] AS decimal(24, 10)) - CAST(CAST(r1.[units] AS decimal(23, 10)) * CAST(r1.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(r1.[cut] AS decimal(24, 10))) AS m1
            FROM [reference].[part] AS r1
            GROUP BY r1.[deal_ref]
        ) AS r1 ON r1.[deal_ref] = t0.[deal_no]
        LEFT JOIN (
            SELECT r2.[deal_ref],
                   COUNT_BIG(*) AS m0
            FROM [reference].[part] AS r2
            WHERE r2.[cut] > @p0
            GROUP BY r2.[deal_ref]
        ) AS r2 ON r2.[deal_ref] = t0.[deal_no]
        LEFT JOIN (
            SELECT r3.[deal_ref],
                   SUM(CAST(r3.[units] AS decimal(23, 10)) * CAST(r3.[each] AS decimal(24, 10))) AS m0
            FROM [reference].[part] AS r3
            WHERE CAST(r3.[units] AS decimal(23, 10)) * CAST(r3.[each] AS decimal(24, 10)) > @p1
            GROUP BY r3.[deal_ref]
        ) AS r3 ON r3.[deal_ref] = t0.[deal_no]
) AS r
WHERE r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
