-- values: p0 Int64, p1 Int64
SELECT r.n::bigint, r.c0::bigint, r.c1::numeric(38, 10), r.c2::numeric(38, 10), r.c3::numeric(38, 10), r.c4::numeric, r.c5::numeric(38, 10), r.c6::numeric, r.c7::numeric(38, 10), r.c8::numeric
FROM (
    SELECT ROW_NUMBER() OVER () AS n,
           p0.m0 AS c0,
           p0.m1 AS c1,
           p0.m2 AS c2,
           p0.m3 AS c3,
           p0.m4 AS c4,
           p0.m5 AS c5,
           p0.m6 AS c6,
           p0.m7 AS c7,
           p0.m8 AS c8
    FROM (
        SELECT count(*) AS g0
        FROM "reference"."part" AS t0
    ) AS g
    CROSS JOIN (
        SELECT count(*) AS m0,
               sum(t0."units" * t0."each") AS m1,
               sum(t0."units" * t0."each" * t0."cut") AS m2,
               sum(t0."units" * t0."each" - t0."units" * t0."each" * t0."cut") AS m3,
               round((sum(t0."units" * t0."each"))::numeric(26, 10) / NULLIF((count(t0."units" * t0."each"))::numeric(38, 10), 0), 10) AS m4,
               MAX(t0."units" * t0."each") AS m5,
               sum((t0."units"::bigint + t0."units")::numeric) AS m6,
               sum(t0."units" * j1."list") AS m7,
               round((sum(round((t0."units" * t0."each")::numeric(26, 10) / NULLIF(t0."units"::numeric(38, 10), 0), 10)))::numeric(26, 10) / NULLIF((count(round((t0."units" * t0."each")::numeric(26, 10) / NULLIF(t0."units"::numeric(38, 10), 0), 10)))::numeric(38, 10), 0), 10) AS m8
        FROM "reference"."part" AS t0
            LEFT JOIN "reference"."goods" AS j1 ON j1."goods_no" = t0."goods_ref"
    ) AS p0
) AS r
WHERE r.n > @p0 AND r.n <= @p0 + @p1 + 1
ORDER BY r.n
