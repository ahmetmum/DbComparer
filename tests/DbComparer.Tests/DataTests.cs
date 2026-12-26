using DbComparer.Core.Data;
using DbComparer.Core.Deploy;
using DbComparer.Core.Schema;
using Xunit.Abstractions;

namespace DbComparer.Tests;

public class DataTests(ITestOutputHelper log)
{
    const string PgDdl = """
        CREATE TABLE parent (id serial PRIMARY KEY, name text NOT NULL UNIQUE);
        CREATE TABLE child (code text PRIMARY KEY, parent_id integer NOT NULL REFERENCES parent(id), n numeric, f double precision, ts timestamptz, d date, b bytea, j jsonb, arr text[], g uuid, ok boolean, iv interval, calc integer GENERATED ALWAYS AS (parent_id * 2) STORED);
        CREATE TABLE node (id integer PRIMARY KEY, up integer REFERENCES node(id));
        """;
    const string MsDdl = """
        CREATE TABLE parent (id int IDENTITY PRIMARY KEY, name nvarchar(100) NOT NULL UNIQUE);
        CREATE TABLE child (code nvarchar(50) COLLATE Turkish_CI_AS PRIMARY KEY, parent_id int NOT NULL REFERENCES parent(id), n decimal(38,10), f float, ts datetimeoffset, d date, b varbinary(max), x xml, m money, g uniqueidentifier, ok bit, dt datetime, big varchar(8000), calc AS (parent_id*2), rv rowversion);
        CREATE TABLE node (id int PRIMARY KEY, up int REFERENCES node(id));
        """;
    const string PgDev = """
        INSERT INTO parent VALUES (1,'bir'),(2,'iki'),(50,'elli');
        INSERT INTO child VALUES ('ı',1,1.50,0.1,'2026-03-29 03:30+03','2026-12-31','\x00ff','{"a": "it''s"}','{x,"y z",NULL}','6f9619ff-8b86-d011-b42d-00c04fc964ff',true,'1 day 02:00'),
          ('İ',2,12345678901234567890123456789.123,'NaN','infinity',NULL,NULL,NULL,NULL,NULL,false,NULL),('z''; DROP TABLE x; --',50,NULL,1e300,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL),('😀',1,1,1,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL),('ﬀ',1,1,1,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL),('A',1,1,1,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL),('a',1,1,1,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL);
        INSERT INTO node VALUES (9,NULL),(1,9),(5,1);
        """;
    const string PgTest = """
        INSERT INTO parent VALUES (1,'iki'),(2,'bir'),(3,'silinecek');
        INSERT INTO child VALUES ('ı',2,1.5,0.2,'2026-03-29 03:30+00','2026-01-01','\x01','{}','{}',NULL,NULL,NULL),('eski',3,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL),('a',1,1.0,1,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL);
        INSERT INTO node VALUES (7,NULL),(5,7);
        """;
    const string MsDev = """
        SET IDENTITY_INSERT parent ON; INSERT parent (id,name) VALUES (1,N'bir'),(2,N'iki'),(50,N'elli');
        INSERT child (code,parent_id,n,f,ts,d,b,x,m,g,ok,dt,big) VALUES (N'ı',1,1.5,0.1,'2026-03-29T03:30:00.1234567+03:00','20261231',0x00FF,N'<a b="it''s">ğ</a>',12.3456,'6f9619ff-8b86-d011-b42d-00c04fc964ff',1,'2026-02-03T04:05:06.997',REPLICATE('q',7999)+'1'),
          (N'İ',2,1234567890123456789012345678.0123456789,1.7976931348623157E+308,NULL,NULL,NULL,NULL,-0.0001,NULL,0,NULL,NULL),(N'z''; DROP TABLE x; --',50,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,'satir1'+CHAR(10)+'GO'+CHAR(10)+'satir3'),(N'😀',1,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL),(N'ﬀ',1,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL),(N'A',1,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL);
        INSERT node VALUES (9,NULL),(1,9),(5,1);
        """;
    const string MsTest = """
        SET IDENTITY_INSERT parent ON; INSERT parent (id,name) VALUES (1,N'iki'),(2,N'bir'),(3,N'silinecek');
        INSERT child (code,parent_id,n,f,ts,d,b,x,m,g,ok,dt,big) VALUES (N'ı',2,1.5,0.2,NULL,'20260101',0x01,NULL,1,NULL,NULL,'2026-03-02T04:05:06',REPLICATE('q',7999)+'2'),(N'eski',3,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL),(N'a',1,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL,NULL);
        INSERT node VALUES (7,NULL),(5,7);
        """;

    static async Task<List<TableDataDiff>> Compare(TestDb a, TestDb b, string? where = null)
    {
        var (sa, sb) = (await a.SchemaAsync(), await b.SchemaAsync());
        var r = new List<TableDataDiff>();
        foreach (var t in sa.Tables)
            r.Add(await DataComparer.CompareAsync(a.K, b.K, DataComparer.CreateSpec(t, sb.FindTable(t.Schema, t.Name)!, where: where, engine: sa.Engine)));
        return r;
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Veri_aktarilir_ve_geri_alinir(DbEngine e)
    {
        var pg = e == DbEngine.PostgreSql;
        await using var dev = await TestDb.CreateAsync(e, (pg ? PgDdl : MsDdl) + (pg ? PgDev : MsDev));
        await using var test = await TestDb.CreateAsync(e, (pg ? PgDdl : MsDdl) + (pg ? PgTest : MsTest));
        await using var original = await TestDb.CreateAsync(e, (pg ? PgDdl : MsDdl) + (pg ? PgTest : MsTest));

        var diffs = await Compare(dev, test);
        Assert.DoesNotContain(diffs.SelectMany(d => d.Rows), r => r.State == DiffState.OnlyInTarget && r.Selected);
        foreach (var r in diffs.SelectMany(d => d.Rows)) r.Selected = true;
        var schema = await test.SchemaAsync();
        var forward = DataScriptBuilder.Build(schema, diffs, true);
        var undo = DataScriptBuilder.Build(schema, diffs, true, reverse: true);
        log.WriteLine(forward.ToText());

        await forward.ExecuteAsync(test.K);
        Assert.All(await Compare(dev, test), d => Assert.Empty(d.Rows));
        // FK'lar eski haline dönmüş, güvenilir ve etkin olmalı
        Assert.Empty(SchemaComparer.Compare(schema, await test.SchemaAsync()).Diffs);
        if (pg) await test.RunAsync("INSERT INTO parent (name) VALUES ('yeni')"); // sayaç çakışmamalı
        else Assert.Equal("0", await test.ScalarAsync("SELECT COUNT(*) FROM sys.foreign_keys WHERE is_disabled=1 OR is_not_trusted=1"));
        if (pg) await test.RunAsync("DELETE FROM parent WHERE name='yeni'");

        await undo.ExecuteAsync(test.K);
        Assert.All(await Compare(original, test), d => Assert.Empty(d.Rows));
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Hedef_arada_degisirse_islem_geri_alinir(DbEngine e)
    {
        const string ddl = "CREATE TABLE t (id int PRIMARY KEY, v int);";
        await using var a = await TestDb.CreateAsync(e, ddl + "INSERT INTO t VALUES (1,1),(2,2),(3,3)");
        await using var b = await TestDb.CreateAsync(e, ddl + "INSERT INTO t VALUES (1,9),(2,9)");
        var script = DataScriptBuilder.Build(await b.SchemaAsync(), await Compare(a, b), true);
        await b.RunAsync("DELETE FROM t WHERE id=2");
        await Assert.ThrowsAsync<DeployException>(() => script.ExecuteAsync(b.K));
        Assert.Equal("9", await b.ScalarAsync($"SELECT v FROM {(e == DbEngine.PostgreSql ? "public" : "dbo")}.t WHERE id=1"));
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Yetim_fk_reddedilir_where_calisir(DbEngine e)
    {
        const string ddl = "CREATE TABLE p (id int PRIMARY KEY); CREATE TABLE c (id int PRIMARY KEY, p int REFERENCES p(id));";
        await using var a = await TestDb.CreateAsync(e, ddl + "INSERT INTO p VALUES (1),(2); INSERT INTO c VALUES (1,1),(2,2)");
        await using var b = await TestDb.CreateAsync(e, ddl);
        var all = await Compare(a, b);
        var onlyChild = all.Where(d => d.Spec.Target.Name == "c").ToList();
        await Assert.ThrowsAsync<DeployException>(() => DataScriptBuilder.Build(b.SchemaAsync().Result, onlyChild, true).ExecuteAsync(b.K));
        Assert.Equal("0", await b.ScalarAsync($"SELECT COUNT(*) FROM {(e == DbEngine.PostgreSql ? "public" : "dbo")}.c"));
        Assert.All(await Compare(a, b, "id = 1 -- yorum"), d => Assert.Single(d.Rows));
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Buyuk_tablo_hizli_karsilastirilir(DbEngine e)
    {
        const int n = 300_000;
        var fill = e == DbEngine.PostgreSql ? $"INSERT INTO t SELECT i, 'satır ' || i, i * 1.5 FROM generate_series(1,{n}) i;"
            : $"INSERT INTO t SELECT TOP {n} ROW_NUMBER() OVER (ORDER BY (SELECT 1)), 'x', 1.5 FROM sys.all_columns a CROSS JOIN sys.all_columns b; UPDATE t SET v=CONCAT(N'satır ',id);";
        const string ddl = "CREATE TABLE t (id int PRIMARY KEY, v varchar(100), n numeric(18,2));";
        await using var a = await TestDb.CreateAsync(e, ddl + fill);
        await using var b = await TestDb.CreateAsync(e, ddl + fill + "UPDATE t SET v='fark' WHERE id % 100 = 0; DELETE FROM t WHERE id > 299000;");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var d = (await Compare(a, b)).Single();
        log.WriteLine($"{e}: {n} satır {sw.ElapsedMilliseconds} ms");
        Assert.Equal(1000, d.Count(DiffState.OnlyInSource));
        Assert.Equal(2990, d.Count(DiffState.Different));
        sw.Restart();
        await DataScriptBuilder.Build(await b.SchemaAsync(), [d], true).ExecuteAsync(b.K);
        log.WriteLine($"{e}: aktarım {sw.ElapsedMilliseconds} ms");
        Assert.Empty((await Compare(a, b)).Single().Rows);
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Kaydedilen_dosya_psql_ve_sqlcmd_ile_calisir(DbEngine e)
    {
        var pg = e == DbEngine.PostgreSql;
        var ddl = "CREATE TABLE t (id int PRIMARY KEY, v " + (pg ? "text" : "nvarchar(200)") + ");";
        var n = pg ? "" : "N";
        var goLine = pg ? "'$(HOME) x\nGO\ny'" : "N'$(HOME) x'+NCHAR(10)+N'GO'+NCHAR(10)+N'y'"; // TestDb de GO'dan böler
        await using var a = await TestDb.CreateAsync(e, ddl + $"INSERT INTO t VALUES (1,{n}'ğüşıöçİ €'),(2,{goLine}),(3,{n}'b')");
        await using var b = await TestDb.CreateAsync(e, ddl + $"INSERT INTO t VALUES (1,{n}'eski')");
        await using var c = await TestDb.CreateAsync(e, ddl + $"INSERT INTO t VALUES (1,{n}'eski')");
        var diff = await Compare(a, b);
        var file = Path.Combine(Path.GetTempPath(), $"dbct-{Guid.NewGuid():N}.sql");
        try
        {
            DataScriptBuilder.Build(await b.SchemaAsync(), diff, true).Save(file, "test");
            Assert.Equal(0, Run(b, file));
            Assert.All(await Compare(a, b), d => Assert.Empty(d.Rows));
            // Ortadaki bir hata dosyadan çalıştırırken de her şeyi geri almalı
            var s = DataScriptBuilder.Build(await c.SchemaAsync(), diff, true);
            s.Statements.Insert(s.Statements.Count - 1, new("SELECT 1/0"));
            s.Save(file);
            Run(c, file);
            Assert.Equal("1", await c.ScalarAsync($"SELECT COUNT(*) FROM {(pg ? "public" : "dbo")}.t"));
        }
        finally { File.Delete(file); }

        int Run(TestDb db, string f)
        {
            var info = pg ? new System.Diagnostics.ProcessStartInfo("psql", ["-X", "-h", "127.0.0.1", "-p", new Npgsql.NpgsqlConnectionStringBuilder(TestDb.Server(DbEngine.PostgreSql)).Port.ToString(), "-U", "postgres", "-d", db.Name, "-f", f])
                : new("sqlcmd", ["-S", new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(TestDb.Server(e)).DataSource, "-E", "-d", db.Name, "-x", "-i", f]);
            info.RedirectStandardOutput = info.RedirectStandardError = true;
            using var p = System.Diagnostics.Process.Start(info)!;
            var err = p.StandardError.ReadToEndAsync();
            log.WriteLine(p.StandardOutput.ReadToEnd() + err.Result);
            p.WaitForExit();
            return p.ExitCode;
        }
    }
}
