using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LC.Core.Build;
using LC.Core.Logging;
using LC.Core.Models;
using LC.Core.Patching;
using LC.Core.Util;

namespace LC.PatchBuilder;

public partial class MainWindow : Window
{
    private readonly BuilderProject _project;
    private readonly ObservableCollection<ChangeRow> _changes = new();
    private readonly ObservableCollection<VolumeRow> _volumes = new();
    private readonly ObservableCollection<string> _history = new();
    private BuildEngine? _engine;
    private CancellationTokenSource? _cts;
    private Manifest? _lastScannedManifest;
    private ReleaseManifestInfo? _lastOutput;
    private bool _busy;

    public MainWindow(BuilderProject project)
    {
        _project = project;
        InitializeComponent();
        ChangesList.ItemsSource = _changes;
        VolumesList.ItemsSource = _volumes;
        HistoryList.ItemsSource = _history;

        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        GameDirBox.Text = _project.GameDirectory;
        OutputDirBox.Text = _project.OutputDirectory;
        UpdateUrlBox.Text = _project.UpdateBaseUrl;
        ExclusionsBox.Text = string.Join(Environment.NewLine, _project.ExclusionPatterns);
        VolumeSizeBox.Text = _project.VolumeSizeMb.ToString(CultureInfo.InvariantCulture);
        CompressionBox.Text = _project.CompressionLevel.ToString(CultureInfo.InvariantCulture);
        ParallelBox.Text = _project.ParallelHashing.ToString(CultureInfo.InvariantCulture);
        DeltaMaxBox.Text = _project.DeltaMaxSourceMb.ToString(CultureInfo.InvariantCulture);
        DeltaEnabledBox.IsChecked = _project.DeltaEnabled;
        NotesBox.Text = _project.ReleaseNotes;
        UpdateBaselineInfo();
        RefreshHistory();

        if (string.IsNullOrWhiteSpace(_project.GameDirectory))
        {
            SetStatus("Select the game directory to begin.", false);
        }
        else
        {
            SetStatus("Project loaded. Scan to inspect changes.", false);
        }

        // First run: suggest a version based on today's date and the last sequence.
        VersionBox.Text = string.IsNullOrWhiteSpace(_project.LastVersion) || _project.LastVersion == "0.0.0"
            ? VersionUtil.DefaultReleaseVersion(DateTimeOffset.Now, 1)
            : VersionUtil.DefaultReleaseVersion(DateTimeOffset.Now, _project.LastSequence + 1);
    }

    private void UpdateBaselineInfo()
    {
        var engine = EnsureEngine();
        var previous = engine.LoadPreviousManifest();
        if (previous is null)
        {
            BaselineText.Text = "No baseline release recorded. The first build will be a full client install.";
            NextSequenceText.Text = "Next sequence: 1";
        }
        else
        {
            var stateFile = Path.Combine(_project.ResolveStateDir(), "releases-info.txt");
            _ = stateFile;
            BaselineText.Text = $"Baseline v{previous.GameVersion}: {previous.FileCount:N0} files, {PathUtil.FormatBytes(previous.TotalSize)} (root {previous.RootHash[..12]}…)";
            NextSequenceText.Text = $"Next sequence: {engine.NextSequence()}";
        }
    }

    private BuildEngine EnsureEngine()
    {
        return _engine ??= new BuildEngine(_project);
    }

    private bool CaptureProject()
    {
        _project.GameDirectory = GameDirBox.Text.Trim();
        _project.OutputDirectory = OutputDirBox.Text.Trim();
        _project.UpdateBaseUrl = UpdateUrlBox.Text.Trim();
        _project.ExclusionPatterns = ExclusionsBox.Text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();
        _project.VolumeSizeMb = ParseInt(VolumeSizeBox.Text, _project.VolumeSizeMb);
        _project.CompressionLevel = ParseInt(CompressionBox.Text, _project.CompressionLevel);
        _project.ParallelHashing = ParseInt(ParallelBox.Text, _project.ParallelHashing);
        _project.DeltaMaxSourceMb = ParseInt(DeltaMaxBox.Text, _project.DeltaMaxSourceMb);
        _project.DeltaEnabled = DeltaEnabledBox.IsChecked == true;
        _project.ReleaseNotes = NotesBox.Text;
        _project.Save(BuilderProject.FileName);

        // The engine captures a reference to the project, so directory changes are picked up live;
        // the hash cache is recreated only when the state directory changes (it is fixed per project).

        try
        {
            _project.Validate();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "LC Patch Builder", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private static int ParseInt(string text, int fallback) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    // ── Chrome ─────────────────────────────────────────────────────────────────────
    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { ToggleMaximize(); return; }
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch (InvalidOperationException) { }
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        BtnMaximize.Glyph = WindowState == WindowState.Maximized ? LC.UI.ChromeGlyph.Restore : LC.UI.ChromeGlyph.Maximize;
        RootBorder.CornerRadius = WindowState == WindowState.Maximized ? new CornerRadius(0) : new CornerRadius(6);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_busy) return;
        var answer = MessageBox.Show(this, "A build is running. Cancel it and exit?", "LC Patch Builder",
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        _cts?.Cancel();
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (PageSetup is null) return;
        var tag = (sender as FrameworkElement)?.Tag as string ?? "setup";
        PageSetup.Visibility = tag == "setup" ? Visibility.Visible : Visibility.Collapsed;
        PageChanges.Visibility = tag == "changes" ? Visibility.Visible : Visibility.Collapsed;
        PageRelease.Visibility = tag == "release" ? Visibility.Visible : Visibility.Collapsed;
        PageUpload.Visibility = tag == "upload" ? Visibility.Visible : Visibility.Collapsed;
        if (tag == "changes" && _lastScannedManifest is not null && _changes.Count == 0)
        {
            ChangesEmpty.Visibility = Visibility.Visible;
        }
    }

    // ── Browsing ───────────────────────────────────────────────────────────────────
    private void BrowseGame_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select the Last Chaos game directory",
            InitialDirectory = Directory.Exists(GameDirBox.Text) ? GameDirBox.Text : AppContext.BaseDirectory
        };
        if (dialog.ShowDialog(this) == true)
        {
            GameDirBox.Text = dialog.FolderName;
            CaptureProject();
            _engine = null;
            UpdateBaselineInfo();
            SetStatus("Game directory selected. Press Scan.", false);
        }
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select the output directory for packages",
            InitialDirectory = Directory.Exists(OutputDirBox.Text) ? OutputDirBox.Text : AppContext.BaseDirectory
        };
        if (dialog.ShowDialog(this) == true)
        {
            OutputDirBox.Text = dialog.FolderName;
            CaptureProject();
        }
    }

    // ── Scan ───────────────────────────────────────────────────────────────────────
    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (!CaptureProject()) return;
        _engine ??= new BuildEngine(_project);

        BeginBusy("Scanning game directory…");
        _cts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<BuildProgress>(p =>
            {
                Progress.Value = p.Percent;
                StatusText.Text = p.Stage switch
                {
                    BuildStage.Scanning => "Hashing files",
                    BuildStage.Diffing => "Comparing manifests",
                    _ => p.Stage.ToString()
                };
                DetailText.Text = p.Detail is { Length: > 0 } ? p.Detail : p.Message;
                FooterText.Text = p.Message;
            });

            var manifest = await _engine.ScanAsync(VersionBox.Text.Trim(), progress, _cts.Token);
            _lastScannedManifest = manifest;
            var previous = _engine.LoadPreviousManifest();
            var diff = ManifestComparer.Compare(previous, manifest);
            ShowDiff(diff, manifest, previous);
            SetStatus($"Scan complete: {manifest.FileCount:N0} files, {PathUtil.FormatBytes(manifest.TotalSize)}.", true);
            TabChanges.IsChecked = true;
        }
        catch (OperationCanceledException)
        {
            SetStatus("Scan cancelled.", false);
        }
        catch (Exception ex)
        {
            Log.Error("Scan failed", ex);
            SetStatus("Scan failed: " + ex.Message, false);
            MessageBox.Show(this, ex.Message, "Scan failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            EndBusy();
        }
    }

    private void ShowDiff(ManifestDiff diff, Manifest manifest, Manifest? previous)
    {
        _changes.Clear();
        foreach (var change in diff.Changes)
        {
            _changes.Add(new ChangeRow
            {
                Kind = change.Kind,
                Path = change.Path,
                Size = change.NewEntry?.Size ?? change.OldEntry?.Size ?? 0,
                Hash = change.NewEntry?.Sha256 ?? change.OldEntry?.Sha256 ?? string.Empty
            });
        }

        AddedCount.Text = $"+{diff.AddedCount} added";
        ModifiedCountText.Text = $"~{diff.ModifiedCount} modified";
        DeletedCountText.Text = $"-{diff.DeletedCount} deleted";
        SizeCountText.Text = $"{PathUtil.FormatBytes(diff.BytesToDownload)} to transfer";
        DiffSummary.Text = previous is null
            ? "No baseline yet — this will be a full client release."
            : $"Baseline v{previous.GameVersion} · {manifest.FileCount:N0} files in this release · {PathUtil.FormatBytes(diff.BytesToDelete)} removed";
        ChangesEmpty.Visibility = diff.Changes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ── Build ──────────────────────────────────────────────────────────────────────
    private async void Build_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (!CaptureProject()) return;
        var version = VersionBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(version))
        {
            MessageBox.Show(this, "Enter a version number.", "LC Patch Builder", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!System.Text.RegularExpressions.Regex.IsMatch(version, @"^[0-9]+(\.[0-9]+){1,3}$"))
        {
            MessageBox.Show(this, "Version must look like 1.0.0 or 2018.11.03.0004.", "LC Patch Builder", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _engine ??= new BuildEngine(_project);
        var engine = _engine;
        var previous = engine.LoadPreviousManifest();
        var question = previous is null
            ? "This is the first release. The package will contain the full client, so expect a large build.\n\nContinue?"
            : $"Build release {version} from the current game directory?\n\nThe baseline is v{previous.GameVersion}.";
        if (MessageBox.Show(this, question, "Build release", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        BeginBusy("Building release…");
        _cts = new CancellationTokenSource();
        var clock = Stopwatch.StartNew();
        try
        {
            var progress = new Progress<BuildProgress>(p =>
            {
                Progress.Value = p.Percent;
                StatusText.Text = p.Stage switch
                {
                    BuildStage.Scanning => "Scanning files",
                    BuildStage.Diffing => "Diffing manifests",
                    BuildStage.Packaging => "Packaging volumes",
                    BuildStage.Metadata => "Writing metadata",
                    BuildStage.Completed => "Release complete",
                    _ => p.Stage.ToString()
                };
                DetailText.Text = p.Detail is { Length: > 0 } ? p.Detail : p.Message;
                FooterText.Text = p.Message;
            });

            var result = await engine.BuildAsync(version, allowEmptyRelease: true, progress, _cts.Token);
            clock.Stop();
            if (!result.Success)
            {
                SetStatus("Build failed: " + result.Error, false);
                ReleaseResultText.Text = "Build failed:\n" + result.Error;
                MessageBox.Show(this, result.Error ?? "Unknown error", "Build failed", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            if (result.Output is null)
            {
                SetStatus("No changes since the last release — nothing to package.", true);
                ReleaseResultText.Text = $"Release {version}: no changed files. Nothing to upload.";
                return;
            }

            _lastOutput = result.Output;
            ShowBuildResult(result);
            UpdateBaselineInfo();
            RefreshHistory();
            SetStatus($"Release {version} ready in {clock.Elapsed.TotalSeconds:0.0}s.", true);
            TabRelease.IsChecked = true;
        }
        catch (OperationCanceledException)
        {
            SetStatus("Build cancelled.", false);
        }
        catch (Exception ex)
        {
            Log.Error("Build failed", ex);
            SetStatus("Build failed: " + ex.Message, false);
            MessageBox.Show(this, ex.Message, "Build failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            EndBusy();
        }
    }

    private void ShowBuildResult(BuildResult result)
    {
        _volumes.Clear();
        if (result.Output is not null)
        {
            foreach (var path in result.Output.VolumePaths)
            {
                var info = new FileInfo(path);
                _volumes.Add(new VolumeRow
                {
                    Name = info.Name,
                    Size = info.Length,
                    Hash = HashUtil.Sha256File(path)
                });
            }
            UploadPathText.Text = result.Output.ReleaseRoot;
        }

        ReleaseResultText.Text =
            $"Release {result.Version} (sequence {result.Sequence}) built successfully.\n\n" +
            $"• {result.Diff.AddedCount} added, {result.Diff.ModifiedCount} modified, {result.Diff.DeletedCount} deleted files\n" +
            $"• {result.Volumes.Count} pack volume(s), {PathUtil.FormatBytes(result.Volumes.Sum(v => v.Size))}\n" +
            $"• Upload folder: {result.Output?.ReleaseRoot}";
        FooterText.Text = "Release staged. Open the UPLOAD tab for deployment instructions.";
    }

    private void RefreshHistory()
    {
        _history.Clear();
        var historyDir = _project.HistoryDirectory;
        if (!Directory.Exists(historyDir)) return;
        foreach (var dir in Directory.EnumerateDirectories(historyDir).OrderByDescending(d => d).Take(12))
        {
            var manifestPath = Path.Combine(dir, "manifest.json");
            var size = File.Exists(manifestPath) ? new FileInfo(manifestPath).Length : 0;
            var when = Directory.GetCreationTime(dir);
            _history.Add($"{Path.GetFileName(dir),-18} {when:yyyy-MM-dd HH:mm}  manifest {PathUtil.FormatBytes(size)}");
        }
    }

    // ── Upload helpers ─────────────────────────────────────────────────────────────
    private void OpenUpload_Click(object sender, RoutedEventArgs e)
    {
        var path = _lastOutput?.ReleaseRoot ?? OutputDirBox.Text;
        if (!Directory.Exists(path)) path = _project.ResolveOutputDir();
        if (!Directory.Exists(path))
        {
            MessageBox.Show(this, "No upload folder exists yet. Build a release first.", "LC Patch Builder", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void CopyUrl_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_project.UpdateBaseUrl);
            SetStatus("Update base URL copied to the clipboard.", true);
        }
        catch (Exception ex)
        {
            Log.Warn("Clipboard copy failed: " + ex.Message);
        }
    }

    // ── Busy state ─────────────────────────────────────────────────────────────────
    private void BeginBusy(string status)
    {
        _busy = true;
        CancelButton.Visibility = Visibility.Visible;
        Progress.Value = 0;
        SetStatus(status, false);
        FooterDot.Fill = new SolidColorBrush(Color.FromRgb(200, 162, 74));
        Mouse.OverrideCursor = null;
    }

    private void EndBusy()
    {
        _busy = false;
        CancelButton.Visibility = Visibility.Collapsed;
        _cts?.Dispose();
        _cts = null;
        FooterDot.Fill = new SolidColorBrush(Color.FromRgb(111, 191, 91));
    }

    private void SetStatus(string text, bool success)
    {
        StatusText.Text = text;
        FooterText.Text = text;
        StatusText.Foreground = new SolidColorBrush(success ? Color.FromRgb(231, 224, 207) : Color.FromRgb(154, 147, 133));
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    // ── Row models ─────────────────────────────────────────────────────────────────



}

/// <summary>One row in the CHANGES grid. Top-level (not nested) so WPF can bind it by name.</summary>
public sealed class ChangeRow
{
    public ChangeKind Kind { get; init; }
    public string Path { get; init; } = string.Empty;
    public long Size { get; init; }
    public string Hash { get; init; } = string.Empty;

    public string KindLabel => Kind switch
    {
        ChangeKind.Added => "ADDED",
        ChangeKind.Modified => "MODIFIED",
        _ => "DELETED"
    };

    public Brush KindBrush => Kind switch
    {
        ChangeKind.Added => new SolidColorBrush(Color.FromRgb(111, 191, 91)),
        ChangeKind.Modified => new SolidColorBrush(Color.FromRgb(232, 204, 132)),
        _ => new SolidColorBrush(Color.FromRgb(196, 92, 70))
    };

    public string SizeText => Util.FormatBytes(Size);
    public string HashPrefix => Hash.Length >= 16 ? Hash[..16] + "…" : Hash;

    private static class Util
    {
        public static string FormatBytes(long bytes) => PathUtil.FormatBytes(bytes);
    }
}

/// <summary>One pack volume in the RELEASE tab. Top-level so the ItemsControl template binds.</summary>
public sealed class VolumeRow
{
    public string Name { get; init; } = string.Empty;
    public long Size { get; init; }
    public string Hash { get; init; } = string.Empty;
    public string SizeText => PathUtil.FormatBytes(Size);
    public string HashPrefix => Hash.Length >= 16 ? Hash[..16] + "…" : Hash;
}
