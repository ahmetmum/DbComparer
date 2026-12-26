using DbComparer.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbComparer.Core.Connections;
using DbComparer.Core.Deploy;
using DbComparer.Core.Reports;
using DbComparer.Core.Schema;
using DiffPlex.DiffBuilder;
using LineType = DiffPlex.DiffBuilder.Model.ChangeType;

namespace DbComparer.App.ViewModels;

public static class Texts
{
    public static string Kind(ObjectKind k) => ObjectText.Kind(k);
    public static string State(DiffState s) => s switch
    {
        DiffState.OnlyInSource => L.T("Yeni"), DiffState.OnlyInTarget => L.T("Fazla"), DiffState.Different => L.T("Farklı"), _ => L.T("Aynı"),
    };
}

public sealed partial class ChangeVm(SchemaChange change, DiffVm owner) : ObservableObject
{
    public SchemaChange Change => change;
    public string Text => change.Description;
    public string? Warning => change.Warning;
    public bool HasWarning => change.Warning != null;
    public bool CanSelect => !change.IsManual;
    public bool IsDestructive => change.IsDestructive;
    public bool Selected
    {
        get => change.Selected;
        set
        {
            if (change.IsManual || change.Selected == value) return;
            change.Selected = value;
            OnPropertyChanged();
            owner.Refresh();
        }
    }
    public void Refresh() => OnPropertyChanged(nameof(Selected));
    public bool CanReject => change.IsGuess;
    [RelayCommand] void Reject() => owner.Reject(change.Rename!);
}

public sealed record DiffLine(string? LeftNo, string Left, string? RightNo, string Right, bool LeftAdd, bool LeftNone, bool RightDel, bool RightNone)
{
    public static List<DiffLine> Build(string left, string right)
    {
        var m = SideBySideDiffBuilder.Diff(right, left, ignoreWhiteSpace: false);
        return [.. m.NewText.Lines.Zip(m.OldText.Lines, (s, t) => new DiffLine(s.Position?.ToString(), s.Text ?? "", t.Position?.ToString(), t.Text ?? "",
            s.Type is LineType.Inserted or LineType.Modified, s.Type == LineType.Imaginary,
            t.Type is LineType.Deleted or LineType.Modified, t.Type == LineType.Imaginary))];
    }
}

public sealed partial class DiffVm : ObservableObject
{
    readonly SchemaViewModel _owner;
    public ObjectDiff Diff { get; }
    public List<ChangeVm> Changes { get; }
    public DiffVm(ObjectDiff diff, SchemaViewModel owner)
    {
        (Diff, _owner) = (diff, owner);
        Changes = [.. diff.Changes.Select(c => new ChangeVm(c, this))];
    }
    public ObjectKey Key => Diff.Key;
    public string Name => Key.ToString();
    public string Kind => Texts.Kind(Diff.Key.Kind);
    public string State => Texts.State(Diff.State);
    public bool IsNew => Diff.State == DiffState.OnlyInSource;
    public bool IsExtra => Diff.State == DiffState.OnlyInTarget;
    public bool HasWarning => Diff.Changes.Any(c => c.Warning != null || c.IsManual);
    public bool CanSelect => Changes.Any(c => c.CanSelect);

    /// <summary>null: bazı alt değişiklikler seçili.</summary>
    public bool? Selected
    {
        get
        {
            var all = Changes.Where(c => c.CanSelect).ToList();
            var n = all.Count(c => c.Selected);
            return n == 0 ? false : n == all.Count ? true : null;
        }
        set => SelectAll(value == true);
    }

    public void SelectAll(bool on)
    {
        foreach (var c in Diff.Changes) c.Selected = on && !c.IsManual;
        foreach (var c in Changes) c.Refresh();
        Refresh();
    }

    public void Reject(Rename r) => _owner.Reject(r);

    public void Refresh()
    {
        OnPropertyChanged(nameof(Selected));
        _owner.RefreshCount();
    }

    /// <summary>Sol: kaynak (olması istenen), sağ: hedef (şu anki).</summary>
    public List<DiffLine> Lines => DiffLine.Build(Diff.SourceSql, Diff.TargetSql);
}

public sealed partial class SchemaViewModel(MainViewModel main) : ObservableObject
{
    static string All => L.T("Tümü");
    SchemaComparison? _cmp;
    (EnvironmentVm env, DbConnector k)[]? _pair;
    List<DiffVm> _all = [];

    [ObservableProperty] List<DiffVm> _items = [];
    [ObservableProperty] DiffVm? _selected;
    [ObservableProperty] string _search = "";
    [ObservableProperty] string _kindFilter = All;
    [ObservableProperty] string _stateFilter = All;
    [ObservableProperty] string _summary = L.T("Kaynak ve hedefi seçip karşılaştırmayı başlat.");
    [ObservableProperty] string _notes = "";
    [ObservableProperty] bool _hasResult;
    [ObservableProperty] int _selectedCount;
    [ObservableProperty] bool _ignoreWhitespace = true;
    [ObservableProperty] bool _ignoreCollation;
    [ObservableProperty] List<string> _kinds = [All];

    public MainViewModel Main => main;
    public string[] States { get; } = [All, Texts.State(DiffState.OnlyInSource), Texts.State(DiffState.Different), Texts.State(DiffState.OnlyInTarget)];

    partial void OnSearchChanged(string value) => Filter();
    partial void OnKindFilterChanged(string value) => Filter();
    partial void OnStateFilterChanged(string value) => Filter();

    void Filter() => Items = [.. _all.Where(d => (KindFilter == null || KindFilter == All || d.Kind == KindFilter) && (StateFilter == null || StateFilter == All || d.State == StateFilter)
                                                 && d.Name.Contains(Search ?? "", StringComparison.OrdinalIgnoreCase))];

    public void RefreshCount() => SelectedCount = _all.Sum(d => d.Diff.Changes.Count(c => c.Selected));

    public void Clear()
    {
        (_cmp, _pair, _all) = (null, null, []);
        Selected = null;
        Items = [];
        HasResult = false;
        SelectedCount = 0;
        Notes = "";
        Summary = L.T("Kaynak ve hedefi seçip karşılaştırmayı başlat.");
    }

    [RelayCommand]
    public async Task Compare()
    {
        if (await main.ConnectPair() is not { } pair) return;
        SchemaComparison? cmp = null;
        var options = Options();
        if (!await main.Run(L.F($"{pair[0].env.Name} ve {pair[1].env.Name} şemaları okunuyor…"), async ct =>
            {
                var s = await Task.WhenAll(SchemaReader.ReadAsync(pair[0].k, ct), SchemaReader.ReadAsync(pair[1].k, ct));
                cmp = SchemaComparer.Compare(s[0], s[1], options);
            })) return;
        Clear();
        Show(cmp!, pair);
        main.Status = L.T("Şema karşılaştırması bitti");
    }

    public CompareOptions Options() => new() { IgnoreWhitespace = IgnoreWhitespace, IgnoreCollation = IgnoreCollation, RejectedRenames = [.. main.Workspace?.RejectedRenames ?? []] };

    /// <summary>Okunmuş şemalarla yeniden karşılaştırır; sunucuya gitmez.</summary>
    public void Reject(Rename r)
    {
        if (_cmp is not { } cmp || _pair is not { } pair || main.Workspace is not { } w) return;
        var at = Selected?.Key;
        w.RejectedRenames.Add(r.Id);
        main.Save();
        Clear();
        Show(SchemaComparer.Compare(cmp.Source, cmp.OriginalTarget, Options()), pair);
        Selected = Items.FirstOrDefault(x => x.Key == at) ?? Items.FirstOrDefault();
    }

    void Show(SchemaComparison cmp, (EnvironmentVm env, DbConnector k)[] pair)
    {
        (_cmp, _pair) = (cmp, pair);
        _all = [.. cmp.Diffs.Select(d => new DiffVm(d, this))];
        Kinds = [All, .. _all.Select(d => d.Kind).Distinct()];
        KindFilter = StateFilter = All;
        Filter();
        Selected = Items.FirstOrDefault();
        HasResult = _all.Count > 0;
        RefreshCount();
        int N(DiffState s) => _all.Count(d => d.Diff.State == s);
        Summary = _all.Count == 0 ? L.T("Şemalar aynı.") : L.F($"{N(DiffState.OnlyInSource)} yeni · {N(DiffState.Different)} farklı · {N(DiffState.OnlyInTarget)} hedefte fazla");
        Notes = string.Join("\n", cmp.Source.Warnings.Select(w => $"{pair[0].env.Name}: {w}").Concat(cmp.Target.Warnings.Select(w => $"{pair[1].env.Name}: {w}")));
    }

    [RelayCommand] void SelectVisible() { foreach (var d in Items) d.SelectAll(true); }
    [RelayCommand] void ClearVisible() { foreach (var d in Items) d.SelectAll(false); }

    [RelayCommand]
    async Task Report()
    {
        if (_cmp is not { } cmp || _pair is not { } p) return;
        await main.SaveReport("sema", () => HtmlReport.Schema(main.Workspace!.Name, p[0].env.Name, [new(p[1].env.Name, p[1].env.IsProduction, cmp, null)]));
    }

    [RelayCommand]
    async Task Preview()
    {
        if (_cmp is not { } cmp || _pair is not { } p) return;
        var script = SchemaScriptBuilder.Build(cmp);
        if (cmp.Target.Tables.Any(t => t.Name == Core.Ef.EfMigrations.HistoryTable))
            script.Warnings.Insert(0, L.F($"'{p[1].env.Name}' EF Core migration'ları ile yönetiliyor. Şemayı buradan değiştirmek migration geçmişini güncellemez; sonraki 'database update' çakışabilir."));
        foreach (var tool in cmp.Target.Tables.Select(Core.Migrations.MigrationHistories.ToolOf).OfType<Core.Migrations.MigrationTool>().Distinct())
            script.Warnings.Insert(0, L.F($"'{p[1].env.Name}' {tool} ile yönetiliyor. Şemayı buradan değiştirmek {tool} geçmişini güncellemez; sonraki migration çakışabilir."));
        var before = cmp.OriginalTarget.ToJson();
        var ok = await main.Deploy(L.T("Şema aktarımı"), script, p[0].env.Name, p[1].env, p[1].k, async ct =>
        {
            if ((await SchemaReader.ReadAsync(p[1].k, ct)).ToJson() != before)
                throw new InvalidOperationException(L.T("Hedef şema karşılaştırmadan sonra değişmiş. Yeniden karşılaştır."));
            await File.WriteAllTextAsync(MainViewModel.BackupPath(p[1].env, "sema", ".json"), before, ct);
        }, async ct =>
        {
            var applied = cmp.Diffs.SelectMany(d => d.Changes).Where(c => c is { Type: ChangeType.Rename, Selected: true }).Select(c => c.Rename!).ToList();
            var undo = SchemaComparer.Compare(cmp.OriginalTarget, await SchemaReader.ReadAsync(p[1].k, ct), new() { KnownRenames = [.. applied.Select(r => r.Inverse(applied))] });
            foreach (var c in undo.Diffs.SelectMany(d => d.Changes)) c.Selected = !c.IsManual;
            var s = SchemaScriptBuilder.Build(undo);
            s.Warnings.Insert(0, L.T("Yalnızca yapıyı geri getirir; silinen kolon ve tablolardaki veri geri gelmez."));
            s.Save(MainViewModel.BackupPath(p[1].env, "sema-geri-al", ".sql"), L.T("Şema geri alma"));
        });
        if (!ok) return;
        var status = main.Status;
        await Compare();
        main.Status = status;
    }
}
