-- values: p0 Int64, p1 Int64, p2 Int64, p3 Int64
SELECT r.n::bigint, r.c0::integer, r.c1::numeric(38, 10), r.c2::numeric(38, 10), r.c3::numeric(38, 10), r.c4::boolean, r.c5::boolean, r.c6::boolean, r.c7::numeric(38, 10), r.c8::numeric, r.c9::bigint
FROM (
    SELECT ROW_NUMBER() OVER (ORDER BY t0."units" * t0."each" - t0."units" * t0."each" * t0."cut" DESC NULLS LAST, t0."part_no") AS n,
           t0."part_no" AS c0,
           t0."units" * t0."each" AS c1,
           t0."units" * t0."each" * t0."cut" AS c2,
           t0."units" * t0."each" - t0."units" * t0."each" * t0."cut" AS c3,
           (t0."cut" > @p0) AS c4,
           (t0."units" * t0."each" * t0."cut" > @p0) AS c5,
           (t0."units" * t0."each" > @p1 AND NOT (t0."back")) AS c6,
           t0."units" * j1."list" AS c7,
           round((t0."units" * t0."each")::numeric(26, 10) / NULLIF(t0."units"::numeric(38, 10), 0), 10) AS c8,
           t0."units"::bigint + t0."units" AS c9
    FROM "reference"."part" AS t0
        LEFT JOIN "reference"."goods" AS j1 ON j1."goods_no" = t0."goods_ref"
) AS r
WHERE r.n > @p2 AND r.n <= @p2 + @p3 + 1
ORDER BY r.n
