-- values: p0 Int64, p1 Int64, p2 Int64, p3 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4
FROM (
    SELECT t0.n,
           t0.[deal_no] AS c0,
           r1.m0 AS c1,
           r1.m1 AS c2,
           COALESCE(r1.m2, 0) AS c3,
           r1.m3 AS c4
    FROM (
        SELECT ROW_NUMBER() OVER (ORDER BY t0.[deal_no]) AS n,
               t0.[deal_no]
        FROM [reference].[deal] AS t0
        ORDER BY n
        OFFSET @p2 ROWS FETCH NEXT @p3 + 1 ROWS ONLY
    ) AS t0
        OUTER APPLY (
            SELECT r1.[deal_ref],
                   SUM(CAST(r1.[units] AS decimal(23, 10)) * CAST(r1.[each] AS decimal(24, 10))) AS m0,
                   SUM(CAST(r1.[units] AS decimal(23, 10)) * CAST(r1.[each] AS decimal(24, 10)) - CAST(CAST(r1.[units] AS decimal(23, 10)) * CAST(r1.[each] AS decimal(24, 10)) AS decimal(23, 10)) * CAST(r1.[cut] AS decimal(24, 10))) AS m1,
                   COUNT_BIG(CASE WHEN r1.[cut] > @p0 THEN 1 END) AS m2,
                   SUM(CASE WHEN CAST(r1.[units] AS decimal(23, 10)) * CAST(r1.[each] AS decimal(24, 10)) > @p1 THEN CAST(r1.[units] AS decimal(23, 10)) * CAST(r1.[each] AS decimal(24, 10)) END) AS m3
            FROM [reference].[part] AS r1
            WHERE r1.[deal_ref] = t0.[deal_no]
            GROUP BY r1.[deal_ref]
        ) AS r1
) AS r
ORDER BY r.n
