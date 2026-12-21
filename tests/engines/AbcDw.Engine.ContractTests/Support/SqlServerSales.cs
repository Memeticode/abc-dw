namespace AbcDw.Engine.ContractTests;

/// <summary>
/// A schema on a SQL Server that is read through a link, and what is to be read of its
/// constraints and indexes. A database on PostgreSQL and one on SQL Server each reach a SQL
/// Server in their own way, and the tests of both read this schema, so that both are held to
/// the same words for it.
/// </summary>
public static class SqlServerSales
{
    public static readonly SqlObjectName Customers = new("sales", "Customers");

    public static readonly SqlObjectName Orders = new("sales", "Orders");

    /// <summary>A view, which has no constraints or indexes of its own.</summary>
    public static readonly SqlObjectName OpenOrders = new("sales", "OpenOrders");

    /// <summary>
    /// The statements that make the schema <c>sales</c> in a database: customers, orders that
    /// refer to them, rules that only a condition can tell, one of them not vouched for, indexes
    /// of more than one kind, and a view. They are run as an administrator of the SQL Server.
    /// </summary>
    public static string Script(string database) =>
        $"""
        USE [{database}];
        SET QUOTED_IDENTIFIER ON;
        GO
        CREATE SCHEMA sales;
        GO
        CREATE TABLE sales.Customers (
            CustomerId int NOT NULL CONSTRAINT PK_Customers PRIMARY KEY,
            Email nvarchar(200) NULL CONSTRAINT UQ_Customers_Email UNIQUE,
            Country char(2) NOT NULL,
            CONSTRAINT CK_Customers_Country CHECK (Country = UPPER(Country)));
        CREATE TABLE sales.Orders (
            OrderId bigint NOT NULL,
            Line smallint NOT NULL,
            CustomerId int NOT NULL CONSTRAINT FK_Orders_Customers REFERENCES sales.Customers (CustomerId) ON DELETE CASCADE,
            Status varchar(10) NOT NULL CONSTRAINT CK_Orders_Status CHECK (Status IN ('open', 'shipped')),
            OrderedOn date NULL,
            Amount decimal(10, 2) NULL,
            CONSTRAINT PK_Orders PRIMARY KEY NONCLUSTERED (OrderId, Line DESC));
        ALTER TABLE sales.Orders WITH NOCHECK ADD CONSTRAINT CK_Orders_Amount CHECK (Amount >= 0 AND OrderedOn IS NOT NULL);
        CREATE CLUSTERED INDEX IX_Orders_Day ON sales.Orders (OrderedOn);
        CREATE INDEX IX_Orders_Open ON sales.Orders (OrderedOn DESC, CustomerId) INCLUDE (Amount) WHERE Status = 'open';
        GO
        CREATE VIEW sales.OpenOrders AS SELECT OrderId FROM sales.Orders WHERE Status = 'open';
        """;

    /// <summary>
    /// The statement that lets a login see how what is in the schema is defined, as an
    /// administrator of the SQL Server can. A login that only reads the rows may not.
    /// </summary>
    public static string LetSeeDefinitions(string database, string login) =>
        $"USE [{database}]; GRANT VIEW DEFINITION ON SCHEMA::sales TO [{login}];";

    /// <summary>What is written in place of a condition that the login of a link may not see.</summary>
    public static string Hidden(string login) => $"(a condition the login {login} may not see)";

    /// <summary>The constraints of the customers, as <see cref="RelationText"/> writes them, in order.</summary>
    /// <param name="condition">The condition of the check as it is read: SQL Server's own words, or what stands for them.</param>
    public static string[] ConstraintsOfCustomers(string condition = "([Country]=upper([Country]))") =>
    [
        $"CK_Customers_Country | Check | Country | - | CHECK {condition} | validated",
        "PK_Customers | PrimaryKey | CustomerId | - | PRIMARY KEY CLUSTERED ([CustomerId]) | validated",
        "UQ_Customers_Email | Unique | Email | - | UNIQUE NONCLUSTERED ([Email]) | validated",
    ];

    /// <summary>
    /// The constraints of the orders, in order, as a login that may see definitions reads them.
    /// A check that was added without the rows being checked is not vouched for, and the columns
    /// of a check are the ones its condition names, in the order the table has them.
    /// </summary>
    public static readonly string[] ConstraintsOfOrders =
    [
        "CK_Orders_Amount | Check | OrderedOn, Amount | - | CHECK ([Amount]>=(0) AND [OrderedOn] IS NOT NULL) | not validated",
        "CK_Orders_Status | Check | Status | - | CHECK ([Status]='shipped' OR [Status]='open') | validated",
        KeysOfOrders[0],
        KeysOfOrders[1],
    ];

    /// <summary>The primary key and the foreign key of the orders, in order.</summary>
    public static string[] KeysOfOrders =>
    [
        "FK_Orders_Customers | ForeignKey | CustomerId | sales.Customers (CustomerId) | FOREIGN KEY ([CustomerId]) " +
        "REFERENCES [sales].[Customers] ([CustomerId]) ON DELETE CASCADE | validated",
        "PK_Orders | PrimaryKey | OrderId, Line | - | PRIMARY KEY NONCLUSTERED ([OrderId], [Line] DESC) | validated",
    ];

    /// <summary>The indexes of the customers, in order: the ones its two constraints are kept as.</summary>
    public static readonly string[] IndexesOfCustomers =
    [
        "PK_Customers | clustered | unique | CustomerId | - | - | PK_Customers",
        "UQ_Customers_Email | nonclustered | unique | Email | - | - | UQ_Customers_Email",
    ];

    /// <summary>The indexes of the orders, in order.</summary>
    /// <param name="condition">The condition of the index that holds only some rows, as it is read.</param>
    public static string[] IndexesOfOrders(string condition = "([Status]='open')") =>
    [
        "IX_Orders_Day | clustered | not unique | OrderedOn | - | - | -",
        $"IX_Orders_Open | nonclustered | not unique | OrderedOn DESC, CustomerId | Amount | {condition} | -",
        "PK_Orders | nonclustered | unique | OrderId, Line DESC | - | - | PK_Orders",
    ];
}
