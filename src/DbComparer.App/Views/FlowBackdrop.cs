using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DbComparer.Core;

namespace DbComparer.App.Views;

/// <summary>İlk ekranın arka planı: ortamların yayın akışındaki sırası ve uygulamanın üç adımı. Metnin sağında kalan alana sığar.</summary>
public sealed class FlowBackdrop : Control
{
    const double Width0 = 650, Height0 = 550, CardW = 200, CardH = 118, StepX = 150, StepY = 144;
    enum Mark { None, Add, Mod, Del }

    // Satırlar Dev'e göre farkı gösterir; akışın ilerisindeki ortam daha geridedir.
    static readonly (string name, string color, Mark[] rows)[] Cards =
    [
        ("Dev", "Dev", [Mark.None, Mark.None, Mark.None]),
        ("Test", "Test", [Mark.None, Mark.Mod, Mark.None]),
        ("QA", "Qa", [Mark.None, Mark.Mod, Mark.Add]),
        ("Prod", "Prod", [Mark.Del, Mark.Mod, Mark.Add]),
    ];
    static string[] Steps => [L.T("Karşılaştır"), L.T("Önizle"), L.T("Aktar")];

    public static readonly StyledProperty<double> FlowLeftProperty = AvaloniaProperty.Register<FlowBackdrop, double>(nameof(FlowLeft));
    /// <summary>Çizimin başlayabileceği yer; solu metne ayrılır.</summary>
    public double FlowLeft { get => GetValue(FlowLeftProperty); set => SetValue(FlowLeftProperty, value); }

    static FlowBackdrop()
    {
        AffectsRender<FlowBackdrop>(FlowLeftProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<FlowBackdrop>(false);
    }
    public FlowBackdrop() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    IBrush Look(string key) => this.TryFindResource(key, ActualThemeVariant, out var x) && x is IBrush b ? b : Brushes.Gray;
    static IBrush Fade(IBrush b, double opacity) => new SolidColorBrush(((ISolidColorBrush)b).Color, opacity);
    FormattedText Text(string s, double size, IBrush brush, FontWeight weight = FontWeight.SemiBold) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(GetValue(Avalonia.Controls.Documents.TextElement.FontFamilyProperty), FontStyle.Normal, weight), size, brush);

    public override void Render(DrawingContext g)
    {
        var (w, h) = (Bounds.Width, Bounds.Height);
        var muted = Look("Muted");
        var dot = Fade(muted, 0.16);
        for (var x = 14.0; x < w; x += 28)
            for (var y = 14.0; y < h; y += 28) g.DrawEllipse(dot, null, new Point(x, y), 1.1, 1.1);

        var scale = Math.Min(1.2, Math.Min((w - FlowLeft - 60) / Width0, (h - 30) / Height0));
        if (scale < 0.35) return;
        using var _ = g.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(FlowLeft + (w - FlowLeft - Width0 * scale) / 2, (h - Height0 * scale) / 2));
        for (var i = 0; i < Cards.Length; i++)
        {
            var at = new Point(i * StepX, Height0 - CardH - i * StepY);
            if (i < Steps.Length) Arrow(g, at, Steps[i], muted);
            Card(g, at, Cards[i]);
        }
    }

    void Arrow(DrawingContext g, Point card, string step, IBrush muted)
    {
        var (x, y) = (card.X + 70, card.Y - 8);
        var (tx, ty) = (card.X + StepX - 10, card.Y - StepY + CardH / 2);
        var pen = new Pen(Fade(muted, 0.75), 2, null, PenLineCap.Round, PenLineJoin.Round);
        g.DrawGeometry(null, pen, Geometry.Parse(FormattableString.Invariant($"M{x},{y} C{x},{ty + 14} {x + 14},{ty} {tx},{ty} M{tx - 8},{ty - 6} L{tx},{ty} L{tx - 8},{ty + 6}")));
        var label = Text(step, 14, muted);
        g.DrawText(label, new Point(x - 14 - label.Width, y - 42));
    }

    void Card(DrawingContext g, Point at, (string name, string color, Mark[] rows) card)
    {
        var (back, fore) = (Look(card.color + "Bg"), Look(card.color + "Fg"));
        g.DrawRectangle(back, new Pen(Fade(fore, 0.28), 1.2), new RoundedRect(new Rect(at, new Size(CardW, CardH)), 13));
        // Veritabanı silindiri
        var (cx, cy) = (at.X + 25, at.Y + 17);
        g.DrawGeometry(null, new Pen(fore, 1.8), Geometry.Parse(FormattableString.Invariant(
            $"M{cx - 8},{cy} A8,3.2 0 1 1 {cx + 8},{cy} A8,3.2 0 1 1 {cx - 8},{cy} V{cy + 14} A8,3.2 0 0 0 {cx + 8},{cy + 14} V{cy} M{cx - 8},{cy + 7} A8,3.2 0 0 0 {cx + 8},{cy + 7}")));
        g.DrawText(Text(card.name, 17, fore, FontWeight.Bold), new Point(at.X + 43, at.Y + 13));
        for (var r = 0; r < card.rows.Length; r++)
        {
            var y = at.Y + 53 + r * 20;
            var line = Fade(fore, 0.26);
            g.DrawRectangle(line, null, new RoundedRect(new Rect(at.X + 17, y, 44, 7), 3.5));
            g.DrawRectangle(line, null, new RoundedRect(new Rect(at.X + 69, y, 62 - r * 13, 7), 3.5));
            if (card.rows[r] == Mark.None) continue;
            var key = card.rows[r].ToString();
            var c = new Point(at.X + CardW - 27, y + 3.5);
            g.DrawRectangle(Look(key + "Bg"), new Pen(Fade(Look(key + "Fg"), 0.35), 1), new RoundedRect(new Rect(c.X - 11, c.Y - 7.5, 22, 15), 5));
            var pen = new Pen(Look(key + "Fg"), 1.7, null, PenLineCap.Round);
            if (card.rows[r] == Mark.Mod) g.DrawGeometry(null, pen, Geometry.Parse(FormattableString.Invariant($"M{c.X - 4},{c.Y + 1} Q{c.X - 2},{c.Y - 3} {c.X},{c.Y} T{c.X + 4},{c.Y - 1}")));
            else g.DrawLine(pen, c.WithX(c.X - 3.5), c.WithX(c.X + 3.5));
            if (card.rows[r] == Mark.Add) g.DrawLine(pen, c.WithY(c.Y - 3.5), c.WithY(c.Y + 3.5));
        }
    }
}
