using DbComparer.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbComparer.Core.Connections;
using DbComparer.Core.Data;
using DbComparer.Core.Reports;
using DbComparer.Core.Schema;
using DbComparer.Core.Workspaces;

namespace DbComparer.App.ViewModels;

public sealed partial class DataTableVm : ObservableObject
{
    readonly DataViewModel _owner;
    public TableDef Source { get; }
    public TableDef Target { get; }
    public ObjectKey Key => Target.Key;
    public string Name => Key.ToString();
    public string DefaultKey { get; }
    [ObservableProperty] bool _selected;
    [ObservableProperty] string _keyText;
    [ObservableProperty] string _ignoredText;
    [ObservableProperty] string _where;
    [ObservableProperty] string _maskText;
    [ObservableProperty] string _result = "";
    [ObservableProperty] bool _hasError;
    [ObservableProperty] bool _hasDiff;
    public TableDataDiff? Diff { get; set; }

    public DataTableVm(TableDef s, TableDef t, DataTableSettings? saved, DataViewModel owner)
    {
        (Source, Target, _owner) = (s, t, owner);
        var key = DataComparer.DefaultKey(t);
        DefaultKey = key.Count > 0 ? string.Join(", ", key) : L.T("anahtar yok, kolon yaz");
        _selected = saved?.Selected ?? false;
        _keyText = string.Join(", ", saved?.KeyColumns ?? []);
        _ignoredText = string.Join(", ", saved?.IgnoredColumns ?? []);
        _where = saved?.Where ?? "";
        _maskText = saved?.Masks ?? "";
    }

    /// <summary>Var olanlara dokunmadan önerileri ekler.</summary>
    [RelayCommand]
    void SuggestMasks()
    {
        Dictionary<string, MaskKind> now;
        try { now = DataMask.Parse(MaskText); } catch (FormatException) { now = []; }
        foreach (var (c, k) in DataMask.Suggest(Target)) now.TryAdd(c, k);
        if (now.Count == 0) { Result = L.T("Kişisel veriye benzeyen kolon bulunamadı"); return; }
        MaskText = DataMask.Format(now);
    }

    public static List<string> Split(string? s) => [.. (s ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    public DataTableSettings ToSettings() => new()
    {
        Selected = Selected, KeyColumns = Split(KeyText), IgnoredColumns = Split(IgnoredText), Where = string.IsNullOrWhiteSpace(Where) ? null : Where,
        Masks = string.IsNullOrWhiteSpace(MaskText) ? null : MaskText,
    };
    public bool IsDefault => !Selected && string.IsNullOrWhiteSpace(KeyText + IgnoredText + Where + MaskText);

    partial void OnKeyTextChanged(string value) => Invalidate();
    partial void OnIgnoredTextChanged(string value) => Invalidate();
    partial void OnWhereChanged(string value) => Invalidate();
    partial void OnMaskTextChanged(string value) => Invalidate();
    partial void OnSelectedChanged(bool value) => _owner.RefreshCount();

    /// <summary>Ayar değişince eski sonuç yanlış satırları aktarmasın.</summary>
    void Invalidate()
    {
        (Diff, Result, HasError, HasDiff) = (null, "", false, false);
        _owner.TableChanged(this);
    }
}

public sealed record CellVm(string Text, string? Old, bool Changed);

public sealed partial class RowVm(RowDiff row, DataViewModel owner) : ObservableObject
{
    public RowDiff Row => row;
    public string State => StateText(row.State);
    public static string StateText(DiffState s) => s switch { DiffState.OnlyInSource => L.T("Ekle"), DiffState.OnlyInTarget => L.T("Sil"), _ => L.T("Güncelle") };
    public bool IsNew => row.State == DiffState.OnlyInSource;
    public bool IsExtra => row.State == DiffState.OnlyInTarget;
    public bool Selected
    {
        get => row.Selected;
        set { if (row.Selected == value) return; row.Selected = value; OnPropertyChanged(); owner.RefreshCount(); }
    }
    public CellVm Cell(int i)
    {
        static string Show(string? s) => s == null ? "NULL" : s.Length > 300 ? s[..300] + "…" : s;
        var now = (row.Source ?? row.Target)![i];
        var changed = row.State == DiffState.Different && row.Source![i] != row.Target![i];
        return new(Show(now), changed ? Show(row.Target![i]) : null, changed);
    }
}

public sealed partial class DataViewModel(MainViewModel main) : ObservableObject
{
    public const int MaxVisibleRows = 5000;
    (EnvironmentVm env, DbConnector k)[]? _pair;
    DbSchema? _targetSchema;
    List<DataTableVm> _all = [];

    [ObservableProperty] List<DataTableVm> _tables = [];
    [ObservableProperty] DataTableVm? _current;
    [ObservableProperty] List<RowVm> _rows = [];
    [ObservableProperty] string _search = "";
    [ObservableProperty] string _rowFilter = L.T("Tümü");
    [ObservableProperty] string _summary = L.T("Tabloları yükle, karşılaştırılacakları seç.");
    [ObservableProperty] string _rowNote = "";
    [ObservableProperty] int _selectedCount;
    [ObservableProperty] bool _deferForeignKeys = true;
    [ObservableProperty] bool _isLoaded;

    public MainViewModel Main => main;
    public string[] RowFilters { get; } = [L.T("Tümü"), L.T("Ekle"), L.T("Güncelle"), L.T("Sil")];

    partial void OnSearchChanged(string value) => FilterTables();
    partial void OnCurrentChanged(DataTableVm? value) => ShowRows();
    partial void OnRowFilterChanged(string value) => ShowRows();

    void FilterTables() => Tables = [.. _all.Where(t => t.Name.Contains(Search ?? "", StringComparison.OrdinalIgnoreCase))];
    public void TableChanged(DataTableVm t) { if (t == Current) ShowRows(); RefreshCount(); }
    public void RefreshCount() => SelectedCount = _all.Where(t => t.Selected).Sum(t => t.Diff?.Rows.Count(r => r.Selected) ?? 0);

    IEnumerable<RowDiff> Visible() => (Current?.Diff?.Rows ?? []).Where(r => RowFilter == null || RowFilter == RowFilters[0] || RowVm.StateText(r.State) == RowFilter);

    void ShowRows()
    {
        Rows = [.. Visible().Take(MaxVisibleRows).Select(r => new RowVm(r, this))];
        var total = Visible().Count();
        var notes = Current?.Diff?.Spec.Notes ?? [];
        RowNote = string.Join(" · ", (total > MaxVisibleRows ? [L.F($"İlk {MaxVisibleRows} satır gösteriliyor (toplam {total}); toplu seçim hepsine uygulanır")] : Array.Empty<string>()).Concat(notes));
    }

    public void Clear()
    {
        if (IsLoaded) SaveSettings();
        (_pair, _targetSchema, _all) = (null, null, []);
        Current = null;
        Tables = [];
        Rows = [];
        IsLoaded = false;
        SelectedCount = 0;
        Summary = L.T("Tabloları yükle, karşılaştırılacakları seç.");
    }

    void SaveSettings()
    {
        if (main.Workspace is not { } w) return;
        foreach (var t in _all)
            if (t.IsDefault) w.DataTables.Remove(t.Name);
            else w.DataTables[t.Name] = t.ToSettings();
        main.Save();
    }

    [RelayCommand]
    public async Task LoadTables()
    {
        if (main.Source?.IsSnapshot == true || main.Target?.IsSnapshot == true) { await main.Dialogs.Message(L.T("Anlık görüntü"), L.T("Anlık görüntüde veri bulunmaz; yalnızca şeması karşılaştırılabilir.")); return; }
        if (await main.ConnectPair() is not { } pair) return;
        DbSchema[]? s = null;
        if (!await main.Run(L.T("Tablolar okunuyor…"), async ct => s = await Task.WhenAll(SchemaReader.ReadAsync(pair[0].k, ct), SchemaReader.ReadAsync(pair[1].k, ct)))) return;
        Clear();
        (_pair, _targetSchema) = (pair, s![1]);
        // Migration geçmişi veri olarak taşınırsa araç şemayı güncel sanır; bilerek listelenmez.
        _all = [.. from t in s[1].Tables where t.PartitionOf == null && t.Name != Core.Ef.EfMigrations.HistoryTable && !Core.Migrations.MigrationHistories.IsBookkeeping(t)
                   let src = s[0].FindTable(t.Schema, t.Name) where src != null
                   select new DataTableVm(src, t, main.Workspace!.DataTables.GetValueOrDefault(t.Key.ToString()), this)];
        FilterTables();
        IsLoaded = true;
        Current = _all.FirstOrDefault(t => t.Selected) ?? _all.FirstOrDefault();
        Summary = L.F($"İki ortamda da bulunan {_all.Count} tablo");
        main.Status = L.T("Tablolar yüklendi");
    }

    [RelayCommand] void CheckVisible() { foreach (var t in Tables) t.Selected = true; }
    [RelayCommand] void UncheckVisible() { foreach (var t in Tables) t.Selected = false; }

    [RelayCommand]
    public async Task Compare()
    {
        if (_pair is not { } p) return;
        var list = _all.Where(t => t.Selected).ToList();
        if (list.Count == 0) { await main.Dialogs.Message(L.T("Tablo seç"), L.T("Karşılaştırılacak en az bir tablo işaretle.")); return; }
        SaveSettings();
        foreach (var t in list) (t.Diff, t.Result, t.HasError, t.HasDiff) = (null, "", false, false);
        var results = new Dictionary<DataTableVm, (TableDataDiff? diff, string? error)>();
        IProgress<string> status = new Progress<string>(x => { if (main.IsBusy) main.Status = x; });
        var done = await main.Run(L.T("Veriler karşılaştırılıyor…"), async ct =>
        {
            foreach (var (t, i) in list.Select((t, i) => (t, i)))
            {
                try
                {
                    var s = t.ToSettings();
                    var spec = DataComparer.CreateSpec(t.Source, t.Target, s.KeyColumns, s.IgnoredColumns, s.Where, p[0].k.Engine, DataMask.Parse(s.Masks), p[1].env.IsProduction);
                    results[t] = (await DataComparer.CompareAsync(p[0].k, p[1].k, spec, new Inline(n => status.Report(L.F($"{i + 1}/{list.Count} {t.Name}: {n:N0} satır"))), ct), null);
                }
                catch (Exception e) when (!ct.IsCancellationRequested) { results[t] = (null, e.Message); } // bir tablo diğerlerini durdurmasın
            }
        });
        foreach (var (t, (diff, error)) in results)
        {
            t.Diff = diff;
            t.HasError = error != null;
            t.HasDiff = diff?.Rows.Count > 0;
            t.Result = error ?? (diff!.Rows.Count == 0 ? L.F($"Aynı ({diff.SameCount:N0} satır)")
                : $"+{diff.Count(DiffState.OnlyInSource):N0}  ~{diff.Count(DiffState.Different):N0}  −{diff.Count(DiffState.OnlyInTarget):N0}");
        }
        Current = list.FirstOrDefault(t => t.HasDiff) ?? Current;
        ShowRows();
        RefreshCount();
        if (!done) return;
        Summary = L.F($"{list.Count(t => t.HasDiff)} tabloda fark var") + (list.Any(t => t.HasError) ? L.F($", {list.Count(t => t.HasError)} tablo karşılaştırılamadı") : "");
        main.Status = L.T("Veri karşılaştırması bitti");
    }

    sealed class Inline(Action<long> f) : IProgress<long> { public void Report(long v) => f(v); }

    void Mark(bool on)
    {
        foreach (var r in Visible()) r.Selected = on;
        ShowRows();
        RefreshCount();
    }
    [RelayCommand]
    async Task Report()
    {
        if (_pair is not { } p) return;
        var rows = _all.Where(t => t.Selected && (t.Diff != null || t.HasError)).Select(t => new DataReportRow(t.Name, t.Diff?.Count(DiffState.OnlyInSource) ?? 0, t.Diff?.Count(DiffState.Different) ?? 0,
            t.Diff?.Count(DiffState.OnlyInTarget) ?? 0, t.Diff?.SameCount ?? 0, t.HasError ? t.Result : null)).ToList();
        if (rows.Count == 0) { await main.Dialogs.Message(L.T("Rapor yok"), L.T("Önce seçili tabloları karşılaştır.")); return; }
        await main.SaveReport("veri", () => HtmlReport.Data(main.Workspace!.Name, p[0].env.Name, p[1].env.Name, rows));
    }

    [RelayCommand] void SelectRows() => Mark(true);
    [RelayCommand] void ClearRows() => Mark(false);

    [RelayCommand]
    async Task Preview()
    {
        if (_pair is not { } p || _targetSchema is not { } schema) return;
        var diffs = _all.Where(t => t is { Selected: true, Diff: not null }).Select(t => t.Diff!).ToList();
        var defer = DeferForeignKeys;
        var script = DataScriptBuilder.Build(schema, diffs, defer);
        if (p[0].env.IsProduction && !p[1].env.IsProduction)
            foreach (var d in diffs.Where(d => d.Rows.Any(r => r.Selected && r.State != DiffState.OnlyInTarget)))
            {
                var open = DataMask.Suggest(d.Spec.Target).Keys.Where(c => !d.Spec.Masks.ContainsKey(c) && d.Spec.Columns.Any(x => x.Name == c)).ToList();
                if (open.Count > 0) script.Warnings.Insert(0, L.F($"{d.Spec.Key}: prod'dan maskelenmeden taşınacak kişisel veri olabilir: {string.Join(", ", open)}"));
            }
        var ok = await main.Deploy(L.T("Veri aktarımı"), script, p[0].env.Name, p[1].env, p[1].k, _ =>
        {
            // Aktarımdan önce yazılır: uygulama yarıda kapansa bile geri alma dosyası hazır olsun.
            DataScriptBuilder.Build(schema, diffs, defer, reverse: true).Save(MainViewModel.BackupPath(p[1].env, "veri-geri-al", ".sql"), L.T("Veri geri alma"));
            return Task.CompletedTask;
        });
        if (!ok) return;
        var status = main.Status;
        await Compare();
        main.Status = status;
    }
}
