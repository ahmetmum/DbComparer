using DbComparer.Core.Ef;
using DbComparer.Core.Schema;
using DbComparer.Core.Workspaces;

namespace DbComparer.Tests;

public class UnitTests
{
    [Fact]
    public void Ef_durumlari()
    {
        EfHistory H(params string[] ids) => new("t", ids.ToDictionary(x => x, _ => "9.0"));
        var rows = EfMigrations.Compare(["1_a", "2_b", "3_c", "4_d"], [H("1_a", "2_b", "3_c", "4_d"), H("1_a", "3_c", "0_x"), null]);
        Assert.Equal([EfRowState.MissingInCode, EfRowState.Synced, EfRowState.OutOfOrder, EfRowState.Synced, EfRowState.Pending], rows.Select(r => r.State));
        Assert.All(rows, r => Assert.Null(r.Applied[2]));
    }

    [Fact]
    public void Ef_proje_taramasi_derleme_ciktisini_atlar()
    {
        var dir = Directory.CreateTempSubdirectory("dbct").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "Migrations"));
            Directory.CreateDirectory(Path.Combine(dir, "obj"));
            File.WriteAllText(Path.Combine(dir, "Migrations", "A.Designer.cs"), "[DbContext(typeof(X))]\n[Migration(\"20260101000000_Init\")]");
            File.WriteAllText(Path.Combine(dir, "obj", "B.cs"), "[Migration(\"yanlis\")]");
            Assert.Equal(["20260101000000_Init"], EfMigrations.ScanProject(dir));
            File.WriteAllText(Path.Combine(dir, "C.cs"), "[DbContext(typeof(App.Y)), Migration(\"2_tek_parantez\")] class C;\n[Migration(\"3_ters\"), DbContext(typeof(X))] class D;");
            Assert.Equal(["20260101000000_Init", "2_tek_parantez", "3_ters"], EfMigrations.ScanProject(dir).Order(StringComparer.Ordinal));
            Assert.Equal(["2_tek_parantez"], EfMigrations.ScanProject(dir, "Y"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Workspace_dosyasinda_parola_yok_parola_sifreli()
    {
        var dir = Directory.CreateTempSubdirectory("dbct").FullName;
        try
        {
            var w = new Workspace { Name = "Şirket", Engine = DbEngine.SqlServer, Environments = [new() { Name = "Prod", IsProduction = true }] };
            var store = new PasswordStore(dir);
            store.Set(w.Environments[0].Id, "gizli-Parola1", persist: true);
            var file = Path.Combine(dir, "x.dbcmp");
            w.Save(file);
            Assert.All(Directory.GetFiles(dir), f => Assert.DoesNotContain("gizli-Parola1", File.ReadAllText(f)));
            Assert.True(Workspace.Load(file).Environments[0].IsProduction);
            if (OperatingSystem.IsWindows()) Assert.Equal("gizli-Parola1", new PasswordStore(dir).Get(w.Environments[0].Id));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Tum_metinlerin_ingilizcesi_var()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d!.FullName, "DbComparer.slnx"))) d = d.Parent;
        var en = Core.L.English();
        var used = new HashSet<string>();
        foreach (var f in Directory.EnumerateFiles(Path.Combine(d.FullName, "src"), "*.*", SearchOption.AllDirectories).Where(f => !f.Contains("\\obj\\") && !f.Contains("\\bin\\") && Path.GetExtension(f) is ".cs" or ".axaml"))
        {
            var text = File.ReadAllText(f);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, """\bL\.T\("((?:[^"\\]|\\.)*)"\)"""))
                used.Add(System.Text.RegularExpressions.Regex.Unescape(m.Groups[1].Value));
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, """\{v:T '((?:[^'\\]|\\.)*)'\}"""))
                used.Add(m.Groups[1].Value.Replace("\\'", "'").Replace("{}", ""));
        }
        Assert.True(used.Count > 200);
        Assert.DoesNotContain(used, k => !en.ContainsKey(k));
        Assert.All(en, x => Assert.False(string.IsNullOrWhiteSpace(x.Value)));
    }
}
