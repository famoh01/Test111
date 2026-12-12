using System.IO.Compression;
using System.Text.Json;
using LC.Core.Delta;
using LC.Core.Logging;
using LC.Core.Models;
using LC.Core.Util;

namespace LC.Core.Patching;

public sealed class PackOptions
{
    /// <summary>Target size of each pack volume. Bigger volumes mean fewer HTTP requests.</summary>
    public long VolumeSizeBytes { get; init; } = 800L * 1024 * 1024;

    /// <summary>0 = store (fastest, best for already-compressed game archives); 1-9 = deflate level.</summary>
    public int CompressionLevel { get; init; } = 0;

    /// <summary>Emit binary LCD1 deltas for modified files up to this size (0 disables deltas).</summary>
    public long MaxDeltaSourceBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>Delete pack entries whose delta would not save at least this fraction of the original.</summary>
    public double MinDeltaSaving { get; init; } = 0.25;

    public string? PreviousGameDirectory { get; init; }

    public string? FromVersion { get; init; }

    public string ToVersion { get; init; } = "0.0.0";
}

public sealed record PackVolumeResult(string FilePath, long Size, string Sha256, int FileCount);

public sealed record PackBuildResult(
    IReadOnlyList<PackVolumeResult> Volumes,
    PatchPackage Package,
    long ChangedBytes,
    long PackedBytes,
    int DeltaCount,
    TimeSpan Duration);

/// <summary>
/// Builds one or more ZIP pack volumes from a manifest diff.
///
/// Inside each volume the *original relative paths* are used so the client can stream-extract
/// entries straight into the game directory; a "patch.json" manifest is stored at the root of
/// the first volume and each volume also gets a per-volume "volume.json" describing its slice.
/// Volumes are ZIP archives so users can inspect them with 7-Zip, and .NET's ZipArchive can
/// read them without extra dependencies.
/// </summary>
public sealed class PatchPackager
{
    private readonly string _sourceRoot;

    public PatchPackager(string sourceRoot) => _sourceRoot = Path.GetFullPath(sourceRoot);

    public async Task<PackBuildResult> BuildAsync(
        ManifestDiff diff,
        Manifest targetManifest,
        string outputDirectory,
        PackOptions options,
        IProgress<PackProgress>? progress,
        CancellationToken ct)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        PathUtil.EnsureDirectory(outputDirectory);

        var writeChanges = diff.Changes.Where(c => c.Kind is ChangeKind.Added or ChangeKind.Modified).ToList();
        var deleteList = diff.Deleted.Select(c => c.Path).ToList();
        var changedBytes = writeChanges.Sum(c => c.NewEntry?.Size ?? 0);

        var package = new PatchPackage
        {
            FromVersion = options.FromVersion,
            ToVersion = options.ToVersion,
            TotalBytes = changedBytes,
            DeleteFiles = deleteList
        };
        foreach (var c in writeChanges) package.WriteFiles.Add(c.NewEntry!);

        // ── Optional per-file binary deltas (huge wins on multi-GB archives) ─────────────
        var deltaStaging = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var deltaEntries = new List<DeltaEntry>();
        if (options.MaxDeltaSourceBytes > 0 && options.PreviousGameDirectory is not null)
        {
            var modified = diff.Modified.Where(c => c.NewEntry is not null && c.OldEntry is not null &&
                                                     c.NewEntry.Size <= options.MaxDeltaSourceBytes).ToList();
            foreach (var change in modified)
            {
                ct.ThrowIfCancellationRequested();
                var oldPath = PathUtil.ResolveInside(options.PreviousGameDirectory, change.Path);
                var newPath = PathUtil.ResolveInside(_sourceRoot, change.Path);
                if (!File.Exists(oldPath) || !File.Exists(newPath)) continue;

                progress?.Report(new PackProgress(PackStage.Delta, change.Path, 0, 0, 0, 0));
                try
                {
                    var delta = BinaryDelta.Create(oldPath, newPath, BinaryDelta.DefaultBlockSize, ct);
                    var saving = change.NewEntry.Size > 0 ? 1 - delta.DeltaLength / (double)change.NewEntry.Size : 0;
                    if (saving < options.MinDeltaSaving) continue;

                    var deltaName = SafeDeltaFileName(change.Path);
                    var deltaPath = Path.Combine(outputDirectory, ".deltas", deltaName);
                    PathUtil.EnsureParentDirectory(deltaPath);
                    await File.WriteAllBytesAsync(deltaPath, delta.Data, ct).ConfigureAwait(false);
                    deltaStaging[change.Path] = deltaPath;
                    deltaEntries.Add(new DeltaEntry
                    {
                        Path = change.Path,
                        BaseSha256 = change.OldEntry!.Sha256,
                        TargetSha256 = change.NewEntry.Sha256,
                        DeltaFile = deltaName
                    });
                    Log.Info($"Delta for {change.Path}: {PathUtil.FormatBytes(change.NewEntry.Size)} -> {PathUtil.FormatBytes(delta.DeltaLength)} ({saving:P0} saved)");
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException)
                {
                    Log.Warn($"Delta generation failed for {change.Path}: {ex.Message}");
                }
            }
        }
        if (deltaEntries.Count > 0) package.Deltas = deltaEntries;

        // ── Split the file set into volumes by uncompressed size ───────────────────────
        var volumes = new List<List<FileChange>>();
        var current = new List<FileChange>();
        long currentBytes = 0;
        foreach (var change in writeChanges.OrderBy(c => PathUtil.SortKey(c.Path), StringComparer.Ordinal))
        {
            var size = change.NewEntry?.Size ?? 0;
            if (current.Count > 0 && currentBytes + size > options.VolumeSizeBytes)
            {
                volumes.Add(current);
                current = new List<FileChange>();
                currentBytes = 0;
            }
            current.Add(change);
            currentBytes += size;
        }
        if (current.Count > 0) volumes.Add(current);
        if (volumes.Count == 0 && deleteList.Count > 0) volumes.Add(new List<FileChange>()); // deletion-only release

        var results = new List<PackVolumeResult>();
        var packageJson = JsonSerializer.Serialize(package, JsonSerializerOptionsFactory.Indented);
        long packedTotal = 0;
        foreach (var (volumeChanges, index) in volumes.Select((v, i) => (v, i)))
        {
            ct.ThrowIfCancellationRequested();
            var name = volumes.Count == 1 ? $"{Safe(options.ToVersion)}.zip" : $"{Safe(options.ToVersion)}_part{index + 1:00}of{volumes.Count:00}.zip";
            var volumePath = Path.Combine(outputDirectory, name);
            Log.Info($"Writing pack volume {name} ({volumeChanges.Count} files)");

            long volumeBytesDone = 0;
            var volumeChangedBytes = volumeChanges.Sum(c => c.NewEntry?.Size ?? 0);
            using (var zipStream = new FileStream(volumePath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous))
            using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                if (index == 0)
                {
                    var meta = zip.CreateEntry(PatchPackage.FileName, CompressionLevel.Optimal);
                    await using var metaStream = meta.Open();
                    await using var writer = new StreamWriter(metaStream);
                    await writer.WriteAsync(packageJson.AsMemory(), ct).ConfigureAwait(false);
                }

                foreach (var change in volumeChanges)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = change.NewEntry!;
                    var sourcePath = PathUtil.ResolveInside(_sourceRoot, change.Path);
                    var level = options.CompressionLevel <= 0
                        ? CompressionLevel.NoCompression
                        : (CompressionLevel)Math.Clamp(options.CompressionLevel, 1, 9);
                    var zipEntry = zip.CreateEntry(entry.Path.Replace('\\', '/'), level);

                    await using (var entryStream = zipEntry.Open())
                    await using (var fileStream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    {
                        await fileStream.CopyToAsync(entryStream, 1 << 20, ct).ConfigureAwait(false);
                    }

                    if (deltaStaging.TryGetValue(change.Path, out var deltaPath))
                    {
                        var deltaEntry = zip.CreateEntry($".deltas/{Path.GetFileName(deltaPath)}", CompressionLevel.NoCompression);
                        await using var deltaDest = deltaEntry.Open();
                        await using var deltaSrc = new FileStream(deltaPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous);
                        await deltaSrc.CopyToAsync(deltaDest, 1 << 20, ct).ConfigureAwait(false);
                    }

                    volumeBytesDone += entry.Size;
                    progress?.Report(new PackProgress(PackStage.Packing, entry.Path, index + 1, volumes.Count, volumeBytesDone, volumeChangedBytes));
                }
            }

            var size = new FileInfo(volumePath).Length;
            packedTotal += size;
            results.Add(new PackVolumeResult(volumePath, size, HashUtil.Sha256File(volumePath), volumeChanges.Count));
            progress?.Report(new PackProgress(PackStage.VolumeHashed, name, index + 1, volumes.Count, volumeChangedBytes, volumeChangedBytes));
        }

        stopwatch.Stop();
        Log.Info($"Pack complete: {results.Count} volume(s), {PathUtil.FormatBytes(packedTotal)} packed from {PathUtil.FormatBytes(changedBytes)} changed, {deltaEntries.Count} deltas, {stopwatch.Elapsed.TotalSeconds:0.0}s");
        return new PackBuildResult(results, package, changedBytes, packedTotal, deltaEntries.Count, stopwatch.Elapsed);
    }

    private static string Safe(string version) => VersionUtil.SanitizeForFileName(version);
    private static string SafeDeltaFileName(string path) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path)))[..32] + ".lcdelta";
}

public enum PackStage
{
    Delta,
    Packing,
    VolumeHashed
}

public sealed record PackProgress(PackStage Stage, string CurrentItem, int VolumeIndex, int VolumeCount, long BytesDone, long BytesTotal)
{
    public double Percent => BytesTotal > 0 ? Math.Clamp(BytesDone * 100.0 / BytesTotal, 0, 100) : (Stage == PackStage.VolumeHashed ? 100 : 0);
}
