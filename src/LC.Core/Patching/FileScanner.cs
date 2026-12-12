using System.Collections.Concurrent;
using LC.Core.Logging;
using LC.Core.Models;
using LC.Core.Util;

namespace LC.Core.Patching;

public sealed record ScanProgress(int FilesHashed, int FilesTotal, long BytesHashed, long BytesTotal, string CurrentFile)
{
    public double Percent => BytesTotal > 0 ? Math.Clamp(BytesHashed * 100.0 / BytesTotal, 0, 100) : (FilesTotal > 0 ? FilesHashed * 100.0 / FilesTotal : 100);
}

public sealed class ScanOptions
{
    /// <summary>Globs of relative paths that are excluded entirely (launcher files, caches, logs...).</summary>
    public GlobSet Excludes { get; init; } = GlobSet.Empty;

    /// <summary>When set, only files whose extension is listed are included.</summary>
    public HashSet<string>? IncludeExtensions { get; init; }

    public int Parallelism { get; init; } = Math.Clamp(Environment.ProcessorCount, 1, 8);

    /// <summary>Reports progress at most every N milliseconds.</summary>
    public int ProgressIntervalMs { get; init; } = 100;

    public HashCache? Cache { get; init; }

    /// <summary>Follow symlinks/junctions. Off by default to avoid escaping the game root.</summary>
    public bool FollowLinks { get; init; }

    public string Version { get; init; } = "0.0.0";

    public bool CaptureDirectories { get; init; } = true;
}

/// <summary>
/// Enumerates a game directory, hashes every file with SHA-256 and produces a sorted manifest.
/// Handles 20 GB+ installs: streaming hashing with 1 MB buffers, bounded parallelism and an
/// optional (size, mtime) hash cache so repeated scans are near-instant.
/// </summary>
public sealed class FileScanner
{
    private static readonly StringComparison PathComparison = StringComparison.OrdinalIgnoreCase;

    public async Task<Manifest> ScanAsync(string rootDirectory, ScanOptions options, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(rootDirectory))
            throw new DirectoryNotFoundException($"Game directory not found: {rootDirectory}");

        var root = Path.GetFullPath(rootDirectory);
        Log.Info($"Scanning '{root}' (parallelism={options.Parallelism}, cache={options.Cache?.Count ?? 0})");

        var enumerationOptions = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = options.FollowLinks ? 0 : FileAttributes.ReparsePoint,
            ReturnSpecialDirectories = false
        };

        var files = new List<(string FullPath, string Relative, long Size, DateTime LastWriteUtc)>();
        var directories = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            string[] subDirs;
            try
            {
                subDirs = Directory.GetDirectories(dir, "*", enumerationOptions);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Cannot enumerate '{dir}': {ex.Message}");
                continue;
            }

            foreach (var sub in subDirs)
            {
                var relDir = PathUtil.ToRelative(root, sub);
                if (relDir.Length == 0 || GlobSet.MatchesPathOrAncestor(options.Excludes, relDir + "/")) continue;
                directories.Add(relDir);
                pending.Push(sub);
            }

            string[] dirFiles;
            try
            {
                dirFiles = Directory.GetFiles(dir, "*", enumerationOptions);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Cannot enumerate '{dir}': {ex.Message}");
                continue;
            }

            foreach (var file in dirFiles)
            {
                var rel = PathUtil.ToRelative(root, file);
                if (rel.Length == 0) continue;
                if (GlobSet.MatchesPathOrAncestor(options.Excludes, rel)) continue;
                if (options.IncludeExtensions is { Count: > 0 } &&
                    !options.IncludeExtensions.Contains(Path.GetExtension(rel)))
                {
                    continue;
                }

                try
                {
                    var info = new FileInfo(file);
                    if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 && !options.FollowLinks) continue;
                    files.Add((file, rel, info.Length, info.LastWriteTimeUtc));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warn($"Cannot stat '{file}': {ex.Message}");
                }
            }
        }

        files.Sort((a, b) => string.CompareOrdinal(PathUtil.SortKey(a.Relative), PathUtil.SortKey(b.Relative)));
        directories.Sort(StringComparer.OrdinalIgnoreCase);

        long totalBytes = files.Sum(f => f.Size);
        long hashedBytes = 0;
        var hashedFiles = 0;
        var entries = new ConcurrentBag<FileEntry>();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        long lastReport = 0;

        var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = options.Parallelism, CancellationToken = ct };
        try
        {
            await Parallel.ForEachAsync(files, parallelOptions, async (item, token) =>
            {
                string hash;
                if (options.Cache is not null && options.Cache.TryGet(item.Relative, item.Size, item.LastWriteUtc, out var cached))
                {
                    hash = cached;
                }
                else
                {
                    hash = await HashUtil.Sha256FileAsync(item.FullPath, token).ConfigureAwait(false);
                    options.Cache?.Set(item.Relative, item.Size, item.LastWriteUtc, hash);
                }

                entries.Add(new FileEntry
                {
                    Path = item.Relative,
                    Size = item.Size,
                    Sha256 = hash,
                    ModifiedUtc = new DateTimeOffset(item.LastWriteUtc, TimeSpan.Zero)
                });

                var doneFiles = Interlocked.Increment(ref hashedFiles);
                var doneBytes = Interlocked.Add(ref hashedBytes, item.Size);
                var now = stopwatch.ElapsedMilliseconds;
                if (progress is not null && now - Interlocked.Read(ref lastReport) >= options.ProgressIntervalMs)
                {
                    Interlocked.Exchange(ref lastReport, now);
                    progress.Report(new ScanProgress(doneFiles, files.Count, doneBytes, totalBytes, item.Relative));
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            options.Cache?.Save();
        }

        var manifest = new Manifest
        {
            GameVersion = options.Version,
            Files = entries.ToList(),
            Directories = options.CaptureDirectories ? directories : null
        };
        manifest.Recalculate();

        Log.Info($"Scan complete: {manifest.FileCount} files, {PathUtil.FormatBytes(manifest.TotalSize)}, root={manifest.RootHash[..12]}… in {stopwatch.Elapsed.TotalSeconds:0.0}s");
        progress?.Report(new ScanProgress(files.Count, files.Count, totalBytes, totalBytes, string.Empty));
        return manifest;
    }
}

/// <summary>Builds a manifest from an in-memory list of files (used by the builder's staging flow).</summary>
public static class ManifestBuilder
{
    public static Manifest FromEntries(IEnumerable<FileEntry> entries, string version = "0.0.0")
    {
        var manifest = new Manifest { GameVersion = version, Files = entries.Select(e => e.Clone()).ToList() };
        manifest.Recalculate();
        return manifest;
    }
}
