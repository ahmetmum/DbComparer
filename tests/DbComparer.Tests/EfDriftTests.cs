using DbComparer.Core.Connections;
using DbComparer.Core.Ef;
using DbComparer.Core.Schema;

namespace DbComparer.Tests;

public class EfDriftTests
{
    [Fact]
    public void Atlanmis_migration_araliklara_girmez() =>
        Assert.Equal([("0", "b"), ("c", "d"), ("e", "f")], EfDrift.Ranges(["a", "b", "c", "d", "e", "f"], ["a", "b", "d", "f"]));

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Yalnizca_elle_yapilan_degisiklikler_bulunur(DbEngine e)
    {
        if (e is DbEngine.MySql or DbEngine.Oracle) return; // örnek EF projesinde bu sağlayıcılar yok
        var pg = e == DbEngine.PostgreSql;
        using var sample = new EfSampleProject();
        var p = sample.Project(e);
        var scripts = await EfSampleProject.ScriptsAsync(e);
        var (s1, s2, s3) = (scripts[0], scripts[1], scripts[2]);

        await using var clean = await TestDb.CreateAsync(e, s1);
        foreach (var s in new[] { s2, s3 }) await clean.RunAsync(s);
        await using var pending = await TestDb.CreateAsync(e, s1);
        await using var skipped = await TestDb.CreateAsync(e, s1);
        await skipped.RunAsync(s3);
        await using var manual = await TestDb.CreateAsync(e, s1);
        foreach (var s in new[] { s2, s3 }) await manual.RunAsync(s);
        await manual.RunAsync(pg ? """CREATE INDEX elle_ix ON "Products" ("Price"); DROP VIEW "ProductNames"; CREATE TABLE elle_tablo (id int); ALTER TABLE "Products" ALTER COLUMN "Name" TYPE varchar(150);"""
            : "CREATE INDEX elle_ix ON Products (Price); DROP VIEW ProductNames; CREATE TABLE elle_tablo (id int); DROP INDEX IX_Products_Name ON Products; ALTER TABLE Products ALTER COLUMN Name nvarchar(150) NOT NULL; CREATE INDEX IX_Products_Name ON Products (Name);");
        await using var noEf = await TestDb.CreateAsync(e, "CREATE TABLE x (id int)");
        var before = await manual.SchemaJsonAsync();

        var r = await EfDrift.CheckAsync(p, clean.K, [("temiz", clean.K), ("bekleyen", pending.K), ("atlanmis", skipped.K), ("elle", manual.K), ("ef yok", noEf.K)]);
        foreach (var x in r.Take(3)) { Assert.Null(x.Error); Assert.Empty(x.Notes); Assert.Empty(x.Diffs); }
        Assert.Null(r[3].Error);
        var products = Assert.Single(r[3].Diffs, d => d.Key.Name == "Products");
        Assert.Equal([ChangeType.AlterColumn, ChangeType.DropIndex], products.Changes.Select(c => c.Type).Order());
        Assert.Equal(DiffState.OnlyInSource, Assert.Single(r[3].Diffs, d => d.Key.Name == "ProductNames").State);
        Assert.Equal(DiffState.OnlyInTarget, Assert.Single(r[3].Diffs, d => d.Key.Name == "elle_tablo").State);
        Assert.Equal(3, r[3].Diffs.Count);
        Assert.NotNull(r[4].Error);

        Assert.Equal(before, await manual.SchemaJsonAsync());
        await AssertNoShadow(clean);

        // Hatalı DbContext anlaşılır biçimde bildirilmeli
        var ex = await Assert.ThrowsAsync<EfToolException>(() => EfDrift.CheckAsync(p with { Context = null }, clean.K, [("temiz", clean.K)]));
        Assert.Contains("DbContext", ex.Message);
    }

    static async Task AssertNoShadow(TestDb db) => Assert.Equal("0", await db.ScalarAsync(db.K.Engine == DbEngine.PostgreSql
        ? $"SELECT count(*) FROM pg_database WHERE datname LIKE '{EfDrift.ShadowPrefix}%'" : $"SELECT COUNT(*) FROM sys.databases WHERE name LIKE '{EfDrift.ShadowPrefix}%'"));
}
