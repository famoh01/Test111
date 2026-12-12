using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace LC.UI;

/// <summary>
/// Deterministic off-screen renderer. Lays out a window at a fixed size, lets the dispatcher
/// process pending work (bindings, timers), then renders it to PNG. Used for documentation
/// screenshots and by CI to prove the UI actually renders.
/// </summary>
public static class Screenshots
{
    public static void Render(FrameworkElement root, int width, int height, string pngPath, int settleMilliseconds = 900)
    {
        var host = new Window
        {
            Width = width,
            Height = height,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            Left = -32000,
            Top = -32000,
            Content = root,
            SizeToContent = SizeToContent.Manual
        };
        host.Show();

        var deadline = DateTime.UtcNow.AddMilliseconds(settleMilliseconds);
        while (DateTime.UtcNow < deadline)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(20);
        }

        host.UpdateLayout();
        root.UpdateLayout();
        var rt = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rt.Render(root);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rt));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(pngPath))!);
        using (var fs = File.Create(pngPath))
        {
            encoder.Save(fs);
        }
        host.Close();
    }
}
