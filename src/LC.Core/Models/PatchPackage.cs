using System.Text.Json.Serialization;

namespace LC.Core.Models;

/// <summary>
/// Describes the contents of a patch pack archive. The pack itself is a ZIP containing
/// the changed files plus <c>patch.json</c> (this document) and is verified before use.
/// </summary>
public sealed class PatchPackage
{
    public const string CurrentFormat = "lc-patch/1";
    public const string FileName = "patch.json";

    [JsonPropertyName("format")]
    public string Format { get; set; } = CurrentFormat;

    [JsonPropertyName("fromVersion")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FromVersion { get; set; }

    [JsonPropertyName("toVersion")]
    public string ToVersion { get; set; } = string.Empty;

    [JsonPropertyName("createdUtc")]
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonPropertyName("totalBytes")]
    public long TotalBytes { get; set; }

    /// <summary>Files to write/overwrite (relative path inside the pack == game relative path).</summary>
    [JsonPropertyName("writeFiles")]
    public List<FileEntry> WriteFiles { get; set; } = new();

    /// <summary>Relative paths to delete from the game directory.</summary>
    [JsonPropertyName("deleteFiles")]
    public List<string> DeleteFiles { get; set; } = new();

    /// <summary>Optional per-file SHA-256 for binary deltas: relative path -> delta entry.</summary>
    [JsonPropertyName("deltas")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DeltaEntry>? Deltas { get; set; }
}

public sealed class DeltaEntry
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    [JsonPropertyName("baseSha256")]
    public string BaseSha256 { get; set; } = string.Empty;

    [JsonPropertyName("targetSha256")]
    public string TargetSha256 { get; set; } = string.Empty;

    /// <summary>Name of the delta file stored inside the pack (".lcdelta").</summary>
    [JsonPropertyName("deltaFile")]
    public string DeltaFile { get; set; } = string.Empty;
}
