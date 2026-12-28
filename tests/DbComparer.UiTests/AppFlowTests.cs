using DbComparer.Core.Ai;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DbComparer.App.ViewModels;
using DbComparer.App.Views;
using DbComparer.Core.Deploy;
using DbComparer.Core.Schema;
using DbComparer.Core.Workspaces;
using DbComparer.Tests;
using static DbComparer.Tests.FlywaySample;

namespace DbComparer.UiTests;

public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App.App>().UseSkia().WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Diyalogları yanıtlar; prod onayının istendiğini kaydeder.</summary>
sealed class FakeDialogs : IDialogs
{
    public List<string> Messages { get; } = [];
    public int ProductionAsked;
    public Action<string, DeployScript, string, bool>? OnPreview;
    public Task Message(string title, string text) { Messages.Add($"{title}: {text}"); return Task.CompletedTask; }
    public AiText? Summary, Explain;
    public Func<Func<AiSettings, string?, Task<List<string>>>, Task<SettingsAnswer?>>? OnSettings;
    public Task Error(string text, AiText? explain) { Explain = explain; return Message("Hata", text); }
    public Task<SettingsAnswer?> Settings(AppSettings app, AiSettings ai, bool hasKey, Func<AiSettings, string?, Task<List<string>>> test) => OnSettings?.Invoke(test) ?? Task.FromResult<SettingsAnswer?>(null);
    public Task<bool> Confirm(string title, string text, string ok) => Task.FromResult(true);
    public Task<bool> ConfirmProduction(string environment, string text) { ProductionAsked++; return Task.FromResult(false); }
    public Task<PasswordAnswer?> AskPassword(EnvironmentConfig env) => Task.FromResult<PasswordAnswer?>(new("x", false));
    public Task<EnvironmentAnswer?> EditEnvironment(EnvironmentConfig env, DbEngine engine, bool isNew, Func<EnvironmentConfig, string?, Task<TestResult>> test) => Task.FromResult<EnvironmentAnswer?>(null);
    public string? NewName;
    public Task<(string name, DbEngine engine)?> NewWorkspace() => Task.FromResult<(string, DbEngine)?>(NewName is { } n ? (n, DbEngine.PostgreSql) : null);
    public Task<bool> PreviewScript(string title, DeployScript script, string target, bool isProduction, bool canApply = true, AiText? summary = null) { Summary = summary; OnPreview?.Invoke(title, script, target, isProduction); return Task.FromResult(true); }
    public Task<string?> PickOpen(string title, string extension = Workspace.Extension, string? folder = null) => Task.FromResult<string?>(null);
    public Task<string?> PickSave(string title, string suggested, string extension, string? folder = null) => Task.FromResult(SaveTo?.Invoke(extension));
    public Task<string?> PickFolder(string title) => Task.FromResult<string?>(null);
    public Func<string, string>? SaveTo;
    public List<string> Opened { get; } = [];
    public Task<ScheduleAnswer?> Schedule(string reference, bool exists, IReadOnlyList<string> missing) => Task.FromResult<ScheduleAnswer?>(null);
    public Task OpenFile(string path) { Opened.Add(path); return Task.CompletedTask; }
}

public class AppFlowTests
{
    static EnvironmentConfig Env(string name, TestDb db, bool prod = false) => db.K.Engine == DbEngine.Oracle
        ? new() { Name = name, Host = "127.0.0.1", User = db.Name, Database = TestDb.Server(DbEngine.Oracle)!.Split('/')[^1].TrimEnd(';'), IsProduction = prod }
        : db.K.Engine == DbEngine.MySql
        ? new() { Name = name, Host = "127.0.0.1", Port = (int)new MySqlConnector.MySqlConnectionStringBuilder(TestDb.Server(DbEngine.MySql)!).Port, User = "root", Database = db.Name, IsProduction = prod, TrustServerCertificate = true }
        : db.K.Engine == DbEngine.PostgreSql
        ? new() { Name = name, Host = "127.0.0.1", Port = new Npgsql.NpgsqlConnectionStringBuilder(TestDb.Server(DbEngine.PostgreSql)).Port, User = "postgres", Database = db.Name, IsProduction = prod }
        : new() { Name = name, Host = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(TestDb.Server(DbEngine.SqlServer)).DataSource, UseWindowsAuth = true, Database = db.Name, IsProduction = prod };

    static string Tag(DbEngine e) => e switch { DbEngine.PostgreSql => "pg", DbEngine.SqlServer => "ms", DbEngine.Oracle => "ora", _ => "my" };

    static void Shot(TopLevel w, string name)
    {
        if (Environment.GetEnvironmentVariable("DBCOMPARER_SHOTS") is not { } dir) return;
        for (var i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
        Directory.CreateDirectory(dir);
        #pragma warning disable CS0618
        w.CaptureRenderedFrame()?.Save(Path.Combine(dir, name + ".png"));
#pragma warning restore CS0618
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Bastan_sona(DbEngine e)
    {
        var home = Directory.CreateTempSubdirectory("dbct-ui").FullName;
        Environment.SetEnvironmentVariable("DBCOMPARER_HOME", home);
        var pg = e == DbEngine.PostgreSql;
        string Sql(string w) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sql", $"{Tag(e)}_{w}.sql"));
        string Ef(params string[] ids) => e == DbEngine.Oracle
            ? "CREATE TABLE \"__EFMigrationsHistory\" (\"MigrationId\" varchar(150) PRIMARY KEY, \"ProductVersion\" varchar(32) NOT NULL);" + string.Concat(ids.Select(i => $"INSERT INTO \"__EFMigrationsHistory\" VALUES ('{i}','10.0.1');")) : e == DbEngine.MySql
            ? "CREATE TABLE `__EFMigrationsHistory` (`MigrationId` varchar(150) PRIMARY KEY, `ProductVersion` varchar(32) NOT NULL);" + string.Concat(ids.Select(i => $"INSERT INTO `__EFMigrationsHistory` VALUES ('{i}','10.0.1');")) : pg
            ? "CREATE TABLE public.\"__EFMigrationsHistory\" (\"MigrationId\" varchar(150) PRIMARY KEY, \"ProductVersion\" varchar(32) NOT NULL);" + string.Concat(ids.Select(i => $"INSERT INTO public.\"__EFMigrationsHistory\" VALUES ('{i}','10.0.1');"))
            : "\nGO\nCREATE TABLE dbo.__EFMigrationsHistory (MigrationId nvarchar(150) NOT NULL CONSTRAINT PK_EF PRIMARY KEY, ProductVersion nvarchar(32) NOT NULL);" + string.Concat(ids.Select(i => $"INSERT dbo.__EFMigrationsHistory VALUES ('{i}','10.0.1');"));
        const string settings = "CREATE TABLE settings (code varchar(50) NOT NULL PRIMARY KEY, val varchar(100), sort_order int);";
        const string devRows = "INSERT INTO settings VALUES ('kdv','20',1),('para_birimi','TRY',2),('dil','tr-TR',3),('tema','koyu',4);";
        const string testRows = "INSERT INTO settings VALUES ('kdv','18',1),('dil','tr-TR',3),('eski_ayar','1',9);";
        string go = e != DbEngine.SqlServer ? "" : "\nGO\n";
        await using var dev = await TestDb.CreateAsync(e, Sql("dev") + go + settings + devRows + Ef("20260101_Init", "20260215_Siparis", "20260301_Kdv"));
        await using var test = await TestDb.CreateAsync(e, Sql("test") + go + settings + testRows + Ef("20260101_Init", "20260301_Kdv"));
        await using var prod = await TestDb.CreateAsync(e, Sql("test") + go + settings + testRows + Ef("20260101_Init"));
        var file = Path.Combine(home, "Siparis.dbcmp");
        Directory.CreateDirectory(Path.Combine(home, "Migrations"));
        foreach (var id in new[] { "20260101_Init", "20260215_Siparis", "20260301_Kdv", "20260401_Yeni" })
            File.WriteAllText(Path.Combine(home, "Migrations", id + ".Designer.cs"), $"[Migration(\"{id}\")]");
        new Workspace { Name = "Sipariş uygulaması", Engine = e, EfProjectPath = ".", Environments = [Env("Dev", dev), Env("Test", test), Env("Prod", prod, true)] }.Save(file);

        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(async () =>
        {
            var tag = Tag(e);
            var d = new FakeDialogs();
            var vm = new MainViewModel(d);
            var w = new MainWindow { DataContext = vm };
            w.Show();
            Shot(w, $"{tag}-0-giris");
            await vm.Load(file);

            Shot(w, $"{tag}-0b-bos");
            await vm.Overview.Compare();
            Assert.Empty(d.Messages);
            Assert.Equal(["Test", "Prod"], vm.Overview.Columns);
            Assert.NotEmpty(vm.Overview.Rows);
            Assert.All(vm.Environments, x => Assert.Contains(e switch { DbEngine.PostgreSql => "PostgreSQL ", DbEngine.SqlServer => "SQL Server 20", DbEngine.Oracle => "Oracle ", _ => "M" }, x.InfoLine));
            Assert.Equal("", vm.Overview.VersionNote);
            Shot(w, $"{tag}-1-ozet");

            vm.SelectedTab = 3;
            await vm.Ef.Check();
            Assert.Equal(["Kod", "Dev", "Test", "Prod", "Durum"], vm.Ef.Columns);
            Assert.Contains(vm.Ef.Rows, r => r.Name == "20260215_Siparis" && r.Cells[^1].IsBad);
            Shot(w, $"{tag}-2-ef");

            vm.SelectedTab = 1;
            await vm.Schema.Compare();
            Assert.Empty(d.Messages);
            vm.Schema.Selected = vm.Schema.Items.First(i => i.Name.EndsWith(e == DbEngine.SqlServer ? "TypeChange" : TestDb.Id(e, "type_change")));
            Shot(w, $"{tag}-3-sema");
            d.OnPreview = (title, script, target, isProd) =>
            {
                Assert.Contains(script.Warnings, x => x.Contains("EF Core"));
                var p = new WindowDialogs(w).CreatePreview(title, script, target, isProd);
                p.Show();
                Shot(p, $"{tag}-4-onizleme");
                p.Close();
            };
            await vm.Schema.PreviewCommand.ExecuteAsync(null);
            Assert.Empty(d.Messages);
            Assert.DoesNotContain(vm.Schema.Items, i => i.Diff.Changes.Any(c => c is { IsDestructive: false, IsManual: false }) && i.Diff.Key.Kind is not (ObjectKind.Role or ObjectKind.Permission));
            Assert.Contains(Directory.GetFiles(AppPaths.Backups), f => f.EndsWith("sema-geri-al.sql"));
            d.OnPreview = null;

            vm.SelectedTab = 2;
            await vm.Data.LoadTables();
            Assert.DoesNotContain(vm.Data.Tables, t => t.Name.Contains("EFMigrations"));
            vm.Data.Tables.Single(t => t.Target.Name == TestDb.Id(e, "settings")).Selected = true;
            await vm.Data.Compare();
            Assert.Equal(3, vm.Data.SelectedCount); // 2 yeni + 1 güncelleme; silme seçili değil
            Shot(w, $"{tag}-5-veri");
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            Shot(w, $"{tag}-6-koyu");
            vm.SelectedTab = 0;
            Shot(w, $"{tag}-7-koyu-ozet");
            vm.SelectedTab = 2;
            await vm.Data.PreviewCommand.ExecuteAsync(null);
            Assert.Empty(d.Messages);
            var s = TestDb.Prefix(e);
            Assert.Equal("5", await test.ScalarAsync($"SELECT COUNT(*) FROM {s}settings"));
            Assert.Equal("20", await test.ScalarAsync($"SELECT val FROM {s}settings WHERE code='kdv'"));

            // Rapor ve anlık görüntü
            d.SaveTo = ext => Path.Combine(home, "cikti" + ext);
            await vm.Data.ReportCommand.ExecuteAsync(null);
            Assert.EndsWith("cikti.html", Assert.Single(d.Opened));
            await vm.Overview.Compare();
            await vm.Overview.ReportCommand.ExecuteAsync(null);
            Assert.Contains("type", File.ReadAllText(Path.Combine(home, "cikti.html")), StringComparison.OrdinalIgnoreCase);
            if (Environment.GetEnvironmentVariable("DBCOMPARER_SHOTS") is { } shots) File.Copy(Path.Combine(home, "cikti.html"), Path.Combine(shots, $"{tag}-rapor.html"), true);
            await vm.TakeSnapshotCommand.ExecuteAsync(vm.Environments[0]);
            Assert.Empty(d.Messages);
            var snap = vm.Environments.Single(x => x.IsSnapshot);
            Assert.Equal("cikti.dbsnap", snap.Config.SnapshotFile);
            vm.Target = snap;
            await vm.Schema.Compare();
            Assert.Empty(vm.Schema.Items);
            vm.Source = vm.Environments[1];
            await vm.Schema.Compare();
            Assert.NotEmpty(vm.Schema.Items);
            var previewed = 0;
            d.OnPreview = (_, _, _, _) => previewed++;
            var saved = File.ReadAllText(Path.Combine(home, "cikti.dbsnap"));
            foreach (var x in vm.Schema.Items) x.SelectAll(true);
            await vm.Schema.PreviewCommand.ExecuteAsync(null);
            Assert.Equal(1, previewed);
            Assert.Equal(saved, File.ReadAllText(Path.Combine(home, "cikti.dbsnap"))); // anlık görüntüye yazılmaz
            await vm.Data.LoadTables();
            Assert.Contains("Anlık görüntü", Assert.Single(d.Messages));
            d.Messages.Clear();
            vm.SelectedTab = 0;
            await vm.Overview.Compare();
            Shot(w, $"{tag}-11-anlik");
            vm.SelectedTab = 2;
            await vm.RemoveEnvironmentCommand.ExecuteAsync(snap);
            vm.Source = vm.Environments[0];
            d.OnPreview = null;

            // Yön değiştir: Prod hedefte ad yazılmadan yazılmamalı
            vm.Target = vm.Environments[2];
            await vm.Data.LoadTables();
            Assert.True(vm.Data.Tables.Single(t => t.Target.Name == TestDb.Id(e, "settings")).Selected); // seçim workspace'ten geldi
            await vm.Data.Compare();
            await vm.Data.PreviewCommand.ExecuteAsync(null);
            Assert.Equal(1, d.ProductionAsked);
            Assert.Equal("18", await prod.ScalarAsync($"SELECT val FROM {s}settings WHERE code='kdv'"));
            vm.SwapCommand.Execute(null);
            Assert.Equal(("Prod", "Dev"), (vm.Source!.Name, vm.Target!.Name));
            Assert.False(vm.Data.IsLoaded); // yön değişince eski sonuç kalmaz
            w.Close();
            return true;
        }, CancellationToken.None);
        // Buraya oturumun kendi iş parçacığında dönülebilir; Dispose orada çağrılırsa kendini sonsuza dek bekler.
        await Task.Run(session.Dispose).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.DoesNotContain("password", File.ReadAllText(file), StringComparison.OrdinalIgnoreCase);
        Directory.Delete(home, true);
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Elle_degisiklik_denetimi(DbEngine e)
    {
        if (e is DbEngine.MySql or DbEngine.Oracle) return; // örnek EF projesinde bu sağlayıcılar yok
        var home = Directory.CreateTempSubdirectory("dbct-ui").FullName;
        Environment.SetEnvironmentVariable("DBCOMPARER_HOME", home);
        var pg = e == DbEngine.PostgreSql;
        using var sample = new EfSampleProject();
        var scripts = await EfSampleProject.ScriptsAsync(e);
        await using var dev = await TestDb.CreateAsync(e, scripts[0]);
        await using var test = await TestDb.CreateAsync(e, scripts[0]);
        await using var prod = await TestDb.CreateAsync(e, scripts[0]);
        foreach (var s in scripts[1..]) { await dev.RunAsync(s); await prod.RunAsync(s); }
        await prod.RunAsync(pg ? """CREATE INDEX ix_acil_duzeltme ON "Products" ("Price"); ALTER TABLE "Products" ADD "GeciciNot" text; DROP VIEW "ProductNames";"""
            : "CREATE INDEX ix_acil_duzeltme ON Products (Price); ALTER TABLE Products ADD GeciciNot nvarchar(max); DROP VIEW ProductNames;");
        var file = Path.Combine(home, "a.dbcmp");
        new Workspace { Name = "Sipariş uygulaması", Engine = e, EfProjectPath = Path.GetRelativePath(home, sample.Folder), EfContext = EfSampleProject.Context(e), Environments = [Env("Prod", prod, true), Env("Dev", dev), Env("Test", test)] }.Save(file);

        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(async () =>
        {
            var d = new FakeDialogs();
            var vm = new MainViewModel(d);
            var w = new MainWindow { DataContext = vm };
            w.Show();
            await vm.Load(file);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, vm.SelectedTab);
            vm.SelectedTab = 3;
            Assert.Equal("Dev", vm.Ef.ShadowServer!.Name); // prod sunucusu önerilmez
            Assert.DoesNotContain(vm.Ef.ShadowServers, x => x.IsProduction);
            await vm.Ef.CheckDrift();
            Assert.Empty(d.Messages);
            Assert.Equal(1, vm.Ef.View);
            Assert.All(vm.Ef.Drifts, x => Assert.Equal("Prod", x.Environment));
            Assert.Equal(["Products", "ProductNames"], vm.Ef.Drifts.Select(x => x.Name.Split('.')[1]));
            Shot(w, $"{Tag(e)}-8-elle");

            vm.Target = vm.Environments.Single(x => x.Name == "Test");
            await vm.Ef.Check();
            Assert.Contains("2 bekleyen", vm.Ef.Summary);
            Assert.Contains("0 kodda yok", vm.Ef.Summary);
            Shot(w, $"{Tag(e)}-9-bekleyen");
            d.OnPreview = (title, script, target, isProd) =>
            {
                Assert.Contains("Test", title);
                var preview = new WindowDialogs(w).CreatePreview(title, script, target, isProd);
                preview.Show();
                Shot(preview, $"{Tag(e)}-10-migration-onizleme");
                preview.Close();
            };
            await vm.Ef.ApplyPending();
            Assert.Empty(d.Messages);
            Assert.All(vm.Ef.Rows, r => Assert.True(r.Cells[^1].IsGood));
            Assert.Contains(Directory.GetFiles(AppPaths.Backups), f => f.EndsWith("migration-geri-al.sql"));
            await vm.Ef.ApplyPending();
            Assert.Contains("bekleyen migration yok", Assert.Single(d.Messages));
            w.Close();
            return true;
        }, CancellationToken.None);
        await Task.Run(session.Dispose).WaitAsync(TimeSpan.FromSeconds(15));
        Directory.Delete(home, true);
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Flyway_gecmisi_karsilastirilir(DbEngine e)
    {
        var home = Directory.CreateTempSubdirectory("dbct-ui").FullName;
        Environment.SetEnvironmentVariable("DBCOMPARER_HOME", home);
        string Sql(params (string? v, string d, int sum, bool ok)[] rows) => "CREATE TABLE settings (code varchar(50) NOT NULL PRIMARY KEY);" + FlywayTable(e) + string.Concat(rows.Select((r, i) => FlywayRow(e, i + 1, r.v, r.d, r.sum, r.ok)));
        await using var dev = await TestDb.CreateAsync(e, Sql(("1", "ilk tablolar", 1, true), ("2", "siparis durumu", 2, true), ("2.1", "kdv orani", 3, true), ("3", "stok hareketi", 4, true), (null, "urun view", 9, true)));
        await using var test = await TestDb.CreateAsync(e, Sql(("1", "ilk tablolar", 1, true), ("2", "siparis durumu", 77, true), ("3", "stok hareketi", 4, true), (null, "urun view", 9, true)));
        await using var prod = await TestDb.CreateAsync(e, Sql(("1", "ilk tablolar", 1, true), ("2", "siparis durumu", 2, false)));
        var file = Path.Combine(home, "Java.dbcmp");
        new Workspace { Name = "Java uygulaması", Engine = e, Environments = [Env("Dev", dev), Env("Test", test), Env("Prod", prod, true)] }.Save(file);

        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(async () =>
        {
            var d = new FakeDialogs();
            var vm = new MainViewModel(d);
            var w = new MainWindow { DataContext = vm };
            w.Show();
            await vm.Load(file);
            vm.SelectedTab = 3;
            await vm.Ef.Check();
            Assert.Empty(d.Messages);
            Assert.Equal(["Dev", "Test", "Prod", "Durum"], vm.Ef.Columns);
            Assert.All(vm.Ef.Rows, r => Assert.Equal("Flyway", r.Kind));
            Assert.Equal("", vm.Ef.Notes); // EF kullanılmıyorsa eksikliği söylenmez
            Assert.Equal("Flyway: 5 migration · 2 eksik · 1 atlanmış · 0 farklı · 1 hatalı", vm.Ef.Summary);
            Shot(w, $"{Tag(e)}-11-flyway");

            await vm.Data.LoadTables();
            Assert.Equal(TestDb.Id(e, "settings"), Assert.Single(vm.Data.Tables).Target.Name);
            w.Close();
            return true;
        }, CancellationToken.None);
        await Task.Run(session.Dispose).WaitAsync(TimeSpan.FromSeconds(15));
        Directory.Delete(home, true);
    }

    [Fact]
    public async Task Yapay_zeka_ayari_hata_ve_ozet()
    {
        var home = Directory.CreateTempSubdirectory("dbct-ui").FullName;
        Environment.SetEnvironmentVariable("DBCOMPARER_HOME", home);
        using var llm = new FakeLlm();
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(async () =>
        {
            async Task Until(Func<bool> ok) { for (var i = 0; i < 200 && !ok(); i++) { await Task.Delay(25); Dispatcher.UIThread.RunJobs(); } Assert.True(ok()); }
            static T Find<T>(Window w, Func<T, bool> match) where T : Control => w.GetVisualDescendants().OfType<T>().First(match);
            static void Click(Window w, string text) => Find<Button>(w, b => Equals(b.Content, text)).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            static bool Shows(Window w, string text) => w.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text?.Contains(text) == true);

            var d = new FakeDialogs();
            var vm = new MainViewModel(d);
            // Ayar yokken hiçbir şey sorulmaz.
            await vm.Run("iş", _ => throw new InvalidOperationException("bozuk"));
            Assert.Null(d.Explain);

            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            d.OnSettings = async test =>
            {
                var w = WindowDialogs.CreateSettings(new(), new(), false, test);
                w.Show();
                Dispatcher.UIThread.RunJobs();
                var boxes = w.GetVisualDescendants().OfType<TextBox>().Where(b => b.TemplatedParent == null).Skip(1).ToList(); // ilki workspace klasörü
                boxes[0].Text = "llm-sunucu";
                Click(w, "Kaydet");
                Assert.True(w.IsVisible && DataValidationErrors.GetHasErrors(boxes[0]) && DataValidationErrors.GetHasErrors(boxes[1]));
                (boxes[0].Text, boxes[2].Text) = (llm.Url, "gizli-anahtar");
                Click(w, "Bağlantıyı dene");
                await Until(() => Shows(w, "2 model var"));
                Find<ComboBox>(w, c => c.ItemsSource is List<string>).SelectedIndex = 1;
                Assert.Equal("qwen3-32b", boxes[1].Text);
                Dispatcher.UIThread.RunJobs();
                Shot(w, "ayarlar");
                w.Close();
                return new("tr", new(), new() { Url = AiSettings.NormalizeUrl(llm.Url)!, Model = "qwen3-32b" }, "gizli-anahtar");
            };
            await vm.OpenSettings();
            Assert.DoesNotContain(Directory.GetFiles(home), f => File.ReadAllText(f).Contains("gizli-anahtar")); // anahtar açık yazılmaz
            Assert.True(new MainViewModel(d).Ai.IsConfigured); // yeniden açılışta hatırlanır
            Assert.Equal(PasswordStore.CanPersist ? "gizli-anahtar" : null, new PasswordStore().Get(AiSettings.KeyId));

            llm.Reply = _ => (200, FakeLlm.Answer("Sunucuya ulaşılamıyor; adres ya da port yanlış olabilir.\n1. Sunucunun açık olduğunu denetle.\n2. Ortam ayarındaki portu kontrol et.\n3. Güvenlik duvarında bu porta izin ver."));
            await vm.Run("Ortamlar okunuyor…", _ => throw new InvalidOperationException("Failed to connect to 10.0.0.5:5432"));
            var error = WindowDialogs.CreateError("Failed to connect to 10.0.0.5:5432", d.Explain);
            error.Show();
            await Until(() => Shows(error, "Güvenlik duvarında"));
            Shot(error, "ai-hata");
            error.Close();
            Assert.Equal("Bearer gizli-anahtar", llm.Requests[^1].auth);
            Assert.Contains("10.0.0.5", llm.Requests[^1].body);

            llm.Reply = _ => (200, FakeLlm.Answer("orders tablosuna status kolonu eklenecek; var olan satırlar 'yeni' değerini alır.\nold_logs tablosu içindeki satırlarla birlikte silinecek.\nÖnce old_logs için yedek alındığını kontrol et."));
            var target = new EnvironmentVm(new() { Name = "Test", Host = "x" }, DbEngine.PostgreSql);
            var script = new DeployScript(DbEngine.PostgreSql, [new("ALTER TABLE public.orders ADD COLUMN status varchar(20) NOT NULL DEFAULT 'yeni'"), new("DROP TABLE public.old_logs")], ["old_logs tablosu silinecek"]);
            await vm.Deploy("Şema aktarımı", script, "Dev", target, new(DbEngine.PostgreSql, "Host=localhost;Port=1;Timeout=1"), _ => throw new InvalidOperationException("dur"));
            var owner = new Window();
            owner.Show();
            var preview = new WindowDialogs(owner).CreatePreview("Şema aktarımı: Dev → Test", script, "Test", false, true, d.Summary);
            preview.Show();
            await Until(() => Shows(preview, "yedek alındığını"));
            Shot(preview, "ai-ozet");
            preview.Close();

            // Yapay zekâ çökse de önizleme çalışır.
            llm.Reply = _ => (500, """{"error":{"message":"bellek doldu"}}""");
            preview = new WindowDialogs(owner).CreatePreview("x", script, "Test", false, true, d.Summary);
            preview.Show();
            await Until(() => Shows(preview, "bellek doldu"));
            Assert.True(Find<Button>(preview, b => b.Content is string t && t.Contains("uygula")).IsEffectivelyEnabled);
            preview.Close();
            owner.Close();

            d.OnSettings = _ => Task.FromResult<SettingsAnswer?>(new("tr", new(), new(), null));
            await vm.OpenSettings();
            Assert.Null(vm.Passwords.Get(AiSettings.KeyId)); // adres boşalınca anahtar da silinir
            Assert.False(new PasswordStore().IsPersisted(AiSettings.KeyId));
            await vm.Run("iş", _ => throw new InvalidOperationException("bozuk"));
            Assert.Null(d.Explain);
            return true;
        }, CancellationToken.None);
        await Task.Run(session.Dispose).WaitAsync(TimeSpan.FromSeconds(15));
        Directory.Delete(home, true);
    }

    [Fact]
    public async Task Workspace_klasoru_kok_olur()
    {
        var home = Directory.CreateTempSubdirectory("dbct-ui").FullName;
        var root = Directory.CreateDirectory(Path.Combine(home, "Projeler")).FullName;
        Environment.SetEnvironmentVariable("DBCOMPARER_HOME", home);
        Directory.CreateDirectory(Path.Combine(root, "ekip"));
        new Workspace { Name = "Stok", Engine = DbEngine.MySql }.Save(Path.Combine(root, "ekip", "Stok.dbcmp"));
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(async () =>
        {
            SettingsAnswer? answer = null;
            var s = WindowDialogs.CreateSettings(new() { WorkspaceFolder = Path.Combine(home, "yok") }, new(), false, (_, _) => Task.FromResult(new List<string>()));
            s.Show();
            Dispatcher.UIThread.RunJobs();
            var box = s.GetVisualDescendants().OfType<TextBox>().First(b => b.TemplatedParent == null);
            var save = s.GetVisualDescendants().OfType<Button>().First(b => Equals(b.Content, "Kaydet"));
            save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.True(s.IsVisible && DataValidationErrors.GetHasErrors(box));
            box.Text = root + Path.DirectorySeparatorChar;
            Dispatcher.UIThread.RunJobs();
            Assert.False(DataValidationErrors.GetHasErrors(box));
            Shot(s, "ayarlar-klasor");
            s.Close();
            answer = new("tr", new() { WorkspaceFolder = root }, new(), null);

            var asked = 0;
            var d = new FakeDialogs { OnSettings = _ => Task.FromResult<SettingsAnswer?>(answer), NewName = "Sipariş: yeni", SaveTo = _ => { asked++; return Path.Combine(root, "baska.dbcmp"); } };
            var vm = new MainViewModel(d);
            var w = new MainWindow { DataContext = vm };
            w.Show();
            await vm.OpenSettings();
            await vm.RefreshFolder();
            Assert.Equal("Stok", Path.GetFileNameWithoutExtension(Assert.Single(vm.FolderWorkspaces)));
            Dispatcher.UIThread.RunJobs();
            Shot(w, "ilk-klasor");
            await vm.NewWorkspaceCommand.ExecuteAsync(null);
            Assert.Equal((0, root), (asked, vm.WorkspaceFolder)); // sormadan köke kaydedildi
            Assert.Equal("Sipariş: yeni", vm.Workspace!.Name);
            await vm.NewWorkspaceCommand.ExecuteAsync(null);
            Assert.Equal(1, asked); // aynı ad varsa üstüne yazmaz, sorar
            Assert.Equal(root, new MainViewModel(d).App.WorkspaceFolder);
            Directory.Move(root, root + "2"); // klasör kaybolursa uygulama çalışmaya devam eder
            await vm.RefreshFolder();
            Assert.Empty(vm.FolderWorkspaces);
            w.Close();
            return true;
        }, CancellationToken.None);
        await Task.Run(session.Dispose).WaitAsync(TimeSpan.FromSeconds(15));
        Directory.Delete(home, true);
    }

    [Fact]
    public async Task Pencere_kapatildigi_boyutta_acilir()
    {
        var home = Directory.CreateTempSubdirectory("dbct-ui").FullName;
        Environment.SetEnvironmentVariable("DBCOMPARER_HOME", home);
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(() =>
        {
            MainWindow Open()
            {
                var w = new MainWindow();
                WindowPlacement.Attach(w);
                w.Show();
                Dispatcher.UIThread.RunJobs();
                return w;
            }
            void Close(Window w) { w.Close(); Dispatcher.UIThread.RunJobs(); }

            var w = Open();
            Assert.Equal((1360, 840, WindowState.Normal), (w.Width, w.Height, w.WindowState)); // ilk açılış
            (w.Width, w.Height) = (1100, 700);
            Dispatcher.UIThread.RunJobs();
            Close(w);

            w = Open();
            Assert.Equal((1100, 700, WindowState.Normal), (w.Width, w.Height, w.WindowState));
            w.WindowState = WindowState.Maximized;
            Dispatcher.UIThread.RunJobs();
            w.WindowState = WindowState.Minimized; // simge durumundayken kapanış
            Dispatcher.UIThread.RunJobs();
            Close(w);

            w = Open();
            Assert.Equal(WindowState.Maximized, w.WindowState);
            Assert.Contains("\"Width\":1100", File.ReadAllText(Path.Combine(home, "window.json"))); // küçültünce dönülecek boyut
            Close(w);

            File.WriteAllText(Path.Combine(home, "window.json"), "bozuk");
            w = Open();
            Assert.Equal(1360, w.Width);
            Close(w);
            return Task.FromResult(true);
        }, CancellationToken.None);
        await Task.Run(session.Dispose).WaitAsync(TimeSpan.FromSeconds(15));
        Directory.Delete(home, true);
    }

    [Fact]
    public async Task Ilk_ekran_gorseli_metne_binmez()
    {
        var home = Directory.CreateTempSubdirectory("dbct-ui").FullName;
        Environment.SetEnvironmentVariable("DBCOMPARER_HOME", home);
        File.WriteAllText(Path.Combine(home, "recent.json"), System.Text.Json.JsonSerializer.Serialize(new[] { "Siparis", "Stok", "Muhasebe" }.Select(x => Path.Combine(home, "projeler", x + ".dbcmp"))));
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(() =>
        {
            foreach (var (name, width, height, dark) in new[] { ("ilk", 1360, 840, false), ("ilk-koyu", 1360, 840, true), ("ilk-dar", 980, 600, false), ("ilk-genis", 2560, 1040, true) })
            {
                Application.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
                var w = new MainWindow { DataContext = new MainViewModel(new FakeDialogs()), Width = width, Height = height };
                w.Show();
                Dispatcher.UIThread.RunJobs();
                Shot(w, name);
                var text = w.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "Welcome");
                Assert.True(w.GetVisualDescendants().OfType<FlowBackdrop>().Single().FlowLeft >= text.Bounds.Right);
                w.Close();
            }
            return Task.FromResult(true);
        }, CancellationToken.None);
        await Task.Run(session.Dispose).WaitAsync(TimeSpan.FromSeconds(15));
        Directory.Delete(home, true);
    }

    [Fact]
    public async Task Zorunlu_alanlar_bosken_uyarir()
    {
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(() =>
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            static TextBox[] Boxes(Window w) => [.. w.GetVisualDescendants().OfType<TextBox>().Where(x => x.IsEffectivelyVisible)];
            static string[] Errors(Window w) => [.. Boxes(w).Where(DataValidationErrors.GetHasErrors).Select(x => (string)DataValidationErrors.GetErrors(x)!.Single())];
            static void Press(Window w, string text)
            {
                w.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == text).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
            }

            var (n, _) = WindowDialogs.CreateNewWorkspace();
            n.Show();
            Assert.Empty(Errors(n)); // açılır açılmaz kızarmaz
            Press(n, "Devam");
            Assert.Equal(["Workspace'e bir ad ver."], Errors(n));
            Assert.True(n.IsVisible && Boxes(n)[0].IsFocused);
            Shot(n, "zorunlu-workspace");
            Boxes(n)[0].Text = "Sipariş";
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(Errors(n));
            Press(n, "Devam");
            Assert.False(n.IsVisible);

            foreach (var e in Enum.GetValues<DbEngine>())
            {
                var tried = 0;
                var w = WindowDialogs.CreateEnvironment(new() { Host = "" }, e, true, (_, _) => { tried++; return Task.FromResult(new TestResult("tamam")); });
                w.Show();
                Dispatcher.UIThread.RunJobs();
                Boxes(w)[2].Text = "70000";
                Press(w, "Bağlantıyı dene");
                Assert.Equal(["Ortama bir ad ver.", "Sunucu adını ya da IP adresini yaz.", "1–65535", e == DbEngine.Oracle ? "Servis adını yaz." : "Veritabanı adını yaz.", "Kullanıcı adını yaz."], Errors(w));
                Shot(w, "zorunlu-ortam-" + e);
                if (e == DbEngine.SqlServer) // Windows oturumuyla kullanıcı adı gerekmez
                {
                    w.GetVisualDescendants().OfType<CheckBox>().First().IsChecked = true;
                    Press(w, "Kaydet");
                    Assert.Equal(4, Errors(w).Length);
                }
                foreach (var b in Boxes(w)) b.Text = "1";
                Press(w, "Bağlantıyı dene");
                Assert.Equal(1, tried);
                Press(w, "Kaydet");
                Assert.False(w.IsVisible);
            }
            return Task.FromResult(true);
        }, CancellationToken.None);
        await Task.Run(session.Dispose).WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task Connection_string_alanlari_doldurur()
    {
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(async () =>
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            foreach (var (e, bad, good, db) in new[]
            {
                (DbEngine.PostgreSql, "Data Source=.;Initial Catalog=x;Password=GIZLI", "postgresql://app:GIZLI@db1:5433/shop?sslmode=require", "shop"),
                (DbEngine.SqlServer, "Host=db1;Username=a;Password=GIZLI", "Server=db1,5433;Database=shop;User Id=app;Password=GIZLI;TrustServerCertificate=true", "shop"),
                (DbEngine.MySql, "Server=db1;Password=GIZLI;Olmayan=1", "Server=db1;Port=5433;Database=shop;Uid=app;Pwd=GIZLI;SslMode=Required", "shop"),
                (DbEngine.Oracle, "Data Source=TAKMA;Password=GIZLI", "Data Source=\"tcps://db1:5433/svc?ssl_server_dn_match=no\";User Id=app;Password=GIZLI", "svc"),
            })
            {
                TextBox[] Boxes(Window w) => [.. w.GetVisualDescendants().OfType<TextBox>().Where(x => x.IsEffectivelyVisible)];
                void Press(Window w, string text)
                {
                    w.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Content as string == text).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs();
                }
                var env = new EnvironmentConfig { Name = "Dev", Host = "eski", Port = 1, Database = "eskidb", User = "eskiuser", UseWindowsAuth = e == DbEngine.SqlServer };
                var owner = new Window();
                owner.Show();
                var w = WindowDialogs.CreateEnvironment(env, e, false, (_, _) => Task.FromResult(new TestResult("tamam")));
                var answer = w.ShowDialog<EnvironmentAnswer?>(owner);
                Dispatcher.UIThread.RunJobs();
                Shot(w, "baglanti-kapali-" + e);
                var before = Boxes(w).Select(b => b.Text).ToArray();

                Press(w, "Connection string'den doldur…");
                var conn = Boxes(w)[0];
                Assert.True(conn.IsFocused);
                conn.Text = bad;
                Dispatcher.UIThread.RunJobs(); // TextChanged sıradan gelir
                Press(w, "Doldur");
                var error = (string)DataValidationErrors.GetErrors(conn)!.Single();
                Assert.Equal(Assert.ThrowsAny<FormatException>(() => Core.Connections.ConnectionStringImport.Parse(e, bad)).Message, error);
                Assert.Equal(before, Boxes(w).Skip(1).Select(b => b.Text));
                Shot(w, "baglanti-hata-" + e);
                conn.Text = good;
                Dispatcher.UIThread.RunJobs();
                Press(w, "Kaydet"); // doldurulmamış metin sessizce yok sayılmaz
                Assert.True(w.IsVisible);
                Assert.Equal("Doldur'a bas ya da metni sil.", DataValidationErrors.GetErrors(conn)!.Single());

                conn.Focus();
                w.KeyPress(Avalonia.Input.Key.Enter, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs();
                Assert.True(w.IsVisible);
                Assert.False(conn.IsEffectivelyVisible);
                Assert.True(string.IsNullOrEmpty(conn.Text));
                Shot(w, "baglanti-dolu-" + e);
                Assert.Equal(["GIZLI"], Boxes(w).Where(b => b.Text == "GIZLI" && b.PasswordChar != default).Select(b => b.Text));
                Press(w, "Kaydet");
                var a = (await answer)!;
                Assert.Equal((env.Id, "Dev", "db1", 5433, db, "app", false, true, true), (a.Env.Id, a.Env.Name, a.Env.Host, a.Env.Port, a.Env.Database, a.Env.User, a.Env.UseWindowsAuth, a.Env.Encrypt, a.Env.TrustServerCertificate));
                Assert.Equal("GIZLI", a.Password);
                Assert.DoesNotContain("GIZLI", System.Text.Json.JsonSerializer.Serialize(a.Env));
                owner.Close();
            }
            return true;
        }, CancellationToken.None);
        await Task.Run(session.Dispose).WaitAsync(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task Ortamlar_akis_sirasinda_gosterilir()
    {
        var home = Directory.CreateTempSubdirectory("dbct-ui").FullName;
        Environment.SetEnvironmentVariable("DBCOMPARER_HOME", home);
        var file = Path.Combine(home, "a.dbcmp");
        EnvironmentConfig E(string n, bool prod = false) => new() { Name = n, Host = "localhost", Database = "siparis_" + n.ToLowerInvariant(), IsProduction = prod };
        new Workspace { Name = "Sipariş uygulaması", Environments = [E("Canlı", true), E("QA"), E("Dev"), E("Test")] }.Save(file);
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(async () =>
        {
            var vm = new MainViewModel(new FakeDialogs());
            var w = new MainWindow { DataContext = vm };
            w.Show();
            await vm.Load(file);
            Assert.Equal(["Dev", "Test", "QA", "Canlı"], vm.Overview.Stages.Select(s => s.Env.Name));
            Assert.Equal([Stage.Dev, Stage.Test, Stage.Qa, Stage.Prod], vm.Environments.Select(x => x.Stage));
            Assert.Equal("Dev", vm.Overview.Stages.Single(s => s.IsReference).Env.Name);
            Assert.Equal(Stage.Qa, new EnvironmentVm(E("PreProd")).Stage);
            Shot(w, "akis");
            Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            Shot(w, "akis-koyu");
            Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
            var (n, answer) = WindowDialogs.CreateNewWorkspace();
            n.Show();
            var engines = n.GetVisualDescendants().OfType<ComboBox>().Single();
            foreach (var e in Enum.GetValues<DbEngine>())
            {
                engines.SelectedItem = e;
                Shot(n, "motor-" + e);
            }
            n.GetVisualDescendants().OfType<TextBox>().First().Text = " a ";
            Assert.Equal(("a", DbEngine.Oracle), answer());
            engines.IsDropDownOpen = true;
            Shot(n, "motorlar");
            n.Close();
            w.Close();
            return true;
        }, CancellationToken.None);
        await Task.Run(session.Dispose).WaitAsync(TimeSpan.FromSeconds(15));
        Directory.Delete(home, true);
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Yeniden_adlandirma_reddedilir_ve_maske_uygulanir(DbEngine e)
    {
        var home = Directory.CreateTempSubdirectory("dbct-ui").FullName;
        Environment.SetEnvironmentVariable("DBCOMPARER_HOME", home);
        static string Table(string mail) => $"CREATE TABLE customers (id int NOT NULL PRIMARY KEY, name varchar(50), {mail} varchar(80), phone varchar(20));";
        await using var prod = await TestDb.CreateAsync(e, Table("email") + "INSERT INTO customers VALUES (1,'Ayse Yilmaz','ayse@firma.com','0532 111 22 33'),(2,'Ali Kaya','ali@firma.com',NULL);");
        await using var dev = await TestDb.CreateAsync(e, Table("mail") + "INSERT INTO customers VALUES (2,'x','x','1');");
        var file = Path.Combine(home, "a.dbcmp");
        new Workspace { Name = "Sipariş uygulaması", Engine = e, Environments = [Env("Dev", dev), Env("Prod", prod, true)] }.Save(file);
        var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
        await session.Dispatch(async () =>
        {
            var d = new FakeDialogs();
            var vm = new MainViewModel(d);
            var w = new MainWindow { DataContext = vm };
            w.Show();
            await vm.Load(file);
            vm.SwapCommand.Execute(null);
            vm.SelectedTab = 1;
            await vm.Schema.Compare();
            var c = vm.Schema.Selected!.Changes.Single();
            Assert.True(c.CanReject && c.Selected);
            Shot(w, $"{Tag(e)}-12-ad");
            c.RejectCommand.Execute(null);
            Assert.Equal(2, vm.Schema.Selected!.Changes.Count);
            Assert.Single(Workspace.Load(file).RejectedRenames);
            vm.Workspace!.RejectedRenames.Clear();
            await vm.Schema.Compare();
            await vm.Schema.PreviewCommand.ExecuteAsync(null);
            Assert.Empty(vm.Schema.Items);

            vm.SelectedTab = 2;
            await vm.Data.LoadTables();
            var t = Assert.Single(vm.Data.Tables);
            t.Selected = true;
            await vm.Data.Compare();
            var warned = 0;
            d.OnPreview = (_, script, _, _) => { warned += script.Warnings.Count(x => x.Contains("email", StringComparison.OrdinalIgnoreCase)); script.Statements.Clear(); };
            await vm.Data.PreviewCommand.ExecuteAsync(null);
            Assert.Equal(1, warned);
            await vm.Data.LoadTables();
            t = Assert.Single(vm.Data.Tables);
            t.SuggestMasksCommand.Execute(null);
            Assert.Equal("name: name, email: email, phone: digits", t.MaskText?.ToLowerInvariant());
            t.Selected = true;
            await vm.Data.Compare();
            Shot(w, $"{Tag(e)}-13-maske");
            d.OnPreview = (_, script, _, _) => { Assert.DoesNotContain("firma.com", script.ToText()); Assert.DoesNotContain("0532", script.ToText()); };
            await vm.Data.PreviewCommand.ExecuteAsync(null);
            Assert.Empty(d.Messages);
            Assert.Equal("2", await dev.ScalarAsync($"SELECT COUNT(*) FROM {TestDb.Prefix(e)}customers WHERE email LIKE '%@example.com'"));
            Assert.Contains("Aynı", t.Result);

            foreach (var dialog in new[] { WindowDialogs.CreateCheckNotice("DbComparer: Sipariş", "2 ortamda şema farkı var; sonuç son kontrolden bu yana değişti.", file) })
            {
                dialog.Show();
                Shot(dialog, "bildirim");
                dialog.Close();
            }
            w.Close();
            return true;
        }, CancellationToken.None);
        await Task.Run(session.Dispose).WaitAsync(TimeSpan.FromSeconds(15));
        Directory.Delete(home, true);
    }

    [DbTheory, ClassData(typeof(Engines))]
    public async Task Ingilizce_arayuzde_cevrilmemis_metin_kalmaz(DbEngine e)
    {
        var home = Directory.CreateTempSubdirectory("dbct-ui").FullName;
        Environment.SetEnvironmentVariable("DBCOMPARER_HOME", home);
        var pg = e == DbEngine.PostgreSql;
        string Sql(string w) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sql", $"{Tag(e)}_{w}.sql"));
        await using var dev = await TestDb.CreateAsync(e, Sql("dev"));
        await using var test = await TestDb.CreateAsync(e, Sql("test"));
        var file = Path.Combine(home, "a.dbcmp");
        new Workspace { Name = "Orders", Engine = e, Environments = [Env("Dev", dev), Env("Test", test)] }.Save(file);
        Core.L.Use("en");
        Core.L.Missing.Clear();
        try
        {
            var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));
            await session.Dispatch(async () =>
            {
                var d = new FakeDialogs();
                var vm = new MainViewModel(d);
                var w = new MainWindow { DataContext = vm };
                w.Show();
                await vm.Load(file);
                await vm.DiscoverEnvironmentCommand.ExecuteAsync(vm.Environments[0]);
                Assert.Contains("tables", vm.Environments[0].InfoLine);
                Assert.Contains("Can change the schema", vm.Environments[0].InfoTip);
                await vm.Overview.Compare();
                Shot(w, $"{Tag(e)}-en-1");
                vm.SelectedTab = 1;
                await vm.Schema.Compare();
                Assert.Contains("extra in target", vm.Schema.Summary);
                vm.Schema.StateFilter = "New";
                Assert.NotEmpty(vm.Schema.Items);
                Assert.All(vm.Schema.Items, x => Assert.Equal("New", x.State));
                vm.Schema.StateFilter = vm.Schema.States[0];
                Shot(w, $"{Tag(e)}-en-2");
                vm.SelectedTab = 2;
                await vm.Data.LoadTables();
                Shot(w, $"{Tag(e)}-en-3");
                vm.SelectedTab = 3;
                await vm.Ef.Check();
                Shot(w, $"{Tag(e)}-en-4");
                Assert.Empty(d.Messages);
                w.Close();
                return true;
            }, CancellationToken.None);
            await Task.Run(session.Dispose).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Empty(Core.L.Missing.Keys);
        }
        finally { Core.L.Use("tr"); }
        Directory.Delete(home, true);
    }
}
