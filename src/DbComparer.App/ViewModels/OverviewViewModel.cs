using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbComparer.Core.Connections;
using DbComparer.Core.Ef;
using DbComparer.Core.Schema;

namespace DbComparer.App.ViewModels;

public enum CellTone { None, Good, Bad, Mid }
public sealed record StatusCell(string Text, CellTone Tone)
{
    public bool IsGood => Tone == CellTone.Good;
    public bool IsBad => Tone == CellTone.Bad;
    public bool IsMid => Tone == CellTone.Mid;
}
public sealed record MatrixRow(string Kind, string Name, IReadOnlyList<StatusCell> Cells);
public sealed record EnvironmentCard(EnvironmentVm Env, string Text, bool IsSame, bool IsError);

/// <summary>Tüm ortamların kaynağa göre durumu tek tabloda.</summary>
public sealed partial class OverviewViewModel(MainViewModel main) : ObservableObject
{
    [ObservableProperty] List<EnvironmentCard> _cards = [];
    [ObservableProperty] List<MatrixRow> _rows = [];
    [ObservableProperty] List<string> _columns = [];
    [ObservableProperty] string _summary = "Kaynak ortam referans alınır; diğer tüm ortamlar onunla karşılaştırılır.";
    public MainViewModel Main => main;

    public void Clear() => (Cards, Rows, Columns) = ([], [], []);

    [RelayCommand]
    public async Task Compare()
    {
        if (main.Source is not { } source || main.Environments.Count < 2) { await main.Dialogs.Message("Ortam seç", "Kaynak ortamı seç; workspace'te en az iki ortam olmalı."); return; }
        var envs = main.Environments.Where(e => e != source).ToList();
        if (await main.Connect(source) is not { } sk) return;
        var conns = new List<(EnvironmentVm env, DbConnector k)>();
        foreach (var e in envs)
            if (await main.Connect(e) is { } k) conns.Add((e, k));
        var options = new CompareOptions { IgnoreWhitespace = main.Schema.IgnoreWhitespace, IgnoreCollation = main.Schema.IgnoreCollation };
        (EnvironmentVm env, SchemaComparison? cmp, string? error)[] r = [];
        if (!await main.Run("Tüm ortamlar okunuyor…", async ct =>
            {
                var s = await SchemaReader.ReadAsync(sk, ct);
                r = await Task.WhenAll(conns.Select(async c =>
                {
                    try { return (c.env, (SchemaComparison?)SchemaComparer.Compare(s, await SchemaReader.ReadAsync(c.k, ct), options), (string?)null); }
                    catch (Exception e) when (!ct.IsCancellationRequested) { return (c.env, null, e.Message); }
                }));
            })) return;
        Cards = [.. r.Select(x => new EnvironmentCard(x.env, x.error ?? (x.cmp!.Diffs.Count == 0 ? "Kaynakla aynı" : $"{x.cmp.Diffs.Count} nesne farklı"), x.cmp?.Diffs.Count == 0, x.error != null))];
        var maps = r.Select(x => x.cmp?.Diffs.ToDictionary(d => d.Key)).ToList();
        Columns = [.. r.Select(x => x.env.Name)];
        Rows = [.. maps.Where(m => m != null).SelectMany(m => m!.Keys).Distinct().OrderBy(k => k.Kind).ThenBy(k => k.ToString(), StringComparer.Ordinal)
            .Select(k => new MatrixRow(Texts.Kind(k.Kind), k.ToString(), [.. maps.Select((m, i) => m == null ? new StatusCell("okunamadı", CellTone.None)
                : !m.TryGetValue(k, out var d) ? new StatusCell("aynı", CellTone.Good)
                : d.State switch
                {
                    DiffState.OnlyInSource => new StatusCell("yok", CellTone.Bad),
                    DiffState.OnlyInTarget => new StatusCell("yalnızca burada", CellTone.Mid),
                    _ => new StatusCell($"{d.Changes.Count} fark", CellTone.Mid),
                })]))];
        Summary = Rows.Count == 0 ? $"Okunabilen tüm ortamlar {source.Name} ile aynı." : $"Referans: {source.Name} · en az bir ortamda farklı {Rows.Count} nesne";
        main.Status = "Ortam özeti hazır";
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
    public string Name => diff.Key.ToString();
    public string Kind => Texts.Kind(diff.Key.Kind);
    public string State => diff.State switch { DiffState.OnlyInTarget => "Elle eklenmiş", DiffState.OnlyInSource => "Elle silinmiş", _ => "Elle değiştirilmiş" };
    public bool IsAdded => diff.State == DiffState.OnlyInTarget;
    public bool IsRemoved => diff.State == DiffState.OnlyInSource;
    /// <summary>Şema ekranındaki ifadeler "hedefi düzelt" yönündedir; burada ortamda ne bulunduğu anlatılır.</summary>
    public string Details => diff.State != DiffState.Different ? "" : string.Join("\n", diff.Changes.Select(c => "• " + c.Type switch
    {
        ChangeType.AddColumn => $"Kolon silinmiş: {c.SourceColumn!.Name}",
        ChangeType.DropColumn => $"Kolon eklenmiş: {c.TargetColumn!.Name} ({c.TargetColumn.Type})",
        ChangeType.AlterColumn => $"Kolon değiştirilmiş: {c.SourceColumn!.Name}",
        ChangeType.AddConstraint => $"Kısıt silinmiş: {c.SourceConstraint!.Name}",
        ChangeType.DropConstraint => $"Kısıt eklenmiş: {c.TargetConstraint!.Name}",
        ChangeType.ReplaceConstraint => $"Kısıt değiştirilmiş: {c.SourceConstraint!.Name}",
        ChangeType.AddIndex => $"Index silinmiş: {c.SourceIndex!.Name}",
        ChangeType.DropIndex => $"Index eklenmiş: {c.TargetIndex!.Name}",
        ChangeType.ReplaceIndex => $"Index değiştirilmiş: {c.SourceIndex!.Name}",
        ChangeType.ReplaceObject => "Tanım değiştirilmiş",
        _ => c.Description,
    }));
    public bool HasDetails => Details != "";
    public List<DiffLine> Lines => DiffLine.Build(diff.SourceSql, diff.TargetSql);
}

public sealed partial class EfViewModel(MainViewModel main) : ObservableObject
{
    [ObservableProperty] List<MatrixRow> _rows = [];
    [ObservableProperty] List<string> _columns = [];
    [ObservableProperty] string _summary = "Her ortama hangi migration'ların uygulandığını gösterir. Salt okunurdur.";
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
    public List<EnvironmentVm> ShadowServers => [.. main.Environments.Where(e => !e.IsProduction)];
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
        if (await main.Dialogs.PickFolder("EF Core projesinin klasörü") is not { } f) return;
        main.Workspace!.EfProjectPath = Path.GetRelativePath(main.WorkspaceFolder!, f);
        main.Save();
        Clear();
    }

    [RelayCommand]
    async Task PickStartup()
    {
        if (await main.Dialogs.PickFolder("Başlangıç projesinin klasörü (API/Web)") is not { } f) return;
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
        if (ProjectPath is not { } folder) { await main.Dialogs.Message("EF projesi gerekli", "Bekleyen migration'ların SQL'ini üretebilmek için önce EF proje klasörünü seç."); return; }
        if (main.Target is not { } target) { await main.Dialogs.Message("Hedef seç", "Migration'ların uygulanacağı hedef ortamı seç."); return; }
        if (await main.Connect(target) is not { } k) return;
        var project = new EfProject(folder, StartupPath, main.Workspace?.EfContext);
        IProgress<string> status = new Progress<string>(x => { if (main.IsBusy) main.Status = x; });
        EfPlan? plan = null;
        if (!await main.Run("Hazırlanıyor…", async ct => plan = await EfDeploy.PrepareAsync(project, k, status, ct))) return;
        if (plan!.Pending.Count == 0)
        {
            main.Status = $"{target.Name}: bekleyen migration yok";
            await main.Dialogs.Message("Güncel", $"'{target.Name}' ortamında bekleyen migration yok.");
            return;
        }
        var ok = await main.Deploy("Migration uygulama", plan.Script, $"{plan.Pending.Count} bekleyen migration", target, k, async ct =>
        {
            await EfDeploy.EnsureUnchangedAsync(plan, k, ct);
            plan.Undo?.Save(MainViewModel.BackupPath(target, "migration-geri-al", ".sql"), "Migration geri alma");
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
        if (ProjectPath is not { } folder) { await main.Dialogs.Message("EF projesi gerekli", "Migration'lardan geçici veritabanı kurabilmek için önce EF proje klasörünü seç."); return; }
        if (ShadowServer is not { } server) { await main.Dialogs.Message("Sunucu gerekli", "Geçici veritabanı için prod olmayan bir ortam ekle."); return; }
        if (!await main.Dialogs.Confirm("Elle yapılmış değişiklikleri ara",
                $"EF projesi derlenip çalıştırılacak:\n{folder}\n\n'{server.Name}' sunucusunda ({server.Config.Host}) geçici bir veritabanı açılıp iş bitince silinecek. Ortam veritabanları yalnızca okunur.", "Başlat")) return;
        if (await main.Connect(server) is not { } sk) return;
        var conns = new List<(string name, DbConnector k)>();
        foreach (var e in main.Environments)
            if (await main.Connect(e) is { } k) conns.Add((e.Name, k));
        var project = new EfProject(folder, StartupPath, main.Workspace?.EfContext);
        var options = new CompareOptions { IgnoreWhitespace = main.Schema.IgnoreWhitespace, IgnoreCollation = main.Schema.IgnoreCollation };
        IProgress<string> status = new Progress<string>(x => { if (main.IsBusy) main.Status = x; });
        List<EfDriftResult> r = [];
        if (!await main.Run("Hazırlanıyor…", async ct => r = await EfDrift.CheckAsync(project, sk, conns, options, status, ct))) return;
        Drifts = [.. conns.Zip(r).SelectMany(x => x.Second.Diffs.Select(d => new DriftVm(x.First.name, d)))];
        SelectedDrift = Drifts.FirstOrDefault();
        DriftNotes = string.Join("\n", conns.Zip(r).SelectMany(x => (x.Second.Error is { } e ? [e] : x.Second.Notes).Select(n => $"{x.First.name}: {n}")));
        DriftSummary = string.Join(" · ", conns.Zip(r).Select(x => $"{x.First.name}: {(x.Second.Error != null ? "denetlenemedi" : x.Second.Diffs.Count == 0 ? "temiz" : $"{x.Second.Diffs.Count} elle değişiklik")}"));
        View = 1;
        main.Status = "Elle değişiklik denetimi bitti";
    }

    [RelayCommand]
    public async Task Check()
    {
        var conns = new List<(EnvironmentVm env, DbConnector k)>();
        foreach (var e in main.Environments)
            if (await main.Connect(e) is { } k) conns.Add((e, k));
        if (conns.Count == 0) return;
        var folder = ProjectPath;
        HashSet<string>? code = null;
        (EfHistory? h, string? error)[] r = [];
        if (!await main.Run("Migration geçmişi okunuyor…", async ct =>
            {
                if (folder != null) code = EfMigrations.ScanProject(folder, main.Workspace?.EfContext);
                r = await Task.WhenAll(conns.Select(async c =>
                {
                    try { return (await EfMigrations.ReadHistoryAsync(c.k, ct), (string?)null); }
                    catch (Exception e) when (!ct.IsCancellationRequested) { return (null, e.Message); }
                }));
            })) return;
        var rows = EfMigrations.Compare(code, [.. r.Select(x => x.h)]);
        Columns = [.. code == null ? Array.Empty<string>() : ["Kod"], .. conns.Select(c => c.env.Name), "Durum"];
        StatusCell Mark(bool? b) => b switch { true => new("✓", CellTone.Good), false => new("bekliyor", CellTone.Mid), _ => new("–", CellTone.None) };
        Rows = [.. rows.Select(x => new MatrixRow("Migration", x.Id, [
            .. code == null ? Array.Empty<StatusCell>() : [x.InCode == true ? new("✓", CellTone.Good) : new("yok", CellTone.Bad)],
            .. x.Applied.Select(Mark),
            new(x.Note, x.State switch { EfRowState.Synced => CellTone.Good, EfRowState.Pending => CellTone.Mid, _ => CellTone.Bad })]))];
        Notes = string.Join("\n", conns.Zip(r, (c, x) => x.error != null ? $"{c.env.Name}: {x.error}" : x.h == null ? $"{c.env.Name}: {EfMigrations.HistoryTable} tablosu yok" : null).Where(x => x != null));
        int N(EfRowState s) => rows.Count(x => x.State == s);
        Summary = rows.Count == 0 ? "Hiç migration bulunamadı." : $"{rows.Count} migration · {N(EfRowState.Pending)} bekleyen · {N(EfRowState.OutOfOrder)} atlanmış" + (code == null ? "" : $" · {N(EfRowState.MissingInCode)} kodda yok");
        View = 0;
        main.Status = "Migration kontrolü bitti";
    }
}
