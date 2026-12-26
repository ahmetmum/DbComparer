using DbComparer.Core.Deploy;
using DbComparer.Core.Schema;
using Xunit.Abstractions;

namespace DbComparer.Tests;

public class SchemaTests(ITestOutputHelper log)
{
    static string Sql(DbEngine e, string which) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sql", $"{e switch { DbEngine.PostgreSql => "pg", DbEngine.SqlServer => "ms", DbEngine.Oracle => "ora", _ => "my" }}_{which}.sql"));

    async Task Deploy(TestDb source, TestDb target, bool includeDrops)
    {
        var cmp = SchemaComparer.Compare(await source.SchemaAsync(), await target.SchemaAsync());
        foreach (var c in cmp.Diffs.SelectMany(d => d.Changes)) c.Selected = !c.IsManual && (includeDrops || !c.IsDestructive);
        var script = SchemaScriptBuilder.Build(cmp);
        log.WriteLine(script.ToText());
        await script.ExecuteAsync(target.K);
    }

    static async Task<List<string>> Remaining(TestDb source, TestDb target)
    {
        var cmp = SchemaComparer.Compare(await source.SchemaAsync(), await target.SchemaAsync());
        return [.. cmp.Diffs.SelectMany(d => d.Changes.Select(c => $"{d.Key.Kind} {d.Key}: {c.Type} {c.Description}{(c.Type == ChangeType.ReplaceObject ? $"\n<{d.SourceObject!.Definition}>\n<{d.TargetObject!.Definition}>" : "")}"))];
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Bos_hedef_tamamen_kurulur(DbEngine e)
    {
        await using var dev = await TestDb.CreateAsync(e, Sql(e, "dev"));
        await using var empty = await TestDb.CreateAsync(e, "");
        await Deploy(dev, empty, true);
        Assert.Empty(await Remaining(dev, empty));
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Eski_hedef_guncellenir_veri_korunur(DbEngine e)
    {
        await using var dev = await TestDb.CreateAsync(e, Sql(e, "dev"));
        await using var test = await TestDb.CreateAsync(e, Sql(e, "test"));
        await Deploy(dev, test, true);
        Assert.Empty(await Remaining(dev, test));
        Assert.Equal("1", await test.ScalarAsync(e == DbEngine.Oracle ? "SELECT COUNT(*) FROM type_change WHERE Code = 'abc' AND Amount = 5 AND Dbl = 10 AND Kind = '7'" : e == DbEngine.MySql ? "SELECT COUNT(*) FROM type_change WHERE Code = 'abc' AND Amount = 5 AND Dbl = 10" : e == DbEngine.PostgreSql ? "SELECT count(*) FROM public.type_change WHERE code = 42 AND amount = 3"
            : "SELECT COUNT(*) FROM dbo.TypeChange WHERE Code = N'abc' AND Amount = 5 AND Dbl = 10"));
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Ters_yonde_de_calisir(DbEngine e)
    {
        await using var dev = await TestDb.CreateAsync(e, Sql(e, "dev"));
        await using var test = await TestDb.CreateAsync(e, Sql(e, "test"));
        await Deploy(test, dev, true);
        // Enum'dan değer silmek otomatik yapılamaz; başka fark kalmamalı.
        Assert.All(await Remaining(test, dev), x => Assert.Contains("Manual", x));
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Varsayilan_secim_hicbir_sey_silmez(DbEngine e)
    {
        await using var dev = await TestDb.CreateAsync(e, Sql(e, "dev"));
        await using var test = await TestDb.CreateAsync(e, Sql(e, "test"));
        var cmp = SchemaComparer.Compare(await dev.SchemaAsync(), await test.SchemaAsync());
        Assert.DoesNotContain(cmp.Diffs.SelectMany(d => d.Changes), c => c.Selected && (c.IsDestructive || c.IsManual));
        await SchemaScriptBuilder.Build(cmp).ExecuteAsync(test.K);
        var left = SchemaComparer.Compare(await dev.SchemaAsync(), await test.SchemaAsync());
        Assert.All(left.Diffs, d => Assert.True(d.Key.Kind is ObjectKind.Role or ObjectKind.Permission || d.Changes.All(c => c.IsDestructive), $"{d.Key}: {string.Join(", ", d.Changes.Select(c => c.Description))}"));
        // Sökülüp kurulan view'daki yetki kaybolmamalı
        if (e == DbEngine.SqlServer) Assert.Contains((await test.SchemaAsync()).Objects, o => o.Definition == "GRANT SELECT ON OBJECT::[dbo].[VBound] TO [Reader]");
        else if (e == DbEngine.PostgreSql) Assert.Equal("1", await test.ScalarAsync("SELECT count(*) FROM pg_catalog.pg_views WHERE viewname='v_only_target'"));
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Hata_olursa_hicbir_degisiklik_kalmaz(DbEngine e)
    {
        var noRollback = e is DbEngine.MySql or DbEngine.Oracle;
        await using var a = await TestDb.CreateAsync(e, "CREATE TABLE t1 (id int PRIMARY KEY); CREATE TABLE t2 (id int PRIMARY KEY, x int NOT NULL)" + (noRollback ? "; CREATE TABLE t3 (id int PRIMARY KEY CHECK (id > 5))" : ""));
        await using var b = await TestDb.CreateAsync(e, "CREATE TABLE t2 (id int PRIMARY KEY); INSERT INTO t2 VALUES (1)" + (noRollback ? "; CREATE TABLE t3 (id int PRIMARY KEY); INSERT INTO t3 VALUES (1)" : ""));
        var error = await Assert.ThrowsAsync<DeployException>(() => Deploy(a, b, false));
        if (noRollback) Assert.Contains($"{SqlDialect.EngineName(e)} yapısal", error.Message); // geri alamaz ama bunu söyler
        else Assert.Single((await b.SchemaAsync()).Tables);
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Birincil_anahtar_varsayilan_secimle_degisir(DbEngine e)
    {
        await using var a = await TestDb.CreateAsync(e, "CREATE TABLE t (id int NOT NULL, b int NOT NULL, PRIMARY KEY (b))");
        await using var b = await TestDb.CreateAsync(e, "CREATE TABLE t (id int NOT NULL, b int NOT NULL, PRIMARY KEY (id))");
        await Deploy(a, b, false);
        Assert.Empty(await Remaining(a, b));
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Snapshot_json_gidis_donus(DbEngine e)
    {
        await using var dev = await TestDb.CreateAsync(e, Sql(e, "dev"));
        var s = await dev.SchemaAsync();
        Assert.Empty(SchemaComparer.Compare(s, DbSchema.FromJson(s.ToJson())).Diffs);
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Degisen_anahtara_dayanan_fk_icin_uyarilir(DbEngine e)
    {
        await using var a = await TestDb.CreateAsync(e, "CREATE TABLE p (id int NOT NULL, tenant int NOT NULL, CONSTRAINT pk_p PRIMARY KEY (tenant, id))");
        await using var b = await TestDb.CreateAsync(e, "CREATE TABLE p (id int NOT NULL, tenant int NOT NULL, CONSTRAINT pk_p PRIMARY KEY (id)); CREATE TABLE c (id int PRIMARY KEY, p int, CONSTRAINT fk_c FOREIGN KEY (p) REFERENCES p(id))");
        var cmp = SchemaComparer.Compare(await a.SchemaAsync(), await b.SchemaAsync());
        var script = SchemaScriptBuilder.Build(cmp);
        Assert.Contains(script.Warnings, w => w.Contains("fk_c", StringComparison.OrdinalIgnoreCase));
        await Assert.ThrowsAsync<DeployException>(() => script.ExecuteAsync(b.K));
        if (e is not (DbEngine.MySql or DbEngine.Oracle)) Assert.Contains((await b.SchemaAsync()).FindTable(TestDb.Prefix(e).TrimEnd('.'), "c")!.Constraints, k => k.Name == "fk_c");
        await Deploy(a, b, true);
        Assert.Empty(await Remaining(a, b));
    }
}
