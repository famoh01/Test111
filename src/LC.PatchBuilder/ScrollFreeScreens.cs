using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LC.Core.Build;
using LC.Core.Models;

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
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/LC.Core;component/UI/ThemeResources.xaml", UriKind.Relative) });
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

        // Populate the change grid with a representative diff so the screenshot documents the real view.
        if (window.FindName("ChangesList") is ListView list && list.ItemsSource is System.Collections.IList rows)
        {
            var sample = new (LC.Core.Models.ChangeKind Kind, string Path, long Size)[]
            {
                (ChangeKind.Added, "data/dungeon/dg_season7_lobby.pak", 184_320_512),
                (ChangeKind.Added, "data/ui/skin_season7.tga", 2_097_152),
                (ChangeKind.Modified, "start.bin", 1_245_184),
                (ChangeKind.Modified, "data/effect/ef_balance.pak", 48_234_496),
                (ChangeKind.Modified, "data/texture/world_iris.tex", 12_582_912),
                (ChangeKind.Modified, "LastChaos.exe", 8_388_608),
                (ChangeKind.Modified, "option.ini", 2_048),
                (ChangeKind.Deleted, "data/dungeon/dg_legacy_lobby.pak", 96_468_992),
                (ChangeKind.Deleted, "data/ui/skin_winter.tga", 1_048_576)
            };
            foreach (var (kind, path, size) in sample)
            {
                rows.Add(new ChangeRow { Kind = kind, Path = path, Size = size, Hash = "9f2c7b6a41d08e5c3b1a9f0e7d6c5b4a39281706f5e4d3c2b1a09f8e7d6c5b4a" });
            }
            if (window.FindName("AddedCount") is TextBlock added) added.Text = "+2 added";
            if (window.FindName("ModifiedCountText") is TextBlock modified) modified.Text = "~5 modified";
            if (window.FindName("DeletedCountText") is TextBlock deleted) deleted.Text = "-2 deleted";
            if (window.FindName("SizeCountText") is TextBlock sizeText) sizeText.Text = "247.1 MB to transfer";
            if (window.FindName("DiffSummary") is TextBlock summary) summary.Text = "Baseline v2018.11.03.0006 · 34,918 files in this release · 97.5 MB removed";
            if (window.FindName("ChangesEmpty") is TextBlock empty) empty.Visibility = Visibility.Collapsed;
        }
        if (window.FindName("TabChanges") is RadioButton changesTab)
        {
            changesTab.IsChecked = true;
            Pump(app, 400);
            RenderPage(window, Path.Combine(outDir, "builder-changes.png"), 1240, 780, app);
        }
        if (window.FindName("VolumesList") is ItemsControl volumes && volumes.ItemsSource is System.Collections.IList volumeRows)
        {
            // Document the post-build state rather than the "Build a release…" empty state.
            volumeRows.Add(new VolumeRow { Name = "lc-patch-2018.11.03.0007-v1.zip", Size = 247_100_000, Hash = "9f2c7b6a41d08e5c3b1a9f0e7d6c5b4a39281706f5e4d3c2b1a09f8e7d6c5b4a" });
            volumeRows.Add(new VolumeRow { Name = "lc-patch-2018.11.03.0007-v2.zip", Size = 96_400_000, Hash = "3b1a9f0e7d6c5b4a39281706f5e4d3c2b1a09f8e7d6c5b4a9f2c7b6a41d08e5c" });
            if (window.FindName("UploadPathText") is TextBlock upload)
                upload.Text = @"C:\LastChaos\Releases\2018.11.03.0007\upload\" + Environment.NewLine +
                              "Upload release.json, manifest.json and both volume zips.";
        }
        if (window.FindName("HistoryList") is ItemsControl history && history.ItemsSource is System.Collections.IList historyRows)
        {
            historyRows.Add("2018.11.03.0007   2 volumes   343.5 MB");
            historyRows.Add("2018.11.03.0006   3 volumes   1.2 GB");
            historyRows.Add("2018.11.03.0005   1 volume    412.0 MB");
        }
        if (window.FindName("ReleaseResultText") is TextBlock result)
            result.Text = "Release 2018.11.03.0007 built · 247.1 MB to download · 9 files changed";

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
