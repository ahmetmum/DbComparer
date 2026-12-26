using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using DbComparer.App.ViewModels;
using DbComparer.App.Views;
using DbComparer.Core.Deploy;
using DbComparer.Core.Schema;
using DbComparer.Core.Workspaces;
using DbComparer.Tests;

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
    public Task<bool> Confirm(string title, string text, string ok) => Task.FromResult(true);
    public Task<bool> ConfirmProduction(string environment, string text) { ProductionAsked++; return Task.FromResult(false); }
    public Task<PasswordAnswer?> AskPassword(EnvironmentConfig env) => Task.FromResult<PasswordAnswer?>(new("x", false));
    public Task<EnvironmentAnswer?> EditEnvironment(EnvironmentConfig env, DbEngine engine, bool isNew, Func<EnvironmentConfig, string?, Task<string>> test) => Task.FromResult<EnvironmentAnswer?>(null);
    public Task<(string name, DbEngine engine)?> NewWorkspace() => Task.FromResult<(string, DbEngine)?>(null);
    public Task<bool> PreviewScript(string title, DeployScript script, string target, bool isProduction) { OnPreview?.Invoke(title, script, target, isProduction); return Task.FromResult(true); }
    public Task<string?> PickOpen(string title) => Task.FromResult<string?>(null);
    public Task<string?> PickSave(string title, string suggested, string extension) => Task.FromResult<string?>(null);
    public Task<string?> PickFolder(string title) => Task.FromResult<string?>(null);
}

public class AppFlowTests
{
    static EnvironmentConfig Env(string name, TestDb db, bool prod = false) => db.K.Engine == DbEngine.PostgreSql
        ? new() { Name = name, Host = "127.0.0.1", Port = new Npgsql.NpgsqlConnectionStringBuilder(TestDb.Server(DbEngine.PostgreSql)).Port, User = "postgres", Database = db.Name, IsProduction = prod }
        : new() { Name = name, Host = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(TestDb.Server(DbEngine.SqlServer)).DataSource, UseWindowsAuth = true, Database = db.Name, IsProduction = prod };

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
        string Sql(string w) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sql", $"{(pg ? "pg" : "ms")}_{w}.sql"));
        string Ef(params string[] ids) => pg
            ? "CREATE TABLE public.\"__EFMigrationsHistory\" (\"MigrationId\" varchar(150) PRIMARY KEY, \"ProductVersion\" varchar(32) NOT NULL);" + string.Concat(ids.Select(i => $"INSERT INTO public.\"__EFMigrationsHistory\" VALUES ('{i}','10.0.1');"))
            : "\nGO\nCREATE TABLE dbo.__EFMigrationsHistory (MigrationId nvarchar(150) NOT NULL CONSTRAINT PK_EF PRIMARY KEY, ProductVersion nvarchar(32) NOT NULL);" + string.Concat(ids.Select(i => $"INSERT dbo.__EFMigrationsHistory VALUES ('{i}','10.0.1');"));
        const string settings = "CREATE TABLE settings (code varchar(50) NOT NULL PRIMARY KEY, val varchar(100), sort_order int);";
        const string devRows = "INSERT INTO settings VALUES ('kdv','20',1),('para_birimi','TRY',2),('dil','tr-TR',3),('tema','koyu',4);";
        const string testRows = "INSERT INTO settings VALUES ('kdv','18',1),('dil','tr-TR',3),('eski_ayar','1',9);";
        string go = pg ? "" : "\nGO\n";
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
            var tag = pg ? "pg" : "ms";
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
            Shot(w, $"{tag}-1-ozet");

            vm.SelectedTab = 3;
            await vm.Ef.Check();
            Assert.Equal(["Kod", "Dev", "Test", "Prod", "Durum"], vm.Ef.Columns);
            Assert.Contains(vm.Ef.Rows, r => r.Name == "20260215_Siparis" && r.Cells[^1].IsBad);
            Shot(w, $"{tag}-2-ef");

            vm.SelectedTab = 1;
            await vm.Schema.Compare();
            Assert.Empty(d.Messages);
            vm.Schema.Selected = vm.Schema.Items.First(i => i.Name.EndsWith(pg ? "type_change" : "TypeChange"));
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
            vm.Data.Tables.Single(t => t.Name.EndsWith(".settings")).Selected = true;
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
            var s = pg ? "public" : "dbo";
            Assert.Equal("5", await test.ScalarAsync($"SELECT COUNT(*) FROM {s}.settings"));
            Assert.Equal("20", await test.ScalarAsync($"SELECT val FROM {s}.settings WHERE code='kdv'"));

            // Yön değiştir: Prod hedefte ad yazılmadan yazılmamalı
            vm.Target = vm.Environments[2];
            await vm.Data.LoadTables();
            Assert.True(vm.Data.Tables.Single(t => t.Name.EndsWith(".settings")).Selected); // seçim workspace'ten geldi
            await vm.Data.Compare();
            await vm.Data.PreviewCommand.ExecuteAsync(null);
            Assert.Equal(1, d.ProductionAsked);
            Assert.Equal("18", await prod.ScalarAsync($"SELECT val FROM {s}.settings WHERE code='kdv'"));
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
            Shot(w, $"{(pg ? "pg" : "ms")}-8-elle");

            vm.Target = vm.Environments[2];
            await vm.Ef.Check();
            Assert.Contains("2 bekleyen", vm.Ef.Summary);
            Assert.Contains("0 kodda yok", vm.Ef.Summary);
            Shot(w, $"{(pg ? "pg" : "ms")}-9-bekleyen");
            d.OnPreview = (title, script, target, isProd) =>
            {
                Assert.Contains("Test", title);
                var preview = new WindowDialogs(w).CreatePreview(title, script, target, isProd);
                preview.Show();
                Shot(preview, $"{(pg ? "pg" : "ms")}-10-migration-onizleme");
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
}
