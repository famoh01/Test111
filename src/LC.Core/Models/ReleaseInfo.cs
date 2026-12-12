using System.Text.Json.Serialization;

namespace LC.Core.Models;

/// <summary>
/// A published game release. <c>release.json</c> is the document the launcher polls;
/// it is intentionally small so version checks are fast and cacheable.
/// </summary>
public sealed class ReleaseInfo
{
    public const string CurrentFormat = "lc-release/1";
    public const string FileName = "release.json";

    [JsonPropertyName("format")]
    public string Format { get; set; } = CurrentFormat;

    /// <summary>Monotonically increasing integer. Authoritative for update ordering.</summary>
    [JsonPropertyName("sequence")]
    public int Sequence { get; set; }

    [JsonPropertyName("version")]
    public string Version { get; set; } = "0.0.0";

    [JsonPropertyName("title")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; set; }

    [JsonPropertyName("publishedUtc")]
    public DateTimeOffset PublishedUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Release notes, displayed in the launcher news panel.</summary>
    [JsonPropertyName("notes")]
    public string Notes { get; set; } = string.Empty;

    [JsonPropertyName("mandatory")]
    public bool Mandatory { get; set; } = true;

    [JsonPropertyName("fileCount")]
    public int FileCount { get; set; }

    [JsonPropertyName("totalBytes")]
    public long TotalBytes { get; set; }

    /// <summary>SHA-256 of the full manifest document for this release.</summary>
    [JsonPropertyName("manifestHash")]
    public string ManifestHash { get; set; } = string.Empty;

    [JsonPropertyName("manifestFile")]
    public string ManifestFile { get; set; } = "manifest.json";

    /// <summary>Root hash the client should end up with after applying this release.</summary>
    [JsonPropertyName("rootHash")]
    public string RootHash { get; set; } = string.Empty;

    [JsonPropertyName("packFile")]
    public string PackFile { get; set; } = string.Empty;

    [JsonPropertyName("packSize")]
    public long PackSize { get; set; }

    /// <summary>SHA-256 of the pack archive(s), in <see cref="PackFiles"/> order.</summary>
    [JsonPropertyName("packSha256")]
    public string PackSha256 { get; set; } = string.Empty;

    /// <summary>Split pack volumes for very large releases (in download order).</summary>
    [JsonPropertyName("packFiles")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PackVolume>? PackFiles { get; set; }

    /// <summary>Minimum launcher version required to install this release.</summary>
    [JsonPropertyName("minLauncherVersion")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MinLauncherVersion { get; set; }

    [JsonPropertyName("gameExecutable")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GameExecutable { get; set; }

    /// <summary>Base URL override for this release's files (absolute or relative to the launcher base URL).</summary>
    [JsonPropertyName("baseUrl")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BaseUrl { get; set; }

    /// <summary>Number of pack volumes emitted for this release.</summary>
    [JsonIgnore]
    public IReadOnlyList<PackVolume> Volumes =>
        PackFiles is { Count: > 0 } ? PackFiles : new List<PackVolume> { new() { Name = PackFile, Size = PackSize, Sha256 = PackSha256 } };

    public long TotalPackBytes => Volumes.Sum(v => v.Size);
}

public sealed class PackVolume
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;
}

/// <summary>Current state published by the game server / patch host.</summary>
public sealed class ServerStatus
{
    [JsonPropertyName("online")]
    public bool Online { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = "Last Chaos";

    [JsonPropertyName("players")]
    public int Players { get; set; }

    [JsonPropertyName("maxPlayers")]
    public int MaxPlayers { get; set; }

    [JsonPropertyName("maintenance")]
    public bool Maintenance { get; set; }

    [JsonPropertyName("maintenanceMessage")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MaintenanceMessage { get; set; }

    [JsonPropertyName("checkedUtc")]
    public DateTimeOffset CheckedUtc { get; set; } = DateTimeOffset.UtcNow;
}
