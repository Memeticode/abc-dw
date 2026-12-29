-- values: p0 Int64, p1 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n,
           p0.m0 AS c0,
           p0.m1 AS c1,
           p0.m2 AS c2,
           p0.m3 AS c3,
           p0.m4 AS c4
    FROM (
        SELECT COUNT_BIG(*) AS g0
        FROM [reference].[account] AS t0
    ) AS g
    CROSS JOIN (
        SELECT COUNT_BIG(*) AS m0,
               SUM(r1.m0) AS m1,
               CAST(ROUND(CAST(SUM(r1.m0) AS decimal(26, 10)) / NULLIF(CAST(COUNT_BIG(r1.m0) AS decimal(38, 10)), 0), 10) AS decimal(38, 10)) AS m2,
               MAX(COALESCE(r1.m1, 0)) AS m3,
               SUM(r1.m2) AS m4
        FROM [reference].[account] AS t0
            LEFT JOIN (
                SELECT r1.[account_ref],
                       SUM(r1.[net]) AS m0,
                       COUNT_BIG(*) AS m1,
                       SUM(r1r1.m0) AS m2
                FROM [reference].[sale] AS r1
                    LEFT JOIN (
                        SELECT r1r1.[sale_ref],
                               SUM(r1r1.[item_net]) AS m0
                        FROM [reference].[item] AS r1r1
                        GROUP BY r1r1.[sale_ref]
                    ) AS r1r1 ON r1r1.[sale_ref] = r1.[sale_key]
                GROUP BY r1.[account_ref]
            ) AS r1 ON r1.[account_ref] = t0.[account_no]
    ) AS p0
) AS r
WHERE r.n > @p0 AND r.n <= @p0 + @p1 + 1
ORDER BY r.n
