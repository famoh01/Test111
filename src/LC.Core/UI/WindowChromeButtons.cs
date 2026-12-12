using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace LC.UI;

/// <summary>Minimize / maximize / close buttons drawn as engraved gold glyphs.</summary>
public enum ChromeGlyph
{
    Minimize,
    Maximize,
    Restore,
    Close,
    Settings,
    Folder,
    Globe,
    Refresh,
    Check,
    ChevronLeft,
    Stop,
    Shield,
    Play,
    Clock,
    Download,
    Wrench,
    Info,
    Telegram
}

public sealed class ChromeButton : FrameworkElement
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(ChromeGlyph), typeof(ChromeButton), new FrameworkPropertyMetadata(ChromeGlyph.Close, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsHoveredProperty = DependencyProperty.Register(
        nameof(IsHovered), typeof(bool), typeof(ChromeButton), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsDangerProperty = DependencyProperty.Register(
        nameof(IsDanger), typeof(bool), typeof(ChromeButton), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GlyphColorProperty = DependencyProperty.Register(
        nameof(GlyphColor), typeof(Color), typeof(ChromeButton), new FrameworkPropertyMetadata(Color.FromRgb(174, 166, 148), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TooltipTextProperty = DependencyProperty.Register(
        nameof(TooltipText), typeof(string), typeof(ChromeButton), new PropertyMetadata(null));

    public ChromeGlyph Glyph { get => (ChromeGlyph)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public bool IsHovered { get => (bool)GetValue(IsHoveredProperty); set => SetValue(IsHoveredProperty, value); }
    public bool IsDanger { get => (bool)GetValue(IsDangerProperty); set => SetValue(IsDangerProperty, value); }
    public Color GlyphColor { get => (Color)GetValue(GlyphColorProperty); set => SetValue(GlyphColorProperty, value); }
    public string? TooltipText { get => (string?)GetValue(TooltipTextProperty); set => SetValue(TooltipTextProperty, value); }

    private double _hoverAlpha;

    /// <summary>Raised when the button is clicked. XAML binds handlers to this like a Button.</summary>
    public event RoutedEventHandler? Click;

    public ChromeButton()
    {
        Width = 22;
        Height = 22;
        Cursor = Cursors.Hand;
        MouseEnter += (_, _) => AnimateHover(true);
        MouseLeave += (_, _) => AnimateHover(false);
        ToolTipOpening += (_, e) => { if (string.IsNullOrEmpty(TooltipText)) e.Handled = true; };
        SetValue(ToolTipProperty, TooltipText);
    }

    private void AnimateHover(bool entering)
    {
        var anim = new DoubleAnimation(entering ? 1 : 0, TimeSpan.FromMilliseconds(140));
        anim.Completed += (_, _) => IsHovered = entering;
        BeginAnimation(HoverAlphaProperty, anim);
    }

    private static readonly DependencyProperty HoverAlphaProperty = DependencyProperty.Register(
        nameof(HoverAlpha), typeof(double), typeof(ChromeButton), new PropertyMetadata(0.0, (d, _) => ((ChromeButton)d).InvalidateVisual()));

    private double HoverAlpha { get => (double)GetValue(HoverAlphaProperty); set => SetValue(HoverAlphaProperty, value); }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        e.Handled = true;
        Click?.Invoke(this, new RoutedEventArgs());
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space)
        {
            Click?.Invoke(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        var center = new Point(w / 2, h / 2);
        var color = IsHovered
            ? (IsDanger ? Color.FromRgb(236, 120, 96) : Color.FromRgb(232, 204, 132))
            : GlyphColor;
        var brush = new SolidColorBrush(color);
        var pen = new Pen(brush, 1.25) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        var s = Math.Min(w, h) * 0.5;

        if (HoverAlpha > 0.01 || IsHovered)
        {
            var bg = new SolidColorBrush(IsDanger
                ? Color.FromArgb((byte)(70 * Math.Max(HoverAlpha, IsHovered ? 1 : 0)), 143, 43, 34)
                : Color.FromArgb((byte)(46 * Math.Max(HoverAlpha, IsHovered ? 1 : 0)), 200, 162, 74));
            dc.DrawRoundedRectangle(bg, null, new Rect(1, 1, w - 2, h - 2), 2, 2);
        }

        switch (Glyph)
        {
            case ChromeGlyph.Minimize:
                dc.DrawLine(pen, new Point(center.X - s * 0.38, center.Y + s * 0.25), new Point(center.X + s * 0.38, center.Y + s * 0.25));
                break;
            case ChromeGlyph.Maximize:
                dc.DrawRectangle(null, pen, new Rect(center.X - s * 0.34, center.Y - s * 0.34, s * 0.68, s * 0.68));
                break;
            case ChromeGlyph.Restore:
                dc.DrawRectangle(null, pen, new Rect(center.X - s * 0.34, center.Y - s * 0.18, s * 0.56, s * 0.56));
                dc.DrawLine(pen, new Point(center.X - s * 0.1, center.Y - s * 0.18), new Point(center.X - s * 0.1, center.Y - s * 0.4));
                dc.DrawLine(pen, new Point(center.X - s * 0.1, center.Y - s * 0.4), new Point(center.X + s * 0.4, center.Y - s * 0.4));
                dc.DrawLine(pen, new Point(center.X + s * 0.4, center.Y - s * 0.4), new Point(center.X + s * 0.4, center.Y + s * 0.1));
                break;
            case ChromeGlyph.Close:
                dc.DrawLine(pen, new Point(center.X - s * 0.3, center.Y - s * 0.3), new Point(center.X + s * 0.3, center.Y + s * 0.3));
                dc.DrawLine(pen, new Point(center.X + s * 0.3, center.Y - s * 0.3), new Point(center.X - s * 0.3, center.Y + s * 0.3));
                break;
            case ChromeGlyph.Settings:
                DrawGear(dc, center, s * 0.62, brush, pen);
                break;
            case ChromeGlyph.Folder:
                DrawFolder(dc, center, s, pen);
                break;
            case ChromeGlyph.Globe:
                DrawGlobe(dc, center, s * 0.7, pen);
                break;
            case ChromeGlyph.Refresh:
                DrawRefresh(dc, center, s * 0.6, pen);
                break;
            case ChromeGlyph.Check:
                dc.DrawLine(pen, new Point(center.X - s * 0.35, center.Y), new Point(center.X - s * 0.08, center.Y + s * 0.26));
                dc.DrawLine(pen, new Point(center.X - s * 0.08, center.Y + s * 0.26), new Point(center.X + s * 0.38, center.Y - s * 0.3));
                break;
            case ChromeGlyph.ChevronLeft:
                dc.DrawLine(pen, new Point(center.X + s * 0.15, center.Y - s * 0.35), new Point(center.X - s * 0.2, center.Y));
                dc.DrawLine(pen, new Point(center.X - s * 0.2, center.Y), new Point(center.X + s * 0.15, center.Y + s * 0.35));
                break;
            case ChromeGlyph.Stop:
                var square = new Rect(center.X - s * 0.3, center.Y - s * 0.3, s * 0.6, s * 0.6);
                dc.DrawRoundedRectangle(brush, null, square, 1.5, 1.5);
                break;
            case ChromeGlyph.Shield:
                DrawShield(dc, center, s * 0.75, pen);
                break;
            case ChromeGlyph.Play:
                var tri = new StreamGeometry();
                using (var ctx = tri.Open())
                {
                    ctx.BeginFigure(new Point(center.X - s * 0.28, center.Y - s * 0.36), true, true);
                    ctx.LineTo(new Point(center.X + s * 0.36, center.Y), true, false);
                    ctx.LineTo(new Point(center.X - s * 0.28, center.Y + s * 0.36), true, false);
                }
                tri.Freeze();
                dc.DrawGeometry(brush, null, tri);
                break;
            case ChromeGlyph.Clock:
                DrawClock(dc, center, s * 0.68, pen);
                break;
            case ChromeGlyph.Download:
                dc.DrawLine(pen, new Point(center.X, center.Y - s * 0.38), new Point(center.X, center.Y + s * 0.16));
                dc.DrawLine(pen, new Point(center.X - s * 0.24, center.Y - s * 0.06), new Point(center.X, center.Y + s * 0.18));
                dc.DrawLine(pen, new Point(center.X + s * 0.24, center.Y - s * 0.06), new Point(center.X, center.Y + s * 0.18));
                dc.DrawLine(pen, new Point(center.X - s * 0.34, center.Y + s * 0.36), new Point(center.X + s * 0.34, center.Y + s * 0.36));
                break;
            case ChromeGlyph.Wrench:
                dc.DrawEllipse(null, pen, new Point(center.X - s * 0.16, center.Y - s * 0.16), s * 0.2, s * 0.2);
                dc.DrawLine(pen, new Point(center.X - s * 0.02, center.Y - s * 0.02), new Point(center.X + s * 0.34, center.Y + s * 0.34));
                break;
            case ChromeGlyph.Info:
                dc.DrawEllipse(null, pen, center, s * 0.6, s * 0.6);
                dc.DrawLine(pen, new Point(center.X, center.Y - s * 0.12), new Point(center.X, center.Y + s * 0.26));
                dc.DrawEllipse(brush, null, new Point(center.X, center.Y - s * 0.3), 1.2, 1.2);
                break;
            case ChromeGlyph.Telegram:
                dc.DrawEllipse(null, pen, center, s * 0.62, s * 0.62);
                dc.DrawLine(pen, new Point(center.X - s * 0.26, center.Y + s * 0.02), new Point(center.X + s * 0.3, center.Y - s * 0.24));
                dc.DrawLine(pen, new Point(center.X + s * 0.3, center.Y - s * 0.24), new Point(center.X + s * 0.1, center.Y + s * 0.3));
                break;
        }
    }

    private static void DrawGear(DrawingContext dc, Point c, double r, Brush brush, Pen pen)
    {
        dc.DrawEllipse(null, pen, c, r * 0.45, r * 0.45);
        for (var i = 0; i < 8; i++)
        {
            var angle = i * Math.PI / 4;
            var p1 = new Point(c.X + Math.Cos(angle) * r * 0.55, c.Y + Math.Sin(angle) * r * 0.55);
            var p2 = new Point(c.X + Math.Cos(angle) * r * 0.95, c.Y + Math.Sin(angle) * r * 0.95);
            dc.DrawLine(pen, p1, p2);
        }
    }

    private static void DrawFolder(DrawingContext dc, Point c, double s, Pen pen)
    {
        var tab = new StreamGeometry();
        using (var ctx = tab.Open())
        {
            ctx.BeginFigure(new Point(c.X - s * 0.5, c.Y - s * 0.18), false, true);
            ctx.LineTo(new Point(c.X - s * 0.2, c.Y - s * 0.38), true, false);
            ctx.LineTo(new Point(c.X + s * 0.2, c.Y - s * 0.38), true, false);
            ctx.LineTo(new Point(c.X + s * 0.5, c.Y - s * 0.18), true, false);
            ctx.LineTo(new Point(c.X + s * 0.5, c.Y + s * 0.36), true, false);
            ctx.LineTo(new Point(c.X - s * 0.5, c.Y + s * 0.36), true, false);
        }
        tab.Freeze();
        dc.DrawGeometry(null, pen, tab);
    }

    private static void DrawGlobe(DrawingContext dc, Point c, double r, Pen pen)
    {
        dc.DrawEllipse(null, pen, c, r, r);
        dc.DrawEllipse(null, pen, c, r * 0.45, r);
        dc.DrawLine(pen, new Point(c.X - r, c.Y), new Point(c.X + r, c.Y));
    }

    private static void DrawRefresh(DrawingContext dc, Point c, double r, Pen pen)
    {
        var arc = new StreamGeometry();
        using (var ctx = arc.Open())
        {
            ctx.BeginFigure(new Point(c.X + r * 0.1, c.Y - r), false, false);
            ctx.ArcTo(new Point(c.X + r * 0.1, c.Y + r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
        }
        arc.Freeze();
        dc.DrawGeometry(null, pen, arc);
        dc.DrawLine(pen, new Point(c.X + r * 0.1, c.Y - r), new Point(c.X - r * 0.3, c.Y - r * 0.62));
        dc.DrawLine(pen, new Point(c.X + r * 0.1, c.Y + r), new Point(c.X + r * 0.5, c.Y + r * 0.6));
    }

    private static void DrawShield(DrawingContext dc, Point c, double r, Pen pen)
    {
        var shield = new StreamGeometry();
        using (var ctx = shield.Open())
        {
            ctx.BeginFigure(new Point(c.X, c.Y - r), false, true);
            ctx.LineTo(new Point(c.X + r * 0.8, c.Y - r * 0.6), true, false);
            ctx.LineTo(new Point(c.X + r * 0.6, c.Y + r * 0.3), true, false);
            ctx.LineTo(new Point(c.X, c.Y + r), true, false);
            ctx.LineTo(new Point(c.X - r * 0.6, c.Y + r * 0.3), true, false);
            ctx.LineTo(new Point(c.X - r * 0.8, c.Y - r * 0.6), true, false);
        }
        shield.Freeze();
        dc.DrawGeometry(null, pen, shield);
    }

    private static void DrawClock(DrawingContext dc, Point c, double r, Pen pen)
    {
        dc.DrawEllipse(null, pen, c, r, r);
        dc.DrawLine(pen, c, new Point(c.X, c.Y - r * 0.6));
        dc.DrawLine(pen, c, new Point(c.X + r * 0.42, c.Y + r * 0.18));
    }
}
