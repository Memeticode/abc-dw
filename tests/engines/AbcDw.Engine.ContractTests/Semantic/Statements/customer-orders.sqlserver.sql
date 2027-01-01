-- values: p0 String, p1 Int64, p2 Int64
SELECT r.n, r.c0, r.c1, r.c2, r.c3, r.c4, r.c5, r.c6
FROM (
    SELECT t0.n,
           t0.[title] AS c0,
           COALESCE(r1.m0, 0) AS c1,
           r1.m1 AS c2,
           r1.m1 AS c3,
           COALESCE(r1.m2, 0) AS c4,
           r1.m3 AS c5,
           t0.[account_no] AS c6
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
                   COUNT_BIG(CASE WHEN r1.[state] = @p0 AND (r1.[state] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 THEN 1 END) AS m2,
                   SUM(CASE WHEN r1.[state] = @p0 AND (r1.[state] + NCHAR(0)) COLLATE Latin1_General_100_BIN2 = (@p0 + NCHAR(0)) COLLATE Latin1_General_100_BIN2 THEN r1.[net] END) AS m3
            FROM [reference].[sale] AS r1
            WHERE r1.[account_ref] = t0.[account_no]
            GROUP BY r1.[account_ref]
        ) AS r1
) AS r
ORDER BY r.n
