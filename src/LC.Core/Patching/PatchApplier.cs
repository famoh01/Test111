using System.IO.Compression;
using System.Text.Json;
using LC.Core.Delta;
using LC.Core.Logging;
using LC.Core.Models;
using LC.Core.Util;

namespace LC.Core.Patching;

public sealed class PatchApplyException : Exception
{
    public PatchApplyException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed record ApplyProgress(string CurrentItem, int FilesDone, int FilesTotal, long BytesDone, long BytesTotal)
{
    public double Percent => BytesTotal > 0 ? Math.Clamp(BytesDone * 100.0 / BytesTotal, 0, 100) : (FilesTotal > 0 ? FilesDone * 100.0 / FilesTotal : 100);
}

/// <summary>
/// Applies downloaded pack volumes to the game directory.
///
/// Safety model:
///  1. Every entry is validated before extraction (path traversal, illegal names, existing
///     backups). Nothing is written until the whole volume's entry list has passed validation.
///  2. Files are extracted to a staging folder, then moved into place with an atomic replace,
///     so a crash mid-install leaves the previous file intact.
///  3. Overwritten/deleted files are copied to a timestamped backup folder first, which lets
///     a failed install be rolled back and keeps the operator's original game files.
///  4. After extraction, every written file is re-hashed against the patch manifest.
/// </summary>
public sealed class PatchApplier
{
    private readonly Func<string, CancellationToken, Task>? _ensureGameClosed;

    public PatchApplier(Func<string, CancellationToken, Task>? ensureGameClosed = null) => _ensureGameClosed = ensureGameClosed;

    public async Task<ApplyResult> ApplyAsync(
        string gameDirectory,
        IReadOnlyList<string> packPaths,
        PatchPackage package,
        ApplyOptions options,
        IProgress<ApplyProgress>? progress,
        CancellationToken ct)
    {
        var root = Path.GetFullPath(gameDirectory);
        PathUtil.EnsureDirectory(root);

        // Defensive: contradictory metadata would make the client back up and then delete the same
        // file, so reject the release before any file is touched.
        var contradictory = package.WriteFiles
            .Select(f => PathUtil.SortKey(f.Path))
            .Intersect(package.DeleteFiles.Select(PathUtil.SortKey), StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (contradictory.Count > 0)
            throw new PatchApplyException($"Patch metadata is contradictory: {string.Join(", ", contradictory.Take(5))} listed as both written and deleted.");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var stagingRoot = Path.Combine(options.StagingDirectory ?? Path.Combine(root, ".lc-staging"), timestamp);
        var backupRoot = Path.Combine(options.BackupDirectory ?? Path.Combine(root, ".lc-backup"), timestamp);
        var journal = new InstallJournal(options.JournalPath ?? Path.Combine(Path.GetTempPath(), "lc-install-journal.json"));
        journal.Begin(package.ToVersion, root);

        var written = new List<string>();
        var backups = new List<(string Original, string Backup)>();
        var deleted = new List<string>();
        long totalBytes = package.WriteFiles.Sum(f => f.Size);
        long doneBytes = 0;
        var doneFiles = 0;

        try
        {
            if (_ensureGameClosed is not null) await _ensureGameClosed(root, ct).ConfigureAwait(false);
            PathUtil.EnsureDirectory(stagingRoot);

            // ── Validate every pack before touching the game folder ─────────────────────
            var knownByPath = package.WriteFiles.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
            var volumeEntries = new List<(string PackPath, List<(string Name, long Length, FileEntry? Known)> Entries)>();
            foreach (var pack in packPaths)
            {
                ct.ThrowIfCancellationRequested();
                using var zip = ZipFile.OpenRead(pack);
                var list = new List<(string, long, FileEntry?)>();
                foreach (var entry in zip.Entries)
                {
                    if (entry.FullName.EndsWith('/') || entry.Name.Length == 0) continue; // directory record
                    if (entry.FullName is PatchPackage.FileName or "volume.json") continue;
                    if (entry.FullName.StartsWith(".deltas/", StringComparison.OrdinalIgnoreCase)) continue;

                    ValidateEntryPath(entry.FullName);
                    knownByPath.TryGetValue(entry.FullName, out var known);
                    list.Add((entry.FullName, entry.Length, known));
                }
                volumeEntries.Add((pack, list));
            }

            // ── Extract into staging ────────────────────────────────────────────────────
            var deltaWritten = await ApplyDeltasAsync(root, stagingRoot, packPaths, package, ct).ConfigureAwait(false);
            foreach (var (packPath, entries) in volumeEntries)
            {
                using var zip = ZipFile.OpenRead(packPath);
                foreach (var (entryName, entryLength, known) in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    var zipEntry = zip.GetEntry(entryName) ?? throw new PatchApplyException($"Pack entry '{entryName}' disappeared during extraction.");
                    var target = PathUtil.ResolveInside(stagingRoot, entryName);
                    PathUtil.EnsureParentDirectory(target);
                    zipEntry.ExtractToFile(target, overwrite: true);
                    if (known is not null && !deltaWritten.Contains(known.Path)) doneBytes += known.Size;
                    else if (known is null) doneBytes += entryLength;
                    doneFiles++;
                    progress?.Report(new ApplyProgress(entryName, doneFiles, package.WriteFiles.Count + package.DeleteFiles.Count, doneBytes, totalBytes));
                }
            }

            // ── Back up and install ─────────────────────────────────────────────────────
            foreach (var entry in package.WriteFiles)
            {
                ct.ThrowIfCancellationRequested();
                var target = PathUtil.ResolveInside(root, entry.Path);
                var staged = PathUtil.ResolveInside(stagingRoot, entry.Path);
                if (!File.Exists(staged))
                {
                    // Delta-applied target or already up to date: verify it and continue.
                    if (File.Exists(target) && HashUtil.HashEquals(await HashUtil.Sha256FileAsync(target, ct).ConfigureAwait(false), entry.Sha256))
                        continue;
                    throw new PatchApplyException($"Pack is missing '{entry.Path}'. The release is incomplete; re-run the update.");
                }

                if (File.Exists(target) && options.CreateBackups)
                {
                    var backupPath = PathUtil.ResolveInside(backupRoot, entry.Path);
                    PathUtil.EnsureParentDirectory(backupPath);
                    File.Copy(target, backupPath, overwrite: true);
                    backups.Add((target, backupPath));
                }

                var stagedHash = await HashUtil.Sha256FileAsync(staged, ct).ConfigureAwait(false);
                if (!HashUtil.HashEquals(stagedHash, entry.Sha256))
                    throw new PatchApplyException($"Extracted file '{entry.Path}' failed SHA-256 verification (expected {entry.Sha256[..12]}…, got {stagedHash[..12]}…).");

                FileOps.AtomicReplace(staged, target);
                written.Add(entry.Path);
                journal.RecordInstalled(entry.Path);
            }

            foreach (var relPath in package.DeleteFiles)
            {
                ct.ThrowIfCancellationRequested();
                var target = PathUtil.ResolveInside(root, relPath);
                if (!File.Exists(target)) continue;
                if (options.CreateBackups)
                {
                    var backupPath = PathUtil.ResolveInside(backupRoot, relPath);
                    PathUtil.EnsureParentDirectory(backupPath);
                    File.Copy(target, backupPath, overwrite: true);
                    backups.Add((target, backupPath));
                }
                FileOps.DeleteFileRetry(target);
                deleted.Add(relPath);
                doneFiles++;
                progress?.Report(new ApplyProgress(relPath, doneFiles, package.WriteFiles.Count + package.DeleteFiles.Count, doneBytes, totalBytes));
            }

            journal.Complete();
            clock.Stop();
            Log.Info($"Applied {package.ToVersion}: {written.Count} written, {deleted.Count} deleted, {backups.Count} backed up in {clock.Elapsed.TotalSeconds:0.0}s");
            foreach (var dir in new[] { backupRoot }) _ = dir;
            return new ApplyResult(written, deleted, backups.Select(b => b.Backup).ToList(), clock.Elapsed, timestamp);
        }
        catch
        {
            // Best effort rollback of files we already replaced.
            try
            {
                foreach (var (original, backup) in backups.AsEnumerable().Reverse())
                {
                    if (File.Exists(backup))
                    {
                        PathUtil.EnsureParentDirectory(original);
                        File.Copy(backup, original, overwrite: true);
                    }
                }
                foreach (var relPath in written)
                {
                    try
                    {
                        var target = PathUtil.ResolveInside(root, relPath);
                        if (File.Exists(target) && !backups.Any(b => string.Equals(b.Original, target, StringComparison.OrdinalIgnoreCase)))
                            File.Delete(target);
                    }
                    catch { }
                }
                Log.Warn("Install failed; previous files were restored from the backup folder.");
            }
            catch (Exception ex)
            {
                Log.Error("Rollback after failed install did not fully succeed", ex);
            }
            throw;
        }
        finally
        {
            try
            {
                if (Directory.Exists(stagingRoot)) Directory.Delete(stagingRoot, recursive: true);
                var stagingParent = Path.GetDirectoryName(stagingRoot);
                if (stagingParent is not null && Directory.Exists(stagingParent) && !Directory.EnumerateFileSystemEntries(stagingParent).Any())
                    Directory.Delete(stagingParent);
            }
            catch { }
        }
    }

    private async Task<HashSet<string>> ApplyDeltasAsync(string root, string stagingRoot, IReadOnlyList<string> packPaths, PatchPackage package, CancellationToken ct)
    {
        var applied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (package.Deltas is null || package.Deltas.Count == 0) return applied;

        var deltaDir = Path.Combine(Path.GetTempPath(), "lc-deltas-" + Guid.NewGuid().ToString("N"));
        PathUtil.EnsureDirectory(deltaDir);
        try
        {
            foreach (var pack in packPaths)
            {
                using var zip = ZipFile.OpenRead(pack);
                foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith(".deltas/", StringComparison.OrdinalIgnoreCase)))
                {
                    var name = entry.Name;
                    var target = Path.Combine(deltaDir, name);
                    entry.ExtractToFile(target, overwrite: true);
                }
            }

            foreach (var delta in package.Deltas)
            {
                ct.ThrowIfCancellationRequested();
                var deltaFile = Path.Combine(deltaDir, delta.DeltaFile);
                if (!File.Exists(deltaFile)) continue;
                var source = PathUtil.ResolveInside(root, delta.Path);
                if (!File.Exists(source)) continue;

                var sourceHash = await HashUtil.Sha256FileAsync(source, ct).ConfigureAwait(false);
                if (!HashUtil.HashEquals(sourceHash, delta.BaseSha256))
                {
                    Log.Warn($"Skipping delta for '{delta.Path}': local file does not match the delta base hash.");
                    continue;
                }

                var staged = PathUtil.ResolveInside(stagingRoot, delta.Path);
                PathUtil.EnsureParentDirectory(staged);
                var result = await Task.Run(() => BinaryDelta.Apply(source, deltaFile, staged, ct), ct).ConfigureAwait(false);
                if (!result.HashVerified || !HashUtil.HashEquals(result.ActualSha256, delta.TargetSha256))
                {
                    try { File.Delete(staged); } catch { }
                    Log.Warn($"Delta for '{delta.Path}' failed verification; the pack will be used instead.");
                    continue;
                }
                applied.Add(delta.Path);
                Log.Info($"Delta applied: {delta.Path} ({PathUtil.FormatBytes(result.BytesWritten)})");
            }
        }
        finally
        {
            PathUtil.DeleteDirectorySafe(deltaDir);
        }
        return applied;
    }

    private static void ValidateEntryPath(string entryPath)
    {
        if (string.IsNullOrWhiteSpace(entryPath)) throw new PatchApplyException("Pack contains an entry with an empty name.");
        if (entryPath.Contains('\0')) throw new PatchApplyException($"Pack entry contains a NUL character: {entryPath}");
        if (Path.IsPathRooted(entryPath)) throw new PatchApplyException($"Pack entry uses an absolute path: {entryPath}");
        var segments = entryPath.Replace('\\', '/').Split('/');
        if (segments.Any(s => s is ".." or ".")) throw new PatchApplyException($"Pack entry attempts path traversal: {entryPath}");
        if (segments.Any(s => s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new PatchApplyException($"Pack entry has an illegal character: {entryPath}");
        // Reserved Windows device names.
        foreach (var seg in segments)
        {
            var bare = seg.Split('.')[0].ToUpperInvariant();
            if (bare is "CON" or "PRN" or "AUX" or "NUL" || (bare.Length == 4 && (bare.StartsWith("COM") || bare.StartsWith("LPT")) && char.IsDigit(bare[3])))
                throw new PatchApplyException($"Pack entry uses a reserved Windows name: {entryPath}");
        }
    }
}

public sealed class ApplyOptions
{
    public bool CreateBackups { get; init; } = true;
    public string? StagingDirectory { get; init; }
    public string? BackupDirectory { get; init; }
    public string? JournalPath { get; init; }
}

public sealed record ApplyResult(IReadOnlyList<string> WrittenFiles, IReadOnlyList<string> DeletedFiles, IReadOnlyList<string> BackupFiles, TimeSpan Duration, string TransactionId);

/// <summary>
/// A write-ahead journal so an interrupted install can be detected and rolled back on next start.
/// </summary>
public sealed class InstallJournal
{
    private readonly string _path;
    private readonly List<string> _installed = new();
    private bool _active;

    public InstallJournal(string path) => _path = path;

    public bool IsInProgress => File.Exists(_path);

    public void Begin(string version, string gameRoot)
    {
        _active = true;
        var doc = new JournalDoc { Version = version, GameRoot = gameRoot, StartedUtc = DateTimeOffset.UtcNow, Installed = _installed };
        Write(doc);
    }

    public void RecordInstalled(string relativePath)
    {
        if (!_active) return;
        _installed.Add(relativePath);
        Write(new JournalDoc { Version = string.Empty, GameRoot = string.Empty, StartedUtc = DateTimeOffset.UtcNow, Installed = _installed });
    }

    public void Complete()
    {
        _active = false;
        try { if (File.Exists(_path)) File.Delete(_path); } catch { }
    }

    public JournalDoc? Read()
    {
        try
        {
            return File.Exists(_path)
                ? JsonSerializer.Deserialize<JournalDoc>(File.ReadAllText(_path), JsonSerializerOptionsFactory.Compact)
                : null;
        }
        catch { return null; }
    }

    private void Write(JournalDoc doc)
    {
        try
        {
            PathUtil.EnsureParentDirectory(_path);
            File.WriteAllText(_path, JsonSerializer.Serialize(doc, JsonSerializerOptionsFactory.Compact));
        }
        catch (Exception ex)
        {
            Log.Warn($"Cannot write install journal: {ex.Message}");
        }
    }

    public sealed class JournalDoc
    {
        public string Version { get; set; } = string.Empty;
        public string GameRoot { get; set; } = string.Empty;
        public DateTimeOffset StartedUtc { get; set; }
        public List<string> Installed { get; set; } = new();
    }
}
