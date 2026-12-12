using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LC.Core.Models;
using LC.Core.Services;
using LC.Core.State;

namespace LC.Launcher;

/// <summary>
/// Renders the real launcher UI to PNGs without user interaction (<c>--render-screens out\dir</c>).
/// The window is positioned off-screen and rendered through RenderTargetBitmap, so it works on
/// CI runners that have no interactive desktop. Used to generate documentation screenshots and
/// to prove in CI that XAML, templates, fonts and artwork all load.
/// </summary>
internal static class ScreenshotRunner
{
    public static int Run(string[] args)
    {
        var outDir = args.SkipWhile(a => !a.Equals("--render-screens", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault()
                     ?? Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(outDir);

        var config = LauncherConfig.Load(Path.Combine(AppContext.BaseDirectory, LauncherConfig.FileName));
        var tempRoot = Path.Combine(Path.GetTempPath(), "lc-shots-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(tempRoot);

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/LC.Core;component/UI/Colors.xaml", UriKind.Relative) });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/LC.Core;component/UI/ThemeResources.xaml", UriKind.Relative) });

        using var repository = new SettingsRepository(Path.Combine(tempRoot, "launcher.db"));
        var state = new ClientState
        {
            InstalledVersion = "2018.11.03.0007",
            InstalledSequence = 7,
            Initialized = true,
            InstalledUtc = DateTimeOffset.Now.AddDays(-2),
            TotalPlays = 128,
            LastCheckUtc = DateTimeOffset.Now
        };

        var vm = new LauncherViewModel(app.Dispatcher, config, repository, state);
        var window = new MainWindow(vm, config)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -30000,
            Top = -30000,
            ShowInTaskbar = false
        };
        window.Show();
        Pump(app, 1500);

        // Fill the account field with a plausible name so the screenshot shows the *rendered* input
        // state (this is what caught the double-padding bug that made every field look empty).
        if (window.FindName("AccountBox") is System.Windows.Controls.TextBox accountBox)
            accountBox.Text = "KaelenDrake";
        if (window.FindName("PasswordBox") is System.Windows.Controls.PasswordBox passwordBox)
            passwordBox.Password = "hunter2";
        Pump(app, 250);

        RenderPage(window, Path.Combine(outDir, "launcher-play.png"), 1120, 660, app);

        if (window.FindName("TabSettings") is RadioButton settingsTab)
        {
            settingsTab.IsChecked = true;
            Pump(app, 400);
            RenderPage(window, Path.Combine(outDir, "launcher-settings.png"), 1120, 660, app);
        }
        if (window.FindName("TabActivity") is RadioButton activityTab)
        {
            activityTab.IsChecked = true;
            Pump(app, 400);
            RenderPage(window, Path.Combine(outDir, "launcher-activity.png"), 1120, 660, app);
        }

        window.Close();
        app.Shutdown();
        try { Directory.Delete(tempRoot, true); } catch { }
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
