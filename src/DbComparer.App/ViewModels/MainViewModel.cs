using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbComparer.Core;
using DbComparer.Core.Ai;
using DbComparer.Core.Connections;
using DbComparer.Core.Deploy;
using DbComparer.Core.Schema;
using DbComparer.Core.Workspaces;

namespace DbComparer.App.ViewModels;

/// <summary>Yayın akışındaki yeri; sıralama ve renk buradan gelir.</summary>
public enum Stage { Dev, Test, Qa, Other, Prod, Snapshot }

public sealed partial class EnvironmentVm(EnvironmentConfig config, DbEngine engine = default) : ObservableObject
{
    public DbEngine Engine => engine;
    public string EngineName => Info?.Product ?? SqlDialect.EngineName(engine);
    public bool IsMariaDb => Info?.Product.StartsWith("MariaDB") == true;
    public EnvironmentConfig Config { get; private set; } = config;
    public string Name => Config.Name;
    public bool IsProduction => Config.IsProduction;
    public bool IsSnapshot => Config.SnapshotFile != null;
    public bool IsServer => !IsSnapshot;
    public Stage Stage => IsSnapshot ? Stage.Snapshot : IsProduction ? Stage.Prod : StageOf(Name);
    public bool IsDev => Stage == Stage.Dev;
    public bool IsTest => Stage == Stage.Test;
    public bool IsQa => Stage == Stage.Qa;
    public bool IsProd => Stage == Stage.Prod;

    static Stage StageOf(string name)
    {
        var n = name.ToLowerInvariant();
        bool Has(params string[] words) => words.Any(n.Contains);
        // "preprod" prod değildir; önce o bakılır.
        return Has("qa", "uat", "stag", "preprod", "pre-prod", "pre prod", "kabul") ? Stage.Qa
            : Has("prod", "live", "canlı", "canli") ? Stage.Prod
            : Has("test") ? Stage.Test
            : Has("dev", "local", "geliştirme", "gelistirme") ? Stage.Dev : Stage.Other;
    }
    public string Address => Config.SnapshotFile is { } f ? L.F($"Anlık görüntü · {Path.GetFileName(f)}") : $"{Config.Host}{(Config.Port is { } p ? $":{p}" : "")} / {Config.Database}{(Config.Schema is { } s ? $" / {s}" : "")}";
    public override string ToString() => Name;
    public void Update(EnvironmentConfig c) { (Config, Info, DiscoveryError) = (c, null, null); OnPropertyChanged(string.Empty); }

    /// <summary>Son keşfin sonucu; diske yazılmaz.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(InfoLine), nameof(InfoTip), nameof(IsMariaDb), nameof(EngineName))] DbInfo? _info;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(InfoLine), nameof(InfoTip))] string? _discoveryError;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(InfoLine))] bool _isDiscovering;
    public string InfoLine => IsDiscovering ? L.T("Keşfediliyor…") : Info?.Short ?? (DiscoveryError != null ? L.T("Bağlanılamadı") : "");
    public string InfoTip => IsSnapshot ? Address : $"{Address}\n\n{Info?.Details ?? DiscoveryError ?? L.T("Sürüm ve yetki bilgisi için ortam menüsünden Keşfet'i seç.")}";
}

public sealed partial class MainViewModel : ObservableObject
{
    public IDialogs Dialogs { get; }
    readonly PasswordStore _passwords;
    /// <summary>Dil değişince pencere yeniden kurulur; oturum parolaları yeni pencereye taşınır.</summary>
    public PasswordStore Passwords => _passwords;
    public Action<string>? ChangeLanguage { get; set; }
    public string OtherLanguage => L.IsEnglish ? "Türkçe" : "English";
    [RelayCommand] void SwitchLanguage() => ChangeLanguage?.Invoke(L.IsEnglish ? "tr" : "en");
    public AppSettings App { get; private set; } = AppSettings.Load();
    public AiSettings Ai { get; private set; } = AiSettings.Load();

    AiText? Ask(Func<(string system, string user)> prompt) => !Ai.IsConfigured ? null
        : ct => Task.Run(() => { var (system, user) = prompt(); return new AiClient(Ai, _passwords.Get(AiSettings.KeyId)).AskAsync(system, user, ct); }, ct);
    AiText? Explain(string operation, string error) { var e = Engine; return Ask(() => AiPrompts.Error(e, operation, error)); }

    [RelayCommand]
    public async Task OpenSettings()
    {
        if (await Dialogs.Settings(App, Ai, _passwords.Get(AiSettings.KeyId) != null, (s, key) => Task.Run(() => new AiClient(s, key ?? _passwords.Get(AiSettings.KeyId)).ModelsAsync())) is not { } a) return;
        try
        {
            a.App.Save();
            a.Ai.Save();
            if (a.Ai.Url == "") _passwords.Forget(AiSettings.KeyId);
            else if (a.Key != null) _passwords.Set(AiSettings.KeyId, a.Key, persist: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Dialogs.Message(L.T("Ayarlar kaydedilemedi"), e.Message); return; }
        (App, Ai) = (a.App, a.Ai);
        _ = RefreshFolder();
        Status = L.T("Ayarlar kaydedildi");
        if (a.Language != (L.IsEnglish ? "en" : "tr")) ChangeLanguage?.Invoke(a.Language);
    }

    public static string AppVersion { get; } = "DbComparer " + typeof(MainViewModel).Assembly.GetName().Version!.ToString(3);
    public string? WorkspacePath => _path;
    string? _path;
    CancellationTokenSource? _cts;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasWorkspace), nameof(WindowTitle), nameof(EngineText), nameof(Engine))] Workspace? _workspace;
    [ObservableProperty] EnvironmentVm? _source;
    [ObservableProperty] EnvironmentVm? _target;
    [ObservableProperty] EnvironmentVm? _selectedEnvironment;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsIdle))] bool _isBusy;
    [ObservableProperty] string _status = L.T("Hazır");
    [ObservableProperty] int _selectedTab;

    public ObservableCollection<EnvironmentVm> Environments { get; } = [];
    public ObservableCollection<string> Recent { get; } = [];
    /// <summary>Workspace klasöründe olup son açılanlarda bulunmayanlar.</summary>
    public ObservableCollection<string> FolderWorkspaces { get; } = [];
    public SchemaViewModel Schema { get; }
    public DataViewModel Data { get; }
    public OverviewViewModel Overview { get; }
    public EfViewModel Ef { get; }

    public bool HasWorkspace => Workspace != null;
    public bool IsIdle => !IsBusy;
    public string WindowTitle => Workspace is { } w ? $"{w.Name} — DbComparer" : "DbComparer";
    public DbEngine Engine => Workspace?.Engine ?? default;
    public string EngineText => Workspace is { } w ? SqlDialect.EngineName(w.Engine) : "";
    public string? WorkspaceFolder => Path.GetDirectoryName(_path);

    static string SettingsFile => Path.Combine(AppPaths.Root, "recent.json");

    public MainViewModel(IDialogs dialogs, PasswordStore? passwords = null)
    {
        _passwords = passwords ?? new();
        Dialogs = dialogs;
        Schema = new(this);
        Data = new(this);
        Overview = new(this);
        Ef = new(this);
        try
        {
            if (File.Exists(SettingsFile))
                foreach (var p in JsonSerializer.Deserialize<List<string>>(File.ReadAllText(SettingsFile)) ?? []) Recent.Add(p);
        }
        catch (Exception e) when (e is IOException or JsonException) { }
    }

    /// <summary>Klasöre başkası da dosya koyabildiği için menü her açıldığında yenilenir.</summary>
    public async Task RefreshFolder()
    {
        var app = App;
        var found = await Task.Run(app.FindWorkspaces);
        if (app != App) return;
        found.RemoveAll(f => Recent.Any(r => string.Equals(r, f, StringComparison.OrdinalIgnoreCase)));
        if (found.SequenceEqual(FolderWorkspaces)) return;
        FolderWorkspaces.Clear();
        foreach (var f in found) FolderWorkspaces.Add(f);
    }

    public void OpenInitial(string? path)
    {
        _ = RefreshFolder();
        path ??= Recent.FirstOrDefault();
        if (path != null && File.Exists(path)) _ = Load(path);
    }

    /// <summary>Menü, öğeleri yüklenirken -1 yazar; bu geçerli bir sayfa değildir.</summary>
    partial void OnSelectedTabChanged(int oldValue, int newValue) { if (newValue < 0) SelectedTab = Math.Max(oldValue, 0); }

    partial void OnSourceChanged(EnvironmentVm? value) { ClearResults(); Overview.Refresh(); }
    partial void OnTargetChanged(EnvironmentVm? value) => ClearResults();

    public void ClearResults()
    {
        Schema.Clear();
        Data.Clear();
    }

    [RelayCommand]
    async Task NewWorkspace()
    {
        if (await Dialogs.NewWorkspace() is not { } a) return;
        var path = App.PathFor(a.name) ?? await Dialogs.PickSave(L.T("Workspace'i kaydet"), a.name, Workspace.Extension, App.WorkspaceFolder);
        if (path == null) return;
        try { new Workspace { Name = a.name, Engine = a.engine }.Save(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Dialogs.Message(L.T("Workspace'i kaydet"), L.F($"Workspace kaydedilemedi: {e.Message}")); return; }
        await Load(path);
    }

    [RelayCommand]
    async Task OpenWorkspace()
    {
        if (await Dialogs.PickOpen(L.T("Workspace aç"), folder: App.WorkspaceFolder) is { } path) await Load(path);
    }

    [RelayCommand] Task OpenRecent(string path) => Load(path);

    public async Task Load(string path)
    {
        Workspace w;
        try { w = Workspace.Load(path); }
        catch (Exception e)
        {
            Recent.Remove(path);
            await Dialogs.Message(L.T("Workspace açılamadı"), e.Message);
            return;
        }
        ClearResults(); // tablo ayarları eski workspace'e kaydedilsin, yenisine karışmasın
        _path = path;
        Workspace = w;
        Environments.Clear();
        foreach (var e in w.Environments.Select(e => new EnvironmentVm(e, w.Engine)).OrderBy(e => e.Stage)) Environments.Add(e);
        Source = Environments.FirstOrDefault();
        Target = Environments.Skip(1).FirstOrDefault();
        Overview.Clear();
        Ef.Clear();
        Recent.Remove(path);
        Recent.Insert(0, path);
        while (Recent.Count > 8) Recent.RemoveAt(8);
        Directory.CreateDirectory(AppPaths.Root);
        File.WriteAllText(SettingsFile, JsonSerializer.Serialize(Recent));
        _ = RefreshFolder();
        OnPropertyChanged(nameof(SelectedTab));
        Status = L.F($"{w.Name} açıldı");
    }

    /// <summary>Workspace dosyası her değişiklikte kaydedilir.</summary>
    public void Save()
    {
        if (Workspace == null || _path == null) return;
        Workspace.Environments = [.. Environments.Select(e => e.Config)];
        try { Workspace.Save(_path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = L.F($"Workspace kaydedilemedi: {e.Message}"); }
    }

    [RelayCommand]
    async Task AddEnvironment()
    {
        if (Workspace == null) return;
        var suggested = new[] { "Dev", "Test", "QA", "Prod" }.FirstOrDefault(n => Environments.All(e => !e.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) ?? L.T("Ortam");
        var like = Environments.LastOrDefault(e => e.IsServer)?.Config;
        var c = new EnvironmentConfig
        {
            Name = suggested, IsProduction = suggested == "Prod", Host = like?.Host ?? "localhost", Port = like?.Port, User = like?.User ?? "",
            UseWindowsAuth = like?.UseWindowsAuth ?? Workspace.Engine == DbEngine.SqlServer, Encrypt = like?.Encrypt ?? false, TrustServerCertificate = like?.TrustServerCertificate ?? false,
        };
        if (await Dialogs.EditEnvironment(c, Workspace.Engine, true, TestConnection) is not { } a) return;
        var vm = new EnvironmentVm(a.Env, Workspace.Engine);
        Environments.Insert(Environments.Count(e => e.Stage <= vm.Stage), vm);
        StorePassword(a);
        Source ??= vm;
        if (Target == null && Source != vm) Target = vm;
        Overview.Clear();
        Ef.Clear();
        Save();
        await Discover(vm, ask: false);
    }

    [RelayCommand]
    async Task EditEnvironment(EnvironmentVm env)
    {
        if (await Dialogs.EditEnvironment(env.Config, Workspace!.Engine, false, TestConnection) is not { } a) return;
        env.Update(a.Env);
        var (from, to) = (Environments.IndexOf(env), Environments.Count(e => e != env && e.Stage <= env.Stage));
        if (from != to)
        {
            var (s, t) = (Source, Target);
            Environments.Move(from, to);
            (Source, Target) = (s, t); // açılır listeler taşımada seçimi bırakabilir
        }
        StorePassword(a);
        ClearResults(); // eski bağlantının sonuçları artık bu ortama ait değil
        Overview.Clear();
        Ef.Clear();
        Save();
        await Discover(env, ask: false);
    }

    [RelayCommand] Task DiscoverEnvironment(EnvironmentVm env) => Discover(env, ask: true);

    /// <summary>Sürüm, boyut ve yetkileri okur. ask false ise parola bilinmiyorken sessizce geçer.</summary>
    public async Task Discover(EnvironmentVm env, bool ask)
    {
        if (env.IsSnapshot || !ask && !env.Config.UseWindowsAuth && _passwords.Get(env.Config.Id) == null) return;
        if (await Connect(env) is not { } k) return;
        var config = env.Config;
        env.IsDiscovering = true;
        DbInfo? info = null;
        string? error = null;
        try { info = await Task.Run(() => DbDiscovery.ReadAsync(k)); }
        catch (Exception e) { error = e.Message; }
        env.IsDiscovering = false;
        if (env.Config != config) return; // bu arada düzenlendi; sonuç eski bağlantıya ait
        (env.Info, env.DiscoveryError) = (info, error);
        Overview.Refresh();
        Status = error == null ? $"{env.Name}: {info!.Short}" : L.F($"{env.Name} keşfedilemedi: {error}");
    }

    /// <summary>Ortamın şemasını dosyaya yazar ve onu salt okunur bir ortam olarak ekler.</summary>
    [RelayCommand]
    public async Task TakeSnapshot(EnvironmentVm env)
    {
        if (await Connect(env) is not { } k) return;
        var name = $"{env.Name} {DateTime.Now:yyyy-MM-dd HH.mm}";
        if (await Dialogs.PickSave(L.T("Anlık görüntüyü kaydet"), $"{Workspace!.Name} {name}", SchemaSnapshot.Extension) is not { } path) return;
        if (!await Run(L.F($"{env.Name} şeması okunuyor…"), async ct =>
                new SchemaSnapshot { Name = name, TakenAt = DateTime.Now, Schema = await SchemaReader.ReadAsync(k, ct) }.Save(path))) return;
        AddSnapshotEnvironment(name, path);
        Status = L.F($"Anlık görüntü kaydedildi: {Path.GetFileName(path)}");
    }

    [RelayCommand]
    async Task OpenSnapshot()
    {
        if (Workspace is not { } w || await Dialogs.PickOpen(L.T("Anlık görüntü aç"), SchemaSnapshot.Extension) is not { } path) return;
        SchemaSnapshot? s = null;
        if (!await Run(L.T("Anlık görüntü okunuyor…"), _ => { s = SchemaSnapshot.Load(path, w.Engine); return Task.CompletedTask; })) return;
        AddSnapshotEnvironment(s!.Name, path);
        Status = L.F($"{s.Name} eklendi");
    }

    void AddSnapshotEnvironment(string name, string path)
    {
        var vm = new EnvironmentVm(new() { Name = name, Host = "", SnapshotFile = Path.GetRelativePath(WorkspaceFolder!, path) }, Workspace!.Engine);
        Environments.Add(vm);
        Source ??= vm;
        if (Target == null && Source != vm) Target = vm;
        Overview.Clear();
        Ef.Clear();
        Save();
    }

    public async Task SaveReport(string kind, Func<string> html)
    {
        if (await Dialogs.PickSave(L.T("Raporu kaydet"), $"{Workspace!.Name} {kind} {DateTime.Now:yyyy-MM-dd}", ".html") is not { } path) return;
        if (!await Run(L.T("Rapor yazılıyor…"), ct => File.WriteAllTextAsync(path, html(), ct))) return;
        Status = L.F($"Rapor kaydedildi: {Path.GetFileName(path)}");
        await Dialogs.OpenFile(path);
    }

    static string GuideFile => Path.Combine(AppContext.BaseDirectory, "docs", "html", "KULLANIM.html");
    public static bool HasGuide => File.Exists(GuideFile);
    [RelayCommand] Task OpenGuide() => Dialogs.OpenFile(GuideFile);

    [RelayCommand]
    async Task RemoveEnvironment(EnvironmentVm env)
    {
        if (!await Dialogs.Confirm(L.T("Ortamı kaldır"), L.F($"'{env.Name}' bu workspace'ten kaldırılsın mı? Veritabanına dokunulmaz."), L.T("Kaldır"))) return;
        Environments.Remove(env);
        _passwords.Forget(env.Config.Id);
        if (Source == env) Source = null;
        if (Target == env) Target = null;
        Overview.Clear();
        Ef.Clear();
        Save();
    }

    void StorePassword(EnvironmentAnswer a)
    {
        if (a.Env.UseWindowsAuth) _passwords.Forget(a.Env.Id);
        else if (a.Password != null) _passwords.Set(a.Env.Id, a.Password, a.Remember);
    }

    async Task<TestResult> TestConnection(EnvironmentConfig env, string? password)
    {
        try
        {
            var k = DbConnector.From(Workspace!.Engine, env, password ?? _passwords.Get(env.Id));
            var info = await Task.Run(() => DbDiscovery.ReadAsync(k));
            return new(L.F($"✓ Bağlandı\n{info.Details}"));
        }
        catch (Exception e) { return new($"✗ {e.Message}", Explain(L.T("Bağlantıyı dene"), e.Message)); }
    }

    [RelayCommand] void Swap() => (Source, Target) = (Target, Source);
    [RelayCommand] void Cancel() => _cts?.Cancel();

    /// <summary>null: kullanıcı parola girmekten vazgeçti.</summary>
    public async Task<DbConnector?> Connect(EnvironmentVm env)
    {
        string? password = null;
        if (env.IsServer && !env.Config.UseWindowsAuth && (password = _passwords.Get(env.Config.Id)) == null)
        {
            if (await Dialogs.AskPassword(env.Config) is not { } a) return null;
            _passwords.Set(env.Config.Id, password = a.Password, a.Remember);
        }
        return DbConnector.From(Workspace!.Engine, env.Config, password, WorkspaceFolder);
    }

    public async Task<(EnvironmentVm env, DbConnector k)[]?> ConnectPair()
    {
        if (Source is not { } s || Target is not { } t) { await Dialogs.Message(L.T("Ortam seç"), L.T("Önce kaynak ve hedef ortamı seç.")); return null; }
        if (s == t) { await Dialogs.Message(L.T("Aynı ortam"), L.T("Kaynak ve hedef farklı olmalı.")); return null; }
        if (await Connect(s) is not { } a || await Connect(t) is not { } b) return null;
        return [(s, a), (t, b)];
    }

    /// <summary>Uzun işi arka planda çalıştırır; hatayı tek yerde gösterir.</summary>
    public async Task<bool> Run(string text, Func<CancellationToken, Task> work)
    {
        if (IsBusy) return false;
        IsBusy = true;
        Status = text;
        _cts = new();
        try
        {
            var ct = _cts.Token;
            await Task.Run(() => work(ct), ct);
            return true;
        }
        catch (Exception) when (_cts.IsCancellationRequested) { Status = L.T("İptal edildi"); return false; }
        catch (Exception e)
        {
            Status = L.T("Hata oluştu");
            await Dialogs.Error(e.Message, Explain(text, e.Message));
            return false;
        }
        finally { IsBusy = false; _cts.Dispose(); _cts = null; }
    }

    /// <summary>Önizleme → onay (prod'da ad yazarak) → uygulama. Uygulandıysa true.</summary>
    public async Task<bool> Deploy(string title, DeployScript script, string source, EnvironmentVm target, DbConnector k, Func<CancellationToken, Task> before, Func<CancellationToken, Task>? after = null)
    {
        if (script.IsEmpty) { await Dialogs.Message(L.T("Seçim yok"), L.T("Aktarılacak bir değişiklik seçilmedi.")); return false; }
        var heading = $"{title}: {source} → {target.Name}";
        if (!await Dialogs.PreviewScript(heading, script, target.Name, target.IsProduction, target.IsServer, Ask(() => AiPrompts.Summary(heading, script, target.IsProduction))) || target.IsSnapshot) return false;
        var text = L.F($"{script.Statements.Count + script.PreStatements.Count} ifade '{target.Name}' ortamında çalıştırılacak:\n{target.Address}");
        if (target.IsProduction ? !await Dialogs.ConfirmProduction(target.Name, text) : !await Dialogs.Confirm(L.T("Değişiklikleri uygula"), text, L.T("Uygula"))) return false;
        var progress = new Progress<(int done, int total)>(p => { if (IsBusy) Status = $"{target.Name}: {p.done}/{p.total}"; });
        var ok = await Run(L.F($"{target.Name} güncelleniyor…"), async ct =>
        {
            await before(ct);
            await script.ExecuteAsync(k, progress, ct);
        });
        // Yarıda kalan MySQL aktarımında uygulanmış ifadeler için de geri alma dosyası gerekir.
        if (!ok && !script.IsAtomic && after != null) await Run(L.T("Geri alma script'i hazırlanıyor…"), after);
        if (!ok) return false;
        if (after != null) await Run(L.T("Geri alma script'i hazırlanıyor…"), after);
        Status = L.F($"{target.Name} güncellendi. Geri alma dosyaları: {AppPaths.Backups}");
        return true;
    }

    public static string BackupPath(EnvironmentVm target, string kind, string ext)
    {
        Directory.CreateDirectory(AppPaths.Backups);
        var name = string.Concat($"{target.Name}_{target.Config.Database}".Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_'));
        return Path.Combine(AppPaths.Backups, $"{DateTime.Now:yyyyMMdd-HHmmss}_{name}_{kind}{ext}");
    }
}
