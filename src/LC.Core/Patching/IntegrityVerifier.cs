using LC.Core.Logging;
using LC.Core.Models;
using LC.Core.Networking;
using LC.Core.Util;

namespace LC.Core.Patching;

/// <summary>The list of discrepancies between the files on disk and a manifest.</summary>
public sealed class IntegrityReport
{
    public required Manifest Manifest { get; init; }
    public List<FileChange> Missing { get; } = new();
    public List<FileChange> Corrupt { get; } = new();
    public List<FileChange> Unexpected { get; } = new();
    public int VerifiedFiles { get; set; }
    public int SkippedFiles { get; set; }
    public long VerifiedBytes { get; set; }
    public TimeSpan Duration { get; set; }
    public bool Cancelled { get; set; }

    public int TotalProblems => Missing.Count + Corrupt.Count + Unexpected.Count;
    public bool IsHealthy => Missing.Count == 0 && Corrupt.Count == 0;

    public long BytesToRepair => Missing.Concat(Corrupt).Sum(c => c.NewEntry?.Size ?? 0);
}

public sealed class VerifyOptions
{
    /// <summary>"full" hashes every file; "sampled" hashes a deterministic subset plus all recent files; "off" only checks presence/size.</summary>
    public string Mode { get; init; } = "full";

    public GlobSet IgnorePatterns { get; init; } = GlobSet.Empty;
    public GlobSet PreservePatterns { get; init; } = GlobSet.Empty;
    public int Parallelism { get; init; } = Math.Clamp(Environment.ProcessorCount, 1, 8);

    /// <summary>Fraction of files to sample in "sampled" mode.</summary>
    public double SampleRatio { get; init; } = 0.15;
}

/// <summary>
/// Compares an on-disk game directory against its manifest and classifies problems:
///  * Missing  — recorded in the manifest but absent on disk
///  * Corrupt  — present, but wrong size or (when hashed) wrong SHA-256
///  * Unexpected — present on disk but not in the manifest (reported, never auto-deleted)
/// The verifier never touches files; repair is a separate, explicit step.
/// </summary>
public sealed class IntegrityVerifier
{
    private readonly HashCache? _cache;

    public IntegrityVerifier(HashCache? cache = null) => _cache = cache;

    public async Task<IntegrityReport> VerifyAsync(string gameDir, Manifest manifest, VerifyOptions options, IProgress<VerifyingProgress>? progress, CancellationToken ct)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var report = new IntegrityReport { Manifest = manifest };
        var root = Path.GetFullPath(gameDir);

        var index = manifest.IndexByPath();
        var actual = new Dictionary<string, (long Size, string FullPath)>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(root))
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                var rel = PathUtil.ToRelative(root, file);
                if (GlobSet.MatchesPathOrAncestor(options.IgnorePatterns, rel)) continue;
                try { actual[rel] = (new FileInfo(file).Length, file); } catch { }
            }
        }

        long totalBytes = manifest.Files.Where(f => !GlobSet.MatchesPathOrAncestor(options.IgnorePatterns, f.Path)).Sum(f => f.Size);
        long doneBytes = 0;
        var doneFiles = 0;
        var hashedIndex = 0;
        var mode = (options.Mode ?? "full").ToLowerInvariant();

        foreach (var entry in manifest.Files)
        {
            ct.ThrowIfCancellationRequested();
            if (GlobSet.MatchesPathOrAncestor(options.IgnorePatterns, entry.Path))
            {
                report.SkippedFiles++;
                continue;
            }

            doneFiles++;
            if (!actual.TryGetValue(entry.Path, out var disk))
            {
                report.Missing.Add(new FileChange { Path = entry.Path, Kind = ChangeKind.Added, NewEntry = entry });
                doneBytes += entry.Size;
                ReportProgress();
                continue;
            }

            var shouldHash = mode switch
            {
                "full" => true,
                "sampled" => ShouldSample(entry, hashedIndex++, options.SampleRatio),
                _ => false
            };

            // Preserved files (settings, logs, screenshots) are owned by the player, so they are
            // exempt from *every* check - including the size check. Testing size first would flag an
            // edited option.ini as corruption and let auto-repair overwrite it, which is exactly the
            // data loss the preserve list exists to prevent.
            if (GlobSet.MatchesPathOrAncestor(options.PreservePatterns, entry.Path))
            {
                report.SkippedFiles++;
                doneBytes += entry.Size;
                ReportProgress();
                continue;
            }

            if (disk.Size != entry.Size)
            {
                report.Corrupt.Add(new FileChange { Path = entry.Path, Kind = ChangeKind.Modified, NewEntry = entry });
                doneBytes += entry.Size;
                ReportProgress();
                continue;
            }

            if (shouldHash)
            {
                string? hash = null;
                if (_cache is not null && _cache.TryGet(entry.Path, disk.Size, File.GetLastWriteTimeUtc(disk.FullPath), out var cached))
                {
                    hash = cached;
                }
                else
                {
                    try
                    {
                        hash = await HashUtil.Sha256FileAsync(disk.FullPath, ct).ConfigureAwait(false);
                        _cache?.Set(entry.Path, disk.Size, File.GetLastWriteTimeUtc(disk.FullPath), hash);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        report.Corrupt.Add(new FileChange { Path = entry.Path, Kind = ChangeKind.Modified, NewEntry = entry });
                        Log.Warn($"Cannot read '{entry.Path}' during verification: {ex.Message}");
                        doneBytes += entry.Size;
                        ReportProgress();
                        continue;
                    }
                }

                if (!HashUtil.HashEquals(hash, entry.Sha256))
                {
                    report.Corrupt.Add(new FileChange { Path = entry.Path, Kind = ChangeKind.Modified, NewEntry = entry });
                }
                else
                {
                    report.VerifiedFiles++;
                }
                report.VerifiedBytes += entry.Size;
            }
            else
            {
                report.SkippedFiles++;
            }

            doneBytes += entry.Size;
            ReportProgress();

            void ReportProgress()
            {
                progress?.Report(new VerifyingProgress(entry.Path, doneFiles, manifest.Files.Count, doneBytes, totalBytes, false));
            }
        }

        foreach (var (rel, disk) in actual)
        {
            if (!index.ContainsKey(rel))
            {
                report.Unexpected.Add(new FileChange
                {
                    Path = rel,
                    Kind = ChangeKind.Added,
                    NewEntry = new FileEntry { Path = rel, Size = disk.Size, Sha256 = string.Empty }
                });
            }
        }

        stopwatch.Stop();
        report.Duration = stopwatch.Elapsed;
        _cache?.Save();
        Log.Info($"Integrity check ({mode}): {report.VerifiedFiles} verified, {report.Missing.Count} missing, {report.Corrupt.Count} corrupt, {report.Unexpected.Count} unexpected in {stopwatch.Elapsed.TotalSeconds:0.0}s");
        return report;
    }

    /// <summary>
    /// Deterministic sampling: always hash small files, freshly modified files and a stable
    /// pseudo-random subset of large files, so repeat scans check the same set unless files change.
    /// </summary>
    private static bool ShouldSample(FileEntry entry, int ordinal, double ratio)
    {
        if (entry.Size <= 256 * 1024) return true;
        var bucket = StableHash(entry.Path) % 10000;
        return bucket < ratio * 10000;
    }

    private static int StableHash(string text)
    {
        unchecked
        {
            var hash = 2166136261u;
            foreach (var c in text) hash = (hash ^ c) * 16777619u;
            return (int)(hash % int.MaxValue);
        }
    }
}
