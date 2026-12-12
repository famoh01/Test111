using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LC.UI;

/// <summary>A single-line text ticker with an optional marquee scroll for long server news.</summary>
public sealed class ScrollingText : ContentControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(ScrollingText), new PropertyMetadata(string.Empty, OnTextChanged));

    public static readonly DependencyProperty AutoScrollProperty = DependencyProperty.Register(
        nameof(AutoScroll), typeof(bool), typeof(ScrollingText), new PropertyMetadata(true));

    private readonly TextBlock _text = new();
    private readonly Grid _host = new();
    private bool _animating;

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public bool AutoScroll { get => (bool)GetValue(AutoScrollProperty); set => SetValue(AutoScrollProperty, value); }

    public ScrollingText()
    {
        _host.ClipToBounds = true;
        _text.VerticalAlignment = VerticalAlignment.Center;
        _text.TextTrimming = TextTrimming.CharacterEllipsis;
        _host.Children.Add(_text);
        Content = _host;
        Loaded += (_, _) => StartScroll();
        Unloaded += (_, _) => CompositionTarget.Rendering -= OnFrame;
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ScrollingText)d)._text.Text = e.NewValue as string ?? string.Empty;

    private void StartScroll()
    {
        if (_animating || !AutoScroll) return;
        _animating = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (!IsVisible || !AutoScroll) return;
        var translate = _text.RenderTransform as TranslateTransform;
        if (translate is null) return;
        _ = translate;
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
