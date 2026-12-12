using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LC.Launcher.Controls;

/// <summary>A single-line text flow that scrolls itself (ticker for server news).</summary>
public sealed class ScrollingText : TextBlock
{
    public static readonly DependencyProperty AutoScrollProperty = DependencyProperty.Register(
        nameof(AutoScroll), typeof(bool), typeof(ScrollingText), new PropertyMetadata(true));

    private bool _animating;

    public bool AutoScroll { get => (bool)GetValue(AutoScrollProperty); set => SetValue(AutoScrollProperty, value); }

    public ScrollingText()
    {
        Loaded += (_, _) => StartScroll();
        Unloaded += (_, _) => CompositionTarget.Rendering -= OnFrame;
        SizeChanged += (_, _) => { _startX = double.NaN; };
    }

    private double _startX = double.NaN;
    private double _speed = 26;

    private void StartScroll()
    {
        if (_animating || !AutoScroll) return;
        _animating = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (!IsVisible) return;
        var host = Parent as FrameworkElement;
        if (host is null) return;
        if (double.IsNaN(_startX)) _startX = ActualWidth + 24;

        var translate = RenderTransform as TranslateTransform ?? new TranslateTransform();
        RenderTransform = translate;

        var available = host.ActualWidth;
        var overflows = ActualWidth > available;
        if (!overflows)
        {
            translate.X = 0;
            return;
        }

        if (translate.X < -ActualWidth - 40) translate.X = available;
        translate.X -= _speed / 60.0;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        // Clip to the host width so the ticker never paints over neighbouring panels.
        if (Parent is FrameworkElement host && host.ActualWidth > 0)
        {
            drawingContext.PushClip(new RectangleGeometry(new Rect(-ActualWidth, 0, ActualWidth, ActualHeight)));
        }
        base.OnRender(drawingContext);
        drawingContext.Pop();
    }
}

/// <summary>A stat with an engraved label above a value, used in the telemetry strip.</summary>
public sealed class StatBlock : Control
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(StatBlock), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(string), typeof(StatBlock), new PropertyMetadata("—"));

    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string Value { get => (string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public StatBlock()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
    }
}
