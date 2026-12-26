using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DbComparer.App.ViewModels;
using DbComparer.Core.Deploy;
using DbComparer.Core.Schema;
using DbComparer.Core.Workspaces;

namespace DbComparer.App.Views;

/// <summary>Küçük formlar kodla kurulur; hepsi ana pencereye bağlı modal pencerelerdir.</summary>
public sealed class WindowDialogs(Window owner) : IDialogs
{
    static Window Make(string title, Control content, double width = 460) => new()
    {
        Title = title, Width = width, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Content = new Border { Padding = new Thickness(18), Child = content },
    };

    static TextBlock Label(string s) => new() { Text = s, Margin = new Thickness(0, 6, 0, 2) };
    static SelectableTextBlock Body(string s) => new() { Text = s, TextWrapping = TextWrapping.Wrap };
    static StackPanel Buttons(params Control[] b)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        p.Children.AddRange(b);
        return p;
    }
    static Button Accent(string text)
    {
        var b = new Button { Content = text, IsDefault = true };
        b.Classes.Add("accent");
        return b;
    }
    static Button CancelButton(string text = "Vazgeç") => new() { Content = text, IsCancel = true };
    static StackPanel Stack(params Control[] c)
    {
        var p = new StackPanel();
        p.Children.AddRange(c);
        return p;
    }

    public async Task Message(string title, string text)
    {
        var ok = Accent("Tamam");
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
        var (yes, no) = (Accent("Prod'a uygula"), CancelButton());
        yes.IsEnabled = false;
        var warn = new TextBlock { Text = "Bu ortam PROD olarak işaretli.", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        warn.Classes.Add("danger");
        var box = new TextBox { PlaceholderText = environment };
        box.TextChanged += (_, _) => yes.IsEnabled = box.Text == environment;
        var w = Make("Prod onayı", Stack(warn, Body(text), Label($"Onaylamak için ortam adını yaz: {environment}"), box, Buttons(no, yes)));
        yes.Click += (_, _) => w.Close(true);
        no.Click += (_, _) => w.Close(false);
        return w.ShowDialog<bool>(owner);
    }

    static CheckBox Remember(bool on) => new()
    {
        Content = "Bu bilgisayarda hatırla (Windows hesabınla şifrelenir)", IsChecked = on, IsVisible = PasswordStore.CanPersist, Margin = new Thickness(0, 6, 0, 0),
    };

    public Task<PasswordAnswer?> AskPassword(EnvironmentConfig env)
    {
        var (ok, no) = (Accent("Bağlan"), CancelButton());
        var box = new TextBox { PasswordChar = '•' };
        var remember = Remember(false);
        var w = Make($"{env.Name} parolası", Stack(Body($"{env.User}@{env.Host} / {env.Database}"), Label("Parola"), box, remember, Buttons(no, ok)));
        ok.Click += (_, _) => w.Close(new PasswordAnswer(box.Text ?? "", remember.IsChecked == true));
        no.Click += (_, _) => w.Close(null);
        w.Opened += (_, _) => box.Focus();
        return w.ShowDialog<PasswordAnswer?>(owner);
    }

    public Task<EnvironmentAnswer?> EditEnvironment(EnvironmentConfig env, DbEngine engine, bool isNew, Func<EnvironmentConfig, string?, Task<string>> test)
    {
        var ms = engine == DbEngine.SqlServer;
        var name = new TextBox { Text = env.Name };
        var host = new TextBox { Text = env.Host, PlaceholderText = ms ? @"sunucu ya da sunucu\örnek" : "localhost" };
        var port = new TextBox { Text = env.Port?.ToString(), PlaceholderText = ms ? "1433" : "5432" };
        var db = new TextBox { Text = env.Database };
        var win = new CheckBox { Content = "Windows kimlik doğrulaması", IsChecked = env.UseWindowsAuth, IsVisible = ms };
        var user = new TextBox { Text = env.User };
        var pass = new TextBox { PasswordChar = '•', PlaceholderText = isNew ? "Boş bırakırsan bağlanırken sorulur" : "Değiştirmek için yaz" };
        var remember = Remember(false);
        var login = Stack(Label("Kullanıcı"), user, Label("Parola"), pass, remember);
        login.IsVisible = !(ms && env.UseWindowsAuth);
        win.IsCheckedChanged += (_, _) => login.IsVisible = win.IsChecked != true;
        var enc = new CheckBox { Content = "Bağlantıyı şifrele (TLS)", IsChecked = env.Encrypt };
        var trust = new CheckBox { Content = "Sunucu sertifikasını doğrulama", IsChecked = env.TrustServerCertificate };
        var prod = new CheckBox { Content = "Prod ortamı (yazarken ad ile onay iste)", IsChecked = env.IsProduction };
        var info = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        var hostRow = new Grid { ColumnDefinitions = new("*,8,90") };
        var portBox = Stack(Label("Port"), port);
        Grid.SetColumn(portBox, 2);
        hostRow.Children.AddRange([Stack(Label("Sunucu"), host), portBox]);
        var (tst, ok, no) = (new Button { Content = "Bağlantıyı dene" }, Accent("Kaydet"), CancelButton());
        var w = Make(isNew ? "Ortam ekle" : "Ortamı düzenle", Stack(Label("Ad"), name, hostRow, Label("Veritabanı"), db, win, login, enc, trust, prod, info, Buttons(tst, no, ok)));

        EnvironmentConfig? Read()
        {
            int? p = null;
            if (!string.IsNullOrWhiteSpace(port.Text))
            {
                if (!int.TryParse(port.Text, out var n) || n is < 1 or > 65535) { info.Text = "Port 1–65535 arasında olmalı."; return null; }
                p = n;
            }
            if (string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrWhiteSpace(host.Text) || string.IsNullOrWhiteSpace(db.Text)) { info.Text = "Ad, sunucu ve veritabanı zorunlu."; return null; }
            return new()
            {
                Id = env.Id, Name = name.Text.Trim(), Host = host.Text.Trim(), Port = p, Database = db.Text.Trim(), User = user.Text?.Trim() ?? "",
                UseWindowsAuth = ms && win.IsChecked == true, Encrypt = enc.IsChecked == true, TrustServerCertificate = trust.IsChecked == true, IsProduction = prod.IsChecked == true,
            };
        }
        string? Password() => string.IsNullOrEmpty(pass.Text) ? null : pass.Text;
        tst.Click += async (_, _) =>
        {
            if (Read() is not { } c) return;
            tst.IsEnabled = false;
            info.Text = "Bağlanıyor…";
            info.Text = await test(c, Password());
            tst.IsEnabled = true;
        };
        ok.Click += (_, _) => { if (Read() is { } c) w.Close(new EnvironmentAnswer(c, Password(), remember.IsChecked == true)); };
        no.Click += (_, _) => w.Close(null);
        return w.ShowDialog<EnvironmentAnswer?>(owner);
    }

    public async Task<(string name, DbEngine engine)?> NewWorkspace()
    {
        var name = new TextBox { PlaceholderText = "ör. Sipariş uygulaması" };
        var engine = new ComboBox { ItemsSource = new[] { "PostgreSQL", "SQL Server" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var (ok, no) = (Accent("Devam"), CancelButton());
        var note = new TextBlock { Text = "Dosya ekiple paylaşılabilir; parolalar içine yazılmaz.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        note.Classes.Add("muted");
        var w = Make("Yeni workspace", Stack(Label("Ad"), name, Label("Veritabanı motoru (tüm ortamlar için)"), engine, note, Buttons(no, ok)));
        ok.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(name.Text)) w.Close(true); };
        no.Click += (_, _) => w.Close(false);
        w.Opened += (_, _) => name.Focus();
        return await w.ShowDialog<bool>(owner) ? (name.Text!.Trim(), engine.SelectedIndex == 1 ? DbEngine.SqlServer : DbEngine.PostgreSql) : null;
    }

    public Task<bool> PreviewScript(string title, DeployScript script, string target, bool isProduction) =>
        CreatePreview(title, script, target, isProduction).ShowDialog<bool>(owner);

    public Window CreatePreview(string title, DeployScript script, string target, bool isProduction)
    {
        var sql = new TextBox
        {
            Text = script.ToText(title, 400_000), IsReadOnly = true, AcceptsReturn = true, FontSize = 12, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"), VerticalContentAlignment = VerticalAlignment.Top,
        };
        var warnings = new TextBlock { Text = string.Join("\n", script.Warnings.Select(x => "⚠ " + x)), Margin = new Thickness(0, 0, 0, 10) };
        warnings.Classes.Add("warn");
        var info = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Text = "Tek işlemde çalışır; hata olursa geri alınır." };
        info.Classes.Add("muted");
        var (save, no, yes) = (new Button { Content = ".sql olarak kaydet…" }, CancelButton("Kapat"), Accent($"{target} ortamına uygula{(isProduction ? " (PROD)" : "")}…"));
        yes.IsDefault = false; // Enter ile yanlışlıkla uygulanmasın
        var top = new ScrollViewer { MaxHeight = 170, Content = warnings, IsVisible = script.Warnings.Count > 0 };
        var bottom = Buttons(info, save, no, yes);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        var w = new Window
        {
            Title = title, Width = 1000, Height = 700, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new DockPanel { Margin = new Thickness(18), Children = { top, bottom, sql } },
        };
        save.Click += async (_, _) =>
        {
            if (await PickSave("Script'i kaydet", $"{DateTime.Now:yyyyMMdd-HHmm}_{target}", ".sql") is not { } path) return;
            try { await Task.Run(() => script.Save(path, title)); info.Text = $"Kaydedildi: {Path.GetFileName(path)}"; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { info.Text = $"Kaydedilemedi: {e.Message}"; }
        };
        yes.Click += (_, _) => w.Close(true);
        no.Click += (_, _) => w.Close(false);
        return w;
    }

    static FilePickerFileType Type(string ext) => new(ext == ".sql" ? "SQL" : "DbComparer workspace") { Patterns = [$"*{ext}"] };

    public async Task<string?> PickOpen(string title) =>
        (await owner.StorageProvider.OpenFilePickerAsync(new() { Title = title, FileTypeFilter = [Type(Workspace.Extension)] })).FirstOrDefault()?.TryGetLocalPath();

    public async Task<string?> PickSave(string title, string suggested, string extension) =>
        (await owner.StorageProvider.SaveFilePickerAsync(new()
        {
            Title = title, SuggestedFileName = string.Join("_", suggested.Split(Path.GetInvalidFileNameChars())), DefaultExtension = extension.TrimStart('.'), FileTypeChoices = [Type(extension)],
        }))?.TryGetLocalPath();

    public async Task<string?> PickFolder(string title) =>
        (await owner.StorageProvider.OpenFolderPickerAsync(new() { Title = title })).FirstOrDefault()?.TryGetLocalPath();
}
