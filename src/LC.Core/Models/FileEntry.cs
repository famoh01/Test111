using System.Text.Json.Serialization;

namespace LC.Core.Models;

/// <summary>
/// One file recorded in a manifest. Paths are always relative to the game root and use
/// forward slashes, so manifests produced on one machine are valid on any client.
/// </summary>
public sealed class FileEntry
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonPropertyName("mtime")]
    public DateTimeOffset ModifiedUtc { get; set; }

    /// <summary>Optional: if set, the client may patch with a binary delta instead of a full copy.</summary>
    [JsonPropertyName("patch")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PatchFileName { get; set; }

    [JsonIgnore]
    public string Directory => Path.Contains('/') ? Path[..Path.LastIndexOf('/')] : string.Empty;

    public FileEntry Clone() => (FileEntry)MemberwiseClone();

    public override string ToString() => $"{Path} ({Size} bytes, {Sha256[..Math.Min(8, Sha256.Length)]})";
}

/// <summary>Change kind for a file when comparing two manifests.</summary>
public enum ChangeKind
{
    Unchanged = 0,
    Added = 1,
    Modified = 2,
    Deleted = 3
}

public sealed class FileChange
{
    public required string Path { get; init; }
    public ChangeKind Kind { get; init; }
    public FileEntry? OldEntry { get; init; }
    public FileEntry? NewEntry { get; init; }

    public long SizeDelta => (NewEntry?.Size ?? 0) - (OldEntry?.Size ?? 0);

    public override string ToString() => $"{Kind}: {Path}";
}

public sealed class ManifestDiff
{
    public required IReadOnlyList<FileChange> Changes { get; init; }

    public IEnumerable<FileChange> Added => Changes.Where(c => c.Kind == ChangeKind.Added);
    public IEnumerable<FileChange> Modified => Changes.Where(c => c.Kind == ChangeKind.Modified);
    public IEnumerable<FileChange> Deleted => Changes.Where(c => c.Kind == ChangeKind.Deleted);

    public int AddedCount => Changes.Count(c => c.Kind == ChangeKind.Added);
    public int ModifiedCount => Changes.Count(c => c.Kind == ChangeKind.Modified);
    public int DeletedCount => Changes.Count(c => c.Kind == ChangeKind.Deleted);
    public int TotalCount => AddedCount + ModifiedCount + DeletedCount;

    public long BytesToDownload => Changes
        .Where(c => c.Kind is ChangeKind.Added or ChangeKind.Modified)
        .Sum(c => c.NewEntry?.Size ?? 0);

    public long BytesToDelete => Changes
        .Where(c => c.Kind == ChangeKind.Deleted)
        .Sum(c => c.OldEntry?.Size ?? 0);

    public bool IsEmpty => TotalCount == 0;

    public static ManifestDiff Empty { get; } = new() { Changes = Array.Empty<FileChange>() };
}
