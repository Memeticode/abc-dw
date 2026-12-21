-- Fills the development SQL Server that stands for two more systems to connect to. The service
-- source-sqlserver-seed runs it when the server has no database named inventory yet.
--
-- Two databases, each another system's, so one connection shows several:
--   inventory   the warehouse system: warehouses, suppliers, stock levels, stock movements, and
--               purchase orders in a schema of their own
--   support     the help desk: agents, tickets, what happened on them, and surveys
--
-- They share keys with the PostgreSQL server's erp database, so a transformation can join them:
--   inventory  Sku            is sales.products.sku in erp      (SKU-00001 to SKU-00040)
--   support    ErpCustomerId  is sales.customers.customer_id in erp   (1 to 120)
--   support    Sku            is the product a ticket is about, where there is one
--
-- The tables have keys, foreign keys, checks, indexes and descriptions, and their columns most of
-- SQL Server's types. A few things are there to show what a dataset can take with more than
-- the usual, or cannot take:
--   inventory.dbo.Warehouses.Location   geography, which AbcDw on PostgreSQL reads with PostGIS
--   support.dbo.Tickets.OpenedAtLocal   datetimeoffset, which AbcDw on PostgreSQL cannot read
--   support.dbo.AgentPay                can be seen, but not read, by the login below
--
-- One login, which reads both. It may also see definitions in both, so that the conditions of
-- checks, and of indexes that hold only some rows, are shown where the constraints and indexes
-- of a table are: SQL Server shows those to no login that only reads the rows. Its password is
-- for this throwaway container and must not be used anywhere else.
--   ops_reader / Ops_reader_dev_only1

SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
GO
CREATE LOGIN ops_reader WITH PASSWORD = 'Ops_reader_dev_only1', CHECK_POLICY = OFF;
GO
CREATE DATABASE inventory;
GO
CREATE DATABASE support;
GO

-- ---------------------------------------------------------------------------------------------
USE inventory;
GO
CREATE SCHEMA purchasing;
GO
CREATE TABLE dbo.Warehouses (
    WarehouseCode char(3) NOT NULL CONSTRAINT PK_Warehouses PRIMARY KEY,
    Name nvarchar(60) NOT NULL,
    City nvarchar(60) NOT NULL,
    Country char(2) NOT NULL,
    OpenedOn date NOT NULL,
    Location geography NULL
);
CREATE TABLE dbo.Suppliers (
    SupplierId int IDENTITY CONSTRAINT PK_Suppliers PRIMARY KEY,
    Name nvarchar(100) NOT NULL,
    Country char(2) NOT NULL,
    Email varchar(200) NULL,
    Rating tinyint NULL CONSTRAINT CK_Suppliers_Rating CHECK (Rating BETWEEN 1 AND 5),
    IsPreferred bit NOT NULL CONSTRAINT DF_Suppliers_IsPreferred DEFAULT 0
);
CREATE TABLE dbo.StockLevels (
    WarehouseCode char(3) NOT NULL CONSTRAINT FK_StockLevels_Warehouses REFERENCES dbo.Warehouses,
    Sku varchar(20) NOT NULL,
    OnHand int NOT NULL,
    Reserved int NOT NULL CONSTRAINT DF_StockLevels_Reserved DEFAULT 0,
    ReorderPoint int NOT NULL,
    BinLocation varchar(12) NULL,
    LastCountedAt datetime2(0) NULL,
    CONSTRAINT PK_StockLevels PRIMARY KEY (WarehouseCode, Sku),
    CONSTRAINT CK_StockLevels_Reserved CHECK (Reserved BETWEEN 0 AND OnHand)
);
CREATE INDEX IX_StockLevels_Sku ON dbo.StockLevels (Sku) INCLUDE (OnHand, Reserved);
CREATE TABLE dbo.StockMovements (
    MovementId bigint IDENTITY CONSTRAINT PK_StockMovements PRIMARY KEY,
    WarehouseCode char(3) NOT NULL CONSTRAINT FK_StockMovements_Warehouses REFERENCES dbo.Warehouses,
    Sku varchar(20) NOT NULL,
    Kind varchar(10) NOT NULL CONSTRAINT CK_StockMovements_Kind CHECK (Kind IN ('receipt', 'pick', 'adjust', 'transfer')),
    Quantity int NOT NULL,
    MovedAt datetime2(3) NOT NULL,
    Reference nvarchar(30) NULL
);
CREATE INDEX IX_StockMovements_Sku_MovedAt ON dbo.StockMovements (Sku, MovedAt);
CREATE INDEX IX_StockMovements_Adjustments ON dbo.StockMovements (MovedAt) WHERE Kind = 'adjust';
CREATE TABLE purchasing.PurchaseOrders (
    PurchaseOrderId int NOT NULL CONSTRAINT PK_PurchaseOrders PRIMARY KEY,
    SupplierId int NOT NULL CONSTRAINT FK_PurchaseOrders_Suppliers REFERENCES dbo.Suppliers,
    WarehouseCode char(3) NOT NULL CONSTRAINT FK_PurchaseOrders_Warehouses REFERENCES dbo.Warehouses,
    OrderedOn date NOT NULL,
    ExpectedOn date NULL,
    Status varchar(12) NOT NULL CONSTRAINT CK_PurchaseOrders_Status CHECK (Status IN ('draft', 'sent', 'received', 'cancelled')),
    Total money NOT NULL,
    ExternalRef uniqueidentifier NOT NULL CONSTRAINT DF_PurchaseOrders_ExternalRef DEFAULT NEWSEQUENTIALID()
);
CREATE TABLE purchasing.PurchaseOrderLines (
    PurchaseOrderId int NOT NULL CONSTRAINT FK_PurchaseOrderLines_PurchaseOrders REFERENCES purchasing.PurchaseOrders,
    LineNumber smallint NOT NULL,
    Sku varchar(20) NOT NULL,
    Quantity int NOT NULL CONSTRAINT CK_PurchaseOrderLines_Quantity CHECK (Quantity > 0),
    UnitCost decimal(12, 4) NOT NULL,
    CONSTRAINT PK_PurchaseOrderLines PRIMARY KEY (PurchaseOrderId, LineNumber)
);
GO
CREATE VIEW dbo.StockBelowReorder AS
SELECT s.WarehouseCode, w.Name AS Warehouse, s.Sku, s.OnHand, s.Reserved, s.OnHand - s.Reserved AS Available, s.ReorderPoint
FROM dbo.StockLevels AS s
JOIN dbo.Warehouses AS w ON w.WarehouseCode = s.WarehouseCode
WHERE s.OnHand - s.Reserved < s.ReorderPoint;
GO

INSERT INTO dbo.Warehouses (WarehouseCode, Name, City, Country, OpenedOn, Location) VALUES
    ('RTM', N'Rotterdam Port', N'Rotterdam', 'NL', '2015-04-01', geography::Point(51.9225, 4.47917, 4326)),
    ('LYS', N'Lyon Saint-Exupéry', N'Lyon', 'FR', '2018-09-15', geography::Point(45.7256, 5.0811, 4326)),
    ('CHI', N'Chicago O''Hare', N'Chicago', 'US', '2016-02-29', geography::Point(41.9742, -87.9073, 4326)),
    ('OSA', N'Osaka Bay', N'Ōsaka', 'JP', '2021-11-08', NULL);

INSERT INTO dbo.Suppliers (Name, Country, Email, Rating, IsPreferred) VALUES
    (N'Hartmann Metallbau', 'DE', 'orders@hartmann.example', 5, 1),
    (N'Fonderie Dubois', 'FR', 'commandes@dubois.example', 4, 1),
    (N'Great Lakes Fasteners', 'US', 'sales@glf.example', 3, 0),
    (N'Kansai Precision', 'JP', NULL, 4, 0),
    (N'Valve & Seal Co.', 'GB', 'trade@valveseal.example', 2, 0),
    (N'Nordström Rör', 'SE', 'order@nordstrom.example', NULL, 0);

-- Every one of erp's 40 products in each warehouse but Osaka, which has the first 20 only.
WITH n AS (SELECT TOP (40) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_objects)
INSERT INTO dbo.StockLevels (WarehouseCode, Sku, OnHand, Reserved, ReorderPoint, BinLocation, LastCountedAt)
SELECT w.WarehouseCode,
       'SKU-' + RIGHT('0000' + CAST(n.n AS varchar(5)), 5),
       on_hand.v,
       (n.n * 3 + w.k) % (on_hand.v / 4 + 1),
       20 + (n.n * 7) % 60,
       CASE WHEN (n.n + w.k) % 9 = 0 THEN NULL
            ELSE CHAR(65 + n.n % 6) + '-' + RIGHT('0' + CAST(1 + n.n % 24 AS varchar(2)), 2) + '-' + CAST(1 + w.k AS varchar(1)) END,
       CASE WHEN n.n % 11 = 0 THEN NULL
            ELSE DATEADD(HOUR, -((n.n * 37 + w.k * 13) % 2000), CAST('2026-12-15T06:00:00' AS datetime2(0))) END
FROM n
CROSS JOIN (VALUES ('RTM', 0), ('LYS', 1), ('CHI', 2), ('OSA', 3)) AS w (WarehouseCode, k)
CROSS APPLY (VALUES ((n.n * 53 + w.k * 29) % 400)) AS on_hand (v)
WHERE w.WarehouseCode <> 'OSA' OR n.n <= 20;

WITH n AS (SELECT TOP (2400) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_objects AS a CROSS JOIN sys.all_objects AS b)
INSERT INTO dbo.StockMovements (WarehouseCode, Sku, Kind, Quantity, MovedAt, Reference)
SELECT CASE n % 7 WHEN 0 THEN 'OSA' WHEN 1 THEN 'LYS' WHEN 2 THEN 'CHI' WHEN 3 THEN 'LYS' ELSE 'RTM' END,
       'SKU-' + RIGHT('0000' + CAST(1 + (n * 17) % (CASE WHEN n % 7 = 0 THEN 20 ELSE 40 END) AS varchar(5)), 5),
       kind.v,
       CASE kind.v WHEN 'receipt' THEN 50 + n % 150
                   WHEN 'pick' THEN -(1 + n % 12)
                   WHEN 'adjust' THEN (n % 5) - 2
                   ELSE -(5 + n % 20) END,
       DATEADD(MINUTE, n * 211, CAST('2025-06-01T07:00:00' AS datetime2(3))),
       CASE kind.v WHEN 'receipt' THEN N'PO-' + CAST(70000 + n % 180 AS nvarchar(10))
                   WHEN 'pick' THEN N'SO-' + CAST(10000 + 1 + n % 500 AS nvarchar(10))
                   WHEN 'transfer' THEN N'TR-' + CAST(n AS nvarchar(10)) END
FROM n
CROSS APPLY (VALUES (CASE WHEN n % 10 = 0 THEN 'receipt' WHEN n % 31 = 0 THEN 'adjust' WHEN n % 23 = 0 THEN 'transfer' ELSE 'pick' END)) AS kind (v);

WITH n AS (SELECT TOP (180) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_objects)
INSERT INTO purchasing.PurchaseOrders (PurchaseOrderId, SupplierId, WarehouseCode, OrderedOn, ExpectedOn, Status, Total)
SELECT 70000 + n,
       1 + n % 6,
       CASE n % 4 WHEN 0 THEN 'RTM' WHEN 1 THEN 'LYS' WHEN 2 THEN 'CHI' ELSE 'OSA' END,
       DATEADD(DAY, n * 3, CAST('2025-05-20' AS date)),
       CASE WHEN n % 8 = 0 THEN NULL ELSE DATEADD(DAY, n * 3 + 10 + n % 20, CAST('2025-05-20' AS date)) END,
       CASE WHEN n > 170 THEN 'draft' WHEN n > 160 THEN 'sent' WHEN n % 17 = 0 THEN 'cancelled' ELSE 'received' END,
       0
FROM n;

WITH n AS (SELECT TOP (5) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_objects)
INSERT INTO purchasing.PurchaseOrderLines (PurchaseOrderId, LineNumber, Sku, Quantity, UnitCost)
SELECT p.PurchaseOrderId,
       n.n,
       'SKU-' + RIGHT('0000' + CAST(1 + (p.PurchaseOrderId * 7 + n.n * 11) % (CASE WHEN p.WarehouseCode = 'OSA' THEN 20 ELSE 40 END) AS varchar(5)), 5),
       25 * (1 + (p.PurchaseOrderId + n.n) % 8),
       CAST(2.5 + ((p.PurchaseOrderId * 31 + n.n * 7) % 260) / 3.0 AS decimal(12, 4))
FROM purchasing.PurchaseOrders AS p
JOIN n ON n.n <= 1 + p.PurchaseOrderId % 5;

UPDATE p SET Total = l.Total
FROM purchasing.PurchaseOrders AS p
JOIN (SELECT PurchaseOrderId, SUM(Quantity * UnitCost) AS Total FROM purchasing.PurchaseOrderLines GROUP BY PurchaseOrderId) AS l
    ON l.PurchaseOrderId = p.PurchaseOrderId;
GO

EXEC sp_addextendedproperty N'MS_Description', N'The places stock is kept, one row each.', N'SCHEMA', N'dbo', N'TABLE', N'Warehouses';
EXEC sp_addextendedproperty N'MS_Description', N'Where the warehouse is, as a point on the earth.', N'SCHEMA', N'dbo', N'TABLE', N'Warehouses', N'COLUMN', N'Location';
EXEC sp_addextendedproperty N'MS_Description', N'How much of a product a warehouse has, as of its last count and the movements since.', N'SCHEMA', N'dbo', N'TABLE', N'StockLevels';
EXEC sp_addextendedproperty N'MS_Description', N'The product, as the SKU erp knows it by.', N'SCHEMA', N'dbo', N'TABLE', N'StockLevels', N'COLUMN', N'Sku';
EXEC sp_addextendedproperty N'MS_Description', N'Promised to orders that have not been picked yet.', N'SCHEMA', N'dbo', N'TABLE', N'StockLevels', N'COLUMN', N'Reserved';
EXEC sp_addextendedproperty N'MS_Description', N'Every change to stock: goods received, picked for an order, moved, or corrected after a count.', N'SCHEMA', N'dbo', N'TABLE', N'StockMovements';
EXEC sp_addextendedproperty N'MS_Description', N'Positive when stock came in, negative when it went out.', N'SCHEMA', N'dbo', N'TABLE', N'StockMovements', N'COLUMN', N'Quantity';
EXEC sp_addextendedproperty N'MS_Description', N'What we ordered from a supplier, for which warehouse.', N'SCHEMA', N'purchasing', N'TABLE', N'PurchaseOrders';
GO

CREATE USER ops_reader FOR LOGIN ops_reader;
ALTER ROLE db_datareader ADD MEMBER ops_reader;
GRANT VIEW DEFINITION TO ops_reader;
GO

-- ---------------------------------------------------------------------------------------------
USE support;
GO
CREATE TABLE dbo.Agents (
    AgentId int NOT NULL CONSTRAINT PK_Agents PRIMARY KEY,
    FullName nvarchar(80) NOT NULL,
    Team varchar(20) NOT NULL CONSTRAINT CK_Agents_Team CHECK (Team IN ('Frontline', 'Technical', 'Billing')),
    Email varchar(200) NOT NULL CONSTRAINT UQ_Agents_Email UNIQUE,
    StartedOn date NOT NULL,
    IsActive bit NOT NULL
);
CREATE TABLE dbo.AgentPay (
    AgentId int NOT NULL CONSTRAINT PK_AgentPay PRIMARY KEY CONSTRAINT FK_AgentPay_Agents REFERENCES dbo.Agents,
    HourlyRate smallmoney NOT NULL,
    BonusPercent decimal(4, 1) NULL
);
CREATE TABLE dbo.Tickets (
    TicketId int NOT NULL CONSTRAINT PK_Tickets PRIMARY KEY,
    ErpCustomerId int NOT NULL,
    Subject nvarchar(200) NOT NULL,
    Channel varchar(10) NOT NULL CONSTRAINT CK_Tickets_Channel CHECK (Channel IN ('email', 'phone', 'chat', 'web')),
    Priority tinyint NOT NULL CONSTRAINT CK_Tickets_Priority CHECK (Priority BETWEEN 1 AND 4),
    Status varchar(12) NOT NULL CONSTRAINT CK_Tickets_Status CHECK (Status IN ('new', 'open', 'waiting', 'solved', 'closed')),
    AssignedTo int NULL CONSTRAINT FK_Tickets_Agents REFERENCES dbo.Agents,
    Sku varchar(20) NULL,
    OpenedAt datetime2(0) NOT NULL,
    SolvedAt datetime2(0) NULL,
    OpenedAtLocal datetimeoffset(0) NOT NULL
);
CREATE INDEX IX_Tickets_ErpCustomerId ON dbo.Tickets (ErpCustomerId);
CREATE INDEX IX_Tickets_Unsolved ON dbo.Tickets (Priority, OpenedAt) WHERE SolvedAt IS NULL;
CREATE TABLE dbo.TicketEvents (
    EventId bigint NOT NULL CONSTRAINT PK_TicketEvents PRIMARY KEY,
    TicketId int NOT NULL CONSTRAINT FK_TicketEvents_Tickets REFERENCES dbo.Tickets,
    AgentId int NULL CONSTRAINT FK_TicketEvents_Agents REFERENCES dbo.Agents,
    Kind varchar(16) NOT NULL CONSTRAINT CK_TicketEvents_Kind CHECK (Kind IN ('customer_reply', 'agent_reply', 'internal_note', 'status_change')),
    HappenedAt datetime2(0) NOT NULL,
    Body nvarchar(max) NULL
);
CREATE INDEX IX_TicketEvents_TicketId ON dbo.TicketEvents (TicketId, HappenedAt);
CREATE TABLE dbo.SatisfactionSurveys (
    TicketId int NOT NULL CONSTRAINT PK_SatisfactionSurveys PRIMARY KEY CONSTRAINT FK_SatisfactionSurveys_Tickets REFERENCES dbo.Tickets,
    Score tinyint NOT NULL CONSTRAINT CK_SatisfactionSurveys_Score CHECK (Score BETWEEN 1 AND 5),
    Comment nvarchar(400) NULL,
    AnsweredAt datetime2(0) NOT NULL
);
GO
CREATE VIEW dbo.CustomerTicketSummary AS
SELECT t.ErpCustomerId,
       COUNT(*) AS Tickets,
       SUM(CASE WHEN t.SolvedAt IS NULL THEN 1 ELSE 0 END) AS Unsolved,
       AVG(CAST(s.Score AS decimal(4, 2))) AS AverageScore,
       MAX(t.OpenedAt) AS LastOpenedAt
FROM dbo.Tickets AS t
LEFT JOIN dbo.SatisfactionSurveys AS s ON s.TicketId = t.TicketId
GROUP BY t.ErpCustomerId;
GO

INSERT INTO dbo.Agents (AgentId, FullName, Team, Email, StartedOn, IsActive) VALUES
    (1, N'Priya Raman', 'Frontline', 'priya.raman@support.example', '2020-02-03', 1),
    (2, N'Tomás Herrera', 'Frontline', 'tomas.herrera@support.example', '2022-07-11', 1),
    (3, N'Mei Lin', 'Technical', 'mei.lin@support.example', '2019-10-21', 1),
    (4, N'Olu Adeyemi', 'Technical', 'olu.adeyemi@support.example', '2023-01-09', 1),
    (5, N'Hanna Virtanen', 'Billing', 'hanna.virtanen@support.example', '2021-05-17', 1),
    (6, N'Jakub Nowak', 'Frontline', 'jakub.nowak@support.example', '2018-03-26', 0);

INSERT INTO dbo.AgentPay (AgentId, HourlyRate, BonusPercent) VALUES
    (1, 31.50, 5.0), (2, 27.00, NULL), (3, 38.25, 7.5), (4, 33.00, 2.5), (5, 30.75, 5.0), (6, 26.00, NULL);

WITH n AS (SELECT TOP (420) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_objects),
t AS (
    SELECT n,
           DATEADD(MINUTE, n * 1013, CAST('2025-03-01T08:00:00' AS datetime2(0))) AS OpenedAt,
           CASE WHEN n > 400 THEN 'new' WHEN n > 385 THEN 'open' WHEN n > 375 THEN 'waiting' WHEN n % 3 = 0 THEN 'closed' ELSE 'solved' END AS Status,
           (n * 7) % 6 AS Zone
    FROM n
)
INSERT INTO dbo.Tickets (TicketId, ErpCustomerId, Subject, Channel, Priority, Status, AssignedTo, Sku, OpenedAt, SolvedAt, OpenedAtLocal)
SELECT 50000 + n,
       1 + (n * 13) % 120,
       CASE n % 8
           WHEN 0 THEN N'Order arrived damaged'
           WHEN 1 THEN N'Where is my delivery?'
           WHEN 2 THEN N'Invoice does not match the order'
           WHEN 3 THEN N'Wrong part shipped'
           WHEN 4 THEN N'Question about installation'
           WHEN 5 THEN N'Request for a credit note'
           WHEN 6 THEN N'Product stopped working'
           ELSE N'Change of delivery address' END,
       CASE n % 4 WHEN 0 THEN 'email' WHEN 1 THEN 'phone' WHEN 2 THEN 'chat' ELSE 'web' END,
       CASE WHEN n % 19 = 0 THEN 1 WHEN n % 5 = 0 THEN 2 WHEN n % 3 = 0 THEN 4 ELSE 3 END,
       Status,
       CASE WHEN Status = 'new' THEN NULL
            ELSE CASE WHEN n % 8 IN (2, 5) THEN 5 WHEN n % 8 IN (4, 6) THEN 3 + n % 2 WHEN n < 120 AND n % 5 = 0 THEN 6 ELSE 1 + n % 2 END END,
       CASE WHEN n % 8 IN (0, 3, 4, 6) THEN 'SKU-' + RIGHT('0000' + CAST(1 + (n * 11) % 40 AS varchar(5)), 5) END,
       OpenedAt,
       CASE WHEN Status IN ('solved', 'closed') THEN DATEADD(MINUTE, 30 + (n * 97) % 4300, OpenedAt) END,
       TODATETIMEOFFSET(DATEADD(HOUR, CASE Zone WHEN 0 THEN -5 WHEN 1 THEN -8 WHEN 2 THEN 0 WHEN 3 THEN 1 WHEN 4 THEN 9 ELSE 1 END, OpenedAt),
                        CASE Zone WHEN 0 THEN '-05:00' WHEN 1 THEN '-08:00' WHEN 2 THEN '+00:00' WHEN 3 THEN '+01:00' WHEN 4 THEN '+09:00' ELSE '+01:00' END)
FROM t;

-- Two to five events on each ticket that has been looked at.
WITH n AS (SELECT TOP (5) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_objects)
INSERT INTO dbo.TicketEvents (EventId, TicketId, AgentId, Kind, HappenedAt, Body)
SELECT t.TicketId * 10 + n.n,
       t.TicketId,
       CASE WHEN n.n % 2 = 0 THEN t.AssignedTo END,
       CASE WHEN n.n % 2 = 1 THEN 'customer_reply' WHEN n.n = 4 AND t.TicketId % 3 = 0 THEN 'internal_note' ELSE 'agent_reply' END,
       DATEADD(MINUTE, n.n * (20 + t.TicketId % 200), t.OpenedAt),
       CASE WHEN n.n % 2 = 1 THEN N'Customer wrote back about ticket ' + CAST(t.TicketId AS nvarchar(10)) + N'.'
            WHEN n.n = 4 AND t.TicketId % 3 = 0 THEN N'Checked stock and the shipment with the warehouse.'
            ELSE N'Replied with next steps.' END
FROM dbo.Tickets AS t
JOIN n ON n.n <= 2 + t.TicketId % 4
WHERE t.AssignedTo IS NOT NULL;

INSERT INTO dbo.SatisfactionSurveys (TicketId, Score, Comment, AnsweredAt)
SELECT TicketId,
       1 + (TicketId * 7) % 5,
       CASE (TicketId * 7) % 5 WHEN 0 THEN N'Took far too long.' WHEN 4 THEN N'Quick and friendly, thank you!' END,
       DATEADD(HOUR, 6 + TicketId % 40, SolvedAt)
FROM dbo.Tickets
WHERE SolvedAt IS NOT NULL AND TicketId % 3 <> 1;
GO

EXEC sp_addextendedproperty N'MS_Description', N'Everything a customer asked the help desk, one row per ticket.', N'SCHEMA', N'dbo', N'TABLE', N'Tickets';
EXEC sp_addextendedproperty N'MS_Description', N'The customer, as sales.customers.customer_id in erp.', N'SCHEMA', N'dbo', N'TABLE', N'Tickets', N'COLUMN', N'ErpCustomerId';
EXEC sp_addextendedproperty N'MS_Description', N'1 is urgent, 4 is low.', N'SCHEMA', N'dbo', N'TABLE', N'Tickets', N'COLUMN', N'Priority';
EXEC sp_addextendedproperty N'MS_Description', N'When the ticket was opened, in the customer''s time zone.', N'SCHEMA', N'dbo', N'TABLE', N'Tickets', N'COLUMN', N'OpenedAtLocal';
EXEC sp_addextendedproperty N'MS_Description', N'Replies, notes and changes of status on a ticket, in order.', N'SCHEMA', N'dbo', N'TABLE', N'TicketEvents';
EXEC sp_addextendedproperty N'MS_Description', N'What the people who work the tickets are paid. Not for the reader of this database.', N'SCHEMA', N'dbo', N'TABLE', N'AgentPay';
GO

CREATE USER ops_reader FOR LOGIN ops_reader;
ALTER ROLE db_datareader ADD MEMBER ops_reader;
GRANT VIEW DEFINITION TO ops_reader;
-- The pay table can be seen, as everything here can, and its rows cannot be read.
DENY SELECT ON dbo.AgentPay TO ops_reader;
GO
