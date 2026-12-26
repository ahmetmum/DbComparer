CREATE SCHEMA sales
GO
CREATE SCHEMA oldstuff
GO
CREATE SEQUENCE sales.InvoiceNo AS bigint START WITH 1 INCREMENT BY 1
GO
CREATE FUNCTION dbo.Vat(@a decimal(18,2)) RETURNS decimal(18,2) WITH SCHEMABINDING AS BEGIN RETURN @a * 0.18 END
GO
CREATE TABLE dbo.Customers (Id int IDENTITY(1,1) PRIMARY KEY, Name nvarchar(100) NULL, LegacyCode varchar(10) DEFAULT 'z')
CREATE INDEX IX_Legacy ON dbo.Customers (LegacyCode)
GO
CREATE TABLE oldstuff.Junk (Id int PRIMARY KEY, CustomerId int REFERENCES dbo.Customers(Id))
GO
CREATE VIEW oldstuff.VJunk AS SELECT * FROM oldstuff.Junk
GO
CREATE TABLE dbo.TypeChange (Id int NOT NULL CONSTRAINT PK_TypeChange PRIMARY KEY, Code varchar(50) NULL DEFAULT 'y', Amount int NULL, Dbl AS (Amount * 3), RefCode smallint NOT NULL CONSTRAINT UQ_RefCode UNIQUE)
CREATE INDEX IX_TypeChange_Code ON dbo.TypeChange (Code)
CREATE TABLE dbo.TypeChild (Id int PRIMARY KEY, RefCode smallint CONSTRAINT FK_TypeChild FOREIGN KEY REFERENCES dbo.TypeChange(RefCode))
INSERT dbo.TypeChange (Id, Code, Amount, RefCode) VALUES (1, 'abc', 5, 9)
INSERT dbo.TypeChild VALUES (1, 9)
GO
CREATE VIEW dbo.VBound WITH SCHEMABINDING AS SELECT Id, Code FROM dbo.TypeChange
GO
CREATE ROLE Reader
GO
GRANT SELECT ON dbo.VBound TO Reader
