-- values: p0 Int64, p1 Int64, p2 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4, r.c5, r.c6, r.c7, r.c8, r.c9
FROM (
    SELECT t0.n,
           t0.[title] AS c0,
           COALESCE(r1.m0, 0) AS c1,
           r1.m1 AS c2,
           r1.m2 AS c3,
           r1.m2 AS c4,
           r1.m3 AS c5,
           r1.m4 AS c6,
           COALESCE(r1.m5, 0) AS c7,
           r1.m6 AS c8,
           t0.[account_no] AS c9
    FROM (
        SELECT ROW_NUMBER() OVER (ORDER BY t0.[account_no]) AS n,
               t0.[title],
               t0.[account_no]
        FROM [reference].[account] AS t0
        ORDER BY n
        OFFSET @p1 ROWS FETCH NEXT @p2 + 1 ROWS ONLY
    ) AS t0
        OUTER APPLY (
            SELECT r1.[account_ref],
                   COUNT_BIG(*) AS m0,
                   SUM(r1.[net]) AS m1,
                   SUM(r1r1.m0) AS m2,
                   MAX(COALESCE(r1r1.m1, 0)) AS m3,
                   CAST(ROUND(CAST(SUM(CAST(COALESCE(r1r1.m1, 0) AS decimal(38, 0))) AS decimal(26, 10)) / NULLIF(CAST(COUNT_BIG(COALESCE(r1r1.m1, 0)) AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS m4,
                   COUNT_BIG(CASE WHEN COALESCE(r1r1.m1, 0) > @p0 THEN 1 END) AS m5,
                   SUM(CASE WHEN COALESCE(r1r1.m1, 0) > @p0 THEN r1.[net] END) AS m6
            FROM [reference].[sale] AS r1
                OUTER APPLY (
                    SELECT r1r1.[sale_ref],
                           SUM(r1r1.[item_net]) AS m0,
                           COUNT_BIG(*) AS m1
                    FROM [reference].[item] AS r1r1
                    WHERE r1r1.[sale_ref] = r1.[sale_key]
                    GROUP BY r1r1.[sale_ref]
                ) AS r1r1
            WHERE r1.[account_ref] = t0.[account_no]
            GROUP BY r1.[account_ref]
        ) AS r1
) AS r
ORDER BY r.n
