using DbComparer.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbComparer.Core.Connections;
using DbComparer.Core.Ef;
using DbComparer.Core.Migrations;
using DbComparer.Core.Reports;
using DbComparer.Core.Schema;

namespace DbComparer.App.ViewModels;

public enum CellTone { None, Good, Bad, Mid }
public sealed record StatusCell(string Text, CellTone Tone)
{
    public bool IsGood => Tone == CellTone.Good;
    public bool IsBad => Tone == CellTone.Bad;
    public bool IsMid => Tone == CellTone.Mid;
}
public sealed record MatrixRow(string Kind, string Name, IReadOnlyList<StatusCell> Cells)
{
    public ObjectKey? Key { get; init; }
}
public sealed record EnvironmentCard(EnvironmentVm Env, string Text, bool IsSame, bool IsError);
/// <summary>Akıştaki bir ortam. Result null: referansın kendisi ya da henüz karşılaştırılmadı.</summary>
public sealed record StageVm(EnvironmentVm Env, bool IsFirst, bool IsReference, EnvironmentCard? Result)
{
    public string Text => IsReference ? L.T("Referans") : Result?.Text ?? L.T("Karşılaştırılmadı");
    public bool IsSame => Result?.IsSame == true;
    public bool IsPlain => Result == null;
    public bool IsError => Result?.IsError == true;
    /// <summary>Anlık görüntü yayın akışının parçası değildir.</summary>
    public bool ShowArrow => !IsFirst && !Env.IsSnapshot;
    public bool CanOpen => !IsReference && !IsSame;
}

/// <summary>Tüm ortamların kaynağa göre durumu tek tabloda.</summary>
public sealed partial class OverviewViewModel(MainViewModel main) : ObservableObject
{
    [ObservableProperty] List<EnvironmentCard> _cards = [];
    [ObservableProperty] List<MatrixRow> _rows = [];
    [ObservableProperty] List<string> _columns = [];
    static string Intro => L.T("Kaynak ortam referans alınır; diğer tüm ortamlar onunla karşılaştırılır.");
    [ObservableProperty] string _summary = Intro;
    [ObservableProperty] List<StageVm> _stages = [];
    EnvironmentVm? _reference;
    List<ReportTarget> _report = [];
    [ObservableProperty] bool _hasResult;
    public bool CanSchedule => OperatingSystem.IsWindows();

    /// <summary>Farklı ana sürümler, dev'de çalışan SQL'in prod'da çalışmamasına yol açabilir.</summary>
    public string VersionNote
    {
        get
        {
            var known = main.Environments.Where(e => e.Info != null).ToList();
            return known.Select(e => (e.Info!.IsAzure, e.Info.Major)).Distinct().Count() > 1
                ? L.F($"Sunucu sürümleri farklı: {string.Join(", ", known.Select(e => $"{e.Name} {e.Info!.Product}"))}") : "";
        }
    }
    public MainViewModel Main => main;

    public void Clear()
    {
        (Cards, Rows, Columns, Summary, _reference) = ([], [], [], Intro, null);
        (_report, HasResult) = ([], false);
        Refresh();
    }

    /// <summary>Sonuç varsa referans, o karşılaştırmanın kaynağıdır; kaynak sonradan değişse bile.</summary>
    public void Refresh()
    {
        Stages = [.. main.Environments.Select((e, i) => new StageVm(e, i == 0, e == (_reference ?? main.Source), Cards.FirstOrDefault(c => c.Env == e)))];
        OnPropertyChanged(nameof(VersionNote));
    }

    [RelayCommand]
    public async Task Compare()
    {
        if (main.Source is not { } source || main.Environments.Count < 2) { await main.Dialogs.Message(L.T("Ortam seç"), L.T("Kaynak ortamı seç; workspace'te en az iki ortam olmalı.")); return; }
        var envs = main.Environments.Where(e => e != source).ToList();
        if (await main.Connect(source) is not { } sk) return;
        var conns = new List<(EnvironmentVm env, DbConnector k)>();
        foreach (var e in envs)
            if (await main.Connect(e) is { } k) conns.Add((e, k));
        var options = main.Schema.Options();
        (EnvironmentVm env, SchemaComparison? cmp, string? error)[] r = [];
        var infos = new System.Collections.Concurrent.ConcurrentDictionary<EnvironmentVm, DbInfo>();
        if (!await main.Run(L.T("Tüm ortamlar okunuyor…"), async ct =>
            {
                var s = await SchemaReader.ReadAsync(sk, ct);
                if (source is { Info: null, IsSnapshot: false }) infos[source] = await DbDiscovery.ReadAsync(sk, ct);
                r = await Task.WhenAll(conns.Select(async c =>
                {
                    try
                    {
                        if (c.env is { Info: null, IsSnapshot: false }) infos[c.env] = await DbDiscovery.ReadAsync(c.k, ct);
                        return (c.env, (SchemaComparison?)SchemaComparer.Compare(s, await SchemaReader.ReadAsync(c.k, ct), options), (string?)null);
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested) { return (c.env, null, e.Message); }
                }));
            })) return;
        Cards = [.. r.Select(x => new EnvironmentCard(x.env, x.error ?? (x.cmp!.Diffs.Count == 0 ? L.T("Kaynakla aynı") : L.F($"{x.cmp.Diffs.Count} nesne farklı")), x.cmp?.Diffs.Count == 0, x.error != null))];
        foreach (var (e, i) in infos) (e.Info, e.DiscoveryError) = (i, null);
        _reference = source;
        (_report, HasResult) = ([.. r.Select(x => new ReportTarget(x.env.Name, x.env.IsProduction, x.cmp, x.error))], true);
        Refresh();
        var maps = r.Select(x => x.cmp?.Diffs.ToDictionary(d => d.Key)).ToList();
        Columns = [.. r.Select(x => x.env.Name)];
        Rows = [.. maps.Where(m => m != null).SelectMany(m => m!.Keys).Distinct().OrderBy(k => k.Kind).ThenBy(k => k.ToString(), StringComparer.Ordinal)
            .Select(k => new MatrixRow(Texts.Kind(k.Kind), k.ToString(), [.. maps.Select((m, i) => m == null ? new StatusCell(L.T("okunamadı"), CellTone.None)
                : !m.TryGetValue(k, out var d) ? new StatusCell(L.T("aynı"), CellTone.Good)
                : d.State switch
                {
                    DiffState.OnlyInSource => new StatusCell(L.T("yok"), CellTone.Bad),
                    DiffState.OnlyInTarget => new StatusCell(L.T("yalnızca burada"), CellTone.Mid),
                    _ => new StatusCell(L.F($"{d.Changes.Count} fark"), CellTone.Mid),
                })]) { Key = k })];
        Summary = Rows.Count == 0 ? L.F($"Okunabilen tüm ortamlar {source.Name} ile aynı.") : L.F($"Referans: {source.Name} · en az bir ortamda farklı {Rows.Count} nesne");
        main.Status = L.T("Ortam özeti hazır");
    }

    [RelayCommand]
    Task Report() => _reference is { } r ? main.SaveReport("ozet", () => HtmlReport.Schema(main.Workspace!.Name, r.Name, _report)) : Task.CompletedTask;

    /// <summary>Kaynak ortamı referans alan kontrolü Windows Görev Zamanlayıcı'ya ekler ya da kaldırır.</summary>
    [RelayCommand]
    public async Task Schedule()
    {
        if (main.Workspace is not { } w || main.Source is not { } source || main.Environments.Count < 2) { await main.Dialogs.Message(L.T("Ortam seç"), L.T("Kaynak ortamı seç; workspace'te en az iki ortam olmalı.")); return; }
        var exists = false;
        if (!await main.Run(L.T("Zamanlanmış kontrol okunuyor…"), async _ => exists = await CheckTask.ExistsAsync(w.Id))) return;
        var missing = main.Environments.Where(e => !e.IsSnapshot && !e.Config.UseWindowsAuth && !main.Passwords.IsPersisted(e.Config.Id)).Select(e => e.Name).ToList();
        main.Status = L.T("Hazır");
        if (await main.Dialogs.Schedule(source.Name, exists, missing) is not { } a) return;
        if (!await main.Run(L.T("Zamanlanmış kontrol kaydediliyor…"), _ => a.Schedule is { } s ? CheckTask.CreateAsync(w.Id, s, main.WorkspacePath!, source.Config.Id) : CheckTask.DeleteAsync(w.Id))) return;
        main.Status = a.Schedule == null ? L.T("Zamanlanmış kontrol kaldırıldı") : L.F($"Zamanlandı. Raporlar: {ScheduledCheck.Folder}");
    }

    [RelayCommand]
    async Task Open(EnvironmentVm env)
    {
        main.Target = env;
        main.SelectedTab = 1;
        await main.Schema.Compare();
    }
}

public sealed class DriftVm(string environment, ObjectDiff diff)
{
    public string Environment => environment;
    public ObjectKey Key => diff.Key;
    public string Name => Key.ToString();
    public string Kind => Texts.Kind(diff.Key.Kind);
    public string State => diff.State switch { DiffState.OnlyInTarget => L.T("Elle eklenmiş"), DiffState.OnlyInSource => L.T("Elle silinmiş"), _ => L.T("Elle değiştirilmiş") };
    public bool IsAdded => diff.State == DiffState.OnlyInTarget;
    public bool IsRemoved => diff.State == DiffState.OnlyInSource;
    /// <summary>Şema ekranındaki ifadeler "hedefi düzelt" yönündedir; burada ortamda ne bulunduğu anlatılır.</summary>
    public string Details => diff.State != DiffState.Different ? "" : string.Join("\n", diff.Changes.Select(c => "• " + c.Type switch
    {
        ChangeType.AddColumn => L.F($"Kolon silinmiş: {c.SourceColumn!.Name}"),
        ChangeType.DropColumn => L.F($"Kolon eklenmiş: {c.TargetColumn!.Name} ({c.TargetColumn.Type})"),
        ChangeType.AlterColumn => L.F($"Kolon değiştirilmiş: {c.SourceColumn!.Name}"),
        ChangeType.AddConstraint => L.F($"Kısıt silinmiş: {c.SourceConstraint!.Name}"),
        ChangeType.DropConstraint => L.F($"Kısıt eklenmiş: {c.TargetConstraint!.Name}"),
        ChangeType.ReplaceConstraint => L.F($"Kısıt değiştirilmiş: {c.SourceConstraint!.Name}"),
        ChangeType.AddIndex => L.F($"Index silinmiş: {c.SourceIndex!.Name}"),
        ChangeType.DropIndex => L.F($"Index eklenmiş: {c.TargetIndex!.Name}"),
        ChangeType.ReplaceIndex => L.F($"Index değiştirilmiş: {c.SourceIndex!.Name}"),
        ChangeType.ReplaceObject => L.T("Tanım değiştirilmiş"),
        _ => c.Description,
    }));
    public bool HasDetails => Details != "";
    public List<DiffLine> Lines => DiffLine.Build(diff.SourceSql, diff.TargetSql);
}

public sealed partial class EfViewModel(MainViewModel main) : ObservableObject
{
    [ObservableProperty] List<MatrixRow> _rows = [];
    [ObservableProperty] List<string> _columns = [];
    [ObservableProperty] string _summary = L.T("EF Core, Flyway ve Liquibase migration'larının hangi ortamda uygulandığını gösterir. Salt okunurdur.");
    [ObservableProperty] string _notes = "";
    [ObservableProperty] List<DriftVm> _drifts = [];
    [ObservableProperty] DriftVm? _selectedDrift;
    [ObservableProperty] string _driftSummary = "";
    [ObservableProperty] string _driftNotes = "";
    [ObservableProperty] int _view;
    public MainViewModel Main => main;

    public string Context
    {
        get => main.Workspace?.EfContext ?? "";
        set { if (main.Workspace is not { } w || Context == value) return; w.EfContext = string.IsNullOrWhiteSpace(value) ? null : value.Trim(); main.Save(); OnPropertyChanged(); }
    }

    /// <summary>Prod sunucusunda geçici veritabanı açılmaz.</summary>
    public List<EnvironmentVm> ShadowServers => [.. main.Environments.Where(e => e is { IsProduction: false, IsSnapshot: false })];
    public EnvironmentVm? ShadowServer
    {
        get => ShadowServers.FirstOrDefault(e => e.Config.Id == main.Workspace?.EfShadowEnvironment) ?? ShadowServers.FirstOrDefault();
        set { if (value == null || main.Workspace is not { } w || w.EfShadowEnvironment == value.Config.Id) return; w.EfShadowEnvironment = value.Config.Id; main.Save(); OnPropertyChanged(); }
    }
    public string? StartupPath => main.Workspace?.EfStartupPath is { } p ? Path.GetFullPath(p, main.WorkspaceFolder!) : null;

    /// <summary>Workspace farklı makinelerde açılabildiği için yol, dosyaya göre göreli saklanır.</summary>
    public string? ProjectPath => main.Workspace?.EfProjectPath is { } p ? Path.GetFullPath(p, main.WorkspaceFolder!) : null;

    public void Clear()
    {
        (Rows, Columns, Notes) = ([], [], "");
        (Drifts, SelectedDrift, DriftSummary, DriftNotes) = ([], null, "", "");
        foreach (var n in new[] { nameof(ProjectPath), nameof(StartupPath), nameof(Context), nameof(ShadowServers), nameof(ShadowServer) }) OnPropertyChanged(n);
    }

    [RelayCommand]
    async Task PickProject()
    {
        if (await main.Dialogs.PickFolder(L.T("EF Core projesinin klasörü")) is not { } f) return;
        main.Workspace!.EfProjectPath = Path.GetRelativePath(main.WorkspaceFolder!, f);
        main.Save();
        Clear();
    }

    [RelayCommand]
    async Task PickStartup()
    {
        if (await main.Dialogs.PickFolder(L.T("Başlangıç projesinin klasörü (API/Web)")) is not { } f) return;
        main.Workspace!.EfStartupPath = Path.GetRelativePath(main.WorkspaceFolder!, f);
        main.Save();
        Clear();
    }

    [RelayCommand]
    void ClearStartup()
    {
        main.Workspace!.EfStartupPath = null;
        main.Save();
        Clear();
    }

    /// <summary>Bekleyen migration'ları yukarıda seçili hedefe uygular.</summary>
    [RelayCommand]
    public async Task ApplyPending()
    {
        if (ProjectPath is not { } folder) { await main.Dialogs.Message(L.T("EF projesi gerekli"), L.T("Bekleyen migration'ların SQL'ini üretebilmek için önce EF proje klasörünü seç.")); return; }
        if (main.Target is not { } target) { await main.Dialogs.Message(L.T("Hedef seç"), L.T("Migration'ların uygulanacağı hedef ortamı seç.")); return; }
        if (await main.Connect(target) is not { } k) return;
        var project = new EfProject(folder, StartupPath, main.Workspace?.EfContext);
        IProgress<string> status = new Progress<string>(x => { if (main.IsBusy) main.Status = x; });
        EfPlan? plan = null;
        if (!await main.Run(L.T("Hazırlanıyor…"), async ct => plan = await EfDeploy.PrepareAsync(project, k, status, ct))) return;
        if (plan!.Pending.Count == 0)
        {
            main.Status = L.F($"{target.Name}: bekleyen migration yok");
            await main.Dialogs.Message(L.T("Güncel"), L.F($"'{target.Name}' ortamında bekleyen migration yok."));
            return;
        }
        var ok = await main.Deploy(L.T("Migration uygulama"), plan.Script, L.F($"{plan.Pending.Count} bekleyen migration"), target, k, async ct =>
        {
            await EfDeploy.EnsureUnchangedAsync(plan, k, ct);
            plan.Undo?.Save(MainViewModel.BackupPath(target, "migration-geri-al", ".sql"), L.T("Migration geri alma"));
        });
        if (!ok) return;
        var done = main.Status;
        main.ClearResults(); // şema değişti, eski karşılaştırmalar geçersiz
        main.Overview.Clear();
        (Drifts, SelectedDrift, DriftSummary, DriftNotes) = ([], null, "", "");
        await Check();
        main.Status = done;
    }

    [RelayCommand]
    public async Task CheckDrift()
    {
        if (ProjectPath is not { } folder) { await main.Dialogs.Message(L.T("EF projesi gerekli"), L.T("Migration'lardan geçici veritabanı kurabilmek için önce EF proje klasörünü seç.")); return; }
        if (ShadowServer is not { } server) { await main.Dialogs.Message(L.T("Sunucu gerekli"), L.T("Geçici veritabanı için prod olmayan bir ortam ekle.")); return; }
        if (!await main.Dialogs.Confirm(L.T("Elle yapılmış değişiklikleri ara"),
                L.F($"EF projesi derlenip çalıştırılacak:\n{folder}\n\n'{server.Name}' sunucusunda ({server.Config.Host}) geçici bir veritabanı açılıp iş bitince silinecek. Ortam veritabanları yalnızca okunur."), L.T("Başlat"))) return;
        if (await main.Connect(server) is not { } sk) return;
        var conns = new List<(string name, DbConnector k)>();
        foreach (var e in main.Environments.Where(e => !e.IsSnapshot))
            if (await main.Connect(e) is { } k) conns.Add((e.Name, k));
        var project = new EfProject(folder, StartupPath, main.Workspace?.EfContext);
        var options = new CompareOptions { IgnoreWhitespace = main.Schema.IgnoreWhitespace, IgnoreCollation = main.Schema.IgnoreCollation };
        IProgress<string> status = new Progress<string>(x => { if (main.IsBusy) main.Status = x; });
        List<EfDriftResult> r = [];
        if (!await main.Run(L.T("Hazırlanıyor…"), async ct => r = await EfDrift.CheckAsync(project, sk, conns, options, status, ct))) return;
        Drifts = [.. conns.Zip(r).SelectMany(x => x.Second.Diffs.Select(d => new DriftVm(x.First.name, d)))];
        SelectedDrift = Drifts.FirstOrDefault();
        DriftNotes = string.Join("\n", conns.Zip(r).SelectMany(x => (x.Second.Error is { } e ? [e] : x.Second.Notes).Select(n => $"{x.First.name}: {n}")));
        DriftSummary = string.Join(" · ", conns.Zip(r).Select(x => $"{x.First.name}: {(x.Second.Error != null ? L.T("denetlenemedi") : x.Second.Diffs.Count == 0 ? L.T("temiz") : L.F($"{x.Second.Diffs.Count} elle değişiklik"))}"));
        View = 1;
        main.Status = L.T("Elle değişiklik denetimi bitti");
    }

    [RelayCommand]
    public async Task Check()
    {
        var conns = new List<(EnvironmentVm env, DbConnector k)>();
        foreach (var e in main.Environments.Where(e => !e.IsSnapshot))
            if (await main.Connect(e) is { } k) conns.Add((e, k));
        if (conns.Count == 0) return;
        var folder = ProjectPath;
        HashSet<string>? code = null;
        (EfHistory? ef, List<MigrationHistory> other, string? error)[] r = [];
        if (!await main.Run(L.T("Migration geçmişi okunuyor…"), async ct =>
            {
                if (folder != null) code = EfMigrations.ScanProject(folder, main.Workspace?.EfContext);
                r = await Task.WhenAll(conns.Select(async c =>
                {
                    try { return (await EfMigrations.ReadHistoryAsync(c.k, ct), await MigrationHistories.ReadAsync(c.k, ct), (string?)null); }
                    catch (Exception e) when (!ct.IsCancellationRequested) { return (null, new List<MigrationHistory>(), e.Message); }
                }));
            })) return;
        var ef = EfMigrations.Compare(code, [.. r.Select(x => x.ef)]);
        var other = MigrationHistories.Compare([.. r.Select(x => x.other)]);
        var tools = Enum.GetValues<MigrationTool>().Where(t => r.Any(x => x.other.Any(h => h.Tool == t))).ToList();
        var usesEf = code != null || r.Any(x => x.ef != null);
        Columns = [.. code == null ? Array.Empty<string>() : [L.T("Kod")], .. conns.Select(c => c.env.Name), L.T("Durum")];
        StatusCell none = new("–", CellTone.None);
        StatusCell Mark(bool? b) => b switch { true => new("✓", CellTone.Good), false => new(L.T("bekliyor"), CellTone.Mid), _ => none };
        StatusCell Cell(MigrationCell? c) => c switch
        {
            null => none,
            { State: AppliedState.Failed } => new(L.T("hata"), CellTone.Bad),
            { State: AppliedState.Missing } => new(L.T("yok"), CellTone.Mid),
            { Different: true } => new(L.T("farklı"), CellTone.Bad),
            { State: AppliedState.Baseline } => new("baseline", CellTone.None),
            { State: AppliedState.MarkedRan } => new("mark_ran", CellTone.None),
            _ => new("✓", CellTone.Good),
        };
        Rows = [
            .. ef.Select(x => new MatrixRow("EF Core", x.Id, [
                .. code == null ? Array.Empty<StatusCell>() : [x.InCode == true ? new("✓", CellTone.Good) : new(L.T("yok"), CellTone.Bad)],
                .. x.Applied.Select(Mark),
                new(x.Note, x.State switch { EfRowState.Synced => CellTone.Good, EfRowState.Pending => CellTone.Mid, _ => CellTone.Bad })])),
            .. other.Select(x => new MatrixRow(x.Tool.ToString(), x.Name, [
                .. code == null ? Array.Empty<StatusCell>() : [none],
                .. x.Cells.Select(Cell),
                new(x.Note, x.State switch { MigrationRowState.Synced => CellTone.Good, MigrationRowState.Missing => CellTone.Mid, _ => CellTone.Bad })]))];
        // Yalnızca kullanılan araçların eksik tablosu söylenir.
        IEnumerable<string> Remarks(string env, EfHistory? h, List<MigrationHistory> o, string? error)
        {
            if (error != null) { yield return $"{env}: {error}"; yield break; }
            if (usesEf && h == null) yield return L.F($"{env}: {EfMigrations.HistoryTable} tablosu yok");
            foreach (var t in tools.Where(t => o.All(x => x.Tool != t))) yield return L.F($"{env}: {t} geçmişi yok");
            foreach (var x in o) if (x.Baseline is { } b) yield return L.F($"{env}: {x.Tool} baseline sürümü {b}; öncekiler uygulanmış sayılır");
        }
        Notes = string.Join("\n", conns.Zip(r).SelectMany(x => Remarks(x.First.env.Name, x.Second.ef, x.Second.other, x.Second.error)));
        int N(EfRowState s) => ef.Count(x => x.State == s);
        var parts = new List<string>();
        if (ef.Count > 0) parts.Add((tools.Count > 0 ? "EF Core: " : "") + L.F($"{ef.Count} migration · {N(EfRowState.Pending)} bekleyen · {N(EfRowState.OutOfOrder)} atlanmış") + (code == null ? "" : L.F($" · {N(EfRowState.MissingInCode)} kodda yok")));
        foreach (var t in tools)
        {
            int M(MigrationRowState s) => other.Count(x => x.Tool == t && x.State == s);
            parts.Add(L.F($"{t}: {other.Count(x => x.Tool == t)} migration · {M(MigrationRowState.Missing)} eksik · {M(MigrationRowState.Skipped)} atlanmış · {M(MigrationRowState.Different)} farklı · {M(MigrationRowState.Failed)} hatalı"));
        }
        Summary = parts.Count == 0 ? L.T("Hiç migration bulunamadı.") : string.Join("\n", parts);
        View = 0;
        main.Status = L.T("Migration kontrolü bitti");
    }
}
