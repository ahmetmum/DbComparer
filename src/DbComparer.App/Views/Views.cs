using DbComparer.Core;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using DbComparer.App.ViewModels;
using DbComparer.Core.Schema;

namespace DbComparer.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Welcome.LayoutUpdated += (_, _) => Backdrop.FlowLeft = Welcome.Bounds.Right + 30;
    }

    void MenuOpened(object? sender, EventArgs e) => _ = (DataContext as MainViewModel)?.RefreshFolder();
}
public partial class SchemaView : UserControl { public SchemaView() => InitializeComponent(); }

/// <summary>XAML'de çeviri: Text="{v:T 'Ortam özeti'}"</summary>
public sealed class TExtension(string key) : Avalonia.Markup.Xaml.MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Core.L.T(key);
}

/// <summary>Nesne türünü renk ve kısaltmayla gösterir; kısaltmalar iki dilde de aynıdır.</summary>
public sealed class KindTag : Border
{
    public static readonly StyledProperty<ObjectKind?> KindProperty = AvaloniaProperty.Register<KindTag, ObjectKind?>(nameof(Kind));
    public ObjectKind? Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    protected override Type StyleKeyOverride => typeof(Border);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property != KindProperty || Kind is not { } kind) return;
        var (text, brush) = kind switch
        {
            ObjectKind.Table => ("TABLE", "KindTable"),
            ObjectKind.View => ("VIEW", "KindView"),
            ObjectKind.MaterializedView => ("MVIEW", "KindView"),
            ObjectKind.Procedure => ("SP", "KindProcedure"),
            ObjectKind.Function => ("FUNC", "KindFunction"),
            ObjectKind.Package => ("PKG", "KindProcedure"),
            ObjectKind.PackageBody => ("BODY", "KindProcedure"),
            ObjectKind.Trigger => ("TRIG", "KindTrigger"),
            ObjectKind.Sequence => ("SEQ", "Muted"),
            ObjectKind.Type => ("TYPE", "Muted"),
            ObjectKind.Schema => ("SCHEMA", "Muted"),
            ObjectKind.Role => ("ROLE", "Muted"),
            ObjectKind.Extension => ("EXT", "Muted"),
            _ => ("GRANT", "Muted"),
        };
        (Width, Height, CornerRadius, BorderThickness, VerticalAlignment) = (58, 20, new(5), new(1), VerticalAlignment.Center);
        var label = new TextBlock { Text = text, FontSize = 10, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        label.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable(brush));
        Bind(BorderBrushProperty, this.GetResourceObservable(brush));
        Child = label;
        ToolTip.SetTip(this, Texts.Kind(kind));
        Avalonia.Automation.AutomationProperties.SetName(label, Texts.Kind(kind));
    }
}

/// <summary>Nesne adı: şema soluk, ad belirgin. Böylece listede göz doğrudan tablo adına gider.</summary>
public sealed class ObjectName : TextBlock
{
    public static readonly StyledProperty<ObjectKey> KeyProperty = AvaloniaProperty.Register<ObjectName, ObjectKey>(nameof(Key));
    public ObjectKey Key { get => GetValue(KeyProperty); set => SetValue(KeyProperty, value); }
    protected override Type StyleKeyOverride => typeof(TextBlock);

    public ObjectName() => TextTrimming = TextTrimming.CharacterEllipsis;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property != KeyProperty) return;
        Inlines!.Clear();
        if (!string.IsNullOrEmpty(Key.Schema))
        {
            var schema = new Run(Key.Schema + ".");
            schema.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("Muted"));
            Inlines.Add(schema);
        }
        Inlines.Add(new Run(Key.Name) { FontWeight = FontWeight.SemiBold });
        Avalonia.Automation.AutomationProperties.SetName(this, Key.ToString());
        ToolTip.SetTip(this, Key.ToString());
    }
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

    static DockPanel Object(ObjectKey k)
    {
        var p = new DockPanel { Margin = new Thickness(8, 3), HorizontalSpacing = 10 };
        p.Children.Add(new KindTag { Kind = k.Kind });
        p.Children.Add(new ObjectName { Key = k, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        return p;
    }

    static DockPanel Named(MatrixRow r)
    {
        var p = new DockPanel { HorizontalSpacing = 2 };
        var tool = new TextBlock { Text = r.Kind, Width = 66, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        tool.Classes.Add("muted");
        p.Children.Add(tool);
        var name = Text(r.Name);
        ToolTip.SetTip(name, r.Name);
        p.Children.Add(name);
        return p;
    }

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
        grid.Columns.Add(Make<MatrixRow>(showKind ? L.T("Nesne") : "Migration", r => r.Key is { } k ? Object(k) : Named(r), 480));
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
