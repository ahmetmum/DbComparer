using System.Globalization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DbComparer.App.ViewModels;
using DbComparer.App.Views;
using DbComparer.Core;
using DbComparer.Core.Reports;
using DbComparer.Core.Workspaces;

namespace DbComparer.App;

public partial class App : Application
{
    static string LanguageFile => Path.Combine(AppPaths.Root, "language.txt");

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            L.Use(SavedLanguage() ?? (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr" ? "tr" : "en"));
            if (desktop.Args is [CheckTask.Argument, var file, var reference]) _ = Check(desktop, file, reference);
            else Open(desktop, desktop.Args?.FirstOrDefault(a => a.EndsWith(Workspace.Extension, StringComparison.OrdinalIgnoreCase)), null);
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Görev Zamanlayıcı'dan gelir: ana pencere açılmaz, yalnızca sonuç değiştiyse küçük pencere çıkar.</summary>
    static async Task Check(IClassicDesktopStyleApplicationLifetime desktop, string file, string reference)
    {
        desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
        var (title, text, report) = ("DbComparer: " + Path.GetFileNameWithoutExtension(file), "", (string?)null);
        try
        {
            var r = await Task.Run(() => ScheduledCheck.RunAsync(file, Guid.Parse(reference), new PasswordStore()));
            if (!r.Changed) { desktop.Shutdown(); return; }
            text = string.Join("\n", [r.Different == 0 ? L.T("Şema farkı kalmadı.") : L.F($"{r.Different} ortamda şema farkı var; sonuç son kontrolden bu yana değişti."), .. r.Errors]);
            report = r.Report;
        }
        catch (Exception e) { text = L.F($"Zamanlanmış kontrol çalışmadı: {e.Message}"); }
        var w = WindowDialogs.CreateCheckNotice(title, text, report);
        w.Closed += (_, _) => desktop.Shutdown();
        w.Show();
    }

    static string? SavedLanguage()
    {
        try { return File.ReadAllText(LanguageFile).Trim() is "tr" or "en" ? File.ReadAllText(LanguageFile).Trim() : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static WindowPlacement? _placement;

    /// <summary>Metinler pencere kurulurken okunduğu için dil değişince pencere yenisiyle değiştirilir.</summary>
    static void Open(IClassicDesktopStyleApplicationLifetime desktop, string? path, MainViewModel? previous)
    {
        var old = desktop.MainWindow;
        _placement?.Save();
        var window = new MainWindow();
        _placement = WindowPlacement.Attach(window);
        var vm = new MainViewModel(new WindowDialogs(window), previous?.Passwords);
        vm.ChangeLanguage = language =>
        {
            L.Use(language);
            try { Directory.CreateDirectory(AppPaths.Root); File.WriteAllText(LanguageFile, language); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // seçim bu oturumda yine geçerli
            vm.ClearResults(); // açık tablo ayarları kaydedilsin
            Open(desktop, vm.WorkspacePath, vm);
        };
        window.DataContext = vm;
        if (old != null)
        {
            window.WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.Manual;
            window.Position = old.Position;
        }
        desktop.MainWindow = window;
        vm.OpenInitial(path);
        if (old == null) return; // ilk pencereyi Avalonia gösterir
        window.Show();
        old.Close();
    }
}
