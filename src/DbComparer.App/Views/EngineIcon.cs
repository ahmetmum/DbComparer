using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DbComparer.Core.Schema;

namespace DbComparer.App.Views;

/// <summary>Veritabanı motorunun simgesi. Çizimler bu uygulama içindir; üreticilerin logoları değildir.</summary>
public sealed class EngineIcon : Control
{
    sealed record Art(string Back, string Fore, string Path, Point[] Eyes);
    static readonly Dictionary<string, Art> All = new()
    {
        ["PostgreSql"] = new("#336791", "#FFFFFF", "M8.6,4.6 C5.6,2.9 2.2,5 2.2,9 C2.2,12.6 4.4,15 7,14.2 C6.2,11 6.6,7 8.6,4.6 Z M15.4,4.6 C18.4,2.9 21.8,5 21.8,9 C21.8,12.6 19.6,15 17,14.2 C17.8,11 17.4,7 15.4,4.6 Z M12,3.6 C15,3.6 16.4,6.4 16.2,9.8 C16.1,12 14.9,13 14.4,14.4 C14,15.8 13.9,17 14.1,18 C14.3,18.9 15.3,18.9 15.6,18 L15.8,17 L18,17.4 C17.9,20 16.6,21.4 14.7,21.4 C12,21.4 11,19.6 10.6,17.4 C10.2,15 9.3,13.6 8.5,12.4 C7.3,8.4 8.4,3.6 12,3.6 Z", [new(10.2, 8.6), new(13.8, 8.6)]),
        ["SqlServer"] = new("#B7252B", "#FFFFFF", "M5,6 C5,2.9 19,2.9 19,6 C19,9.1 5,9.1 5,6 Z M5,8.6 C7,10.9 17,10.9 19,8.6 V12.2 C19,15.3 5,15.3 5,12.2 Z M5,14.8 C7,17.1 17,17.1 19,14.8 V18.2 C19,21.3 5,21.3 5,18.2 Z", []),
        ["MySql"] = new("#00758F", "#FFFFFF", "M4,20 C2.9,18.9 2.2,17.8 2,16.4 C3,16.7 3.9,16.7 4.6,16.3 C5.4,10.6 8.4,7 12.4,5.9 C12.3,4.6 11.7,3.6 10.9,2.8 C13.2,2.9 15.1,3.9 16,5.7 C18.3,6.3 19.7,7.8 20.2,9.6 L22.6,11.2 C21.9,12 20.6,12.2 19.2,12 C17.6,11.8 16.2,11.6 14.8,11.9 C15,13.4 14.5,14.8 13.4,15.8 C13,14.5 12.2,13.4 11.2,12.9 C8.9,13.7 7.3,15.2 6.6,17.4 C6.9,18.4 7.7,19.1 8.7,19.5 C7.2,20.3 5.5,20.4 4,20 Z", [new(17.6, 8.6)]),
        ["MariaDb"] = new("#1F3A4D", "#E3B088", "M2.4,18.6 C4.2,18.6 5.4,17.9 6.5,16.4 C8.3,13.7 10.4,12.7 12.2,11 C13.4,9.8 13.5,8.5 13.8,7.1 C14.3,5 16,3.9 17.9,4.2 C19.3,4.4 20.1,5.3 20.7,6.3 L22.4,7.3 C22,8.5 20.9,8.9 19.5,8.9 C19,10.8 19.4,12 19.2,13.6 C18.9,15.9 17.8,17.2 16.4,18.1 L19.4,19.8 C17.2,20.5 14.9,20.2 13.2,19.3 C10.8,19.9 7.9,20 5.8,20.4 C4.4,20.6 3,20 2.4,18.6 Z", [new(17.9, 6.6)]),
        ["Oracle"] = new("#FFFFFF", "#E2231A", "M7.8,6.4 H16.2 A5.6,5.6 0 0 1 16.2,17.6 H7.8 A5.6,5.6 0 0 1 7.8,6.4 Z M8.2,9.2 A2.8,2.8 0 0 0 8.2,14.8 H15.8 A2.8,2.8 0 0 0 15.8,9.2 Z", []),
    };
    static readonly Dictionary<string, (IBrush back, IBrush fore, Geometry path, Point[] eyes)> Cache = [];

    public static readonly StyledProperty<DbEngine> EngineProperty = AvaloniaProperty.Register<EngineIcon, DbEngine>(nameof(Engine));
    public static readonly StyledProperty<bool> IsMariaDbProperty = AvaloniaProperty.Register<EngineIcon, bool>(nameof(IsMariaDb));
    public DbEngine Engine { get => GetValue(EngineProperty); set => SetValue(EngineProperty, value); }
    /// <summary>MySQL ve MariaDB aynı motorla açılır; sunucunun hangisi olduğu keşifle öğrenilir.</summary>
    public bool IsMariaDb { get => GetValue(IsMariaDbProperty); set => SetValue(IsMariaDbProperty, value); }

    static EngineIcon()
    {
        AffectsRender<EngineIcon>(EngineProperty, IsMariaDbProperty);
        WidthProperty.OverrideDefaultValue<EngineIcon>(20);
        HeightProperty.OverrideDefaultValue<EngineIcon>(20);
    }

    public override void Render(DrawingContext g)
    {
        var name = Engine == DbEngine.MySql && IsMariaDb ? "MariaDb" : Engine.ToString();
        if (!Cache.TryGetValue(name, out var a))
        {
            var art = All[name];
            Cache[name] = a = (Brush.Parse(art.Back), Brush.Parse(art.Fore), Geometry.Parse("F0 " + art.Path), art.Eyes);
        }
        var s = Math.Min(Bounds.Width, Bounds.Height) / 24;
        using var _ = g.PushTransform(Matrix.CreateScale(s, s));
        g.DrawRectangle(a.back, new Pen(new SolidColorBrush(Colors.Black, 0.18), 0.6), new RoundedRect(new Rect(0.4, 0.4, 23.2, 23.2), 5.5));
        using var __ = g.PushTransform(Matrix.CreateTranslation(-12, -12) * Matrix.CreateScale(0.84, 0.84) * Matrix.CreateTranslation(12, 12));
        g.DrawGeometry(a.fore, null, a.path);
        foreach (var e in a.eyes) g.DrawEllipse(a.back, null, e, 0.9, 0.9);
    }
}
