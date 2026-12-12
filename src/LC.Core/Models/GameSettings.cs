using System.Text.Json;
using System.Text.Json.Serialization;

namespace LC.Core.Models;

public enum VideoPreset
{
    Performance = 0,
    Balanced = 1,
    Quality = 2
}

/// <summary>
/// The game settings the launcher can manage. Two storage paths are supported:
/// the launcher's own SQLite database (authoritative) and optional INI mirroring for
/// legacy Last Chaos <c>option.ini</c>-style files in the install directory.
/// </summary>
public sealed class GameSettings
{
    [JsonPropertyName("resolutionWidth")]
    public int ResolutionWidth { get; set; } = 1920;

    [JsonPropertyName("resolutionHeight")]
    public int ResolutionHeight { get; set; } = 1080;

    [JsonPropertyName("fullscreen")]
    public bool Fullscreen { get; set; } = true;

    [JsonPropertyName("windowedBorderless")]
    public bool WindowedBorderless { get; set; }

    [JsonPropertyName("vsync")]
    public bool VSync { get; set; } = true;

    [JsonPropertyName("videoPreset")]
    [JsonConverter(typeof(JsonStringEnumConverter<VideoPreset>))]
    public VideoPreset VideoPreset { get; set; } = VideoPreset.Balanced;

    [JsonPropertyName("masterVolume")]
    public int MasterVolume { get; set; } = 80;

    [JsonPropertyName("musicVolume")]
    public int MusicVolume { get; set; } = 70;

    [JsonPropertyName("effectsVolume")]
    public int EffectsVolume { get; set; } = 80;

    [JsonPropertyName("language")]
    public string Language { get; set; } = "en-US";

    [JsonPropertyName("region")]
    public string Region { get; set; } = "Iris";

    /// <summary>Database of last confirmed-good account name (never the password).</summary>
    [JsonPropertyName("lastAccount")]
    public string? LastAccount { get; set; }

    [JsonPropertyName("extraArguments")]
    public string? ExtraArguments { get; set; }

    /// <summary>Where the generated legacy INI mirror is written (relative to game dir). Null disables mirroring.</summary>
    [JsonPropertyName("imiMirrorFile")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IniMirrorFile { get; set; }

    public GameSettings Clone() => (GameSettings)MemberwiseClone();

    public void Clamp()
    {
        ResolutionWidth = Math.Clamp(ResolutionWidth, 640, 7680);
        ResolutionHeight = Math.Clamp(ResolutionHeight, 480, 4320);
        MasterVolume = Math.Clamp(MasterVolume, 0, 100);
        MusicVolume = Math.Clamp(MusicVolume, 0, 100);
        EffectsVolume = Math.Clamp(EffectsVolume, 0, 100);
        if (string.IsNullOrWhiteSpace(Language)) Language = "en-US";
        if (string.IsNullOrWhiteSpace(Region)) Region = "Iris";
    }

    public static readonly (int Width, int Height)[] CommonResolutions =
    [
        (1024, 768), (1280, 720), (1366, 768), (1440, 900), (1600, 900),
        (1920, 1080), (1920, 1200), (2560, 1440), (2560, 1600), (3440, 1440), (3840, 2160)
    ];

    public string ResolutionText => $"{ResolutionWidth} x {ResolutionHeight}";

    /// <summary>Legacy INI key/value representation, used when <see cref="IniMirrorFile"/> is configured.</summary>
    public Dictionary<string, string> ToIniPairs()
    {
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Width"] = ResolutionWidth.ToString(),
            ["Height"] = ResolutionHeight.ToString(),
            ["FullScreen"] = Fullscreen ? "1" : "0",
            ["Vsync"] = VSync ? "1" : "0",
            ["BgmVolume"] = MusicVolume.ToString(),
            ["EffectVolume"] = EffectsVolume.ToString(),
            ["MasterVolume"] = MasterVolume.ToString(),
            ["Language"] = Language,
            ["Region"] = Region,
            ["LastAccount"] = LastAccount ?? string.Empty
        };
    }
}
