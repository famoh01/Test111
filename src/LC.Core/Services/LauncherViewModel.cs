using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using LC.Core.Logging;
using LC.Core.Models;
using LC.Core.Networking;
using LC.Core.Patching;
using LC.Core.State;
using LC.Core.Util;

namespace LC.Core.Services;

/// <summary>
/// The launcher's presentation state and the single place that coordinates update,
/// status, settings and game-launch activities. UI code binds to this and only performs
/// view concerns; everything else (threading, retries, persistence) lives here or in LC.Core.
/// </summary>
public sealed class LauncherViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly LauncherConfig _config;
    private readonly SettingsRepository _repository;
    private readonly ClientState _state;
    private readonly string _dataDir;
    private readonly string _statePath;
    private readonly CancellationTokenSource _lifetime = new();
    private DownloadManager _downloads;
    private ReleaseService _releases;
    private UpdateService _updates;
    private GameLauncher _gameLauncher;
    private ServerStatusService _statusService;
    private HashCache _hashCache;
    private CancellationTokenSource? _activityCts;
    private DispatcherTimer? _statusTimer;
    private DateTimeOffset _lastStatusCheck = DateTimeOffset.MinValue;

    public LauncherViewModel(Dispatcher dispatcher, LauncherConfig config, SettingsRepository repository, ClientState state)
    {
        _dispatcher = dispatcher;
        _config = config;
        _repository = repository;
        _state = state;
        _dataDir = Path.Combine(AppContext.BaseDirectory, "data");
        Directory.CreateDirectory(_dataDir);
        _statePath = ClientState.DefaultPath(AppContext.BaseDirectory);

        _hashCache = new HashCache(Path.Combine(_dataDir, "hash-cache.json"));
        _downloads = DownloadManager.Create(config.Network);
        _releases = new ReleaseService(_downloads, config);
        _updates = BuildUpdateService();
        _gameLauncher = new GameLauncher(config);
        _statusService = new ServerStatusService(config, _downloads);

        Settings = repository.LoadSettings(config.DefaultSettings.Clone());
        Status = $"Preparing {config.Title} {config.Subtitle}…";
        BuildLaunchArgumentsPreview();
    }

    private UpdateService BuildUpdateService() => new(_config, _state, _config.GameDirectory, _dataDir, _releases, _downloads, _hashCache, _statePath);

    // ── Observable properties ───────────────────────────────────────────────────────
    private string _status = string.Empty;
    private string _detail = string.Empty;
    private double _progress;
    private bool _isIndeterminate;
    private bool _isBusy;
    private bool _canPlay;
    private bool _isUpToDate;
    private string _versionText = "—";
    private string _serverName = "Iris";
    private bool _serverOnline;
    private bool _maintenance;
    private string _maintenanceMessage = string.Empty;
    private int _players;
    private int _maxPlayers = 2000;
    private string _news = string.Empty;
    private string _downloadRate = string.Empty;
    private string _eta = string.Empty;
    private string _lastChecked = "never";
    private string _lastInstalled = "never";
    private bool _cancelVisible;
    private string _repairLabel = "Verify Files";
    private GameSettings _settings = new();
    private string _launchArgumentsPreview = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Detail { get => _detail; private set => Set(ref _detail, value); }
    public double Progress { get => _progress; private set => Set(ref _progress, value); }
    public bool IsIndeterminate { get => _isIndeterminate; private set => Set(ref _isIndeterminate, value); }
    public bool IsBusy { get => _isBusy; private set { Set(ref _isBusy, value); Raise(nameof(IsIdle)); OnPropertyChanged(nameof(CanPlay)); } }
    public bool IsIdle => !_isBusy;
    public bool CanPlay { get => _canPlay && !_isBusy; private set => Set(ref _canPlay, value); }
    public bool IsUpToDate { get => _isUpToDate; private set => Set(ref _isUpToDate, value); }
    public string VersionText { get => _versionText; private set => Set(ref _versionText, value); }
    public string ServerName { get => _serverName; private set => Set(ref _serverName, value); }
    public bool ServerOnline { get => _serverOnline; private set => Set(ref _serverOnline, value); }
    public bool Maintenance { get => _maintenance; private set => Set(ref _maintenance, value); }
    public string MaintenanceMessage { get => _maintenanceMessage; private set => Set(ref _maintenanceMessage, value); }
    public int Players { get => _players; private set => Set(ref _players, value); }
    public int MaxPlayers { get => _maxPlayers; private set => Set(ref _maxPlayers, value); }
    public string PlayersText => $"{Players:N0} / {MaxPlayers:N0}";
    public string News { get => _news; private set => Set(ref _news, value); }
    public string DownloadRate { get => _downloadRate; private set => Set(ref _downloadRate, value); }
    public string Eta { get => _eta; private set => Set(ref _eta, value); }
    public string LastChecked { get => _lastChecked; private set => Set(ref _lastChecked, value); }
    public string LastInstalled { get => _lastInstalled; private set => Set(ref _lastInstalled, value); }
    public bool CancelVisible { get => _cancelVisible; private set => Set(ref _cancelVisible, value); }
    public string RepairLabel { get => _repairLabel; private set => Set(ref _repairLabel, value); }
    public string LaunchArgumentsPreview { get => _launchArgumentsPreview; private set => Set(ref _launchArgumentsPreview, value); }
    public string Title => _config.Title;
    public string Subtitle => _config.Subtitle;
    public string GameDirectory => _config.GameDirectory;
    public string UpdateBaseUrl => _config.UpdateBaseUrl;
    public bool HasRegisterUrl => !string.IsNullOrWhiteSpace(_config.RegisterUrl);
    public bool HasWebsiteUrl => !string.IsNullOrWhiteSpace(_config.WebsiteUrl);
    public bool HasDiscordUrl => !string.IsNullOrWhiteSpace(_config.DiscordUrl);
    public bool HasSupportUrl => !string.IsNullOrWhiteSpace(_config.SupportUrl);
    public IReadOnlyList<string> RecentHistory { get; private set; } = Array.Empty<string>();

    public GameSettings Settings
    {
        get => _settings;
        set
        {
            Set(ref _settings, value);
            BuildLaunchArgumentsPreview();
        }
    }

    public ObservableCollection<string> ActivityLog { get; } = new();

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
    }

    private void OnPropertyChanged(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private void Raise(string name) => OnPropertyChanged(name);

    /// <summary>Marshals a UI mutation onto the dispatcher thread.</summary>
    private void Ui(Action action)
    {
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.BeginInvoke(action);
    }

    // ── Startup ─────────────────────────────────────────────────────────────────────
    public async Task InitializeAsync()
    {
        AddActivity("Launcher started.");
        var manifest = _updates.LoadInstalledManifest();
        if (_state.Initialized)
        {
            VersionText = $"v{_state.InstalledVersion}";
            LastInstalled = _state.InstalledUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "unknown";
        }
        else
        {
            VersionText = "not installed yet";
        }
        LastChecked = _state.LastCheckUtc?.ToLocalTime().ToString("HH:mm:ss") ?? "never";
        News = LoadCachedNews();

        // Detect an interrupted install from a previous session.
        var journal = new InstallJournal(Path.Combine(_dataDir, "install-journal.json"));
        if (journal.IsInProgress)
        {
            AddActivity("A previous install was interrupted; assets will be re-verified.");
            Log.Warn("Install journal present at startup — forcing a repair pass.");
            _ = RunUpdateAsync(repair: true);
        }

        await RefreshServerStatusAsync();
        StartStatusTimer();
        _ = CheckForUpdatesQuietlyAsync();
        if (manifest is null && !journal.IsInProgress && !_state.Initialized)
        {
            Status = "Ready to install";
            Detail = "Press Repair to download the full game client.";
        }
    }

    private void StartStatusTimer()
    {
        _statusTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(Math.Max(60, _config.Update.CheckIntervalSeconds))
        };
        _statusTimer.Tick += async (_, _) => await RefreshServerStatusAsync();
        _statusTimer.Start();
    }

    private string LoadCachedNews()
    {
        var cached = _repository.LoadNews();
        return cached?.Body is { Length: > 0 } body ? body : _config.Branding.NewsFallback;
    }

    // ── Server status ───────────────────────────────────────────────────────────────
    public async Task RefreshServerStatusAsync()
    {
        try
        {
            var status = await _statusService.CheckAsync(_lifetime.Token);
            _lastStatusCheck = DateTimeOffset.UtcNow;
            Ui(() =>
            {
                ServerName = status.Name;
                ServerOnline = status.Online;
                Maintenance = status.Maintenance;
                MaintenanceMessage = status.MaintenanceMessage ?? string.Empty;
                Players = status.Players;
                MaxPlayers = status.MaxPlayers;
                Raise(nameof(PlayersText));
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Warn($"Server status check failed: {ex.Message}");
            Ui(() => ServerOnline = false);
        }
    }

    // ── Update / repair ─────────────────────────────────────────────────────────────
    public Task RunUpdateAsync(bool repair) => RunUpdateInternalAsync(repair, interactive: true);

    private async Task CheckForUpdatesQuietlyAsync()
    {
        if (!_config.Update.AutoUpdate) return;
        await Task.Delay(350);
        await RunUpdateInternalAsync(repair: false, interactive: false);
    }

    private async Task RunUpdateInternalAsync(bool repair, bool interactive)
    {
        if (IsBusy) return;
        _activityCts?.Dispose();
        _activityCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var ct = _activityCts.Token;

        Ui(() =>
        {
            IsBusy = true;
            CancelVisible = interactive;
            IsIndeterminate = false;
            Progress = 0;
            IsUpToDate = false;
            Status = repair ? "Preparing repair…" : "Checking for updates…";
            Detail = string.Empty;
            DownloadRate = string.Empty;
            Eta = string.Empty;
        });

        var progress = new Progress<UpdateStatus>(status => Ui(() => ApplyStatus(status, repair)));

        var options = new UpdateOptionsRuntime
        {
            ForceRepair = repair,
            AutoUpdate = true,
            VerifyMode = repair ? "full" : _config.Integrity.VerifyOnStartup,
            VerifyDownloads = _config.Update.VerifyDownloads,
            DeletePacksAfterInstall = _config.Update.DeletePacksAfterInstall,
            CreateBackups = true
        };

        UpdateOutcome outcome;
        try
        {
            outcome = await _updates.RunAsync(options, progress, ct);
        }
        catch (Exception ex)
        {
            outcome = UpdateOutcome.Failure(ex.Message);
        }

        var manifest = _updates.LoadInstalledManifest();
        Ui(() =>
        {
            IsBusy = false;
            CancelVisible = false;
            IsIndeterminate = false;
            if (outcome.Error is not null && outcome.Error != "Cancelled")
            {
                Status = "Update failed";
                Detail = outcome.Error;
                Progress = 0;
            }
            else if (outcome.Error == "Cancelled")
            {
                Status = _state.Initialized ? "Ready" : "Not installed";
                Detail = "Update cancelled.";
            }
            else if (outcome.UpToDate)
            {
                Status = outcome.FromVersion == outcome.ToVersion && _state.Initialized ? "Ready" : "Ready";
                Detail = outcome.Updated && _state.InstalledVersion != "0.0.0" ? $"Up to date — v{_state.InstalledVersion}" : "Up to date.";
                Progress = 100;
                IsUpToDate = _state.Initialized;
            }
            else
            {
                Status = "Ready";
                Detail = $"Update installed — v{outcome.ToVersion}";
                Progress = 100;
                IsUpToDate = true;
            }

            VersionText = _state.Initialized ? $"v{_state.InstalledVersion}" : "not installed";
            LastInstalled = _state.InstalledUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "never";
            LastChecked = DateTimeOffset.Now.ToString("HH:mm:ss");
            CanPlay = _state.Initialized && File.Exists(_gameLauncher.PendingExecutable ?? string.Empty);
            RecentHistory = _repository.RecentHistory();
            Raise(nameof(RecentHistory));
        });

        _repository.RecordUpdate(_state.InstalledVersion, _state.InstalledSequence, repair ? "repair" : "update",
            outcome.FilesWritten, outcome.BytesDownloaded, (long)outcome.Duration.TotalMilliseconds,
            outcome.Error is null, outcome.Error);

        if (outcome.Error is null && outcome.Updated && _state.Initialized)
        {
            AddActivity(repair
                ? $"Repair complete: {outcome.FilesWritten} file(s) restored."
                : $"Updated to v{outcome.ToVersion} ({outcome.FilesWritten} written, {outcome.FilesDeleted} removed, {PathUtil.FormatBytes(outcome.BytesDownloaded)} downloaded).");
            RefreshNewsQuietly();
        }
        else if (outcome.Error is not null && outcome.Error != "Cancelled")
        {
            AddActivity("Update failed: " + outcome.Error);
        }
        else if (interactive)
        {
            AddActivity("No action required.");
        }
        _ = manifest;
    }

    private void ApplyStatus(UpdateStatus status, bool repair)
    {
        Status = status.Phase switch
        {
            UpdatePhase.Checking => "Checking for updates…",
            UpdatePhase.Verifying => repair ? "Verifying files (repair)…" : "Verifying local files…",
            UpdatePhase.Downloading => "Downloading patch…",
            UpdatePhase.Extracting => "Inspecting package…",
            UpdatePhase.Applying => repair ? "Repairing game files…" : "Installing update…",
            UpdatePhase.VerifyingResult => "Verifying installation…",
            UpdatePhase.UpToDate => "Ready",
            UpdatePhase.Failed => "Update failed",
            UpdatePhase.Cancelled => "Cancelled",
            _ => status.Message
        };
        Detail = status.Detail is { Length: > 0 } detail ? detail : status.Message;
        if (status.Phase is UpdatePhase.Downloading)
        {
            IsIndeterminate = status.BytesTotal <= 0;
            Progress = status.BytesTotal > 0 ? status.Percent : 0;
            DownloadRate = status.BytesPerSecond > 0 ? $"{PathUtil.FormatBytes((long)status.BytesPerSecond)}/s" : string.Empty;
            Eta = status.BytesTotal > 0 && status.BytesPerSecond > 1024
                ? "ETA " + FormatEta((status.BytesTotal - status.BytesDone) / status.BytesPerSecond)
                : string.Empty;
        }
        else
        {
            IsIndeterminate = false;
            if (status.Phase is UpdatePhase.Checking) Progress = Math.Max(Progress, 4);
            else if (status.Phase is UpdatePhase.Verifying) Progress = Math.Max(Progress, Math.Min(60, status.Percent * 0.6));
            else if (status.Phase is UpdatePhase.Extracting) Progress = Math.Max(Progress, 65);
            else if (status.Phase is UpdatePhase.Applying) Progress = Math.Max(Progress, Math.Min(95, status.Percent));
            else if (status.Phase is UpdatePhase.VerifyingResult) Progress = Math.Max(Progress, 95);
            else if (status.Phase is UpdatePhase.UpToDate) Progress = 100;
            if (status.Phase is not UpdatePhase.Downloading) { DownloadRate = string.Empty; Eta = string.Empty; }
        }

        if (status.Phase is UpdatePhase.Failed)
        {
            Status = "Update failed";
            Detail = status.Message;
        }
    }

    private static string FormatEta(double seconds) => seconds switch
    {
        < 1 => "<1s",
        < 60 => $"{seconds:0}s",
        < 3600 => $"{seconds / 60:0}m {seconds % 60:00}s",
        _ => $"{seconds / 3600:0}h {(seconds % 3600) / 60:00}m"
    };

    public void CancelActivity() => _activityCts?.Cancel();

    public async Task VerifyOnlyAsync()
    {
        if (IsBusy) return;
        Ui(() =>
        {
            IsBusy = true;
            IsIndeterminate = true;
            Status = "Verifying files…";
            Detail = string.Empty;
        });
        try
        {
            var report = await _updates.CheckIntegrityAsync("full", new Progress<VerifyingProgress>(p =>
                Ui(() =>
                {
                    IsIndeterminate = false;
                    Progress = p.Percent;
                    Detail = p.CurrentItem;
                })), _lifetime.Token);

            Ui(() =>
            {
                IsBusy = false;
                IsIndeterminate = false;
                Progress = 100;
                if (report.Manifest.Files.Count == 0)
                {
                    Status = "No manifest installed";
                    Detail = "Run Repair to install the game files.";
                }
                else if (report.IsHealthy)
                {
                    Status = "Verification complete";
                    Detail = $"{report.VerifiedFiles} file(s) verified — no damage found.";
                }
                else
                {
                    Status = "Damaged files detected";
                    Detail = $"{report.Missing.Count} missing, {report.Corrupt.Count} corrupt. Use Repair.";
                }
            });
            AddActivity($"Verification: {report.VerifiedFiles} verified, {report.Missing.Count} missing, {report.Corrupt.Count} corrupt.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Ui(() => { IsBusy = false; IsIndeterminate = false; Status = "Verification failed"; Detail = ex.Message; });
        }
    }

    // ── Start game ──────────────────────────────────────────────────────────────────
    public GameLaunchResult StartGame()
    {
        if (IsBusy || !_state.Initialized)
        {
            return new GameLaunchResult(false, 0, string.Empty, "Install or update the game before starting it.");
        }

        Settings.Clamp();
        _repository.SaveSettings(Settings);
        _gameLauncher.WriteIniMirror(Settings, _config.GameDirectory);

        var result = _gameLauncher.Start(Settings);
        if (result.Started)
        {
            _state.TotalPlays++;
            _state.LastPlayedUtc = DateTimeOffset.UtcNow;
            _state.Save(_statePath);
            _repository.LogEvent("game-start", result.ExecutablePath);
            AddActivity($"Game started: {Path.GetFileName(result.ExecutablePath)} (pid {result.ProcessId}).");
            Ui(() => Detail = "Have a good hunt, adventurer. The gates close behind you.");
        }
        else
        {
            _repository.LogEvent("game-start-failed", result.Error);
            AddActivity("Start failed: " + (result.Error ?? "unknown reason"));
        }
        return result;
    }

    public void SaveSettings()
    {
        Settings.Clamp();
        _repository.SaveSettings(Settings);
        BuildLaunchArgumentsPreview();
        AddActivity("Game settings saved.");
    }

    private void BuildLaunchArgumentsPreview()
    {
        var parts = new List<string>
        {
            Settings.Fullscreen ? "-fullscreen" : "-windowed",
            $"-res {Settings.ResolutionWidth}x{Settings.ResolutionHeight}"
        };
        if (Settings.WindowedBorderless) parts.Add("-borderless");
        if (!Settings.VSync) parts.Add("-novsync");
        parts.Add($"-volume {Settings.MasterVolume}");
        LaunchArgumentsPreview = string.Join(' ', parts);
    }

    // ── News ───────────────────────────────────────────────────────────────────────
    public async Task RefreshNewsQuietly()
    {
        if (string.IsNullOrWhiteSpace(_config.NewsUrl)) return;
        try
        {
            var body = await _downloads.GetStringAsync(_config.NewsUrl!, 512 * 1024, _lifetime.Token);
            body = TryExtractNotes(body);
            if (string.IsNullOrWhiteSpace(body)) return;
            _repository.SaveNews(body);
            Ui(() => News = body);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Debug($"News fetch failed: {ex.Message}");
        }
    }

    private static string TryExtractNotes(string body)
    {
        if (body.TrimStart().StartsWith('{'))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("notes", out var notes)) return notes.GetString() ?? body;
                if (doc.RootElement.TryGetProperty("news", out var news)) return news.GetString() ?? body;
            }
            catch (System.Text.Json.JsonException) { }
        }
        return body.Trim();
    }

    public void AddActivity(string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {message}";
        Ui(() =>
        {
            ActivityLog.Insert(0, line);
            while (ActivityLog.Count > 60) ActivityLog.RemoveAt(ActivityLog.Count - 1);
        });
    }

    public void OpenExternal(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Cannot open URL {url}: {ex.Message}");
        }
    }

    public void OpenGameFolder()
    {
        try
        {
            Directory.CreateDirectory(_config.GameDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_config.GameDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Cannot open game folder: {ex.Message}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        _statusTimer?.Stop();
        _activityCts?.Cancel();
        _lifetime.Cancel();
        _state.Save(_statePath);
        _hashCache.Save();
        _downloads.Dispose();
        await Task.CompletedTask;
    }
}
