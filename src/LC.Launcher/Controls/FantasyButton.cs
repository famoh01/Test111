using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace LC.Launcher.Controls;

/// <summary>
/// Custom-drawn fantasy action button: beveled stone plate, gold inlay border, sheen,
/// ember glow on hover, "pressed" inset and a soft pulse for the primary (Start Game) style.
/// Drawn in code so it scales crisply at any DPI and needs no image assets.
/// </summary>
public sealed class FantasyButton : Button
{
    public enum ButtonKind
    {
        Secondary,
        Primary,
        Danger,
        Ghost
    }

    private static readonly DependencyPropertyKey IsHoveredKey =
        DependencyProperty.RegisterReadOnly(nameof(IsHovered), typeof(bool), typeof(FantasyButton), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsHoveredProperty = IsHoveredKey.DependencyProperty;

    private static readonly DependencyPropertyKey IsPressedKey =
        DependencyProperty.RegisterReadOnly(nameof(IsPressed), typeof(bool), typeof(FantasyButton), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsPressedProperty = IsPressedKey.DependencyProperty;

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(ButtonKind), typeof(FantasyButton),
        new FrameworkPropertyMetadata(ButtonKind.Secondary, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GlowProperty = DependencyProperty.Register(
        nameof(Glow), typeof(double), typeof(FantasyButton), new PropertyMetadata(0.0, OnGlowChanged));

    private static void OnGlowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((FantasyButton)d).InvalidateVisual();

    public bool IsHovered => (bool)GetValue(IsHoveredProperty);
    public bool IsPressed => (bool)GetValue(IsPressedProperty);
    public ButtonKind Kind { get => (ButtonKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }

    /// <summary>0..1 ambient glow (pulsed for the primary button).</summary>
    public double Glow { get => (double)GetValue(GlowProperty); set => SetValue(GlowProperty, value); }

    static FantasyButton()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(FantasyButton), new FrameworkPropertyMetadata(typeof(FantasyButton)));
    }

    public FantasyButton()
    {
        Focusable = true;
        Cursor = Cursors.Hand;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        MouseEnter += (_, _) => { SetValue(IsHoveredKey, true); AnimateGlow(0.35 + AmbientGlow); };
        MouseLeave += (_, _) => { SetValue(IsHoveredKey, false); AnimateGlow(AmbientGlow); };
        IsEnabledChanged += (_, e) =>
        {
            if (!(bool)e.NewValue) SetValue(IsHoveredKey, false);
            InvalidateVisual();
        };
        Loaded += (_, _) => StartPulse();
    }

    private double AmbientGlow => Kind == ButtonKind.Primary ? 0.55 : 0;

    private void StartPulse()
    {
        if (Kind != ButtonKind.Primary) return;
        var anim = new DoubleAnimation(0.35, 0.85, TimeSpan.FromSeconds(2.2))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        BeginAnimation(GlowProperty, anim);
    }

    private void AnimateGlow(double target)
    {
        if (Kind == ButtonKind.Primary) return; // pulse owns the property
        var anim = new DoubleAnimation(target, TimeSpan.FromMilliseconds(160)) { EasingFunction = new QuadraticEase() };
        BeginAnimation(GlowProperty, anim);
    }

    protected override void OnIsPressedChanged(DependencyPropertyChangedEventArgs e)
    {
        SetValue(IsPressedKey, IsPressed);
        base.OnIsPressedChanged(e);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        var disabled = !IsEnabled;
        var opacity = disabled ? 0.45 : 1.0;
        var pressOffset = IsPressed ? 1.5 : 0;
        var rect = new Rect(1, 1 + pressOffset, w - 2, h - 2 - pressOffset);
        var radius = 3.0;

        Color top, bottom, border, textColor;
        switch (Kind)
        {
            case ButtonKind.Primary:
                top = Color.FromRgb(74, 52, 22);
                bottom = Color.FromRgb(33, 24, 12);
                border = Color.FromRgb(232, 204, 132);
                textColor = Color.FromRgb(255, 240, 205);
                break;
            case ButtonKind.Danger:
                top = Color.FromRgb(64, 26, 22);
                bottom = Color.FromRgb(28, 12, 11);
                border = Color.FromRgb(196, 92, 70);
                textColor = Color.FromRgb(245, 220, 210);
                break;
            case ButtonKind.Ghost:
                top = Color.FromArgb(18, 255, 255, 255);
                bottom = Color.FromArgb(6, 255, 255, 255);
                border = Color.FromArgb(90, 200, 162, 74);
                textColor = Color.FromRgb(200, 190, 170);
                break;
            default:
                top = Color.FromRgb(30, 34, 44);
                bottom = Color.FromRgb(13, 15, 20);
                border = Color.FromRgb(138, 110, 50);
                textColor = Color.FromRgb(231, 224, 207);
                break;
        }

        if (IsHovered && !disabled)
        {
            top = Lighten(top, 0.16);
            bottom = Lighten(bottom, 0.10);
            border = Lighten(border, 0.22);
        }

        // Glow behind the plate (primary only).
        if (Glow > 0.01 && !disabled)
        {
            var glowBrush = new RadialGradientBrush
            {
                GradientOrigin = new Point(0.5, 0.5),
                Center = new Point(0.5, 0.5),
                RadiusX = 0.75,
                RadiusY = 0.9
            };
            glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(Glow * 150), 255, 175, 70), 0));
            glowBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 175, 70), 1));
            dc.DrawRoundedRectangle(glowBrush, null, new Rect(-10, -10, w + 20, h + 20), radius + 6, radius + 6);
        }

        var fill = new LinearGradientBrush(top, bottom, 90);
        var borderPen = new Pen(new SolidColorBrush(border), IsHovered ? 1.6 : 1.2);
        borderPen.Freeze();
        dc.DrawRoundedRectangle(fill, borderPen, rect, radius, radius);

        // Inset sheen along the top edge.
        var sheenRect = new Rect(rect.X + 2, rect.Y + 2, rect.Width - 4, rect.Height * 0.45);
        var sheen = new LinearGradientBrush(Color.FromArgb(disabled ? (byte)10 : (byte)42, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90);
        dc.DrawRoundedRectangle(sheen, null, sheenRect, radius, radius);

        // Inner finer border line.
        var innerPen = new Pen(new SolidColorBrush(Color.FromArgb(disabled ? (byte)30 : (byte)90, border.R, border.G, border.B)), 0.8);
        innerPen.Freeze();
        dc.DrawRoundedRectangle(null, innerPen, new Rect(rect.X + 3.5, rect.Y + 3.5, rect.Width - 7, rect.Height - 7), 2, 2);

        // Content (icon + text) is projected through ContentPresenter; render text if plain string.
        var text = Content as string;
        if (!string.IsNullOrEmpty(text))
        {
            var typeface = TryFindResource("Font.Display") as FontFamily ?? new FontFamily("Segoe UI");
            var size = Math.Max(11, Math.Min(15, h * 0.32));
            var ft = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(typeface, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), size,
                new SolidColorBrush(textColor), VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                TextAlignment = TextAlignment.Center,
                MaxTextWidth = rect.Width - 16
            };
            dc.DrawText(ft, new Point(rect.X + (rect.Width - ft.Width) / 2, rect.Y + (rect.Height - ft.Height) / 2));
        }
        else
        {
            // Complex content (panels) — let the base class render it.
            base.OnRender(dc);
        }
    }

    private static Color Lighten(Color c, double amount) => Color.FromRgb(
        (byte)Math.Min(255, c.R + 255 * amount),
        (byte)Math.Min(255, c.G + 255 * amount),
        (byte)Math.Min(255, c.B + 255 * amount));
}
