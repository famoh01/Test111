using System.Diagnostics;
using System.Text;
using System.Text.Json;
using LC.Core.Logging;
using LC.Core.Models;
using LC.Core.Patching;
using LC.Core.Util;

namespace LC.Core.Build;

public enum BuildStage
{
    Scanning,
    Diffing,
    Packaging,
    Metadata,
    Completed,
    Failed,
    Cancelled
}

public sealed record BuildProgress(BuildStage Stage, string Message, double Percent, string? Detail = null, long BytesDone = 0, long BytesTotal = 0);

/// <summary>Header/footer template written into patch host root, ready for static hosting.</summary>
public sealed record ReleaseManifestInfo(string ReleasePath, string ManifestPath, IReadOnlyList<string> VolumePaths, string ReleaseRoot, string Version, int Sequence);

public sealed record BuildResult(
    bool Success,
    string Version,
    int Sequence,
    ManifestDiff Diff,
    IReadOnlyList<PackVolumeResult> Volumes,
    ReleaseManifestInfo? Output,
    TimeSpan Duration,
    string? Error = null);

/// <summary>
/// The patch-building pipeline used by the GM application:
///   scan → compare with previous release → package changes → write release.json → stage upload layout.
/// It is deliberately independent of the GUI so it can be unit/integration tested and automated.
/// </summary>
public sealed class BuildEngine
{
    private readonly BuilderProject _project;
    private readonly HashCache _hashCache;

    public BuildEngine(BuilderProject project, HashCache? hashCache = null)
    {
        _project = project;
        _hashCache = hashCache ?? new HashCache(Path.Combine(project.ResolveStateDir(), "hash-cache.json"));
    }

    /// <summary>Scans the game directory and returns the manifest without publishing anything.</summary>
    public async Task<Manifest> ScanAsync(string version, IProgress<BuildProgress>? progress, CancellationToken ct)
    {
        _project.Validate();
        var scanner = new FileScanner();
        var manifest = await scanner.ScanAsync(
            _project.GameDirectory,
            _project.ToScanOptions(version, _hashCache),
            new Progress<ScanProgress>(p => progress?.Report(new BuildProgress(
                BuildStage.Scanning,
                $"Hashing {p.FilesHashed:N0} / {p.FilesTotal:N0} files",
                p.Percent,
                p.CurrentFile,
                p.BytesHashed,
                p.BytesTotal))),
            ct).ConfigureAwait(false);

        Directory.CreateDirectory(_project.ResolveStateDir());
        File.WriteAllText(_project.WorkingManifestPath, JsonSerializer.Serialize(manifest, JsonSerializerOptionsFactory.Compact));
        _hashCache.Save();
        return manifest;
    }

    /// <summary>Loads the manifest of the last published release, if any.</summary>
    public Manifest? LoadPreviousManifest()
    {
        try
        {
            if (!File.Exists(_project.PreviousManifestPath)) return null;
            var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(_project.PreviousManifestPath), JsonSerializerOptionsFactory.Compact);
            manifest?.Recalculate();
            return manifest;
        }
        catch (Exception ex)
        {
            Log.Warn($"Previous manifest unreadable: {ex.Message}");
            return null;
        }
    }

    public int NextSequence()
    {
        var last = Math.Max(_project.LastSequence, LoadPreviousManifest() is { } m ? TrySequenceFromVersion(m.GameVersion) : 0);
        return last + 1;
    }

    private static int TrySequenceFromVersion(string version)
    {
        var parts = version.Split('.');
        return parts.Length == 4 && int.TryParse(parts[3], out var seq) ? seq : 0;
    }

    /// <summary>
    /// Builds a release: scans, diffs against the previous release, packs the changed files,
    /// emits release.json + manifest.json, and lays out an upload-ready folder tree.
    /// </summary>
    public async Task<BuildResult> BuildAsync(
        string version,
        bool allowEmptyRelease,
        IProgress<BuildProgress>? progress,
        CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        ManifestDiff diff = ManifestDiff.Empty;
        var volumes = new List<PackVolumeResult>();
        try
        {
            _project.Validate();
            var sequence = NextSequence();
            progress?.Report(new BuildProgress(BuildStage.Scanning, "Scanning game directory…", 0));

            var manifest = await ScanAsync(version, progress, ct).ConfigureAwait(false);
            var previous = LoadPreviousManifest();
            progress?.Report(new BuildProgress(BuildStage.Diffing, "Comparing with the previous release…", 40));

            diff = ManifestComparer.Compare(previous, manifest);
            Log.Info($"Release {version}: {diff.AddedCount} added, {diff.ModifiedCount} modified, {diff.DeletedCount} deleted " +
                     $"({PathUtil.FormatBytes(diff.BytesToDownload)} to download, base {(previous is null ? "none (full install)" : previous.GameVersion)}).");

            if (diff.IsEmpty && previous is not null && !allowEmptyRelease)
            {
                clock.Stop();
                return new BuildResult(true, version, sequence, diff, volumes, null, clock.Elapsed, null);
            }

            var outputDir = Path.Combine(_project.ResolveOutputDir(), version);
            PathUtil.EnsureDirectory(outputDir);

            progress?.Report(new BuildProgress(BuildStage.Packaging, "Building patch volumes…", 45));
            var packager = new PatchPackager(_project.GameDirectory);
            var packOptions = new PackOptions
            {
                VolumeSizeBytes = (long)_project.VolumeSizeMb * 1024 * 1024,
                CompressionLevel = _project.CompressionLevel,
                MaxDeltaSourceBytes = _project.DeltaEnabled ? (long)_project.DeltaMaxSourceMb * 1024 * 1024 : 0,
                // Deltas require the previous build tree; the builder keeps a pristine mirror of the
                // previously released files in builder-state/previous-tree when possible.
                PreviousGameDirectory = ResolveDeltaBaseDirectory(),
                FromVersion = previous?.GameVersion,
                ToVersion = version
            };

            var packProgress = new Progress<PackProgress>(p => progress?.Report(new BuildProgress(
                BuildStage.Packaging,
                p.Stage switch
                {
                    PackStage.Delta => $"Delta {Path.GetFileName(p.CurrentItem)}",
                    PackStage.Packing => $"Packing volume {p.VolumeIndex}/{p.VolumeCount} — {p.CurrentItem}",
                    _ => $"Hashing volume {p.CurrentItem}"
                },
                45 + p.Percent * 0.4,
                p.CurrentItem,
                p.BytesDone,
                p.BytesTotal)));

            var deltaBase = ResolveDeltaBaseDirectory();
            packOptions = new PackOptions
            {
                VolumeSizeBytes = packOptions.VolumeSizeBytes,
                CompressionLevel = packOptions.CompressionLevel,
                MaxDeltaSourceBytes = packOptions.MaxDeltaSourceBytes,
                PreviousGameDirectory = Directory.Exists(deltaBase) ? deltaBase : null,
                FromVersion = packOptions.FromVersion,
                ToVersion = packOptions.ToVersion
            };

            var packResult = await packager.BuildAsync(diff, manifest, outputDir, packOptions, packProgress, ct).ConfigureAwait(false);
            volumes.AddRange(packResult.Volumes);

            progress?.Report(new BuildProgress(BuildStage.Metadata, "Writing release metadata…", 88));
            var output = WriteReleaseArtifacts(manifest, packResult, version, sequence, previous, _project, diff);

            // Persist the new baseline so the next release diffs against this one.
            PathUtil.EnsureDirectory(_project.ResolveStateDir());
            // Mirror the released files so the *next* build can emit deltas against exactly what
            // clients now have. Without this the delta base directory never exists and every release
            // silently ships full files (observed: "0 deltas" on a 3 MB pack with 200 changed bytes).
            var deltaMirror = MirrorReleasedTree(manifest, deltaBase, ct);
            Log.Info($"Delta base mirrored: {deltaMirror} file(s) → {deltaBase}");
            File.Copy(_project.WorkingManifestPath, _project.PreviousManifestPath, overwrite: true);
            var historyDir = Path.Combine(_project.HistoryDirectory, version);
            PathUtil.EnsureDirectory(historyDir);
            File.Copy(_project.WorkingManifestPath, Path.Combine(historyDir, "manifest.json"), overwrite: true);

            _project.LastVersion = version;
            _project.LastSequence = sequence;
            _project.ReleaseNotes = string.Empty;

            progress?.Report(new BuildProgress(BuildStage.Completed, $"Release {version} ready for upload.", 100));
            clock.Stop();
            Log.Info($"Release {version} built in {clock.Elapsed.TotalSeconds:0.0}s → {output.ReleaseRoot}");
            return new BuildResult(true, version, sequence, diff, volumes, output, clock.Elapsed);
        }
        catch (OperationCanceledException)
        {
            clock.Stop();
            return new BuildResult(false, version, 0, diff, volumes, null, clock.Elapsed, "Cancelled");
        }
        catch (Exception ex)
        {
            clock.Stop();
            Log.Error($"Release build failed: {version}", ex);
            return new BuildResult(false, version, 0, diff, volumes, null, clock.Elapsed, ex.Message);
        }
    }

    /// <summary>
    /// Directory used to generate binary deltas. The builder maintains <c>builder-state/previous-tree</c>
    /// as a copy of the previously released version, so deltas are produced against exactly what clients have.
    /// </summary>
    public string ResolveDeltaBaseDirectory() => Path.Combine(_project.ResolveStateDir(), "previous-tree");

    /// <summary>
    /// Copies the files listed in <paramref name="manifest"/> from the game folder into
    /// <paramref name="destination"/>, producing the pristine baseline the next build diffs against.
    /// The tree is rebuilt from scratch so a file deleted from the release also disappears here.
    /// </summary>
    private int MirrorReleasedTree(Manifest manifest, string destination, CancellationToken ct)
    {
        PathUtil.DeleteDirectorySafe(destination);
        PathUtil.EnsureDirectory(destination);
        var copied = 0;
        foreach (var entry in manifest.Files)
        {
            ct.ThrowIfCancellationRequested();
            var source = PathUtil.ResolveInside(_project.GameDirectory, entry.Path);
            if (!File.Exists(source)) continue; // cannot happen after a successful scan; be defensive
            var target = PathUtil.ResolveInside(destination, entry.Path);
            PathUtil.EnsureParentDirectory(target);
            File.Copy(source, target, overwrite: true);
            copied++;
        }
        return copied;
    }

    private ReleaseManifestInfo WriteReleaseArtifacts(
        Manifest manifest, PackBuildResult packResult, string version, int sequence, Manifest? previous, BuilderProject project, ManifestDiff diff)
    {
        var releaseRoot = Path.Combine(project.ResolveOutputDir(), version, "upload");
        PathUtil.EnsureDirectory(releaseRoot);

        var manifestJson = JsonSerializer.Serialize(manifest, JsonSerializerOptionsFactory.Compact);
        var manifestPath = Path.Combine(releaseRoot, "manifest.json");
        File.WriteAllText(manifestPath, manifestJson);

        var volumes = new List<PackVolume>();
        foreach (var volume in packResult.Volumes)
        {
            var dest = Path.Combine(releaseRoot, Path.GetFileName(volume.FilePath));
            File.Copy(volume.FilePath, dest, overwrite: true);
            volumes.Add(new PackVolume { Name = Path.GetFileName(volume.FilePath), Size = volume.Size, Sha256 = volume.Sha256 });
        }

        var release = new ReleaseInfo
        {
            Sequence = sequence,
            Version = version,
            Title = $"Last Chaos — {version}",
            PublishedUtc = DateTimeOffset.UtcNow,
            Notes = string.IsNullOrWhiteSpace(project.ReleaseNotes) ? DefaultNotes(diff, version) : project.ReleaseNotes,
            Mandatory = true,
            FileCount = manifest.FileCount,
            TotalBytes = manifest.TotalSize,
            ManifestHash = HashUtil.Sha256Hex(manifestJson),
            ManifestFile = "manifest.json",
            RootHash = manifest.RootHash,
            MinLauncherVersion = "1.0.0",
            GameExecutable = project.GameExecutable,
            PackFiles = volumes,
            PackFile = volumes.Count == 1 ? volumes[0].Name : volumes.FirstOrDefault()?.Name ?? string.Empty,
            PackSize = volumes.Count == 1 ? volumes[0].Size : 0,
            PackSha256 = volumes.Count == 1 ? volumes[0].Sha256 : string.Empty
        };

        var releasePath = Path.Combine(releaseRoot, ReleaseInfo.FileName);
        File.WriteAllText(releasePath, JsonSerializer.Serialize(release, JsonSerializerOptionsFactory.Indented));

        // Upload helper: an rsync-free copy script + README the GM can hand to hosting.
        File.WriteAllText(Path.Combine(releaseRoot, "UPLOAD.txt"), UploadInstructions(project, release));
        File.WriteAllText(Path.Combine(releaseRoot, "checksums.sha256"), ChecksumList(releaseRoot));

        _ = previous;
        return new ReleaseManifestInfo(
            releasePath,
            manifestPath,
            volumes.Select(v => Path.Combine(releaseRoot, v.Name)).ToList(),
            releaseRoot,
            version,
            sequence);
    }

    private static string DefaultNotes(ManifestDiff diff, string version)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Last Chaos client {version}");
        sb.AppendLine();
        sb.AppendLine($"{diff.AddedCount} new file(s), {diff.ModifiedCount} updated, {diff.DeletedCount} removed.");
        foreach (var change in diff.Changes.Take(25))
        {
            var marker = change.Kind switch
            {
                ChangeKind.Added => "+",
                ChangeKind.Modified => "~",
                _ => "-"
            };
            sb.AppendLine($"  {marker} {change.Path}");
        }
        if (diff.Changes.Count > 25) sb.AppendLine($"  … and {diff.Changes.Count - 25} more.");
        return sb.ToString().TrimEnd();
    }

    private static string UploadInstructions(BuilderProject project, ReleaseInfo release)
    {
        var sb = new StringBuilder();
        sb.AppendLine("LC PATCH BUILDER — UPLOAD PACKAGE");
        sb.AppendLine("================================");
        sb.AppendLine();
        sb.AppendLine($"Release : {release.Version}  (sequence {release.Sequence})");
        sb.AppendLine($"Created : {release.PublishedUtc:u}");
        sb.AppendLine($"Files   : {release.FileCount:N0}  ·  {PathUtil.FormatBytes(release.TotalBytes)} unpacked");
        sb.AppendLine($"Volumes : {release.Volumes.Count}  ·  {PathUtil.FormatBytes(release.TotalPackBytes)}");
        sb.AppendLine();
        sb.AppendLine("Upload every file in this folder to the launcher's update base URL:");
        sb.AppendLine("  " + project.UpdateBaseUrl);
        sb.AppendLine();
        sb.AppendLine("Required files:");
        foreach (var name in new[] { "release.json", "manifest.json" }.Concat(release.Volumes.Select(v => v.Name)))
        {
            sb.AppendLine("  " + name);
        }
        sb.AppendLine();
        sb.AppendLine("Hosting requirements:");
        sb.AppendLine("  * Serve static files with Accept-Ranges: bytes (resumable downloads).");
        sb.AppendLine("  * Send Cache-Control: no-cache for release.json and manifest.json.");
        sb.AppendLine("  * Enable HTTPS; the launcher refuses plain HTTP unless explicitly allowed.");
        sb.AppendLine("  * Set the correct Content-Type: application/json for .json files.");
        sb.AppendLine();
        sb.AppendLine("Sanity check (PowerShell):");
        sb.AppendLine("  Invoke-RestMethod " + project.UpdateBaseUrl + "release.json");
        return sb.ToString();
    }

    private static string ChecksumList(string root)
    {
        var sb = new StringBuilder();
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
                     .Where(f => !f.EndsWith("checksums.sha256", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            sb.AppendLine($"{HashUtil.Sha256File(file)}  {Path.GetFileName(file)}");
        }
        return sb.ToString();
    }
}
