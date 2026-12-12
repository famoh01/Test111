using System.Text.Json;
using System.Text.Json.Serialization;

namespace LC.Core.Models;

/// <summary>
/// Operator-supplied launcher configuration (launcher.config.json next to LC Launcher.exe).
/// Everything has a safe default so the launcher still runs if the file is missing.
/// </summary>
public sealed class LauncherConfig
{
    public const string FileName = "launcher.config.json";

    [JsonPropertyName("title")]
    public string Title { get; set; } = "LAST CHAOS";

    [JsonPropertyName("subtitle")]
    public string Subtitle { get; set; } = "2018";

    /// <summary>HTTP base URL that hosts release.json, manifests and pack volumes.</summary>
    [JsonPropertyName("updateBaseUrl")]
    public string UpdateBaseUrl { get; set; } = "http://localhost:8080/";

    /// <summary>Optional JSON endpoint returning <see cref="ServerStatus"/>.</summary>
    [JsonPropertyName("statusUrl")]
    public string? StatusUrl { get; set; } = "http://localhost:8080/status.json";

    /// <summary>Optional plain news endpoint (JSON with a "notes" field, or raw text).</summary>
    [JsonPropertyName("newsUrl")]
    public string? NewsUrl { get; set; }

    [JsonPropertyName("registerUrl")]
    public string? RegisterUrl { get; set; }

    [JsonPropertyName("websiteUrl")]
    public string? WebsiteUrl { get; set; }

    [JsonPropertyName("supportUrl")]
    public string? SupportUrl { get; set; }

    [JsonPropertyName("discordUrl")]
    public string? DiscordUrl { get; set; }

    /// <summary>Game folder. Relative paths resolve against the launcher directory.</summary>
    [JsonPropertyName("gameDirectory")]
    public string GameDirectory { get; set; } = "game";

    [JsonPropertyName("gameExecutable")]
    public string GameExecutable { get; set; } = "start.bin";

    /// <summary>Executable started when the player clicks Start Game. Empty disables the official launcher chain.</summary>
    [JsonPropertyName("clientExecutable")]
    public string ClientExecutable { get; set; } = "LastChaos.exe";

    [JsonPropertyName("clientArguments")]
    public string ClientArguments { get; set; } = string.Empty;

    [JsonPropertyName("requireElevation")]
    public bool RequireElevation { get; set; }

    [JsonPropertyName("server")]
    public ServerOptions Server { get; set; } = new();

    [JsonPropertyName("network")]
    public NetworkOptions Network { get; set; } = new();

    [JsonPropertyName("integrity")]
    public IntegrityOptions Integrity { get; set; } = new();

    [JsonPropertyName("update")]
    public UpdateOptions Update { get; set; } = new();

    [JsonPropertyName("settingsDefaults")]
    public GameSettings DefaultSettings { get; set; } = new();

    [JsonPropertyName("branding")]
    public BrandingOptions Branding { get; set; } = new();

    public static LauncherConfig Load(string? path)
    {
        var options = JsonSerializerOptionsFactory.Indented;
        if (path is not null && File.Exists(path))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<LauncherConfig>(File.ReadAllText(path), options);
                if (loaded is not null) return loaded.Normalize(path);
            }
            catch (JsonException)
            {
                // A broken config must not brick the launcher: fall back to defaults.
            }
        }
        return new LauncherConfig().Normalize(path);
    }

    public LauncherConfig Normalize(string? configPath)
    {
        var baseDir = configPath is not null
            ? Path.GetDirectoryName(Path.GetFullPath(configPath))!
            : AppContext.BaseDirectory;

        GameDirectory = ResolvePath(baseDir, GameDirectory);
        Server ??= new ServerOptions();
        Network ??= new NetworkOptions();
        Integrity ??= new IntegrityOptions();
        Update ??= new UpdateOptions();
        DefaultSettings ??= new GameSettings();
        Branding ??= new BrandingOptions();
        Network.Normalize();
        Update.Normalize();
        return this;
    }

    private static string ResolvePath(string baseDir, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Path.Combine(baseDir, "game");
        value = Util.PathUtil.ExpandEnvironment(value.Trim());
        return Path.IsPathRooted(value) ? Path.GetFullPath(value) : Path.GetFullPath(Path.Combine(baseDir, value));
    }

    public string ResolveUpdateUrl(string relative) => new Uri(new Uri(UpdateBaseUrl.EndsWith('/') ? UpdateBaseUrl : UpdateBaseUrl + "/"), relative).ToString();
}

public sealed class ServerOptions
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "Iris";

    /// <summary>Optional TCP endpoint probed when the HTTP status endpoint is unavailable.</summary>
    [JsonPropertyName("tcpHost")]
    public string? TcpHost { get; set; }

    [JsonPropertyName("tcpPort")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TcpPort { get; set; }

    /// <summary>Players shown when the status endpoint does not report a live count.</summary>
    [JsonPropertyName("displayedPlayers")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DisplayedPlayers { get; set; }

    [JsonPropertyName("maxPlayers")]
    public int MaxPlayers { get; set; } = 2000;
}

public sealed class NetworkOptions
{
    [JsonPropertyName("requestTimeoutSeconds")]
    public int RequestTimeoutSeconds { get; set; } = 30;

    [JsonPropertyName("maxRetries")]
    public int MaxRetries { get; set; } = 3;

    /// <summary>Parallel file/segment downloads. 1 disables parallelism (best for weak links).</summary>
    [JsonPropertyName("parallelDownloads")]
    public int ParallelDownloads { get; set; } = 4;

    [JsonPropertyName("bandwidthLimitKbps")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? BandwidthLimitKbps { get; set; }

    [JsonPropertyName("useSystemProxy")]
    public bool UseSystemProxy { get; set; } = true;

    [JsonPropertyName("proxyUrl")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProxyUrl { get; set; }

    [JsonPropertyName("userAgent")]
    public string UserAgent { get; set; } = "LcLauncher/1.0 (Windows)";

    [JsonPropertyName("allowInsecureHttp")]
    public bool AllowInsecureHttp { get; set; } = true;

    public void Normalize()
    {
        RequestTimeoutSeconds = Math.Clamp(RequestTimeoutSeconds, 5, 600);
        MaxRetries = Math.Clamp(MaxRetries, 0, 10);
        ParallelDownloads = Math.Clamp(ParallelDownloads, 1, 16);
    }
}

public sealed class IntegrityOptions
{
    /// <summary>Full SHA-256 verification of the install on startup ("full", "sampled", "off").</summary>
    [JsonPropertyName("verifyOnStartup")]
    public string VerifyOnStartup { get; set; } = "sampled";

    /// <summary>Run an automatic repair without asking when corruption is found.</summary>
    [JsonPropertyName("autoRepair")]
    public bool AutoRepair { get; set; } = true;

    /// <summary>Paths that are never hashed, repaired or deleted.</summary>
    [JsonPropertyName("ignorePatterns")]
    public List<string> IgnorePatterns { get; set; } =
    [
        "*.log",
        "*.db",
        "*.db-wal",
        "*.db-shm",
        "launcher.config.json",
        "LcLauncher.exe",
        "LcLauncher.dll",
        "LcLauncher.runtimeconfig.json",
        "LcLauncher.deps.json",
        "logs/**",
        "Screenshots/**",
        "*.ini.bak"
    ];

    /// <summary>Paths where the client stores its own settings; never verified or overwritten.</summary>
    [JsonPropertyName("preservePatterns")]
    public List<string> PreservePatterns { get; set; } =
    [
        "option.ini",
        "*.cfg",
        "userdata/**"
    ];

    [JsonPropertyName("blockedAfterFailures")]
    public int RepairConsecutiveFailureLimit { get; set; } = 3;
}

public sealed class UpdateOptions
{
    /// <summary>Automatically install updates when a newer release is found.</summary>
    [JsonPropertyName("autoUpdate")]
    public bool AutoUpdate { get; set; } = true;

    /// <summary>Re-verify downloaded pack bytes (slower, but catches ISP/proxy corruption).</summary>
    [JsonPropertyName("verifyDownloads")]
    public bool VerifyDownloads { get; set; } = true;

    /// <summary>Delete pack volumes after a successful install.</summary>
    [JsonPropertyName("deletePacksAfterInstall")]
    public bool DeletePacksAfterInstall { get; set; } = true;

    /// <summary>Where downloaded packs are staged. Relative to the launcher directory.</summary>
    [JsonPropertyName("downloadDirectory")]
    public string DownloadDirectory { get; set; } = "download-cache";

    [JsonPropertyName("maxDeltaSizeBytes")]
    public long MaxDeltaSizeBytes { get; set; } = 64L * 1024 * 1024;

    [JsonPropertyName("checkIntervalSeconds")]
    public int CheckIntervalSeconds { get; set; } = 300;

    public void Normalize()
    {
        CheckIntervalSeconds = Math.Clamp(CheckIntervalSeconds, 30, 86400);
        MaxDeltaSizeBytes = Math.Max(0, MaxDeltaSizeBytes);
    }
}

public sealed class BrandingOptions
{
    [JsonPropertyName("accentColor")]
    public string AccentColor { get; set; } = "#C8A24A";

    [JsonPropertyName("newsFallback")]
    public string NewsFallback { get; set; } =
        "Welcome to the realm of Iris.\n\nGather your allies, sharpen your blades — the gates of the Last Chaos are open once more.";
}

public static class JsonSerializerOptionsFactory
{
    public static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    public static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };
}
