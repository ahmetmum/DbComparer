using DbComparer.Core.Connections;
using DbComparer.Core.Migrations;
using DbComparer.Core.Schema;
using static DbComparer.Core.Migrations.MigrationHistories;
using static DbComparer.Tests.FlywaySample;

namespace DbComparer.Tests;

public class MigrationHistoryTests
{
    static MigrationHistory Fly(params (string? v, string d, string type, string? sum, bool ok)[] r) => Flyway("t", r.Select(x => new FlywayRecord(x.v, x.d, x.type, "", x.sum, x.ok)));
    static MigrationHistory Liqui(params (string id, string type, string? sum)[] r) => Liquibase("t", r.Select(x => new LiquibaseRecord(x.id, "a", "db/x.xml", x.type, x.sum)));

    [Fact]
    public void Flyway_durumlari()
    {
        var rows = Compare([
            [Fly(("1", "ilk", "SQL", "11", true), ("1.1", "ara", "SQL", "12", true), ("2", "iki", "SQL", "13", true), ("10", "on", "SQL", "14", true), (null, "urun view", "SQL", "20", true), (null, "urun view", "SQL", "21", true))],
            [Fly((null, "<< Flyway Schema Creation >>", "SCHEMA", null, true), ("1.0", "ilk", "SQL", "11", true), ("2", "iki", "SQL", "99", true), ("10", "on", "SQL", "14", false), (null, "urun view", "SQL", "20", true))],
            []]);
        Assert.Equal(["V1 ilk", "V1.1 ara", "V2 iki", "V10 on", "R urun view"], rows.Select(r => r.Name)); // 10, 2'den sonra
        Assert.Equal([MigrationRowState.Synced, MigrationRowState.Skipped, MigrationRowState.Different, MigrationRowState.Failed, MigrationRowState.Different], rows.Select(r => r.State));
        Assert.All(rows, r => Assert.Null(r.Cells[2])); // geçmişi olmayan ortam "eksik" sayılmaz
    }

    [Fact]
    public void Flyway_geri_alma_silme_ve_baseline()
    {
        var a = Fly(("1", "a", "SQL", "1", true), ("2", "b", "SQL", "2", true), ("3", "c", "SQL", "3", true), ("3", "c", "UNDO_SQL", "9", true), ("4", "d", "SQL", "4", true), ("4", "d", "DELETE", null, true));
        Assert.Equal(["V1", "V2"], a.Entries.Select(x => x.Key));
        var rows = Compare([[a], [Fly(("2", "<< Flyway Baseline >>", "BASELINE", null, true))]]);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => { Assert.Equal(MigrationRowState.Synced, r.State); Assert.Equal(AppliedState.Baseline, r.Cells[1]!.State); });
        Assert.Empty(Compare([[Fly(("1", "<< Flyway Baseline >>", "BASELINE", null, true))], [Fly()]]));
        // Hata verip onarılan ve yeniden çalışan migration'ın son hali geçerli
        Assert.Equal(AppliedState.Applied, Assert.Single(Fly(("1", "a", "SQL", "1", false), ("1", "a", "SQL", "1", true)).Entries).State);
    }

    [Theory, InlineData("001", "1"), InlineData("1.0", "1"), InlineData("1_10", "1.10"), InlineData("0", "0"), InlineData("20260101120000", "20260101120000")]
    public void Flyway_surumu_normallesir(string v, string expected) => Assert.Equal(expected, NormalizeVersion(v));

    [Fact]
    public void Liquibase_durumlari()
    {
        var rows = Compare([
            [Liqui(("1", "EXECUTED", "9:aa"), ("2", "EXECUTED", "9:bb"), ("3", "RERAN", "9:cc"), ("4", "EXECUTED", "9:dd"))],
            [Liqui(("1", "EXECUTED", "8:zz"), ("x", "EXECUTED", "9:ee"), ("3", "MARK_RAN", "9:cc"), ("4", "EXECUTED", "9:DEGISTI"))]]);
        Assert.Equal(["1", "x", "2", "3", "4"], rows.Select(r => r.Name.Split(' ')[0]));
        // Farklı sağlama algoritması (8 / 9) fark sayılmaz
        Assert.Equal([MigrationRowState.Synced, MigrationRowState.Missing, MigrationRowState.Missing, MigrationRowState.Synced, MigrationRowState.Different], rows.Select(r => r.State));
        Assert.Equal(AppliedState.MarkedRan, rows[3].Cells[1]!.State);
        var other = Liquibase("t", [new("1", "a", "classpath:/db/x.xml", "EXECUTED", "9:aa")]);
        Assert.Equal(Liqui(("1", "EXECUTED", "9:aa")).Entries[0].Key, other.Entries[0].Key);
    }

    [Fact]
    public void Birden_cok_tablo_adiyla_eslesir()
    {
        MigrationHistory H(string table, string v) => Flyway(table, [new(v, "a", "SQL", "", "1", true)]);
        var rows = Compare([[H("siparis.f", "1"), H("stok.f", "1")], [H("SIPARIS.f", "1")]]);
        Assert.Equal(["siparis.f: V1 a", "stok.f: V1 a"], rows.Select(r => r.Name));
        Assert.Equal(AppliedState.Applied, rows[0].Cells[1]!.State);
        Assert.Null(rows[1].Cells[1]);
    }

    static string LiquibaseTable(DbEngine e) =>
        $"CREATE TABLE {TestDb.Prefix(e)}DATABASECHANGELOG (ID varchar(255) NOT NULL, AUTHOR varchar(255) NOT NULL, FILENAME varchar(255) NOT NULL, DATEEXECUTED {(e == DbEngine.SqlServer ? "datetime2" : "timestamp")} NOT NULL, ORDEREXECUTED int NOT NULL, EXECTYPE varchar(10) NOT NULL, MD5SUM varchar(35), DESCRIPTION varchar(255), COMMENTS varchar(255), TAG varchar(255), LIQUIBASE varchar(20), CONTEXTS varchar(255), LABELS varchar(255), DEPLOYMENT_ID varchar(10));";
    static string LiquibaseRow(DbEngine e, int order, string id, string type) =>
        $"INSERT INTO {TestDb.Prefix(e)}DATABASECHANGELOG (ID, AUTHOR, FILENAME, DATEEXECUTED, ORDEREXECUTED, EXECTYPE, MD5SUM) VALUES ('{id}', 'ayse', 'db/changelog.xml', CURRENT_TIMESTAMP, {order}, '{type}', '9:ab{id}');";

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Gecmis_veritabanindan_okunur(DbEngine e)
    {
        await using var db = await TestDb.CreateAsync(e, "CREATE TABLE a (id int PRIMARY KEY, version int, description varchar(10));" + FlywayTable(e) + LiquibaseTable(e)
            + $"CREATE TABLE {TestDb.Prefix(e)}DATABASECHANGELOGLOCK (ID int NOT NULL PRIMARY KEY);");
        await db.RunAsync(FlywayRow(e, 2, null, "urun view", -7) + FlywayRow(e, 1, "1", "ilk", 11) + FlywayRow(e, 3, "2", "iki", 12, ok: false)
            + LiquibaseRow(e, 2, "2", "MARK_RAN") + LiquibaseRow(e, 1, "1", "EXECUTED"));
        var h = await ReadAsync(db.K);
        var fly = h.Single(x => x.Tool == MigrationTool.Flyway).Entries;
        Assert.Equal(["V1", "Rurun view", "V2"], fly.Select(x => x.Key));
        Assert.Equal([AppliedState.Applied, AppliedState.Applied, AppliedState.Failed], fly.Select(x => x.State));
        Assert.Equal("-7", fly[1].Checksum);
        var liqui = h.Single(x => x.Tool == MigrationTool.Liquibase).Entries;
        Assert.Equal([AppliedState.Applied, AppliedState.MarkedRan], liqui.Select(x => x.State));
        Assert.Equal("1 · ayse · db/changelog.xml", liqui[0].Name);
        Assert.Equal([MigrationTool.Flyway, MigrationTool.Liquibase], (await DbDiscovery.ReadAsync(db.K)).MigrationTools);
        Assert.Equal(3, (await db.SchemaAsync()).Tables.Count(IsBookkeeping)); // veri ekranında listelenmezler
    }
}
