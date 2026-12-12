using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using LC.Core.Logging;
using LC.Core.Models;
using LC.Core.Networking;
using LC.Core.Patching;
using LC.Core.State;
using LC.Core.Util;

namespace LC.Core.Services;

/// <summary>High-level update phases, surfaced verbatim in the launcher UI.</summary>
public enum UpdatePhase
{
    Idle,
    Checking,
    Verifying,
    Downloading,
    Extracting,
    Applying,
    VerifyingResult,
    RestartRequired,
    UpToDate,
    Failed,
    Cancelled
}

public sealed record UpdateStatus(
    UpdatePhase Phase,
    string Message,
    double Percent = 0,
    string? Detail = null,
    long BytesDone = 0,
    long BytesTotal = 0,
    double BytesPerSecond = 0)
{
    public bool IsBusy => Phase is UpdatePhase.Checking or UpdatePhase.Verifying or UpdatePhase.Downloading
        or UpdatePhase.Extracting or UpdatePhase.Applying or UpdatePhase.VerifyingResult;

    public bool IsTerminal => Phase is UpdatePhase.UpToDate or UpdatePhase.Failed or UpdatePhase.Cancelled;
}

public sealed class UpdateOptionsRuntime
{
    public bool ForceRepair { get; init; }
    public bool AutoUpdate { get; init; } = true;
    public string VerifyMode { get; init; } = "sampled";
    public bool VerifyDownloads { get; init; } = true;
    public bool DeletePacksAfterInstall { get; init; } = true;
    public bool CreateBackups { get; init; } = true;
}

public sealed record UpdateOutcome(
    bool Updated,
    bool UpToDate,
    string FromVersion,
    string ToVersion,
    int FilesWritten,
    int FilesDeleted,
    long BytesDownloaded,
    TimeSpan Duration,
    string? Error = null)
{
    public static UpdateOutcome Failure(string error, TimeSpan duration = default) =>
        new(false, false, string.Empty, string.Empty, 0, 0, 0, duration, error);
}

/// <summary>
/// Orchestrates a complete client update:
///   1. Verify the local install against the installed manifest (integrity + repair detection)
///   2. Compare with the remote manifest (version + diff)
///   3. Download pack volumes with progress (resumable, parallel)
///   4. Verify each pack's SHA-256, extract and apply atomically with backups
///   5. Re-verify the result and persist the new client state
/// Repair and update share the same path; a force-repair simply bypasses the version check.
/// </summary>
public sealed class UpdateService
{
    private readonly LauncherConfig _config;
    private readonly ClientState _state;
    private readonly string _gameDir;
    private readonly string _dataDir;
    private readonly ReleaseService _releases;
    private readonly DownloadManager _downloads;
    private readonly HashCache _hashCache;
    private readonly string _statePath;

    public UpdateService(
        LauncherConfig config,
        ClientState state,
        string gameDirectory,
        string dataDirectory,
        ReleaseService releases,
        DownloadManager downloads,
        HashCache hashCache,
        string statePath)
    {
        _config = config;
        _state = state;
        _gameDir = gameDirectory;
        _dataDir = dataDirectory;
        _releases = releases;
        _downloads = downloads;
        _hashCache = hashCache;
        _statePath = statePath;
    }

    public ClientState State => _state;
    public string GameDirectory => _gameDir;

    /// <summary>Path of the installed manifest (as downloaded on first install).</summary>
    public string InstalledManifestPath => Path.Combine(_dataDir, "installed-manifest.json");

    public async Task<UpdateOutcome> RunAsync(
        UpdateOptionsRuntime options,
        IProgress<UpdateStatus> progress,
        CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var fromVersion = _state.InstalledVersion;
        var bytesDownloaded = 0L;

        void Report(UpdatePhase phase, string message, double percent = 0, string? detail = null, long don = 0, long tot = 0, double bps = 0) =>
            progress.Report(new UpdateStatus(phase, message, percent, detail, don, tot, bps));

        try
        {
            Report(UpdatePhase.Checking, "Consulting the release host…");
            var remote = await _releases.GetBundleAsync(
                await _releases.GetReleaseInfoAsync(ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("No release has been published on the update host yet."),
                ct).ConfigureAwait(false);

            Report(UpdatePhase.Checking, "Comparing versions…", 15);
            var remoteManifest = remote.Manifest;
            var isNewer = remote.Release.Sequence > _state.InstalledSequence ||
                          (remote.Release.Sequence == _state.InstalledSequence && VersionUtil.IsNewer(remote.Release.Version, _state.InstalledVersion));
            var needsFullInstall = !_state.Initialized || !File.Exists(InstalledManifestPath);
            var repairRequested = options.ForceRepair;

            Manifest? installedManifest = null;
            if (!needsFullInstall)
            {
                installedManifest = LoadInstalledManifest();
            }

            // ── Local integrity check (also detects damage that needs repair) ─────────────
            IntegrityReport? integrity = null;
            if (installedManifest is not null && (repairRequested || !isNewer || !options.AutoUpdate))
            {
                Report(UpdatePhase.Verifying, "Verifying local files…", 0);
                integrity = await VerifyLocalAsync(installedManifest, options.VerifyMode, ct, (p) =>
                {
                    Report(UpdatePhase.Verifying, $"Verifying {Short(p.CurrentItem)}", p.Percent * 0.9, p.CurrentItem, p.BytesCompleted, p.BytesTotal);
                }).ConfigureAwait(false);

                if (!integrity.IsHealthy && options.AutoUpdate)
                {
                    Log.Warn($"Integrity check found {integrity.TotalProblems} problem(s); a repair pass will be applied.");
                }
            }

            var noUpdateAvailable = !isNewer && !repairRequested && (integrity?.IsHealthy ?? true);
            if (noUpdateAvailable)
            {
                _state.LastCheckUtc = DateTimeOffset.UtcNow;
                _state.Save(_statePath);
                Report(UpdatePhase.UpToDate, $"You are up to date ({_state.InstalledVersion}).", 100);
                clock.Stop();
                return new UpdateOutcome(true, true, fromVersion, _state.InstalledVersion, 0, 0, 0, clock.Elapsed);
            }

            if (!isNewer && repairRequested && integrity is { IsHealthy: true })
            {
                Report(UpdatePhase.UpToDate, "Repair check complete — every file matches the manifest.", 100);
                clock.Stop();
                return new UpdateOutcome(true, true, fromVersion, _state.InstalledVersion, 0, 0, 0, clock.Elapsed);
            }

            // ── Determine the work ───────────────────────────────────────────────────────
            var diff = installedManifest is null
                ? ManifestComparer.Compare(null, remoteManifest)
                : ManifestComparer.Compare(installedManifest, remoteManifest);

            // Files that failed integrity must be re-fetched even if the manifests agree.
            var forced = new List<FileChange>();
            if (integrity is not null)
            {
                foreach (var bad in integrity.Missing.Concat(integrity.Corrupt))
                {
                    var target = remoteManifest.Files.FirstOrDefault(f => string.Equals(f.Path, bad.Path, StringComparison.OrdinalIgnoreCase));
                    if (target is not null && diff.Changes.All(c => !string.Equals(c.Path, target.Path, StringComparison.OrdinalIgnoreCase)))
                    {
                        forced.Add(new FileChange { Path = target.Path, Kind = ChangeKind.Modified, NewEntry = target });
                    }
                }
            }
            var effectiveDiff = new ManifestDiff { Changes = diff.Changes.Concat(forced).OrderBy(c => PathUtil.SortKey(c.Path), StringComparer.Ordinal).ToList() };

            var currentRelease = _state.InstalledVersion;
            var downloadDir = Path.Combine(AppContext.BaseDirectory, _config.Update.DownloadDirectory);
            PathUtil.EnsureDirectory(downloadDir);

            // ── Packs or direct file downloads ───────────────────────────────────────────
            if (!string.IsNullOrEmpty(remote.Release.PackFile) || remote.Release.PackFiles is { Count: > 0 })
            {
                var volumes = remote.Release.Volumes;
                var totalPackBytes = volumes.Sum(v => v.Size);
                Report(UpdatePhase.Downloading, $"Downloading {volumes.Count} patch volume(s)…", 0, null, 0, totalPackBytes);

                var downloadList = volumes.Select(v => (
                    Url: _config.ResolveUpdateUrl(v.Name),
                    Destination: Path.Combine(downloadDir, v.Name),
                    Sha256: (string?)v.Sha256,
                    Size: v.Size,
                    DisplayName: v.Name)).ToList();

                var packProgress = new Progress<DownloadProgress>(p =>
                {
                    Report(UpdatePhase.Downloading, p.Percent >= 99.9 ? "Download complete — verifying…" : $"Downloading {p.CurrentItem}",
                        p.Percent, p.CurrentItem, p.BytesReceived, p.TotalBytes ?? totalPackBytes, p.BytesPerSecond);
                });

                var results = await _downloads.DownloadManyAsync(downloadList, packProgress, ct, verify: options.VerifyDownloads).ConfigureAwait(false);
                bytesDownloaded = results.Sum(r => downloadList.First(d => d.Destination == r.FilePath).Size);

                Report(UpdatePhase.Extracting, "Inspecting patch package…", 0);
                var packPaths = results.Select(r => r.FilePath).ToList();
                var package = ReadPackage(packPaths) ?? SynthesizePackage(effectiveDiff, remote.Release);

                Report(UpdatePhase.Applying, $"Installing v{remote.Release.Version}…", 5);
                var applier = new PatchApplier((root, token) => Task.Run(() => EnsureGameClosed(root), token));
                var applyProgress = new Progress<ApplyProgress>(p =>
                    Report(UpdatePhase.Applying, $"Installing {Short(p.CurrentItem)}", 5 + p.Percent * 0.85, p.CurrentItem, p.BytesDone, p.BytesTotal));

                var applied = await applier.ApplyAsync(_gameDir, packPaths, package, new ApplyOptions
                {
                    CreateBackups = options.CreateBackups,
                    StagingDirectory = Path.Combine(_dataDir, "staging"),
                    BackupDirectory = Path.Combine(_dataDir, "backups"),
                    JournalPath = Path.Combine(_dataDir, "install-journal.json")
                }, applyProgress, ct).ConfigureAwait(false);

                if (options.DeletePacksAfterInstall)
                {
                    foreach (var path in packPaths)
                    {
                        try { File.Delete(path); } catch { }
                    }
                }

                // ── Final verification + state commit ────────────────────────────────────
                Report(UpdatePhase.VerifyingResult, "Verifying installed files…", 92);
                await ApplyResultVerification(remoteManifest, options.VerifyMode, ct, progress).ConfigureAwait(false);

                CommitState(remote, fromVersion, applied.WrittenFiles.Count, applied.DeletedFiles.Count);
                clock.Stop();
                Report(UpdatePhase.UpToDate, $"Update to v{remote.Release.Version} complete.", 100);
                return new UpdateOutcome(true, false, fromVersion, remote.Release.Version, applied.WrittenFiles.Count, applied.DeletedFiles.Count, bytesDownloaded, clock.Elapsed);
            }

            // ── No pack published: download the individual changed files ─────────────────
            Report(UpdatePhase.Downloading, "Downloading changed files…", 0);
            var stagingDir = Path.Combine(_dataDir, "download", "staging-" + Guid.NewGuid().ToString("N")[..8]);
            PathUtil.EnsureDirectory(stagingDir);
            try
            {
                var fileList = effectiveDiff.Changes
                    .Where(c => c.Kind is ChangeKind.Added or ChangeKind.Modified && c.NewEntry is not null)
                    .Select(c => (
                        Url: _config.ResolveUpdateUrl(c.Path),
                        Destination: PathUtil.ResolveInside(stagingDir, c.Path),
                        Sha256: (string?)c.NewEntry!.Sha256,
                        Size: c.NewEntry.Size,
                        DisplayName: c.Path)).ToList();

                var fileProgress = new Progress<DownloadProgress>(p =>
                    Report(UpdatePhase.Downloading, $"Downloading {Short(p.CurrentItem)}", p.Percent, p.CurrentItem, p.BytesReceived, p.TotalBytes ?? effectiveDiff.BytesToDownload, p.BytesPerSecond));

                await _downloads.DownloadManyAsync(fileList, fileProgress, ct, verify: options.VerifyDownloads).ConfigureAwait(false);
                bytesDownloaded = fileList.Sum(f => f.Size);

                Report(UpdatePhase.Applying, "Applying files…", 90);
                var written = 0;
                foreach (var change in effectiveDiff.Changes.Where(c => c.Kind is ChangeKind.Added or ChangeKind.Modified))
                {
                    ct.ThrowIfCancellationRequested();
                    var staged = PathUtil.ResolveInside(stagingDir, change.Path);
                    var target = PathUtil.ResolveInside(_gameDir, change.Path);
                    if (!File.Exists(staged)) continue;
                    PathUtil.EnsureParentDirectory(target);
                    if (options.CreateBackups && File.Exists(target))
                    {
                        var backup = Path.Combine(_dataDir, "backups", DateTime.Now.ToString("yyyyMMdd-HHmmss"), change.Path.Replace('/', '\\'));
                        PathUtil.EnsureParentDirectory(backup);
                        File.Copy(target, backup, overwrite: true);
                    }
                    FileOps.AtomicReplace(staged, target);
                    written++;
                }
                var deleted = 0;
                foreach (var change in effectiveDiff.Changes.Where(c => c.Kind == ChangeKind.Deleted))
                {
                    var target = PathUtil.ResolveInside(_gameDir, change.Path);
                    if (!File.Exists(target)) continue;
                    if (options.CreateBackups)
                    {
                        var backup = Path.Combine(_dataDir, "backups", DateTime.Now.ToString("yyyyMMdd-HHmmss"), change.Path.Replace('/', '\\'));
                        PathUtil.EnsureParentDirectory(backup);
                        File.Copy(target, backup, overwrite: true);
                    }
                    FileOps.DeleteFileRetry(target);
                    deleted++;
                }

                Report(UpdatePhase.VerifyingResult, "Verifying installed files…", 95);
                await ApplyResultVerification(remoteManifest, options.VerifyMode, ct, progress).ConfigureAwait(false);
                CommitState(remote, fromVersion, written, deleted);
                clock.Stop();
                Report(UpdatePhase.UpToDate, $"Update to v{remote.Release.Version} complete.", 100);
                return new UpdateOutcome(true, false, fromVersion, remote.Release.Version, written, deleted, bytesDownloaded, clock.Elapsed);
            }
            finally
            {
                PathUtil.DeleteDirectorySafe(stagingDir);
            }
        }
        catch (OperationCanceledException)
        {
            clock.Stop();
            Report(UpdatePhase.Cancelled, "Update cancelled. Your game files are unchanged.");
            Log.Warn("Update cancelled by user.");
            return new UpdateOutcome(false, false, fromVersion, string.Empty, 0, 0, bytesDownloaded, clock.Elapsed, "Cancelled");
        }
        catch (Exception ex)
        {
            clock.Stop();
            Log.Error("Update failed", ex);
            Report(UpdatePhase.Failed, "Update failed: " + ex.Message);
            return UpdateOutcome.Failure(ex.Message, clock.Elapsed);
        }
    }

    private async Task ApplyResultVerification(Manifest remoteManifest, string mode, CancellationToken ct, IProgress<UpdateStatus> progress)
    {
        var verifier = new IntegrityVerifier(_hashCache);
        var report = await verifier.VerifyAsync(_gameDir, remoteManifest, new VerifyOptions
        {
            Mode = mode,
            IgnorePatterns = new GlobSet(_config.Integrity.IgnorePatterns),
            PreservePatterns = new GlobSet(_config.Integrity.PreservePatterns)
        }, new Progress<VerifyingProgress>(p =>
        {
            progress.Report(new UpdateStatus(UpdatePhase.VerifyingResult, $"Verifying {Short(p.CurrentItem)}", 92 + p.Percent * 0.07, p.CurrentItem, p.BytesCompleted, p.BytesTotal));
        }), ct).ConfigureAwait(false);

        if (!report.IsHealthy)
        {
            var problems = string.Join(", ", report.Missing.Concat(report.Corrupt).Take(5).Select(c => c.Path));
            throw new PatchApplyException($"{report.TotalProblems} file(s) still differ after install ({problems}). Run Repair to retry.");
        }
    }

    private async Task<IntegrityReport> VerifyLocalAsync(Manifest installedManifest, string mode, CancellationToken ct, Action<VerifyingProgress> onProgress)
    {
        var verifier = new IntegrityVerifier(_hashCache);
        return await verifier.VerifyAsync(_gameDir, installedManifest, new VerifyOptions
        {
            Mode = mode,
            IgnorePatterns = new GlobSet(_config.Integrity.IgnorePatterns),
            PreservePatterns = new GlobSet(_config.Integrity.PreservePatterns)
        }, new Progress<VerifyingProgress>(onProgress), ct).ConfigureAwait(false);
    }

    /// <summary>Public integrity check used by the UI's "Repair" and settings panels.</summary>
    public async Task<IntegrityReport> CheckIntegrityAsync(string mode, IProgress<VerifyingProgress>? progress, CancellationToken ct)
    {
        var manifest = LoadInstalledManifest();
        if (manifest is null)
        {
            return new IntegrityReport { Manifest = new Manifest() };
        }
        var verifier = new IntegrityVerifier(_hashCache);
        return await verifier.VerifyAsync(_gameDir, manifest, new VerifyOptions
        {
            Mode = mode,
            IgnorePatterns = new GlobSet(_config.Integrity.IgnorePatterns),
            PreservePatterns = new GlobSet(_config.Integrity.PreservePatterns)
        }, progress, ct).ConfigureAwait(false);
    }

    public Manifest? LoadInstalledManifest()
    {
        try
        {
            if (!File.Exists(InstalledManifestPath)) return null;
            var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(InstalledManifestPath), JsonSerializerOptionsFactory.Compact);
            manifest?.Recalculate();
            return manifest;
        }
        catch (Exception ex)
        {
            Log.Warn($"Installed manifest unreadable: {ex.Message}");
            return null;
        }
    }

    private void CommitState(ReleaseService.ReleaseBundle remote, string fromVersion, int written, int deleted)
    {
        PathUtil.EnsureDirectory(_dataDir);
        File.WriteAllText(InstalledManifestPath, JsonSerializer.Serialize(remote.Manifest, JsonSerializerOptionsFactory.Compact));

        _state.InstalledVersion = remote.Release.Version;
        _state.InstalledSequence = remote.Release.Sequence;
        _state.RootHash = remote.Manifest.RootHash;
        _state.ManifestHash = remote.ManifestHash;
        _state.InstalledUtc = DateTimeOffset.UtcNow;
        _state.LastCheckUtc = DateTimeOffset.UtcNow;
        _state.Initialized = true;
        _state.Save(_statePath);

        Log.Info($"Installed v{remote.Release.Version} (sequence {remote.Release.Sequence}) from v{fromVersion}: {written} written, {deleted} deleted.");
    }

    private PatchPackage? ReadPackage(IReadOnlyList<string> packPaths)
    {
        foreach (var pack in packPaths)
        {
            try
            {
                using var zip = ZipFile.OpenRead(pack);
                var entry = zip.GetEntry(PatchPackage.FileName);
                if (entry is null) continue;
                using var reader = new StreamReader(entry.Open());
                var json = reader.ReadToEnd();
                return JsonSerializer.Deserialize<PatchPackage>(json, JsonSerializerOptionsFactory.Compact);
            }
            catch (Exception ex)
            {
                Log.Warn($"Cannot read patch metadata from {Path.GetFileName(pack)}: {ex.Message}");
            }
        }
        return null;
    }

    private static PatchPackage SynthesizePackage(ManifestDiff diff, ReleaseInfo release)
    {
        return new PatchPackage
        {
            ToVersion = release.Version,
            WriteFiles = diff.Changes.Where(c => c.Kind is ChangeKind.Added or ChangeKind.Modified).Select(c => c.NewEntry!).ToList(),
            DeleteFiles = diff.Changes.Where(c => c.Kind == ChangeKind.Deleted).Select(c => c.Path).ToList(),
            TotalBytes = diff.BytesToDownload
        };
    }

    private void EnsureGameClosed(string gameDir)
    {
        var exe = Path.Combine(gameDir, _config.ClientExecutable);
        var name = Path.GetFileNameWithoutExtension(exe);
        if (!string.IsNullOrEmpty(name) && FileOps.IsProcessRunning(name))
        {
            throw new PatchApplyException($"Please close {name}.exe before updating the game.");
        }
    }

    private static string Short(string path)
    {
        if (path.Length <= 44) return path;
        return "…" + path[^43..];
    }
}
