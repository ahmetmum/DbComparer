using DbComparer.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DbComparer.App.ViewModels;
using DbComparer.Core.Deploy;
using DbComparer.Core.Reports;
using DbComparer.Core.Schema;
using DbComparer.Core.Workspaces;

namespace DbComparer.App.Views;

/// <summary>Küçük formlar kodla kurulur; hepsi ana pencereye bağlı modal pencerelerdir.</summary>
public sealed class WindowDialogs(Window owner) : IDialogs
{
    static Window Make(string title, Control content, double width = 460) => TitleBar.FollowTheme(new()
    {
        Title = title, Width = width, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Content = new Border { Padding = new Thickness(24, 20), Child = content },
    });

    static TextBlock Label(string s) => new() { Text = s, FontSize = 12, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 4) };
    static TextBlock Required(string s) { var l = Label(s + " *"); ToolTip.SetTip(l, L.T("Zorunlu")); return l; }

    /// <summary>Hatayı kutunun altında gösterir. İlk denemeye kadar susar, sonra yazdıkça güncellenir.</summary>
    sealed class Fields
    {
        readonly List<(TextBox box, Func<string?> check)> _all = [];
        public void Add(TextBox box, Func<string?> check)
        {
            _all.Add((box, check));
            box.TextChanged += (_, _) => { if (DataValidationErrors.GetHasErrors(box)) Show(box, check()); };
        }
        public void Require(TextBox box, string message, Func<bool>? when = null) => Add(box, () => when?.Invoke() != false && string.IsNullOrWhiteSpace(box.Text) ? message : null);

        public bool Check()
        {
            TextBox? first = null;
            foreach (var (box, check) in _all)
                if (Show(box, check())) first ??= box;
            first?.Focus();
            return first == null;
        }
        static bool Show(TextBox box, string? error)
        {
            if (error == null) DataValidationErrors.ClearErrors(box); else DataValidationErrors.SetErrors(box, [error]);
            return error != null;
        }
    }

    static SelectableTextBlock Body(string s) => new() { Text = s, FontSize = 13, LineHeight = 20, TextWrapping = TextWrapping.Wrap };
    static StackPanel Buttons(params Control[] b)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        p.Children.AddRange(b);
        return p;
    }
    static Button Accent(string text)
    {
        var b = new Button { Content = text, IsDefault = true };
        b.Classes.Add("accent");
        return b;
    }
    static Button CancelButton(string? text = null) => new() { Content = text ?? L.T("Vazgeç"), IsCancel = true };
    static StackPanel Stack(params Control[] c)
    {
        var p = new StackPanel();
        p.Children.AddRange(c);
        return p;
    }

    public async Task Message(string title, string text)
    {
        var ok = Accent(L.T("Tamam"));
        ok.IsCancel = true;
        var w = Make(title, Stack(new ScrollViewer { MaxHeight = 420, Content = Body(text) }, Buttons(ok)), 560);
        ok.Click += (_, _) => w.Close();
        await w.ShowDialog(owner);
    }

    public Task<bool> Confirm(string title, string text, string ok)
    {
        var (yes, no) = (Accent(ok), CancelButton());
        var w = Make(title, Stack(Body(text), Buttons(no, yes)));
        yes.Click += (_, _) => w.Close(true);
        no.Click += (_, _) => w.Close(false);
        return w.ShowDialog<bool>(owner);
    }

    public Task<bool> ConfirmProduction(string environment, string text)
    {
        var (yes, no) = (Accent(L.T("Prod'a uygula")), CancelButton());
        var warn = new TextBlock { Text = L.T("Bu ortam PROD olarak işaretli."), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        warn.Classes.Add("danger");
        var box = new TextBox { PlaceholderText = environment };
        var fields = new Fields();
        fields.Add(box, () => box.Text == environment ? null : string.IsNullOrWhiteSpace(box.Text) ? L.T("Ortam adını yaz.") : L.T("Ortam adı aynı değil."));
        var w = Make(L.T("Prod onayı"), Stack(warn, Body(text), Required(L.F($"Onaylamak için ortam adını yaz: {environment}")), box, Buttons(no, yes)));
        yes.Click += (_, _) => { if (fields.Check()) w.Close(true); };
        w.Opened += (_, _) => box.Focus();
        no.Click += (_, _) => w.Close(false);
        return w.ShowDialog<bool>(owner);
    }

    static CheckBox Remember(bool on) => new()
    {
        Content = L.T("Bu bilgisayarda hatırla (Windows hesabınla şifrelenir)"), IsChecked = on, IsVisible = PasswordStore.CanPersist, Margin = new Thickness(0, 6, 0, 0),
    };

    public Task<PasswordAnswer?> AskPassword(EnvironmentConfig env)
    {
        var (ok, no) = (Accent(L.T("Bağlan")), CancelButton());
        var box = new TextBox { PasswordChar = '•' };
        var remember = Remember(false);
        var w = Make(L.F($"{env.Name} parolası"), Stack(Body($"{env.User}@{env.Host} / {env.Database}"), Label(L.T("Parola")), box, remember, Buttons(no, ok)));
        ok.Click += (_, _) => w.Close(new PasswordAnswer(box.Text ?? "", remember.IsChecked == true));
        no.Click += (_, _) => w.Close(null);
        w.Opened += (_, _) => box.Focus();
        return w.ShowDialog<PasswordAnswer?>(owner);
    }

    public Task<EnvironmentAnswer?> EditEnvironment(EnvironmentConfig env, DbEngine engine, bool isNew, Func<EnvironmentConfig, string?, Task<string>> test) =>
        CreateEnvironment(env, engine, isNew, test).ShowDialog<EnvironmentAnswer?>(owner);

    public static Window CreateEnvironment(EnvironmentConfig env, DbEngine engine, bool isNew, Func<EnvironmentConfig, string?, Task<string>> test)
    {
        var ms = engine == DbEngine.SqlServer;
        var name = new TextBox { Text = env.Name };
        var host = new TextBox { Text = env.Host, PlaceholderText = ms ? L.T(@"sunucu ya da sunucu\örnek") : "localhost" };
        var port = new TextBox { Text = env.Port?.ToString(), PlaceholderText = engine switch { DbEngine.SqlServer => "1433", DbEngine.MySql => "3306", DbEngine.Oracle => "1521", _ => "5432" } };
        var ora = engine == DbEngine.Oracle;
        var db = new TextBox { Text = env.Database, PlaceholderText = ora ? "ORCLPDB1" : null };
        var schema = new TextBox { Text = env.Schema, PlaceholderText = L.T("Boşsa kullanıcının kendi şeması") };
        var schemaBox = Stack(Label(L.T("Şema")), schema);
        schemaBox.IsVisible = ora;
        var win = new CheckBox { Content = L.T("Windows kimlik doğrulaması"), IsChecked = env.UseWindowsAuth, IsVisible = ms };
        var user = new TextBox { Text = env.User };
        var pass = new TextBox { PasswordChar = '•', PlaceholderText = isNew ? L.T("Boş bırakırsan bağlanırken sorulur") : L.T("Değiştirmek için yaz") };
        var remember = Remember(false);
        var login = Stack(Required(L.T("Kullanıcı")), user, Label(L.T("Parola")), pass, remember);
        login.IsVisible = !(ms && env.UseWindowsAuth);
        win.IsCheckedChanged += (_, _) => login.IsVisible = win.IsChecked != true;
        var enc = new CheckBox { Content = L.T("Bağlantıyı şifrele (TLS)"), IsChecked = env.Encrypt };
        var trust = new CheckBox { Content = L.T("Sunucu sertifikasını doğrulama"), IsChecked = env.TrustServerCertificate };
        var prod = new CheckBox { Content = L.T("Prod ortamı (yazarken ad ile onay iste)"), IsChecked = env.IsProduction };
        var info = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        var hostRow = new Grid { ColumnDefinitions = new("*,8,90") };
        var portBox = Stack(Label("Port"), port);
        Grid.SetColumn(portBox, 2);
        hostRow.Children.AddRange([Stack(Required(L.T("Sunucu")), host), portBox]);
        var (tst, ok, no) = (new Button { Content = L.T("Bağlantıyı dene") }, Accent(L.T("Kaydet")), CancelButton());
        var w = Make(isNew ? L.T("Ortam ekle") : L.T("Ortamı düzenle"), Stack(Required(L.T("Ad")), name, hostRow, Required(ora ? L.T("Servis adı") : L.T("Veritabanı")), db, win, login, schemaBox, enc, trust, prod, info, Buttons(tst, no, ok)));

        var fields = new Fields();
        fields.Require(name, L.T("Ortama bir ad ver."));
        fields.Require(host, L.T("Sunucu adını ya da IP adresini yaz."));
        fields.Add(port, () => string.IsNullOrWhiteSpace(port.Text) || int.TryParse(port.Text, out var n) && n is >= 1 and <= 65535 ? null : "1–65535");
        fields.Require(db, ora ? L.T("Servis adını yaz.") : L.T("Veritabanı adını yaz."));
        fields.Require(user, L.T("Kullanıcı adını yaz."), () => login.IsVisible);

        EnvironmentConfig? Read()
        {
            if (!fields.Check()) { info.Text = ""; return null; }
            int? p = string.IsNullOrWhiteSpace(port.Text) ? null : int.Parse(port.Text);
            return new()
            {
                Id = env.Id, Name = name.Text!.Trim(), Host = host.Text!.Trim(), Port = p, Database = db.Text!.Trim(), User = user.Text?.Trim() ?? "", Schema = ora && !string.IsNullOrWhiteSpace(schema.Text) ? schema.Text.Trim() : null,
                UseWindowsAuth = ms && win.IsChecked == true, Encrypt = enc.IsChecked == true, TrustServerCertificate = trust.IsChecked == true, IsProduction = prod.IsChecked == true,
            };
        }
        string? Password() => string.IsNullOrEmpty(pass.Text) ? null : pass.Text;
        tst.Click += async (_, _) =>
        {
            if (Read() is not { } c) return;
            tst.IsEnabled = false;
            info.Text = L.T("Bağlanıyor…");
            info.Text = await test(c, Password());
            tst.IsEnabled = true;
        };
        ok.Click += (_, _) => { if (Read() is { } c) w.Close(new EnvironmentAnswer(c, Password(), remember.IsChecked == true)); };
        no.Click += (_, _) => w.Close(null);
        return w;
    }

    public async Task<(string name, DbEngine engine)?> NewWorkspace()
    {
        var (w, answer) = CreateNewWorkspace();
        return await w.ShowDialog<bool>(owner) ? answer() : null;
    }

    public static (Window window, Func<(string name, DbEngine engine)> answer) CreateNewWorkspace()
    {
        var name = new TextBox { PlaceholderText = L.T("ör. Sipariş uygulaması") };
        var engine = new ComboBox { ItemsSource = Enum.GetValues<DbEngine>(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch, ItemTemplate = new FuncDataTemplate<DbEngine>((e, _) =>
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Children = { new EngineIcon { Engine = e } } };
            if (e == DbEngine.MySql) row.Children.Add(new EngineIcon { Engine = e, IsMariaDb = true, Margin = new Thickness(-4, 0, 0, 0) });
            row.Children.Add(new TextBlock { Text = SqlDialect.EngineName(e), VerticalAlignment = VerticalAlignment.Center });
            return row;
        }) };
        var (ok, no) = (Accent(L.T("Devam")), CancelButton());
        var note = new TextBlock { Text = L.T("Dosya ekiple paylaşılabilir; parolalar içine yazılmaz."), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        note.Classes.Add("muted");
        var w = Make(L.T("Yeni workspace"), Stack(Required(L.T("Ad")), name, Label(L.T("Veritabanı motoru (tüm ortamlar için)")), engine, note, Buttons(no, ok)));
        var fields = new Fields();
        fields.Require(name, L.T("Workspace'e bir ad ver."));
        ok.Click += (_, _) => { if (fields.Check()) w.Close(true); };
        no.Click += (_, _) => w.Close(false);
        w.Opened += (_, _) => name.Focus();
        return (w, () => (name.Text!.Trim(), (DbEngine)engine.SelectedItem!));
    }

    public Task<bool> PreviewScript(string title, DeployScript script, string target, bool isProduction, bool canApply = true) =>
        CreatePreview(title, script, target, isProduction, canApply).ShowDialog<bool>(owner);

    public Window CreatePreview(string title, DeployScript script, string target, bool isProduction, bool canApply = true)
    {
        var sql = new TextBox
        {
            Text = script.ToText(title, 400_000), IsReadOnly = true, AcceptsReturn = true, FontSize = 12, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), VerticalContentAlignment = VerticalAlignment.Top,
        };
        var warnings = new TextBlock { Text = string.Join("\n", script.Warnings.Select(x => "⚠ " + x)), Margin = new Thickness(0, 0, 0, 10) };
        warnings.Classes.Add("warn");
        var info = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Text = script.IsAtomic ? L.T("Tek işlemde çalışır; hata olursa geri alınır.") : L.F($"Sırayla çalışır; {SqlDialect.EngineName(script.Engine)} yapısal değişiklikleri geri alamaz.") };
        info.Classes.Add("muted");
        var (save, no, yes) = (new Button { Content = L.T(".sql olarak kaydet…") }, CancelButton(L.T("Kapat")), Accent(L.F($"{target} ortamına uygula{(isProduction ? " (PROD)" : "")}…")));
        yes.IsVisible = canApply;
        if (!canApply) info.Text = L.T("Anlık görüntüye yazılamaz; SQL dosyaya kaydedilebilir.");
        yes.IsDefault = false; // Enter ile yanlışlıkla uygulanmasın
        var top = new ScrollViewer { MaxHeight = 170, Content = warnings, IsVisible = script.Warnings.Count > 0 };
        var bottom = Buttons(info, save, no, yes);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        var w = TitleBar.FollowTheme(new Window
        {
            Title = title, Width = 1000, Height = 700, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new DockPanel { Margin = new Thickness(24, 20), Children = { top, bottom, sql } },
        });
        save.Click += async (_, _) =>
        {
            if (await PickSave(L.T("Script'i kaydet"), $"{DateTime.Now:yyyyMMdd-HHmm}_{target}", ".sql") is not { } path) return;
            try { await Task.Run(() => script.Save(path, title)); info.Text = L.F($"Kaydedildi: {Path.GetFileName(path)}"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { info.Text = L.F($"Kaydedilemedi: {e.Message}"); }
        };
        yes.Click += (_, _) => w.Close(true);
        no.Click += (_, _) => w.Close(false);
        return w;
    }

    static FilePickerFileType Type(string ext) => new(ext switch { ".sql" => "SQL", ".html" => "HTML", SchemaSnapshot.Extension => L.T("Şema anlık görüntüsü"), _ => "DbComparer workspace" }) { Patterns = [$"*{ext}"] };

    public async Task<string?> PickOpen(string title, string extension = Workspace.Extension) =>
        (await owner.StorageProvider.OpenFilePickerAsync(new() { Title = title, FileTypeFilter = [Type(extension)] })).FirstOrDefault()?.TryGetLocalPath();

    public async Task<string?> PickSave(string title, string suggested, string extension) =>
        (await owner.StorageProvider.SaveFilePickerAsync(new()
        {
            Title = title, SuggestedFileName = string.Join("_", suggested.Split(Path.GetInvalidFileNameChars())), DefaultExtension = extension.TrimStart('.'), FileTypeChoices = [Type(extension)],
        }))?.TryGetLocalPath();

    public async Task OpenFile(string path)
    {
        if (!await owner.Launcher.LaunchFileInfoAsync(new FileInfo(path))) await Message(L.T("Dosya açılamadı"), path);
    }

    public Task<ScheduleAnswer?> Schedule(string reference, bool exists, IReadOnlyList<string> missing)
    {
        var often = new ComboBox { ItemsSource = new[] { L.T("Her gün"), L.T("Saatte bir"), L.T("4 saatte bir") }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var at = new TextBox { Text = "09:00" };
        var info = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        info.Classes.Add("warn");
        if (missing.Count > 0) info.Text = L.F($"Parolası kayıtlı olmayan ortamlar okunamaz: {string.Join(", ", missing)}. Ortamı düzenleyip parolayı 'hatırla' ile kaydet.");
        var (ok, remove, no) = (Accent(exists ? L.T("Güncelle##schedule") : L.T("Zamanla")), new Button { Content = L.T("Zamanlamayı kaldır"), IsVisible = exists }, CancelButton());
        var w = Make(L.T("Zamanlanmış kontrol"), Stack(
            Body(L.F($"Tüm ortamların şeması {reference} ile karşılaştırılır; HTML rapor yazılır. Hiçbir ortamda değişiklik yapılmaz. Sonuç bir öncekinden farklıysa pencere açılır. Oturumun açıkken çalışır.")),
            Label(L.T("Sıklık")), often, Required(L.T("Başlangıç saati (SS:dd)")), at, info, Buttons(remove, no, ok)));
        TimeOnly t = default;
        var fields = new Fields();
        fields.Add(at, () => TimeOnly.TryParseExact(at.Text?.Trim(), ["HH:mm", "H:mm"], null, System.Globalization.DateTimeStyles.None, out t) ? null : L.T("Saat 09:00 biçiminde olmalı."));
        ok.Click += (_, _) =>
        {
            if (!fields.Check()) return;
            w.Close(new ScheduleAnswer(new(t, often.SelectedIndex switch { 1 => 1, 2 => 4, _ => null })));
        };
        remove.Click += (_, _) => w.Close(new ScheduleAnswer(null));
        no.Click += (_, _) => w.Close(null);
        return w.ShowDialog<ScheduleAnswer?>(owner);
    }

    /// <summary>Zamanlanmış kontrolün, ana pencere olmadan açtığı küçük pencere.</summary>
    public static Window CreateCheckNotice(string title, string text, string? report)
    {
        var (open, close) = (Accent(L.T("Raporu aç")), CancelButton(L.T("Kapat")));
        open.IsVisible = report != null;
        var w = Make(title, Stack(Body(text), Buttons(close, open)), 420);
        (w.WindowStartupLocation, w.Topmost) = (WindowStartupLocation.CenterScreen, true);
        open.Click += async (_, _) => { await w.Launcher.LaunchFileInfoAsync(new FileInfo(report!)); w.Close(); };
        close.Click += (_, _) => w.Close();
        return w;
    }

    public async Task<string?> PickFolder(string title) =>
        (await owner.StorageProvider.OpenFolderPickerAsync(new() { Title = title })).FirstOrDefault()?.TryGetLocalPath();
}
