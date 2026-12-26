using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

// EfDrift testlerinin kullandığı örnek proje. Bağlantı adresi bilerek geçersizdir: script üretmek bağlantı gerektirmez.
Console.WriteLine("Yalnızca dotnet ef için.");

public class PgContext : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder o) => o.UseNpgsql("Host=gecersiz.invalid;Database=x");
}

public class MsContext : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder o) => o.UseSqlServer("Server=gecersiz.invalid;Database=x");
}

public abstract class InitBase : Migration
{
    protected override void Up(MigrationBuilder b)
    {
        b.CreateTable("Products", t => new { Id = t.Column<int>(nullable: false), Name = t.Column<string>(maxLength: 100, nullable: false) }, constraints: t => t.PrimaryKey("PK_Products", x => x.Id));
        b.CreateIndex("IX_Products_Name", "Products", "Name");
    }
    protected override void Down(MigrationBuilder b) => b.DropTable("Products");
}
public abstract class PriceBase : Migration
{
    protected override void Up(MigrationBuilder b) => b.AddColumn<decimal>("Price", "Products", precision: 18, scale: 2, nullable: false, defaultValue: 0m);
    protected override void Down(MigrationBuilder b) => b.DropColumn("Price", "Products");
}
public abstract class ViewBase : Migration
{
    protected override void Up(MigrationBuilder b) => b.Sql(ActiveProvider.Contains("Npgsql")
        ? "CREATE VIEW \"ProductNames\" AS SELECT \"Name\" FROM \"Products\";" : "EXEC(N'CREATE VIEW ProductNames AS SELECT Name FROM Products');");
    protected override void Down(MigrationBuilder b) => b.Sql(ActiveProvider.Contains("Npgsql") ? "DROP VIEW \"ProductNames\";" : "DROP VIEW ProductNames;");
}

[DbContext(typeof(PgContext)), Migration("20260101000000_Init")] public class PgInit : InitBase;
[DbContext(typeof(PgContext)), Migration("20260201000000_Price")] public class PgPrice : PriceBase;
[DbContext(typeof(PgContext)), Migration("20260301000000_View")] public class PgView : ViewBase;
[DbContext(typeof(MsContext)), Migration("20260101000000_Init")] public class MsInit : InitBase;
[DbContext(typeof(MsContext)), Migration("20260201000000_Price")] public class MsPrice : PriceBase;
[DbContext(typeof(MsContext)), Migration("20260301000000_View")] public class MsView : ViewBase;
