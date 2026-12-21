-- Puts a few tables into the AbcDw development database that a source can register as datasets:
-- data that has "already landed" in the database, in a schema named landed.
--
-- The compose file runs it every time it starts. It does nothing when the landed schema is
-- already there, so tables you have changed are left as they are. To get them back as new:
--
--   docker compose -f .dev/docker-compose.yml exec postgres psql -U abcdw -d abcdw -c "DROP SCHEMA landed CASCADE"
--   docker compose -f .dev/docker-compose.yml up -d
--
-- The drop takes with it every dataset view that reads these tables.

SELECT NOT EXISTS (SELECT FROM pg_namespace WHERE nspname = 'landed') AS seed_landed \gset

\if :seed_landed

BEGIN;

CREATE SCHEMA landed;

CREATE TABLE landed.customers (
    customer_id   integer PRIMARY KEY,
    name          varchar(100) NOT NULL,
    email         varchar(200),
    country       char(2) NOT NULL,
    is_active     boolean NOT NULL,
    created_at    timestamptz NOT NULL
);

INSERT INTO landed.customers
SELECT n,
       (ARRAY['Northwind', 'Alder', 'Birch', 'Cedar', 'Dune', 'Ember', 'Fjord', 'Grove'])[1 + n % 8]
           || ' ' || (ARRAY['Trading', 'Supply', 'Works', 'Partners', 'Foods'])[1 + n % 5] || ' ' || n,
       CASE WHEN n % 11 = 0 THEN NULL ELSE 'orders' || n || '@example.com' END,
       (ARRAY['US', 'CA', 'GB', 'DE', 'FR', 'JP'])[1 + n % 6],
       n % 9 <> 0,
       timestamptz '2024-01-01 08:00+00' + n * interval '31 hours'
FROM generate_series(1, 120) AS n;

-- A foreign key, a check, and two indexes, for the Definition tab of a dataset to show.
CREATE TABLE landed.orders (
    order_id      bigint PRIMARY KEY,
    customer_id   integer NOT NULL REFERENCES landed.customers,
    ordered_on    date NOT NULL,
    status        varchar(20) NOT NULL CONSTRAINT orders_status_check CHECK (status IN ('open', 'shipped', 'cancelled')),
    -- A column name with a space and capitals, which cannot be part of a dataset.
    "Order Total" numeric(12, 2) NOT NULL,
    shipped_at    timestamptz,
    notes         text
);

CREATE INDEX orders_ordered_on_idx ON landed.orders (ordered_on DESC);
CREATE INDEX orders_open_idx ON landed.orders (customer_id) WHERE status = 'open';

INSERT INTO landed.orders
SELECT 10000 + n,
       1 + n * 7 % 120,
       date '2025-01-01' + n * 3 % 640,
       (ARRAY['open', 'open', 'shipped', 'shipped', 'shipped', 'cancelled'])[1 + n % 6],
       round((20 + (n * 53 % 900) / 7.0)::numeric, 2),
       CASE WHEN n % 6 IN (2, 3, 4)
            THEN timestamptz '2025-01-03 14:30+00' + (n * 3 % 640) * interval '1 day' END,
       CASE WHEN n % 10 = 0 THEN 'Leave at the side door.' END
FROM generate_series(1, 500) AS n;

CREATE VIEW landed.daily_sales AS
SELECT ordered_on,
       count(*) AS orders,
       sum("Order Total")::numeric(14, 2) AS sales
FROM landed.orders
WHERE status <> 'cancelled'
GROUP BY ordered_on;

-- The awkward cases.

-- A column of a type PostgreSQL has by itself for a shape (point), which is read as a flat
-- shape, a Geometry value, where the database has PostGIS, and is not read where it has none.
CREATE TABLE landed.store_locations (
    store_id      integer PRIMARY KEY,
    name          varchar(60) NOT NULL,
    position      point NOT NULL,
    opened_on     date
);

INSERT INTO landed.store_locations VALUES
    (1, 'Harbor Road', point(-122.33, 47.61), '2019-04-01'),
    (2, 'Mill Lane', point(-0.12, 51.51), '2021-09-15'),
    (3, 'Kanal Strasse', point(13.40, 52.52), NULL);

-- A table whose name has a space and capitals.
CREATE TABLE landed."Price List" (
    sku           varchar(20) PRIMARY KEY,
    price         numeric(12, 2) NOT NULL
);

INSERT INTO landed."Price List" VALUES ('SKU-00001', 16.83), ('SKU-00002', 29.17);

-- A table with no rows.
CREATE TABLE landed.returns (
    return_id     integer PRIMARY KEY,
    order_id      bigint NOT NULL,
    returned_on   date NOT NULL,
    reason        text
);

COMMIT;

\echo The landed schema was created.

\else

\echo The landed schema is already there; nothing was changed.

\endif
