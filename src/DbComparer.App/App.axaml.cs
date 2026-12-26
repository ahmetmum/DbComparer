using System.Globalization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DbComparer.App.ViewModels;
using DbComparer.App.Views;
using DbComparer.Core;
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
            Open(desktop, desktop.Args?.FirstOrDefault(a => a.EndsWith(Workspace.Extension, StringComparison.OrdinalIgnoreCase)), null);
        }
        base.OnFrameworkInitializationCompleted();
    }

    static string? SavedLanguage()
    {
        try { return File.ReadAllText(LanguageFile).Trim() is "tr" or "en" ? File.ReadAllText(LanguageFile).Trim() : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Metinler pencere kurulurken okunduğu için dil değişince pencere yenisiyle değiştirilir.</summary>
    static void Open(IClassicDesktopStyleApplicationLifetime desktop, string? path, MainViewModel? previous)
    {
        var old = desktop.MainWindow;
        var window = new MainWindow();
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
            (window.Position, window.Width, window.Height, window.WindowState) = (old.Position, old.Width, old.Height, old.WindowState);
        }
        desktop.MainWindow = window;
        vm.OpenInitial(path);
        if (old == null) return; // ilk pencereyi Avalonia gösterir
        window.Show();
        old.Close();
    }
}
