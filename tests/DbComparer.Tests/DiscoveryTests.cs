using DbComparer.Core.Connections;
using DbComparer.Core.Schema;

namespace DbComparer.Tests;

public class DiscoveryTests
{
    [DbTheory, ClassData(typeof(Engines))]
    public async Task Ortam_bilgisi_okunur(DbEngine e)
    {
        await using var db = await TestDb.CreateAsync(e, "CREATE TABLE a (id int PRIMARY KEY); CREATE TABLE b (id int);");
        var i = await DbDiscovery.ReadAsync(db.K);
        Assert.Equal(2, i.Tables);
        Assert.True(i.Major >= (e == DbEngine.MySql ? 8 : 12));
        Assert.StartsWith(e switch { DbEngine.PostgreSql => "PostgreSQL ", DbEngine.SqlServer => "SQL Server 20", DbEngine.Oracle => "Oracle ", _ => "M" }, i.Product);
        Assert.True(i.SizeBytes >= (e == DbEngine.Oracle ? 0 : e == DbEngine.MySql ? 1 << 14 : 1 << 20));
        Assert.True(i.CanChangeSchema && i.CanCreateDatabase == (e != DbEngine.Oracle) && !i.ReadOnly && !i.HasEfHistory);
        Assert.Empty(i.Warnings);
        Assert.NotEmpty(i.Collation);
        await db.RunAsync($"CREATE TABLE {SqlDialect.For(e).Quote("__EFMigrationsHistory")} (id int)");
        Assert.True((await DbDiscovery.ReadAsync(db.K)).HasEfHistory);
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Yetkisiz_kullanici_taninir(DbEngine e)
    {
        if (e != DbEngine.PostgreSql) return; // LocalDB yalnızca Windows oturumuyla bağlanır
        await using var db = await TestDb.CreateAsync(e, "CREATE TABLE a (id int)");
        var role = "dbct_ro_" + Guid.NewGuid().ToString("N")[..8];
        await db.RunAsync($"CREATE ROLE {role} LOGIN; REVOKE CREATE ON SCHEMA public FROM PUBLIC;");
        try
        {
            var cs = new Npgsql.NpgsqlConnectionStringBuilder(TestDb.Server(e)) { Database = db.Name, Username = role }.ConnectionString;
            var i = await DbDiscovery.ReadAsync(new DbConnector(e, cs));
            Assert.Equal(role, i.User);
            Assert.False(i.CanChangeSchema);
            Assert.False(i.CanCreateDatabase);
            Assert.Equal(1, i.Tables);
        }
        finally { await db.RunAsync($"DROP ROLE {role}"); }
    }
}
