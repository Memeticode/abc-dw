-- Fills the development SQL Server that stands for "another system" to connect to. The service
-- source-sqlserver-seed runs it when the server has no database named sales yet.
--
-- Two databases, so one connection shows several:
--   sales   customers, orders, order lines, and a view, with descriptions, in dbo and in a
--           schema of its own
--   hr      employees
--
-- The columns have most of SQL Server's types, so that what a dataset reads of each can be
-- seen. One of them, a datetimeoffset, is a type AbcDw cannot read through PostgreSQL.
--
-- One login, which reads both. Its password is for this throwaway container and must not be
-- used anywhere else.
--   sales_reader / Sales_reader_dev_only1

CREATE LOGIN sales_reader WITH PASSWORD = 'Sales_reader_dev_only1', CHECK_POLICY = OFF;
GO
CREATE DATABASE sales;
GO
CREATE DATABASE hr;
GO

USE sales;
GO
CREATE SCHEMA ops;
GO
CREATE TABLE dbo.Customers (
    CustomerId int IDENTITY PRIMARY KEY,
    Name nvarchar(100) NOT NULL,
    Country char(2) NOT NULL,
    IsActive bit NOT NULL DEFAULT 1,
    CreditLimit money NULL,
    ExternalId uniqueidentifier NOT NULL DEFAULT NEWID(),
    CreatedAt datetime2(7) NOT NULL DEFAULT SYSUTCDATETIME()
);
CREATE TABLE dbo.Orders (
    OrderId int IDENTITY PRIMARY KEY,
    CustomerId int NOT NULL REFERENCES dbo.Customers (CustomerId),
    OrderDate date NOT NULL,
    Status varchar(20) NOT NULL CHECK (Status IN ('open', 'shipped', 'cancelled')),
    Note nvarchar(max) NULL,
    PlacedAt datetimeoffset(7) NOT NULL
);
CREATE TABLE dbo.OrderLines (
    OrderId int NOT NULL REFERENCES dbo.Orders (OrderId),
    LineNumber smallint NOT NULL,
    Product nvarchar(50) NOT NULL,
    Quantity decimal(9, 2) NOT NULL,
    UnitPrice decimal(12, 4) NOT NULL,
    PRIMARY KEY (OrderId, LineNumber)
);
CREATE TABLE ops.Shipments (
    ShipmentId bigint PRIMARY KEY,
    OrderId int NOT NULL,
    ShippedOn date NOT NULL,
    Weight real NULL,
    Carrier nvarchar(30) NULL,
    Label varbinary(16) NULL
);
GO
CREATE VIEW dbo.OrderTotals AS
SELECT o.OrderId, o.CustomerId, o.OrderDate, SUM(l.Quantity * l.UnitPrice) AS Total
FROM dbo.Orders o JOIN dbo.OrderLines l ON l.OrderId = o.OrderId
GROUP BY o.OrderId, o.CustomerId, o.OrderDate;
GO

INSERT INTO dbo.Customers (Name, Country, IsActive, CreditLimit) VALUES
    (N'Müller & Söhne', 'DE', 1, 25000),
    (N'Acme Corporation', 'US', 1, 100000),
    (N'Société Générale de Café', 'FR', 0, NULL),
    (N'Nordic Timber', 'SE', 1, 5000);
INSERT INTO dbo.Orders (CustomerId, OrderDate, Status, Note, PlacedAt) VALUES
    (1, '2026-11-02', 'shipped', N'Deliver to the back door.', '2026-11-02T09:15:00+01:00'),
    (2, '2026-11-15', 'open', NULL, '2026-11-15T16:40:00-05:00'),
    (2, '2026-12-01', 'cancelled', N'Customer called to cancel.', '2026-12-01T08:00:00-05:00'),
    (4, '2026-12-10', 'open', NULL, '2026-12-10T11:30:00+01:00');
INSERT INTO dbo.OrderLines (OrderId, LineNumber, Product, Quantity, UnitPrice) VALUES
    (1, 1, N'Oak planks', 40, 12.5),
    (1, 2, N'Screws (box)', 3, 4.99),
    (2, 1, N'Anvil', 1, 899),
    (3, 1, N'Rocket skates', 2, 249.95),
    (4, 1, N'Pine beams', 12, 31.2);
INSERT INTO ops.Shipments (ShipmentId, OrderId, ShippedOn, Weight, Carrier, Label) VALUES
    (900001, 1, '2026-11-04', 412.5, N'DHL', 0x0A0B0C0D);
GO

EXEC sp_addextendedproperty N'MS_Description', N'Everyone who has bought from us.', N'SCHEMA', N'dbo', N'TABLE', N'Customers';
EXEC sp_addextendedproperty N'MS_Description', N'Two-letter ISO country code.', N'SCHEMA', N'dbo', N'TABLE', N'Customers', N'COLUMN', N'Country';
EXEC sp_addextendedproperty N'MS_Description', N'One row per order a customer placed.', N'SCHEMA', N'dbo', N'TABLE', N'Orders';
EXEC sp_addextendedproperty N'MS_Description', N'When the order was placed, in the customer''s time zone.', N'SCHEMA', N'dbo', N'TABLE', N'Orders', N'COLUMN', N'PlacedAt';
GO

CREATE USER sales_reader FOR LOGIN sales_reader;
ALTER ROLE db_datareader ADD MEMBER sales_reader;
GO

USE hr;
GO
CREATE TABLE dbo.Employees (
    EmployeeId int PRIMARY KEY,
    FullName nvarchar(80) NOT NULL,
    HiredOn date NOT NULL,
    Salary decimal(10, 2) NOT NULL,
    StartsAt time(0) NOT NULL
);
INSERT INTO dbo.Employees VALUES
    (1, N'Ana Ortega', '2021-03-01', 72000, '08:30'),
    (2, N'Ben Okafor', '2023-09-18', 64000, '09:00');
GO
CREATE USER sales_reader FOR LOGIN sales_reader;
ALTER ROLE db_datareader ADD MEMBER sales_reader;
GO
