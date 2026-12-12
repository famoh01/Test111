using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace LC.Launcher.Controls;

/// <summary>
/// The launcher's progress bar: recessed trench, animated gold→ember fill with a moving
/// sheen and a determinate/indeterminate mode. Rendered by hand for full control over the
/// fantasy styling and to avoid the default WPF chrome.
/// </summary>
public sealed class DarkProgressBar : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(DarkProgressBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnValueChanged, CoerceValue));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(DarkProgressBar),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsIndeterminateProperty = DependencyProperty.Register(
        nameof(IsIndeterminate), typeof(bool), typeof(DarkProgressBar),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnIndeterminateChanged));

    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(
        nameof(Accent), typeof(Brush), typeof(DarkProgressBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowGlowProperty = DependencyProperty.Register(
        nameof(ShowGlow), typeof(bool), typeof(DarkProgressBar),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    private static double CoerceValue(DependencyObject d, object baseValue)
    {
        var bar = (DarkProgressBar)d;
        return Math.Clamp((double)baseValue, 0, bar.Maximum);
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((DarkProgressBar)d).InvalidateVisual();

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public bool IsIndeterminate { get => (bool)GetValue(IsIndeterminateProperty); set => SetValue(IsIndeterminateProperty, value); }
    public Brush? Accent { get => (Brush?)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public bool ShowGlow { get => (bool)GetValue(ShowGlowProperty); set => SetValue(ShowGlowProperty, value); }

    private double _phase;
    private bool _animating;

    public DarkProgressBar()
    {
        Height = 18;
        MinHeight = 10;
        IsHitTestVisible = false;
        Loaded += (_, _) => StartAnimation();
        Unloaded += (_, _) => CompositionTarget.Rendering -= OnFrame;
    }

    private static void OnIndeterminateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (DarkProgressBar)d;
        if ((bool)e.NewValue) bar.StartAnimation();
    }

    private void StartAnimation()
    {
        if (_animating) return;
        _animating = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        _phase = (_phase + 1.1) % 360;
        if (IsIndeterminate || ShowGlow) InvalidateVisual();
        if (!IsVisible) { CompositionTarget.Rendering -= OnFrame; _animating = false; }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 4 || h <= 4) return;

        var trench = new Rect(0.5, 0.5, w - 1, h - 1);
        var trenchFill = new LinearGradientBrush(Color.FromRgb(8, 9, 12), Color.FromRgb(17, 19, 25), 90);
        var trenchPen = new Pen(new SolidColorBrush(Color.FromArgb(200, 58, 52, 40)), 1);
        trenchPen.Freeze();
        dc.DrawRoundedRectangle(trenchFill, trenchPen, trench, 2.5, 2.5);

        var inner = new Rect(2.5, 2.5, w - 5, h - 5);
        var percent = Maximum > 0 ? Math.Clamp(Value / Maximum, 0, 1) : 0;

        if (IsIndeterminate)
        {
            var barW = Math.Max(24, inner.Width * 0.28);
            var shift = (Math.Sin(_phase * Math.PI / 180) * 0.5 + 0.5) * (inner.Width - barW);
            dc.PushClip(new RectangleGeometry(inner, 2, 2));
            DrawFill(dc, new Rect(inner.X + shift, inner.Y, barW, inner.Height), _phase);
            dc.Pop();
            return;
        }

        if (percent <= 0) return;

        var fillRect = new Rect(inner.X, inner.Y, Math.Max(0, inner.Width * percent), inner.Height);
        dc.PushClip(new RectangleGeometry(inner, 2, 2));
        DrawFill(dc, fillRect, _phase);
        dc.Pop();
    }

    private void DrawFill(DrawingContext dc, Rect fillRect, double phase)
    {
        if (fillRect.Width <= 0) return;
        var accent = Accent as SolidColorBrush;
        var gold = accent?.Color ?? Color.FromRgb(200, 162, 74);
        var gradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        gradient.GradientStops.Add(new GradientStop(Lighten(gold, 0.45), 0));
        gradient.GradientStops.Add(new GradientStop(gold, 0.42));
        gradient.GradientStops.Add(new GradientStop(Darken(gold, 0.30), 1));

        if (ShowGlow)
        {
            var glow = new RadialGradientBrush
            {
                GradientOrigin = new Point(0.5, 0.5),
                Center = new Point(0.5, 0.5),
                RadiusX = 0.6,
                RadiusY = 1.1
            };
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(90, gold.R, gold.G, gold.B), 0));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, gold.R, gold.G, gold.B), 1));
            dc.DrawRectangle(glow, null, new Rect(fillRect.X - 6, fillRect.Y - 4, fillRect.Width + 12, fillRect.Height + 8));
        }

        dc.DrawRectangle(gradient, null, fillRect);

        // Travelling sheen.
        var sheenX = fillRect.X + (phase / 360.0) * fillRect.Width * 1.6 - fillRect.Width * 0.3;
        var sheenBrush = new LinearGradientBrush(Color.FromArgb(0, 255, 255, 255), Color.FromArgb(110, 255, 245, 220), 0);
        sheenBrush.StartPoint = new Point(0, 0);
        sheenBrush.EndPoint = new Point(1, 0);
        sheenBrush.GradientStops.Insert(0, new GradientStop(Color.FromArgb(0, 255, 255, 255), 0));
        var sheenRect = new Rect(sheenX, fillRect.Y, Math.Max(24, fillRect.Width * 0.22), fillRect.Height);
        dc.PushClip(new RectangleGeometry(fillRect));
        dc.DrawRectangle(sheenBrush, null, sheenRect);
        dc.Pop();

        // Leading edge highlight.
        var edge = new SolidColorBrush(Color.FromArgb(200, 255, 240, 200));
        dc.DrawRectangle(edge, null, new Rect(fillRect.Right - 1.5, fillRect.Y, 1.5, fillRect.Height));
    }

    private static Color Lighten(Color c, double amount) => Color.FromRgb(
        (byte)Math.Min(255, c.R + 255 * amount), (byte)Math.Min(255, c.G + 255 * amount), (byte)Math.Min(255, c.B + 255 * amount));

    private static Color Darken(Color c, double amount) => Color.FromRgb(
        (byte)Math.Max(0, c.R - 255 * amount), (byte)Math.Max(0, c.G - 255 * amount), (byte)Math.Max(0, c.B - 255 * amount));
}
