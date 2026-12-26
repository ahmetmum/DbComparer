CREATE SCHEMA sales
GO
CREATE TYPE dbo.Phone FROM varchar(20) NULL
GO
CREATE TYPE dbo.IdList AS TABLE (id int NOT NULL PRIMARY KEY, note nvarchar(50) NULL)
GO
CREATE SEQUENCE sales.InvoiceNo AS bigint START WITH 1000 INCREMENT BY 5
GO
CREATE FUNCTION dbo.Vat(@a decimal(18,2)) RETURNS decimal(18,2) WITH SCHEMABINDING AS BEGIN RETURN @a * 0.20 END
GO
CREATE TABLE dbo.Customers (Id int IDENTITY(1,1) PRIMARY KEY, Name nvarchar(200) NOT NULL, Phone dbo.Phone, Active bit NOT NULL DEFAULT 1, [Tuhaf ]] Ad] nvarchar(max) NULL)
GO
CREATE TABLE sales.Orders (Id bigint IDENTITY(1,1) NOT NULL, CustomerId int NOT NULL REFERENCES dbo.Customers(Id) ON DELETE CASCADE, Total decimal(18,2) NOT NULL CONSTRAINT DF_Orders_Total DEFAULT (0),
  Vat AS (dbo.Vat([Total])), Invoice bigint DEFAULT (NEXT VALUE FOR sales.InvoiceNo), CreatedAt datetime2(3) NOT NULL DEFAULT sysutcdatetime(), CONSTRAINT PK_Orders PRIMARY KEY NONCLUSTERED (Id), CONSTRAINT CK_Total CHECK (Total >= 0))
GO
CREATE CLUSTERED INDEX CX_Orders ON sales.Orders (CreatedAt DESC, Id)
CREATE INDEX IX_Orders_Customer ON sales.Orders (CustomerId) INCLUDE (Total) WHERE Total > 0
GO
CREATE TABLE dbo.TypeChange (Id int NOT NULL CONSTRAINT PK_TypeChange PRIMARY KEY, Code nvarchar(100) NOT NULL DEFAULT N'x', Amount bigint NULL, Dbl AS (Amount * 2) PERSISTED, RefCode int NOT NULL CONSTRAINT UQ_RefCode UNIQUE)
CREATE INDEX IX_TypeChange_Code ON dbo.TypeChange (Code)
CREATE TABLE dbo.TypeChild (Id int PRIMARY KEY, RefCode int CONSTRAINT FK_TypeChild FOREIGN KEY REFERENCES dbo.TypeChange(RefCode))
GO
CREATE VIEW dbo.VBound WITH SCHEMABINDING AS SELECT Id, Code FROM dbo.TypeChange
GO
-- yorum satırı: CREATE burada geçiyor
/* CREATE VIEW değil */
CREATE   VIEW sales.VOrders AS SELECT o.Id, c.Name, o.Total, o.Vat FROM sales.Orders o JOIN dbo.Customers c ON c.Id = o.CustomerId
GO
CREATE VIEW sales.AFirst AS SELECT * FROM sales.VOrders
GO
CREATE FUNCTION sales.BigOrders(@min decimal(18,2)) RETURNS TABLE AS RETURN SELECT Id, Total FROM sales.AFirst WHERE Total > @min
GO
CREATE PROCEDURE dbo.UseList @ids dbo.IdList READONLY AS BEGIN SELECT * FROM @ids i JOIN dbo.Customers c ON c.Id = i.id END
GO
CREATE TRIGGER sales.TrgOrders ON sales.Orders AFTER UPDATE AS BEGIN SET NOCOUNT ON; END
GO
CREATE TABLE dbo.ACycle (Id int PRIMARY KEY, BId int NULL)
CREATE TABLE dbo.BCycle (Id int PRIMARY KEY, AId int NULL CONSTRAINT FK_B_A REFERENCES dbo.ACycle(Id))
ALTER TABLE dbo.ACycle ADD CONSTRAINT FK_A_B FOREIGN KEY (BId) REFERENCES dbo.BCycle(Id)
GO
CREATE ROLE Reader
GO
GRANT SELECT ON dbo.VBound TO Reader
GRANT EXECUTE ON dbo.UseList TO Reader
DENY DELETE ON SCHEMA::sales TO Reader
