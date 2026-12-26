CREATE TABLE customers (Id int NOT NULL AUTO_INCREMENT PRIMARY KEY, Name varchar(200) NOT NULL, Active tinyint(1) NOT NULL DEFAULT 1, Kind enum('a','b''c') DEFAULT 'b''c', `Tuhaf `` Ad` text NULL COMMENT 'it''s \\ açıklama');
CREATE TABLE orders (Id bigint NOT NULL AUTO_INCREMENT, CustomerId int NOT NULL, Total decimal(18,2) NOT NULL DEFAULT 0, Vat decimal(18,2) GENERATED ALWAYS AS (Total * 0.2) STORED, Note varchar(50) DEFAULT 'x\\y', Token varchar(36) DEFAULT (uuid()),
  CreatedAt datetime(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3) ON UPDATE CURRENT_TIMESTAMP(3), Flags bit(4) DEFAULT b'101', Doc json, PRIMARY KEY (Id), CONSTRAINT CK_Total CHECK (Total >= 0 AND Note <> 'it''s'),
  CONSTRAINT FK_Orders_Customer FOREIGN KEY (CustomerId) REFERENCES customers(Id) ON DELETE CASCADE);
CREATE INDEX IX_Orders_Note ON orders (Note(10), CreatedAt DESC);
CREATE FULLTEXT INDEX FT_Note ON orders (Note);
CREATE TABLE type_change (Id int NOT NULL, Code varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL DEFAULT 'x', Amount bigint NULL COMMENT 'tutar', Dbl bigint GENERATED ALWAYS AS (Amount * 2) STORED, RefCode int NOT NULL, Extra int unsigned, PRIMARY KEY (Id, RefCode), UNIQUE KEY UQ_RefCode (RefCode));
CREATE INDEX IX_TypeChange_Code ON type_change (Code, Amount);
CREATE TABLE type_child (Id int PRIMARY KEY, RefCode int, CONSTRAINT FK_TypeChild FOREIGN KEY (RefCode) REFERENCES type_change(RefCode));
CREATE TABLE auto_moved (Id int NOT NULL AUTO_INCREMENT, Code varchar(10), PRIMARY KEY (Id));
CREATE FUNCTION vat(a decimal(18,2)) RETURNS decimal(18,2) DETERMINISTIC RETURN a * 0.20;
CREATE VIEW z_orders AS SELECT o.Id, c.Name, o.Total, vat(o.Total) AS Vat FROM orders o JOIN customers c ON c.Id = o.CustomerId;
CREATE VIEW a_first AS SELECT * FROM z_orders WHERE Name <> 'x';
CREATE PROCEDURE big_orders(IN p decimal(18,2)) BEGIN DECLARE n int; SELECT COUNT(*) INTO n FROM a_first WHERE Total > p; SELECT n; END;
CREATE TRIGGER trg_orders BEFORE UPDATE ON orders FOR EACH ROW BEGIN SET NEW.Note = CONCAT(NEW.Note, ';'); SET NEW.Token = NULL; END;
CREATE TABLE a_cycle (Id int PRIMARY KEY, BId int NULL);
CREATE TABLE b_cycle (Id int PRIMARY KEY, AId int NULL, CONSTRAINT FK_B_A FOREIGN KEY (AId) REFERENCES a_cycle(Id));
ALTER TABLE a_cycle ADD CONSTRAINT FK_A_B FOREIGN KEY (BId) REFERENCES b_cycle(Id);
