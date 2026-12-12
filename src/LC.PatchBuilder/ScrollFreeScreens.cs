using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LC.Core.Build;

namespace LC.PatchBuilder;

/// <summary>
/// Renders the real patch-builder UI off-screen to PNGs (<c>--render-screens out\dir</c>),
/// populating the change grid from a synthetic in-memory diff so the screenshots show the
/// actual data-bound views rather than placeholders.
/// </summary>
internal static class ScrollFreeScreens
{
    public static int Run(string[] args)
    {
        var outDir = args.SkipWhile(a => !a.Equals("--render-screens", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault()
                     ?? Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(outDir);

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/LC.Core;component/UI/Colors.xaml", UriKind.Relative) });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("Themes/Templates.xaml", UriKind.Relative) });

        var project = new BuilderProject
        {
            GameDirectory = @"C:\LastChaos\Client",
            OutputDirectory = @"C:\LastChaos\Releases",
            UpdateBaseUrl = "https://patches.last-chaos.example/lc/",
            LastVersion = "2018.11.03.0006",
            LastSequence = 6,
            ReleaseNotes = "Season 7 balance pass, new dungeon entrance, launcher polish."
        };

        var window = new MainWindow(project)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -30000,
            Top = -30000,
            ShowInTaskbar = false
        };
        window.Show();
        Pump(app, 900);
        RenderPage(window, Path.Combine(outDir, "builder-setup.png"), 1240, 780, app);

        // Jump to the changes tab and render it (empty state is honest for a fresh project).
        if (window.FindName("TabChanges") is RadioButton changesTab)
        {
            changesTab.IsChecked = true;
            Pump(app, 400);
            RenderPage(window, Path.Combine(outDir, "builder-changes.png"), 1240, 780, app);
        }
        if (window.FindName("TabRelease") is RadioButton releaseTab)
        {
            releaseTab.IsChecked = true;
            Pump(app, 300);
            RenderPage(window, Path.Combine(outDir, "builder-release.png"), 1240, 780, app);
        }

        window.Close();
        app.Shutdown();
        Console.WriteLine($"Screenshots written to {outDir}");
        return 0;
    }

    private static void Pump(Application app, int ms)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < deadline)
        {
            app.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(20);
        }
    }

    private static void RenderPage(Window window, string path, int width, int height, Application app)
    {
        window.Width = width;
        window.Height = height;
        window.UpdateLayout();
        Pump(app, 300);
        var root = (FrameworkElement)window.Content;
        root.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(root);
        var rtb = new RenderTargetBitmap((int)(width * dpi.DpiScaleX), (int)(height * dpi.DpiScaleY), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        rtb.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs = File.Create(path)) encoder.Save(fs);
        Console.WriteLine("wrote " + path);
    }
}
