using DbComparer.Core.Data;
using DbComparer.Core.Deploy;
using DbComparer.Core.Reports;
using DbComparer.Core.Schema;
using DbComparer.Core.Workspaces;

namespace DbComparer.Tests;

/// <summary>AppPaths ortam değişkeniyle belirlendiği için bu sınıftaki testler sırayla koşar.</summary>
public class FeatureTests
{
    static readonly DataMask Mask = new(new byte[32]);
    static ColumnDef Col(string name, string type, bool nullable = true) => new() { Name = name, Type = type, Nullable = nullable };

    [Fact]
    public void Maske_ayni_degere_ayni_sonucu_verir()
    {
        var c = Col("x", "character varying(100)");
        string? M(string? v, MaskKind k, string type = "character varying(100)") => Mask.Apply(v, k, Col("x", type));
        Assert.Equal(M("a@b.com", MaskKind.Email), M("a@b.com", MaskKind.Email));
        Assert.NotEqual(M("a@b.com", MaskKind.Email), M("b@b.com", MaskKind.Email));
        Assert.EndsWith("@example.com", M("a@b.com", MaskKind.Email));
        Assert.Equal(10, M("a@b.com", MaskKind.Email, "varchar(10)")!.Length);
        Assert.Matches(@"^\+\d\d \(\d{3}\) \d{3}-\d{4}$", M("+90 (532) 111-2233", MaskKind.Digits));
        Assert.NotEqual("+90 (532) 111-2233", M("+90 (532) 111-2233", MaskKind.Digits));
        Assert.Matches("^[A-Z][a-z]+ [A-Z][a-z]+$", M("Ayşe Yılmaz", MaskKind.Name));
        Assert.Matches("^[A-Z][a-z]+$", M("Ayşe", MaskKind.Name));
        Assert.Null(M(null, MaskKind.Email));
        Assert.Equal("", M("", MaskKind.Text));
        Assert.Null(M("1990-01-01", MaskKind.Null));
        Assert.Equal(30, M("a".PadRight(30), MaskKind.Text, "char(30)")!.Length);
        Assert.Equal(M("a".PadRight(30), MaskKind.Text)!.TrimEnd(), M("a", MaskKind.Text)); // char ile varchar aynı değeri verir
        Assert.NotEqual(new DataMask([1]).Apply("a", MaskKind.Text, c), Mask.Apply("a", MaskKind.Text, c));
    }

    [Fact]
    public void Maske_yazimi_ve_onerisi()
    {
        var m = DataMask.Parse(" E-posta : EMAIL, ad:name ");
        Assert.Equal("E-posta: email, ad: name", DataMask.Format(m));
        foreach (var bad in new[] { "ad", "ad:", "ad: 3", "ad: xyz", ":name" }) Assert.Throws<FormatException>(() => DataMask.Parse(bad));
        var t = new TableDef { Name = "customers", Columns = [Col("id", "integer"), Col("name", "text"), Col("Eposta", "text"), Col("phone_number", "text"), Col("birth_date", "date"), Col("address1", "text"), Col("status", "text"), Col("tckn", "bigint", false)] };
        Assert.Equal("name: name, Eposta: email, phone_number: digits, birth_date: null, address1: text", DataMask.Format(DataMask.Suggest(t)));
        t.Name = "products";
        Assert.DoesNotContain("name", DataMask.Suggest(t).Keys); // ürün adı kişisel veri değildir
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Maskeli_aktarim_gercek_degeri_tasimaz(DbEngine e)
    {
        const string table = "CREATE TABLE customers (id int NOT NULL PRIMARY KEY, name varchar(50), email varchar(80), code char(20), birth date, note varchar(50), CONSTRAINT uq_mail UNIQUE (email));";
        await using var prod = await TestDb.CreateAsync(e, table + "INSERT INTO customers VALUES (1,'Ayse Yilmaz','ayse@firma.com','X1','1990-01-02','vip'),(2,'Ali Kaya','ali@firma.com','X2',NULL,NULL),(3,NULL,NULL2,'','1980-01-01','a');".Replace("NULL2", "'c@firma.com'"));
        await using var dev = await TestDb.CreateAsync(e, table + "INSERT INTO customers VALUES (2,'eski','eski@x.com','eski',NULL,NULL);");
        var schema = await dev.SchemaAsync();
        var t = schema.Tables.Single();
        DataTableSpec Spec(string masks, bool toProd = false) => DataComparer.CreateSpec(t, t, null, null, null, e, DataMask.Parse(TestDb.Id(e, masks)), toProd);
        const string all = "name: name, email: email, code: text, birth: null";
        var diff = await DataComparer.CompareAsync(prod.K, dev.K, Spec(all), mask: Mask);
        var script = DataScriptBuilder.Build(schema, [diff], false);
        foreach (var secret in new[] { "Yilmaz", "firma.com", "X1", "1990" }) Assert.DoesNotContain(secret, script.ToText());
        await script.ExecuteAsync(dev.K);
        var again = await DataComparer.CompareAsync(prod.K, dev.K, Spec(all), mask: Mask);
        Assert.Empty(again.Rows);
        Assert.Equal(3, again.SameCount);
        Assert.Throws<InvalidOperationException>(() => Spec("id: text"));
        Assert.Throws<InvalidOperationException>(() => Spec("birth: digits"));
        Assert.Throws<InvalidOperationException>(() => Spec("yok: text"));
        var back = Spec(all, toProd: true);
        Assert.Equal(["id", "note"], back.Columns.Select(c => c.Name.ToLowerInvariant())); // sahte değer prod'a gitmez
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Zamanlanmis_kontrol_yalnizca_degisince_haber_verir(DbEngine e)
    {
        var home = Directory.CreateTempSubdirectory("dbct-check").FullName;
        var old = Environment.GetEnvironmentVariable("DBCOMPARER_HOME");
        Environment.SetEnvironmentVariable("DBCOMPARER_HOME", home);
        try
        {
            await using var a = await TestDb.CreateAsync(e, "CREATE TABLE t (id int NOT NULL PRIMARY KEY, v varchar(20))");
            await using var b = await TestDb.CreateAsync(e, "CREATE TABLE t (id int NOT NULL PRIMARY KEY)");
            var (sa, sb) = (new SchemaSnapshot { Name = "Dev", Schema = await a.SchemaAsync() }, new SchemaSnapshot { Name = "<Prod>", Schema = await b.SchemaAsync() });
            sa.Save(Path.Combine(home, "a.dbsnap"));
            sb.Save(Path.Combine(home, "b.dbsnap"));
            Assert.Empty(SchemaComparer.Compare(sa.Schema, SchemaSnapshot.Load(Path.Combine(home, "a.dbsnap"), e).Schema).Diffs);
            var other = Enum.GetValues<DbEngine>().First(x => x != e);
            Assert.Throws<InvalidDataException>(() => SchemaSnapshot.Load(Path.Combine(home, "a.dbsnap"), other));
            var w = new Workspace { Name = "Sipariş", Engine = e, Environments = [new() { Name = "Dev", SnapshotFile = "a.dbsnap" }, new() { Name = "<Prod>", SnapshotFile = "b.dbsnap" }] };
            var file = Path.Combine(home, "w.dbcmp");
            w.Save(file);
            Task<CheckResult> Run() => ScheduledCheck.RunAsync(file, w.Environments[0].Id, new PasswordStore(home));
            var r = await Run();
            Assert.True(r is { Changed: true, Different: 1, Errors.Count: 0 });
            var html = await File.ReadAllTextAsync(r.Report);
            Assert.Contains("&lt;Prod&gt;", html);
            Assert.DoesNotContain("<Prod>", html);
            Assert.False((await Run()).Changed);
            sa.Save(Path.Combine(home, "b.dbsnap"));
            Assert.True(await Run() is { Changed: true, Different: 0 });
            Assert.False((await Run()).Changed);
            w.Environments.Add(new() { Name = "Test", Host = "yok" }); // parolası kayıtlı değil
            w.Save(file);
            r = await Run();
            Assert.True(r.Changed);
            Assert.Contains("Test", Assert.Single(r.Errors));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DBCOMPARER_HOME", old);
            Directory.Delete(home, true);
        }
    }

    [Fact]
    public void Oracle_betigi_ifadelere_bolunur()
    {
        var b = OracleScript.Split("""
            -- yorum; burada
            CREATE TABLE a (x varchar2(9) DEFAULT ';/' /* ; */);
            INSERT INTO a VALUES ('it''s; ok');
            CREATE OR REPLACE EDITIONABLE PROCEDURE p IS
            BEGIN
              NULL;
            END;
            /
            BEGIN p; END;
            /
            -- son
            """);
        Assert.Equal(4, b.Count);
        Assert.EndsWith("/* ; */)", b[0]);
        Assert.Equal("INSERT INTO a VALUES ('it''s; ok')", b[1]);
        Assert.EndsWith("END;", b[2]);
        Assert.Equal("BEGIN p; END;", b[3]);
    }

    [Fact]
    public void MySql_ef_script_delimiter_bloklari_ayrilir()
    {
        var b = Core.Ef.EfDrift.Batches(DbEngine.MySql, "CREATE TABLE a (id int);\nDELIMITER //\nCREATE PROCEDURE p() BEGIN\nSELECT 1; END//\nDELIMITER ;\nCALL p();\n").ToList();
        Assert.Equal(["CREATE TABLE a (id int);", "CREATE PROCEDURE p() BEGIN\nSELECT 1; END", "CALL p();"], b);
    }

    [Fact]
    public void Gorev_xml_gecerli()
    {
        var id = Guid.NewGuid();
        var x = System.Xml.Linq.XDocument.Parse(CheckTask.Xml(new(new(9, 30), 4), @"C:\A & B\DbComparer.exe", @"D:\iş\a.dbcmp", id, @"PC\kişi"));
        var ns = x.Root!.Name.Namespace;
        Assert.Equal($"--scheduled-check \"D:\\iş\\a.dbcmp\" {id}", x.Descendants(ns + "Arguments").Single().Value);
        Assert.Equal("PT4H", x.Descendants(ns + "Interval").Single().Value);
        Assert.EndsWith("T09:30:00", x.Descendants(ns + "StartBoundary").Single().Value);
    }

    /// <summary>Kullanıcının bilgisayarında görev açmamak için yalnızca CI'da koşar.</summary>
    [Fact]
    public async Task Gorev_zamanlayiciya_eklenir_ve_silinir()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == null) return;
        var id = Guid.NewGuid();
        Assert.False(await CheckTask.ExistsAsync(id));
        await CheckTask.CreateAsync(id, new(new(9, 0), null), "a.dbcmp", Guid.NewGuid());
        await CheckTask.CreateAsync(id, new(new(9, 0), 1), "a.dbcmp", Guid.NewGuid());
        Assert.True(await CheckTask.ExistsAsync(id));
        await CheckTask.DeleteAsync(id);
        Assert.False(await CheckTask.ExistsAsync(id));
    }
}
