-- Fills the development server that stands for "another system" to connect to.
--
-- It runs once, when the server's data volume is first created. To run it again, throw the
-- volume away: docker compose -f .dev/docker-compose.yml down -v (this also empties the AbcDw
-- database).
--
-- Two databases, so one connection shows several:
--   erp   customers, products, orders, order lines, a view, and a few awkward cases
--   crm   accounts, contacts, activities, and a view
--
-- The tables have keys, foreign keys, a few checks, and indexes of more than one kind, so
-- that the Definition tab of a table or a dataset has something to show.
--
-- Two logins. The passwords are for this throwaway container and must not be used anywhere else.
--   source_reader / source_reader_dev_only   reads erp and crm
--   erp_reader    / erp_reader_dev_only      reads erp, and may not connect to crm

CREATE ROLE source_reader LOGIN PASSWORD 'source_reader_dev_only';
CREATE ROLE erp_reader LOGIN PASSWORD 'erp_reader_dev_only';

CREATE DATABASE erp;
CREATE DATABASE crm;

REVOKE CONNECT ON DATABASE crm FROM PUBLIC;
GRANT CONNECT ON DATABASE crm TO source_reader;

-- ---------------------------------------------------------------------------------------------
\connect erp

CREATE SCHEMA sales;

CREATE TABLE sales.customers (
    customer_id   integer PRIMARY KEY,
    name          varchar(100) NOT NULL,
    email         varchar(200),
    country       char(2) NOT NULL,
    is_active     boolean NOT NULL,
    created_at    timestamptz NOT NULL,
    CONSTRAINT customers_country_check CHECK (country = upper(country))
);

-- An index on an expression.
CREATE INDEX customers_email_idx ON sales.customers (lower(email));

INSERT INTO sales.customers
SELECT n,
       (ARRAY['Northwind', 'Alder', 'Birch', 'Cedar', 'Dune', 'Ember', 'Fjord', 'Grove'])[1 + n % 8]
           || ' ' || (ARRAY['Trading', 'Supply', 'Works', 'Partners', 'Foods'])[1 + n % 5] || ' ' || n,
       CASE WHEN n % 11 = 0 THEN NULL ELSE 'orders' || n || '@example.com' END,
       (ARRAY['US', 'CA', 'GB', 'DE', 'FR', 'JP'])[1 + n % 6],
       n % 9 <> 0,
       timestamptz '2024-01-01 08:00+00' + n * interval '31 hours'
FROM generate_series(1, 120) AS n;

CREATE TABLE sales.products (
    product_id    integer PRIMARY KEY,
    sku           varchar(20) NOT NULL UNIQUE,
    name          varchar(100) NOT NULL,
    category      varchar(40) NOT NULL,
    -- A column name with a space and capitals, which cannot be part of a dataset.
    "Unit Price"  numeric(12, 2) NOT NULL,
    weight_kg     double precision,
    discontinued  boolean NOT NULL DEFAULT false
);

INSERT INTO sales.products
SELECT n,
       'SKU-' || lpad(n::text, 5, '0'),
       (ARRAY['Widget', 'Bracket', 'Gasket', 'Valve', 'Fitting'])[1 + n % 5] || ' ' || n,
       (ARRAY['Hardware', 'Plumbing', 'Electrical', 'Tools'])[1 + n % 4],
       round((4.5 + (n * 37 % 400) / 3.0)::numeric, 2),
       CASE WHEN n % 7 = 0 THEN NULL ELSE round((0.1 + (n * 13 % 90) / 10.0)::numeric, 2) END,
       n % 13 = 0
FROM generate_series(1, 40) AS n;

CREATE TABLE sales.orders (
    order_id      bigint PRIMARY KEY,
    customer_id   integer NOT NULL REFERENCES sales.customers,
    ordered_on    date NOT NULL,
    status        varchar(20) NOT NULL,
    shipped_at    timestamptz,
    reference     uuid NOT NULL,
    notes         text,
    CONSTRAINT orders_status_check CHECK (status IN ('open', 'shipped', 'cancelled'))
);

-- A plain index, and one that holds only some of the rows and keeps a column beside its order.
CREATE INDEX orders_customer_idx ON sales.orders (customer_id);
CREATE INDEX orders_open_idx ON sales.orders (ordered_on DESC) INCLUDE (customer_id) WHERE status = 'open';

INSERT INTO sales.orders
SELECT 10000 + n,
       1 + n * 7 % 120,
       date '2025-01-01' + n * 3 % 640,
       (ARRAY['open', 'open', 'shipped', 'shipped', 'shipped', 'cancelled'])[1 + n % 6],
       CASE WHEN n % 6 IN (2, 3, 4)
            THEN timestamptz '2025-01-03 14:30+00' + (n * 3 % 640) * interval '1 day' END,
       md5('order ' || n)::uuid,
       CASE WHEN n % 10 = 0 THEN 'Leave at the side door.' END
FROM generate_series(1, 500) AS n;

CREATE TABLE sales.order_lines (
    order_id      bigint NOT NULL REFERENCES sales.orders,
    line_number   smallint NOT NULL,
    product_id    integer NOT NULL REFERENCES sales.products,
    quantity      integer NOT NULL,
    unit_price    numeric(12, 2) NOT NULL,
    PRIMARY KEY (order_id, line_number),
    CONSTRAINT order_lines_quantity_check CHECK (quantity > 0)
);

CREATE INDEX order_lines_product_idx ON sales.order_lines (product_id);

INSERT INTO sales.order_lines
SELECT o.order_id,
       l,
       1 + (o.order_id * 3 + l * 11) % 40,
       1 + (o.order_id + l) % 12,
       p."Unit Price"
FROM sales.orders AS o
CROSS JOIN LATERAL generate_series(1, 1 + (o.order_id % 4)::integer) AS l
JOIN sales.products AS p ON p.product_id = 1 + (o.order_id * 3 + l * 11) % 40;

CREATE VIEW sales.open_orders AS
SELECT o.order_id,
       o.ordered_on,
       c.name AS customer_name,
       c.country,
       sum(l.quantity * l.unit_price)::numeric(14, 2) AS order_total
FROM sales.orders AS o
JOIN sales.customers AS c ON c.customer_id = o.customer_id
JOIN sales.order_lines AS l ON l.order_id = o.order_id
WHERE o.status = 'open'
GROUP BY o.order_id, o.ordered_on, c.name, c.country;

-- The awkward cases.

-- A table name with capitals, and a column of a type PostgreSQL has by itself for a shape
-- (point), longitude first. It is read as a flat shape, or as a place on the earth when a
-- dataset is registered so.
CREATE TABLE sales."Warehouses" (
    warehouse_id  integer PRIMARY KEY,
    name          varchar(60) NOT NULL,
    location      point NOT NULL,
    opened_on     date
);

INSERT INTO sales."Warehouses" VALUES
    (1, 'Harbor Road', point(-122.33, 47.61), '2019-04-01'),
    (2, 'Mill Lane', point(-0.12, 51.51), '2021-09-15'),
    (3, 'Kanal Strasse', point(13.40, 52.52), NULL);

-- JSON, bytes, a time of day, and a number with no stated size.
CREATE TABLE sales.shipments (
    shipment_id   uuid PRIMARY KEY,
    order_id      bigint NOT NULL REFERENCES sales.orders,
    carrier       varchar(40) NOT NULL,
    pickup_time   time,
    label         bytea,
    tracking      jsonb,
    cost          numeric
);

-- An index of another kind than the usual one.
CREATE INDEX shipments_tracking_idx ON sales.shipments USING gin (tracking);

INSERT INTO sales.shipments
SELECT md5('shipment ' || o.order_id)::uuid,
       o.order_id,
       (ARRAY['Postal', 'Courier', 'Freight'])[1 + (o.order_id % 3)::integer],
       time '08:00' + (o.order_id % 9) * interval '45 minutes',
       decode(md5('label ' || o.order_id), 'hex'),
       jsonb_build_object('events', (o.order_id % 5)::integer, 'signed', o.order_id % 2 = 0),
       round(5 + (o.order_id % 70) / 3.0, 4)
FROM sales.orders AS o
WHERE o.status = 'shipped';

-- A table with no rows, and one that erp_reader and source_reader may not read.
CREATE TABLE sales.returns (
    return_id     integer PRIMARY KEY,
    order_id      bigint NOT NULL REFERENCES sales.orders,
    returned_on   date NOT NULL,
    reason        text
);

CREATE SCHEMA payroll;

CREATE TABLE payroll.salaries (
    employee_id   integer PRIMARY KEY,
    annual_salary numeric(12, 2) NOT NULL
);

INSERT INTO payroll.salaries VALUES (1, 61000), (2, 74500), (3, 58250);

GRANT USAGE ON SCHEMA sales TO source_reader, erp_reader;
GRANT SELECT ON ALL TABLES IN SCHEMA sales TO source_reader, erp_reader;
-- The payroll schema can be seen, and its table cannot be read.
GRANT USAGE ON SCHEMA payroll TO source_reader, erp_reader;

-- ---------------------------------------------------------------------------------------------
\connect crm

CREATE TABLE public.accounts (
    account_id    integer PRIMARY KEY,
    name          varchar(100) NOT NULL,
    segment       varchar(30) NOT NULL,
    owner         varchar(60) NOT NULL,
    -- Matches sales.customers.customer_id in the erp database, where there is one.
    erp_customer  integer
);

INSERT INTO public.accounts
SELECT n,
       (ARRAY['Northwind', 'Alder', 'Birch', 'Cedar', 'Dune', 'Ember', 'Fjord', 'Grove'])[1 + n % 8]
           || ' ' || (ARRAY['Trading', 'Supply', 'Works', 'Partners', 'Foods'])[1 + n % 5] || ' ' || n,
       (ARRAY['Enterprise', 'Mid-market', 'Small business'])[1 + n % 3],
       (ARRAY['Avery', 'Blake', 'Casey', 'Devon'])[1 + n % 4],
       CASE WHEN n % 4 = 0 THEN NULL ELSE n END
FROM generate_series(1, 80) AS n;

CREATE TABLE public.contacts (
    contact_id    integer PRIMARY KEY,
    account_id    integer NOT NULL REFERENCES public.accounts,
    full_name     varchar(100) NOT NULL,
    email         varchar(200),
    phone         varchar(30),
    opted_in      boolean NOT NULL
);

CREATE INDEX contacts_account_idx ON public.contacts (account_id);

INSERT INTO public.contacts
SELECT n,
       1 + n % 80,
       (ARRAY['Jordan', 'Morgan', 'Riley', 'Quinn', 'Rowan', 'Sage'])[1 + n % 6]
           || ' ' || (ARRAY['Hale', 'Ives', 'Kerr', 'Lund', 'Moss'])[1 + n % 5],
       CASE WHEN n % 8 = 0 THEN NULL ELSE 'contact' || n || '@example.com' END,
       CASE WHEN n % 3 = 0 THEN '+1 555 01' || lpad((n % 100)::text, 2, '0') END,
       n % 4 <> 0
FROM generate_series(1, 200) AS n;

CREATE TABLE public.activities (
    activity_id   bigint PRIMARY KEY,
    contact_id    integer NOT NULL REFERENCES public.contacts,
    kind          varchar(20) NOT NULL,
    happened_at   timestamp NOT NULL,
    minutes       smallint,
    summary       text,
    CONSTRAINT activities_kind_check CHECK (kind IN ('call', 'email', 'meeting', 'note'))
);

INSERT INTO public.activities
SELECT n,
       1 + n * 3 % 200,
       (ARRAY['call', 'email', 'meeting', 'note'])[1 + n % 4],
       timestamp '2025-02-01 09:00' + n * interval '7 hours',
       CASE WHEN n % 4 IN (0, 2) THEN (10 + n % 50)::smallint END,
       'Follow-up ' || n
FROM generate_series(1, 600) AS n;

CREATE VIEW public.account_activity AS
SELECT a.account_id,
       a.name,
       count(v.activity_id) AS activities,
       max(v.happened_at) AS last_activity_at
FROM public.accounts AS a
LEFT JOIN public.contacts AS c ON c.account_id = a.account_id
LEFT JOIN public.activities AS v ON v.contact_id = c.contact_id
GROUP BY a.account_id, a.name;

GRANT SELECT ON ALL TABLES IN SCHEMA public TO source_reader;
