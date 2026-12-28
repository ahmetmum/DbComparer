using DbComparer.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DbComparer.App.ViewModels;
using DbComparer.Core.Ai;
using DbComparer.Core.Connections;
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

    /// <summary>Yapay zekâ metni pencere açıldıktan sonra gelir; pencere kapanınca istek bırakılır. Gelmezse asıl iş etkilenmez.</summary>
    static Border AiCard(string heading, Window w, AiText? ask, double maxHeight)
    {
        var text = Body("");
        var title = new TextBlock { Text = heading, FontSize = 12, FontWeight = FontWeight.SemiBold };
        var note = new TextBlock { Text = L.T("Yapay zekâ üretti; hatalı olabilir."), FontSize = 11 };
        note.Classes.Add("muted");
        var stack = Stack(title, new ScrollViewer { MaxHeight = maxHeight, Content = text }, note);
        stack.Spacing = 5;
        var card = new Border { Padding = new Thickness(14, 10), Child = stack, IsVisible = ask != null };
        card.Classes.Add("card");
        var cts = new CancellationTokenSource();
        w.Closed += (_, _) => cts.Cancel();
        card.Tag = (Func<AiText, Task>)(async a =>
        {
            (card.IsVisible, note.IsVisible, text.Text) = (true, false, L.T("Hazırlanıyor…"));
            try { text.Text = await a(cts.Token); note.IsVisible = true; }
            catch (Exception) when (cts.IsCancellationRequested) { }
            catch (Exception e) { text.Text = L.F($"Yapay zekâ yanıt veremedi: {e.Message}"); }
        });
        if (ask != null) w.Opened += (_, _) => _ = ((Func<AiText, Task>)card.Tag)(ask);
        return card;
    }

    public Task Error(string text, AiText? explain) => CreateError(text, explain).ShowDialog(owner);

    public static Window CreateError(string text, AiText? explain)
    {
        var ok = Accent(L.T("Tamam"));
        ok.IsCancel = true;
        var body = Stack(new ScrollViewer { MaxHeight = 300, Content = Body(text) });
        var w = Make(L.T("Hata"), Stack(body, Buttons(ok)), 560);
        var card = AiCard(L.T("Olası neden ve çözüm"), w, explain, 260);
        card.Margin = new Thickness(0, 14, 0, 0);
        body.Children.Add(card);
        ok.Click += (_, _) => w.Close();
        return w;
    }

    public Task<SettingsAnswer?> Settings(AppSettings app, AiSettings ai, bool hasKey, Func<AiSettings, string?, Task<List<string>>> test) => CreateSettings(app, ai, hasKey, test).ShowDialog<SettingsAnswer?>(owner);

    public static Window CreateSettings(AppSettings app, AiSettings ai, bool hasKey, Func<AiSettings, string?, Task<List<string>>> test)
    {
        static TextBlock Section(string s) => new() { Text = s, FontSize = 15, FontWeight = FontWeight.SemiBold };
        static TextBlock Note(string s) { var t = new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }; t.Classes.Add("muted"); return t; }
        var language = new ComboBox { ItemsSource = new[] { "Türkçe", "English" }, SelectedIndex = L.IsEnglish ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var folder = new TextBox { Text = app.WorkspaceFolder, PlaceholderText = L.T("Her seferinde sorulsun") };
        var pick = new Button { Content = L.T("Seç…"), Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(pick, Dock.Right);
        var url = new TextBox { Text = ai.Url, PlaceholderText = "http://llm-sunucu:8000/v1" };
        var model = new TextBox { Text = ai.Model, PlaceholderText = L.T("Bağlantıyı deneyince modeller listelenir") };
        var key = new TextBox { PasswordChar = '•', PlaceholderText = hasKey ? L.T("Değiştirmek için yaz") : L.T("Sunucu istemiyorsa boş bırak") };
        var trust = new CheckBox { Content = L.T("Sunucu sertifikasını doğrulama"), IsChecked = ai.TrustServerCertificate, Margin = new Thickness(0, 6, 0, 0) };
        var info = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), MaxHeight = 160 };
        var models = new ComboBox { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = L.T("Sunucudaki modeller"), Margin = new Thickness(0, 6, 0, 0) };
        models.SelectionChanged += (_, _) => { if (models.SelectedItem is string m) model.Text = m; };
        var (tst, ok, no) = (new Button { Content = L.T("Bağlantıyı dene") }, Accent(L.T("Kaydet")), CancelButton());
        var head = Section(L.T("Yapay zekâ (isteğe bağlı)"));
        head.Margin = new Thickness(0, 22, 0, 0);
        var w = Make(L.T("Ayarlar"), Stack(
            Section(L.T("Genel")), Label(L.T("Dil")), language,
            Label(L.T("Workspace klasörü")), new DockPanel { Children = { pick, folder } },
            Note(L.T("Yeni workspace'ler buraya kaydedilir, dosya açma penceresi burada başlar ve klasördekiler menüde listelenir. Var olan dosyalar taşınmaz.")),
            head, Note(L.T("Adres girersen hatalar açıklanır, aktarımdan önce yapılacak işin özeti çıkarılır. OpenAI uyumlu her sunucu olur. Tablo ve kolon adları, yapısal SQL ve hata metni bu adrese gönderilir; satır değerleri ayıklanır.")),
            Label(L.T("Adres")), url, Label("Model"), model, models, Label(L.T("API anahtarı")), key,
            Note(PasswordStore.CanPersist ? L.T("Anahtar Windows hesabınla şifrelenir, workspace dosyasına yazılmaz. Yapay zekâyı kapatmak için adresi boşalt.")
                : L.T("Bu işletim sisteminde anahtar diske yazılmaz, uygulama kapanınca unutulur. Yapay zekâyı kapatmak için adresi boşalt.")),
            trust, info, Buttons(tst, no, ok)), 500);

        pick.Click += async (_, _) =>
        {
            var start = string.IsNullOrWhiteSpace(folder.Text) ? null : await w.StorageProvider.TryGetFolderFromPathAsync(folder.Text.Trim());
            if ((await w.StorageProvider.OpenFolderPickerAsync(new() { Title = L.T("Workspace klasörü"), SuggestedStartLocation = start })).FirstOrDefault()?.TryGetLocalPath() is { } f) folder.Text = f;
        };
        string? Folder() => string.IsNullOrWhiteSpace(folder.Text) ? null : Path.TrimEndingDirectorySeparator(folder.Text.Trim().Trim('"'));

        bool Off() => string.IsNullOrWhiteSpace(url.Text);
        var testing = false;
        var fields = new Fields();
        fields.Add(folder, () => testing || Folder() is not { } f || Path.IsPathFullyQualified(f) && Directory.Exists(f) ? null : L.T("Bu klasör yok ya da ulaşılamıyor."));
        fields.Add(url, () => Off() && !testing || AiSettings.NormalizeUrl(url.Text) != null ? null : L.T("http:// ya da https:// ile başlayan bir adres yaz."));
        fields.Require(model, L.T("Model adını yaz ya da bağlantıyı deneyip seç."), () => !testing && !Off());
        AiSettings Read() => Off() ? new() : new() { Url = AiSettings.NormalizeUrl(url.Text)!, Model = model.Text?.Trim() ?? "", TrustServerCertificate = trust.IsChecked == true };
        string? Key() => string.IsNullOrWhiteSpace(key.Text) ? null : key.Text.Trim();
        tst.Click += async (_, _) =>
        {
            testing = true;
            var valid = fields.Check();
            testing = false;
            if (!valid) { info.Text = ""; return; }
            tst.IsEnabled = false;
            info.Text = L.T("Bağlanıyor…");
            try
            {
                var found = await test(Read(), Key());
                (models.ItemsSource, models.IsVisible) = (found, found.Count > 1);
                if (string.IsNullOrWhiteSpace(model.Text) && found.Count == 1) model.Text = found[0];
                var known = found.Count == 0 || string.IsNullOrWhiteSpace(model.Text) || found.Contains(model.Text.Trim());
                info.Text = !known ? L.F($"Bağlandı, ama '{model.Text}' modeli sunucuda yok.") : found.Count == 0 ? L.T("✓ Bağlandı; sunucu model listesi vermedi.") : L.F($"✓ Bağlandı; {found.Count} model var.");
            }
            catch (Exception e) { info.Text = $"✗ {e.Message}"; }
            tst.IsEnabled = true;
        };
        ok.Click += (_, _) => { if (fields.Check()) w.Close(new SettingsAnswer(language.SelectedIndex == 1 ? "en" : "tr", new() { WorkspaceFolder = Folder() }, Read(), Key())); };
        no.Click += (_, _) => w.Close(null);
        return w;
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

    public Task<EnvironmentAnswer?> EditEnvironment(EnvironmentConfig env, DbEngine engine, bool isNew, Func<EnvironmentConfig, string?, Task<TestResult>> test) =>
        CreateEnvironment(env, engine, isNew, test).ShowDialog<EnvironmentAnswer?>(owner);

    public static Window CreateEnvironment(EnvironmentConfig env, DbEngine engine, bool isNew, Func<EnvironmentConfig, string?, Task<TestResult>> test)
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
        var paste = new Button { Content = L.T("Connection string'den doldur…") };
        var (conn, fill) = (new TextBox { PlaceholderText = L.T("Connection string'i yapıştır") }, new Button { Content = L.T("Doldur"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top });
        DockPanel.SetDock(fill, Dock.Right);
        var import = Stack(Label("Connection string"), new DockPanel { Children = { fill, conn } });
        import.IsVisible = false;
        var body = Stack(paste, import, Required(L.T("Ad")), name, hostRow, Required(ora ? L.T("Servis adı") : L.T("Veritabanı")), db, win, login, schemaBox, enc, trust, prod, info);
        var w = Make(isNew ? L.T("Ortam ekle") : L.T("Ortamı düzenle"), Stack(body, Buttons(tst, no, ok)));
        var help = AiCard(L.T("Olası neden ve çözüm"), w, null, 150);
        help.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(help);

        var fields = new Fields();
        fields.Add(conn, () => string.IsNullOrWhiteSpace(conn.Text) ? null : L.T("Doldur'a bas ya da metni sil."));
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
        paste.Click += (_, _) => { (paste.IsVisible, import.IsVisible) = (false, true); conn.Focus(); };
        void Fill()
        {
            ImportedConnection c;
            try { c = ConnectionStringImport.Parse(engine, conn.Text); }
            catch (FormatException e) { info.Text = ""; DataValidationErrors.SetErrors(conn, [e.Message]); return; }
            (host.Text, port.Text, enc.IsChecked, trust.IsChecked) = (c.Host, c.Port?.ToString(), c.Encrypt, c.TrustServerCertificate);
            if (c.Database != null) db.Text = c.Database;
            if (c.UseWindowsAuth is { } windows) win.IsChecked = windows;
            if (c.User != null) user.Text = c.User;
            // Kullanıcı değiştiyse önceden yazılmış parola ona ait değildir.
            if (c.User != null || c.Password != null || c.UseWindowsAuth == true) pass.Text = c.UseWindowsAuth == true ? null : c.Password;
            conn.Text = ""; // parola ekranda açık kalmasın
            (paste.IsVisible, import.IsVisible, help.IsVisible) = (true, false, false);
            info.Text = L.T("Alanlar dolduruldu; kaydetmeden önce gözden geçir.");
            name.Focus();
        }
        fill.Click += (_, _) => Fill();
        conn.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { e.Handled = true; Fill(); } }; // pencerenin varsayılan düğmesi Kaydet
        tst.Click += async (_, _) =>
        {
            if (Read() is not { } c) return;
            tst.IsEnabled = false;
            info.Text = L.T("Bağlanıyor…");
            help.IsVisible = false;
            var r = await test(c, Password());
            info.Text = r.Text;
            tst.IsEnabled = true;
            if (r.Explain != null) await ((Func<AiText, Task>)help.Tag!)(r.Explain);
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

    public Task<bool> PreviewScript(string title, DeployScript script, string target, bool isProduction, bool canApply = true, AiText? summary = null) =>
        CreatePreview(title, script, target, isProduction, canApply, summary).ShowDialog<bool>(owner);

    public Window CreatePreview(string title, DeployScript script, string target, bool isProduction, bool canApply = true, AiText? summary = null)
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
        if (summary != null)
        {
            var card = AiCard(L.T("Yapılacak işin özeti"), w, summary, 150);
            card.Margin = new Thickness(0, 0, 0, 12);
            DockPanel.SetDock(card, Dock.Top);
            ((DockPanel)w.Content!).Children.Insert(0, card);
        }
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

    async Task<IStorageFolder?> Start(string? folder) => folder == null ? null : await owner.StorageProvider.TryGetFolderFromPathAsync(folder);

    public async Task<string?> PickOpen(string title, string extension = Workspace.Extension, string? folder = null) =>
        (await owner.StorageProvider.OpenFilePickerAsync(new() { Title = title, SuggestedStartLocation = await Start(folder), FileTypeFilter = [Type(extension)] })).FirstOrDefault()?.TryGetLocalPath();

    public async Task<string?> PickSave(string title, string suggested, string extension, string? folder = null) =>
        (await owner.StorageProvider.SaveFilePickerAsync(new()
        {
            Title = title, SuggestedStartLocation = await Start(folder), SuggestedFileName = string.Join("_", suggested.Split(Path.GetInvalidFileNameChars())), DefaultExtension = extension.TrimStart('.'), FileTypeChoices = [Type(extension)],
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
