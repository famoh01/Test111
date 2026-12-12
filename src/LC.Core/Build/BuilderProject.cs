using System.Text.Json;
using System.Text.Json.Serialization;
using LC.Core.Models;
using LC.Core.Patching;
using LC.Core.Util;

namespace LC.Core.Build;

/// <summary>
/// Persisted settings for a game directory managed by LC Patch Builder. Stored as
/// <c>lc-builder.project.json</c> next to the builder (or inside the game folder on request).
/// </summary>
public sealed class BuilderProject
{
    public const string FileName = "lc-builder.project.json";

    [JsonPropertyName("format")]
    public string Format { get; set; } = "lc-builder-project/1";

    [JsonPropertyName("gameDirectory")]
    public string GameDirectory { get; set; } = string.Empty;

    [JsonPropertyName("outputDirectory")]
    public string OutputDirectory { get; set; } = string.Empty;

    [JsonPropertyName("stateDirectory")]
    public string StateDirectory { get; set; } = "builder-state";

    [JsonPropertyName("lastVersion")]
    public string LastVersion { get; set; } = "0.0.0";

    [JsonPropertyName("lastSequence")]
    public int LastSequence { get; set; }

    [JsonPropertyName("releaseNotes")]
    public string ReleaseNotes { get; set; } = string.Empty;

    [JsonPropertyName("exclusionPatterns")]
    public List<string> ExclusionPatterns { get; set; } = new()
    {
        "*.log", "*.tmp", "*.db", "*.db-wal", "*.db-shm",
        "launcher.config.json", "LcLauncher.exe", "LcLauncher.dll", "LcLauncher.runtimeconfig.json", "LcLauncher.deps.json",
        "LcPatchBuilder.exe", "LcPatchBuilder.dll", BuilderProject.FileName,
        "logs/**", "Screenshots/**", ".lc-staging/**", ".lc-backup/**", "builder-state/**", "publish/**"
    };

    [JsonPropertyName("updateBaseUrl")]
    public string UpdateBaseUrl { get; set; } = "https://patches.example.com/lastchaos/";

    [JsonPropertyName("gameExecutable")]
    public string GameExecutable { get; set; } = "start.bin";

    [JsonPropertyName("clientExecutable")]
    public string ClientExecutable { get; set; } = "LastChaos.exe";

    [JsonPropertyName("volumeSizeMb")]
    public int VolumeSizeMb { get; set; } = 800;

    [JsonPropertyName("compressionLevel")]
    public int CompressionLevel { get; set; }

    [JsonPropertyName("deltaEnabled")]
    public bool DeltaEnabled { get; set; } = true;

    [JsonPropertyName("deltaMaxSourceMb")]
    public int DeltaMaxSourceMb { get; set; } = 64;

    [JsonPropertyName("parallelHashing")]
    public int ParallelHashing { get; set; } = Math.Clamp(Environment.ProcessorCount, 1, 8);

    /// <summary>Where the previous release manifest lives (auto-filled from StateDirectory).</summary>
    [JsonIgnore]
    public string PreviousManifestPath => Path.Combine(ResolveStateDir(), "current-manifest.json");

    /// <summary>Where the builder remembers the last scanned manifest (so releases diff correctly).</summary>
    [JsonIgnore]
    public string WorkingManifestPath => Path.Combine(ResolveStateDir(), "working-manifest.json");

    [JsonIgnore]
    public string HistoryDirectory => Path.Combine(ResolveStateDir(), "releases");

    public string ResolveStateDir()
    {
        var dir = string.IsNullOrWhiteSpace(StateDirectory) ? "builder-state" : StateDirectory;
        return Path.IsPathRooted(dir) ? dir : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, dir));
    }

    public string ResolveOutputDir()
    {
        var dir = string.IsNullOrWhiteSpace(OutputDirectory) ? "dist" : OutputDirectory;
        return Path.IsPathRooted(dir) ? dir : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, dir));
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(GameDirectory))
            throw new InvalidOperationException("Select the game directory first.");
        if (!Directory.Exists(GameDirectory))
            throw new DirectoryNotFoundException($"Game directory does not exist: {GameDirectory}");
        VolumeSizeMb = Math.Clamp(VolumeSizeMb, 16, 8192);
        CompressionLevel = Math.Clamp(CompressionLevel, 0, 9);
        ParallelHashing = Math.Clamp(ParallelHashing, 1, 16);
        DeltaMaxSourceMb = Math.Clamp(DeltaMaxSourceMb, 0, 4096);
        if (!string.IsNullOrWhiteSpace(UpdateBaseUrl) && !UpdateBaseUrl.EndsWith('/')) UpdateBaseUrl += "/";
        ExclusionPatterns ??= new List<string>();
    }

    public ScanOptions ToScanOptions(string version, HashCache? cache) => new()
    {
        Excludes = new GlobSet(ExclusionPatterns),
        Parallelism = ParallelHashing,
        Cache = cache,
        Version = version
    };

    public static BuilderProject Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var project = JsonSerializer.Deserialize<BuilderProject>(File.ReadAllText(path), JsonSerializerOptionsFactory.Indented);
                if (project is not null) return project;
            }
        }
        catch (JsonException)
        {
            // fall through to defaults
        }
        return new BuilderProject();
    }

    public void Save(string path)
    {
        try
        {
            PathUtil.EnsureParentDirectory(path);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonSerializerOptionsFactory.Indented));
            FileOps.AtomicReplace(tmp, path);
        }
        catch (Exception ex)
        {
            Logging.Log.Warn($"Cannot save builder project: {ex.Message}");
        }
    }
}
