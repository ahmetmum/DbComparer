using DbComparer.Core.Ef;
using DbComparer.Core.Schema;

namespace DbComparer.Tests;

public class EfDeployTests
{
    [Fact]
    public void Script_migrationlara_bolunur_hicbir_sey_eksilmez()
    {
        const string sql = "A; INSERT h VALUES ('1_a', '9'); B; INSERT h VALUES ('2_b', '9'); C; INSERT h VALUES ('3_c', '9');";
        var r = EfDeploy.Split(sql, ["1_a", "2_b", "3_c"]);
        Assert.Equal(["1_a", "2_b", "3_c"], r.Select(x => x.migration));
        Assert.Contains("B;", r[1].sql);
        Assert.Equal(sql, string.Concat(r.Select(x => x.sql)));
        var odd = EfDeploy.Split("X; Y;", ["1_a", "2_b"]);
        Assert.Equal(("1_a … 2_b", "X; Y;"), Assert.Single(odd));
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Bekleyenler_uygulanir_down_geri_alir(DbEngine e)
    {
        if (e is DbEngine.MySql or DbEngine.Oracle) return; // örnek EF projesinde bu sağlayıcılar yok
        var pg = e == DbEngine.PostgreSql;
        using var sample = new EfSampleProject();
        var p = sample.Project(e);
        const string init = EfSampleProject.Init, price = EfSampleProject.Price, view = EfSampleProject.View;
        var scripts = await EfSampleProject.ScriptsAsync(e);
        var s1 = scripts[0];
        var insert = pg ? "INSERT INTO \"Products\" (\"Id\",\"Name\") VALUES (1,'kalem');" : "INSERT Products (Id,Name) VALUES (1,N'kalem');";
        async Task<string[]> Applied(TestDb db) => [.. ((await EfMigrations.ReadHistoryAsync(db.K))?.Applied.Keys ?? Enumerable.Empty<string>()).Order(StringComparer.Ordinal)];

        // Eski ortam: iki migration bekliyor, veri korunmalı
        await using var old = await TestDb.CreateAsync(e, s1);
        await old.RunAsync(insert);
        var before = await old.SchemaJsonAsync();
        var plan = await EfDeploy.PrepareAsync(p, old.K);
        Assert.Equal([price, view], plan.Pending);
        Assert.Empty(plan.Script.Warnings);
        await EfDeploy.EnsureUnchangedAsync(plan, old.K, default);
        await plan.Script.ExecuteAsync(old.K);
        Assert.Equal([init, price, view], await Applied(old));
        await using var expected = await TestDb.CreateAsync(e, s1);
        foreach (var s in scripts[1..]) await expected.RunAsync(s);
        Assert.DoesNotContain(SchemaComparer.Compare(await expected.SchemaAsync(), await old.SchemaAsync()).Diffs, d => d.Key.Kind is not (ObjectKind.Role or ObjectKind.Permission));
        Assert.Empty((await EfDeploy.PrepareAsync(p, old.K)).Pending);
        await Assert.ThrowsAsync<Core.Deploy.DeployException>(() => EfDeploy.EnsureUnchangedAsync(plan, old.K, default));
        // Down
        await plan.Undo!.ExecuteAsync(old.K);
        Assert.Equal([init], await Applied(old));
        Assert.Equal(before, await old.SchemaJsonAsync());
        Assert.Equal("1", await old.ScalarAsync(pg ? "SELECT count(*) FROM public.\"Products\"" : "SELECT COUNT(*) FROM Products"));
    }
}

/// <summary>Ayrı sınıf: diğer EF testleriyle aynı anda koşar.</summary>
public class EfDeployFailureTests
{
    [DbTheory, ClassData(typeof(Engines))]
    public async Task Cakisma_geri_alinir_atlanan_ve_bos_ortam_uygulanir(DbEngine e)
    {
        if (e is DbEngine.MySql or DbEngine.Oracle) return; // örnek EF projesinde bu sağlayıcılar yok
        var pg = e == DbEngine.PostgreSql;
        using var sample = new EfSampleProject();
        var p = sample.Project(e);
        const string init = EfSampleProject.Init, price = EfSampleProject.Price, view = EfSampleProject.View;
        var (s1, s3) = (await EfSampleProject.ScriptsAsync(e)) is [var a, _, var c] ? (a, c) : throw new InvalidOperationException();
        async Task<string[]> Applied(TestDb db) => [.. ((await EfMigrations.ReadHistoryAsync(db.K))?.Applied.Keys ?? Enumerable.Empty<string>()).Order(StringComparer.Ordinal)];

        // İkinci migration çakışırsa ilki de geri alınmalı
        await using var broken = await TestDb.CreateAsync(e, s1);
        await broken.RunAsync(pg ? "CREATE VIEW \"ProductNames\" AS SELECT 1 AS x" : "CREATE VIEW ProductNames AS SELECT 1 AS x");
        var before = await broken.SchemaJsonAsync();
        var ex = await Assert.ThrowsAsync<Core.Deploy.DeployException>(async () => await (await EfDeploy.PrepareAsync(p, broken.K)).Script.ExecuteAsync(broken.K));
        Assert.Contains(view, ex.Message);
        Assert.Equal([init], await Applied(broken));
        Assert.Equal(before, await broken.SchemaJsonAsync());

        // Atlanmış migration uyarıyla uygulanır; boş veritabanı baştan kurulur
        await using var skipped = await TestDb.CreateAsync(e, s1);
        await skipped.RunAsync(s3);
        var plan = await EfDeploy.PrepareAsync(p, skipped.K);
        Assert.Equal([price], plan.Pending);
        Assert.Contains(plan.Script.Warnings, w => w.Contains("atlanmış"));
        await plan.Script.ExecuteAsync(skipped.K);
        await using var empty = await TestDb.CreateAsync(e, "");
        await (await EfDeploy.PrepareAsync(p, empty.K)).Script.ExecuteAsync(empty.K);
        foreach (var db in new[] { skipped, empty }) Assert.Equal([init, price, view], await Applied(db));
    }
}
