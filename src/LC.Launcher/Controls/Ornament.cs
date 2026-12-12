using System.Windows;
using System.Windows.Media;

namespace LC.Launcher.Controls;

/// <summary>A horizontal gold divider with a diamond finial — the launcher's signature rule.</summary>
public sealed class Ornament : FrameworkElement
{
    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(
        nameof(Accent), typeof(Brush), typeof(Ornament), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? Accent { get => (Brush?)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    public Ornament()
    {
        Height = 12;
        HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 4 || h <= 2) return;

        var accent = Accent ?? new SolidColorBrush(Color.FromRgb(200, 162, 74));
        var mid = h / 2;
        var center = w / 2;

        var fadeLeft = new LinearGradientBrush(Color.FromArgb(0, 200, 162, 74), Color.FromArgb(190, 200, 162, 74), 0);
        var fadeRight = new LinearGradientBrush(Color.FromArgb(190, 200, 162, 74), Color.FromArgb(0, 200, 162, 74), 0);
        var penLeft = new Pen(fadeLeft, 1);
        var penRight = new Pen(fadeRight, 1);
        penLeft.Freeze();
        penRight.Freeze();

        dc.DrawLine(penLeft, new Point(0, mid), new Point(center - 9, mid));
        dc.DrawLine(penRight, new Point(center + 9, mid), new Point(w, mid));

        // Diamond finial + flanking dots.
        var diamond = new StreamGeometry();
        using (var ctx = diamond.Open())
        {
            ctx.BeginFigure(new Point(center, mid - 4.2), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(center + 4.2, mid), true, false);
            ctx.LineTo(new Point(center, mid + 4.2), true, false);
            ctx.LineTo(new Point(center - 4.2, mid), true, false);
        }
        diamond.Freeze();
        dc.DrawGeometry(accent, null, diamond);
        dc.DrawEllipse(accent, null, new Point(center - 9, mid), 1.4, 1.4);
        dc.DrawEllipse(accent, null, new Point(center + 9, mid), 1.4, 1.4);
    }
}
