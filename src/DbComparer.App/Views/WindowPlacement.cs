using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using DbComparer.Core.Workspaces;

namespace DbComparer.App.Views;

/// <summary>Ana pencere kapatıldığı boyutta (ya da ekranı kaplamış olarak) açılır. Konum saklanmaz: ekran düzeni değişse de pencere ortada görünür.</summary>
public sealed class WindowPlacement
{
    sealed record Saved(double Width, double Height, bool Maximized);
    static string FilePath => Path.Combine(AppPaths.Root, "window.json");

    readonly Window _window;
    Size _normal;
    bool _maximized;

    WindowPlacement(Window window)
    {
        _window = window;
        if (Load() is { } s)
        {
            // Küçük bir ekrana geçildiyse pencere dışarı taşmasın.
            var limit = window.Screens.Primary is { } p ? p.WorkingArea.Size.ToSize(p.Scaling) : Size.Infinity;
            window.Width = Math.Max(window.MinWidth, Math.Min(s.Width, limit.Width));
            window.Height = Math.Max(window.MinHeight, Math.Min(s.Height, limit.Height));
            if (s.Maximized) window.WindowState = WindowState.Maximized;
        }
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        (_normal, _maximized) = (new(window.Width, window.Height), window.WindowState == WindowState.Maximized);
        window.PropertyChanged += (_, e) =>
        {
            // Ekranı kaplarken boyut, durumdan önce değişir; ikisi de yerine oturduktan sonra bakılır.
            if (e.Property == TopLevel.ClientSizeProperty || e.Property == Window.WindowStateProperty) Dispatcher.UIThread.Post(Track, DispatcherPriority.Background);
        };
        window.Closing += (_, _) => { Track(); Save(); };
    }

    public static WindowPlacement Attach(Window window) => new(window);

    void Track()
    {
        if (!_window.IsVisible || _window.WindowState == WindowState.Minimized) return; // simge durumundayken kapanırsa önceki hali geçerli
        _maximized = _window.WindowState != WindowState.Normal;
        if (!_maximized) _normal = _window.ClientSize;
    }

    static Saved? Load()
    {
        try { return JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath)) is { Width: > 0 and < 20000, Height: > 0 and < 20000 } s ? s : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(new Saved(_normal.Width, _normal.Height, _maximized)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // yalnızca görünüm tercihi
    }
}
