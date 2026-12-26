using DbComparer.Core;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using DbComparer.App.ViewModels;

namespace DbComparer.App.Views;

public partial class MainWindow : Window { public MainWindow() => InitializeComponent(); }
public partial class SchemaView : UserControl { public SchemaView() => InitializeComponent(); }

/// <summary>XAML'de çeviri: Text="{v:T 'Ortam özeti'}"</summary>
public sealed class TExtension(string key) : Avalonia.Markup.Xaml.MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Core.L.T(key);
}

public static class Convert
{
    public static readonly Avalonia.Data.Converters.IValueConverter FileName = new Avalonia.Data.Converters.FuncValueConverter<string, string>(p => Path.GetFileNameWithoutExtension(p) ?? "");
}

static class Columns
{
    public static DataGridTemplateColumn Make<T>(string header, Func<T, Control> cell, double? width = null) where T : class => new()
    {
        Header = header, IsReadOnly = true, Width = width is { } w ? new(w) : DataGridLength.Auto, MaxWidth = 700,
        CellTemplate = new FuncDataTemplate<T>((x, _) => x == null ? new Panel() : cell(x)),
    };

    public static TextBlock Text(string s) => new() { Text = s, FontSize = 13, Margin = new Thickness(8, 3), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    public static Border Badge(string s, bool add, bool del)
    {
        var b = new Border { Child = new TextBlock { Text = s }, Margin = new Thickness(6, 2), HorizontalAlignment = HorizontalAlignment.Left };
        b.Classes.Add("badge");
        b.Classes.Set("add", add);
        b.Classes.Set("del", del);
        return b;
    }

    /// <summary>Ortam sayısı değiştikçe kolonları yeniden kurar.</summary>
    public static void Matrix(DataGrid grid, List<string> envs, bool showKind)
    {
        grid.Columns.Clear();
        if (showKind) grid.Columns.Add(Make<MatrixRow>(L.T("Tür"), r => Text(r.Kind)));
        grid.Columns.Add(Make<MatrixRow>(showKind ? L.T("Nesne") : "Migration", r => Text(r.Name), 420));
        for (var i = 0; i < envs.Count; i++)
        {
            var n = i;
            grid.Columns.Add(Make<MatrixRow>(envs[i], r => n >= r.Cells.Count ? new Panel() : r.Cells[n].Tone == CellTone.None ? Text(r.Cells[n].Text) : Badge(r.Cells[n].Text, r.Cells[n].IsGood, r.Cells[n].IsBad)));
        }
    }

    public static void Watch<T>(UserControl view, string property, Action<T> update) where T : class, INotifyPropertyChanged
    {
        T? vm = null;
        void Changed(object? s, PropertyChangedEventArgs e) { if (e.PropertyName == property) update(vm!); }
        view.DataContextChanged += (_, _) =>
        {
            if (vm != null) vm.PropertyChanged -= Changed;
            vm = view.DataContext as T;
            if (vm == null) return;
            vm.PropertyChanged += Changed;
            update(vm);
        };
    }
}

public partial class MatrixView : UserControl
{
    public MatrixView()
    {
        InitializeComponent();
        Columns.Watch<OverviewViewModel>(this, nameof(OverviewViewModel.Columns), vm => Columns.Matrix(Grid, vm.Columns, true));
    }
}

public partial class EfView : UserControl
{
    public EfView()
    {
        InitializeComponent();
        Columns.Watch<EfViewModel>(this, nameof(EfViewModel.Columns), vm => Columns.Matrix(Grid, vm.Columns, false));
    }
}

public partial class DataView : UserControl
{
    public DataView()
    {
        InitializeComponent();
        Core.Data.DataTableSpec? shown = null;
        Columns.Watch<DataViewModel>(this, nameof(DataViewModel.Rows), vm =>
        {
            var spec = vm.Current?.Diff?.Spec;
            if (spec == shown) return;
            shown = spec;
            Grid.Columns.Clear();
            if (spec == null) return;
            Grid.Columns.Add(Columns.Make<RowVm>("", r =>
            {
                var c = new CheckBox { MinWidth = 0, Margin = new Thickness(8, 0), IsChecked = r.Selected };
                c.IsCheckedChanged += (_, _) => r.Selected = c.IsChecked == true;
                return c;
            }));
            Grid.Columns.Add(Columns.Make<RowVm>(L.T("İşlem"), r => Columns.Badge(r.State, r.IsNew, r.IsExtra)));
            for (var i = 0; i < spec.Columns.Count; i++)
            {
                var n = i;
                var name = spec.Columns[i].Name;
                Grid.Columns.Add(Columns.Make<RowVm>(spec.KeyColumns.Contains(name) ? L.F($"{name} (anahtar)") : name, r =>
                {
                    var cell = r.Cell(n);
                    if (!cell.Changed) return Columns.Text(cell.Text);
                    var b = new Border { Child = Columns.Text($"{cell.Old} → {cell.Text}") };
                    b.Classes.Add("mod");
                    ToolTip.SetTip(b, L.F($"Hedef: {cell.Old}\nKaynak: {cell.Text}"));
                    return b;
                }));
            }
        });
    }
}
