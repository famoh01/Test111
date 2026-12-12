using System.Text.Json.Serialization;
using LC.Core.Util;

namespace LC.Core.Models;

/// <summary>
/// The canonical description of a game directory at a point in time.
/// Produced by LC Patch Builder, consumed by LC Launcher for integrity repair.
/// </summary>
public sealed class Manifest
{
    public const string CurrentFormat = "lc-manifest/1";

    [JsonPropertyName("format")]
    public string Format { get; set; } = CurrentFormat;

    [JsonPropertyName("gameVersion")]
    public string GameVersion { get; set; } = "0.0.0";

    [JsonPropertyName("createdUtc")]
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("totalSize")]
    public long TotalSize { get; set; }

    [JsonPropertyName("fileCount")]
    public int FileCount { get; set; }

    [JsonPropertyName("rootHash")]
    public string RootHash { get; set; } = string.Empty;

    /// <summary>Manifests are sorted by path so the serialized form is deterministic.</summary>
    [JsonPropertyName("files")]
    public List<FileEntry> Files { get; set; } = new();

    /// <summary>Directories that must exist even when empty.</summary>
    [JsonPropertyName("directories")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Directories { get; set; }

    public Dictionary<string, FileEntry> IndexByPath()
    {
        var dict = new Dictionary<string, FileEntry>(Files.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var f in Files) dict[f.Path] = f;
        return dict;
    }

    public void Recalculate()
    {
        Files.Sort((a, b) => string.CompareOrdinal(PathUtil.SortKey(a.Path), PathUtil.SortKey(b.Path)));
        FileCount = Files.Count;
        TotalSize = Files.Sum(f => f.Size);
        RootHash = ComputeRootHash();
    }

    /// <summary>
    /// The manifest root hash binds every path, size and content hash into one value.
    /// Servers can advertise just this hash in a status endpoint for cheap change detection.
    /// </summary>
    public string ComputeRootHash()
    {
        var sb = new System.Text.StringBuilder(Files.Count * 100);
        foreach (var f in Files.OrderBy(f => PathUtil.SortKey(f.Path), StringComparer.Ordinal))
        {
            sb.Append(PathUtil.SortKey(f.Path)).Append('|').Append(f.Size).Append('|').Append(f.Sha256.ToLowerInvariant()).Append('\n');
        }
        return HashUtil.Sha256Hex(sb.ToString());
    }

    public Manifest CloneShallow() => new()
    {
        Format = Format,
        GameVersion = GameVersion,
        CreatedUtc = CreatedUtc,
        TotalSize = TotalSize,
        FileCount = FileCount,
        RootHash = RootHash,
        Files = Files.Select(f => f.Clone()).ToList(),
        Directories = Directories is null ? null : new List<string>(Directories)
    };
}

/// <summary>Compares two manifests and yields added/modified/deleted files.</summary>
public static class ManifestComparer
{
    public static ManifestDiff Compare(Manifest? oldManifest, Manifest newManifest)
    {
        var oldIndex = oldManifest?.IndexByPath() ?? new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
        var changes = new List<FileChange>();

        foreach (var newEntry in newManifest.Files)
        {
            if (!oldIndex.TryGetValue(newEntry.Path, out var oldEntry))
            {
                changes.Add(new FileChange { Path = newEntry.Path, Kind = ChangeKind.Added, NewEntry = newEntry });
            }
            else if (oldEntry.Size != newEntry.Size || !HashUtil.HashEquals(oldEntry.Sha256, newEntry.Sha256))
            {
                changes.Add(new FileChange { Path = newEntry.Path, Kind = ChangeKind.Modified, OldEntry = oldEntry, NewEntry = newEntry });
            }
        }

        var newPaths = new HashSet<string>(newManifest.Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        foreach (var oldEntry in oldIndex.Values)
        {
            if (!newPaths.Contains(oldEntry.Path))
            {
                changes.Add(new FileChange { Path = oldEntry.Path, Kind = ChangeKind.Deleted, OldEntry = oldEntry });
            }
        }

        changes.Sort((a, b) => string.CompareOrdinal(PathUtil.SortKey(a.Path), PathUtil.SortKey(b.Path)));
        return new ManifestDiff { Changes = changes };
    }
}
