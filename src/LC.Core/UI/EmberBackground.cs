using LC.Core.Logging;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LC.UI;

/// <summary>
/// Window backdrop: paints the embedded dark-fantasy artwork with a cinematic treatment
/// (slow ken-burns drift, vignette, gold ember particles, scan-line grain) and falls back to
/// a painterly gradient if the artwork is missing. Rendering is capped at ~30 fps and pauses
/// when the window is not visible, so it costs little on a gaming PC.
/// </summary>
public sealed class EmberBackground : FrameworkElement
{
    private static readonly Random Rng = new(2018);

    private readonly List<Particle> _embers = new();

    private readonly TimeSpan _start = TimeSpan.Zero;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private static readonly BitmapSource? SharedArt = TryLoadArt();
    private readonly BitmapSource? _art = SharedArt;
    private DateTime _lastFrame = DateTime.MinValue;
    private double _vignettePhase;

    private sealed class Particle
    {
        public double X, Y, Speed, Size, Drift, Phase, Opacity;
    }

    public EmberBackground()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
        Loaded += OnLoaded;
        Unloaded += (_, _) => CompositionTarget.Rendering -= OnRendering;
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue) CompositionTarget.Rendering += OnRendering;
            else CompositionTarget.Rendering -= OnRendering;
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        CompositionTarget.Rendering += OnRendering;
        SeedEmbers();
    }

    private static BitmapSource? TryLoadArt()
    {
        // Art is a WPF <Resource>, i.e. packed inside LC.Core.g.resources rather than exposed as a
        // standalone manifest stream. Application.GetResourceStream understands the pack scheme and
        // does not require a running Application instance, so it works in --render-screens too.
        var uri = new Uri("pack://application:,,,/LC.Core;component/Resources/background.png", UriKind.Absolute);
        try
        {
            var info = Application.GetResourceStream(uri);
            if (info?.Stream is not null)
            {
                using var stream = info.Stream;
                return Decode(stream);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Background art unavailable ({ex.GetType().Name}: {ex.Message}); falling back to the gradient.");
        }

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = uri;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex)
        {
            Log.Warn($"Background art could not be decoded ({ex.GetType().Name}); using gradient only.");
            return null;
        }
    }

    private static BitmapSource Decode(Stream stream)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = stream;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void SeedEmbers()
    {
        _embers.Clear();
        for (var i = 0; i < 46; i++)
        {
            _embers.Add(new Particle
            {
                X = Rng.NextDouble(),
                Y = Rng.NextDouble(),
                Speed = 0.008 + Rng.NextDouble() * 0.025,
                Size = 0.8 + Rng.NextDouble() * 2.4,
                Drift = (Rng.NextDouble() - 0.5) * 0.012,
                Phase = Rng.NextDouble() * Math.PI * 2,
                Opacity = 0.15 + Rng.NextDouble() * 0.55
            });
        }

    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        if ((now - _lastFrame).TotalMilliseconds < 33) return; // ~30 fps cap
        var dt = _lastFrame == DateTime.MinValue ? 0.033 : (now - _lastFrame).TotalSeconds;
        _lastFrame = now;

        var t = _clock.Elapsed.TotalSeconds;
        foreach (var p in _embers)
        {
            p.Y -= p.Speed * dt * 0.35;
            p.X += Math.Sin(t * 0.6 + p.Phase) * 0.00035 + p.Drift * dt * 0.2;
            if (p.Y < -0.02) { p.Y = 1.02; p.X = Rng.NextDouble(); }
            if (p.X < -0.02) p.X = 1.01;
            if (p.X > 1.02) p.X = -0.01;
        }
        _vignettePhase += dt;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 1 || h <= 1) return;

        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(7, 8, 11)), null, new Rect(0, 0, w, h));

        // Ken-burns artwork: a very slow zoom + pan, biased so the citadel stays right of centre.
        if (_art is not null)
        {
            var t = _clock.Elapsed.TotalSeconds;
            var zoom = 1.045 + Math.Sin(t * 0.02) * 0.012;
            var offsetX = Math.Sin(t * 0.017) * 0.008;
            var offsetY = Math.Cos(t * 0.013) * 0.006;

            var artRatio = _art.PixelWidth / (double)_art.PixelHeight;
            var targetRatio = w / h;
            double drawW, drawH;
            if (targetRatio > artRatio) { drawW = w * zoom; drawH = drawW / artRatio; }
            else { drawH = h * zoom; drawW = drawH * artRatio; }
            var left = (w - drawW) / 2 + offsetX * w;
            var top = (h - drawH) / 2 + offsetY * h;

            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);
            dc.DrawImage(_art, new Rect(left, top, drawW, drawH));
        }
        else
        {
            var gradient = new LinearGradientBrush(
                Color.FromRgb(14, 17, 24),
                Color.FromRgb(35, 27, 20),
                new Point(0, 0), new Point(1, 1));
            dc.DrawRectangle(gradient, null, new Rect(0, 0, w, h));
        }

        // Readability scrim on the left where the UI lives, and a bottom scrim for the footer.
        var leftScrim = new LinearGradientBrush(Color.FromArgb(232, 6, 7, 10), Color.FromArgb(0, 6, 7, 10), new Point(0, 0.5), new Point(0.62, 0.5));
        dc.DrawRectangle(leftScrim, null, new Rect(0, 0, w, h));

        var bottomScrim = new LinearGradientBrush(Color.FromArgb(235, 5, 5, 8), Color.FromArgb(0, 5, 5, 8), new Point(0.5, 1), new Point(0.5, 0.55));
        dc.DrawRectangle(bottomScrim, null, new Rect(0, 0, w, h));

        // Vignette
        var vignette = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.55, 0.45),
            Center = new Point(0.55, 0.45),
            RadiusX = 0.85,
            RadiusY = 0.9
        };
        vignette.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.35));
        vignette.GradientStops.Add(new GradientStop(Color.FromArgb(150, 0, 0, 0), 1.0));
        dc.DrawRectangle(vignette, null, new Rect(0, 0, w, h));

        // Embers (only in the exposed right-hand area, so the text column stays clean).
        foreach (var p in _embers)
        {
            var x = p.X * w;
            if (x < w * 0.34) continue;
            var y = p.Y * h;
            var glow = new RadialGradientBrush
            {
                GradientOrigin = new Point(0.5, 0.5),
                Center = new Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5
            };
            var flicker = 0.7 + 0.3 * Math.Sin(_clock.Elapsed.TotalSeconds * 2.2 + p.Phase);
            var alpha = (byte)(p.Opacity * flicker * 255);
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, 255, 170, 80), 0));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 120, 40), 1));
            var size = p.Size * 6;
            dc.DrawEllipse(glow, null, new Point(x, y), size, size);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)Math.Min(255, alpha * 2.2), 255, 220, 160)), null, new Point(x, y), p.Size * 0.55, p.Size * 0.55);
        }

        // Thin gold hairline frame, with a soft inner glow — the "inscribed plate" look.
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(64, 200, 162, 74)), 1);
        pen.Freeze();
        dc.DrawRectangle(null, pen, new Rect(10.5, 10.5, w - 21, h - 21));
        var corner = new Pen(new SolidColorBrush(Color.FromArgb(120, 232, 204, 132)), 1.2);
        corner.Freeze();
        const double arm = 26;
        var inset = 10.5;
        // corner ticks
        dc.DrawLine(corner, new Point(inset, inset + arm), new Point(inset, inset));
        dc.DrawLine(corner, new Point(inset, inset), new Point(inset + arm, inset));
        dc.DrawLine(corner, new Point(w - inset, inset + arm), new Point(w - inset, inset));
        dc.DrawLine(corner, new Point(w - inset, inset), new Point(w - inset - arm, inset));
        dc.DrawLine(corner, new Point(inset, h - inset - arm), new Point(inset, h - inset));
        dc.DrawLine(corner, new Point(inset, h - inset), new Point(inset + arm, h - inset));
        dc.DrawLine(corner, new Point(w - inset, h - inset - arm), new Point(w - inset, h - inset));
        dc.DrawLine(corner, new Point(w - inset, h - inset), new Point(w - inset - arm, h - inset));
    }
}
