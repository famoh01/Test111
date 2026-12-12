using System.Text.Json;
using System.Text.Json.Serialization;
using LC.Core.Logging;
using LC.Core.Models;
using LC.Core.Util;

namespace LC.Core.State;

/// <summary>
/// The launcher's record of what is installed locally. Written atomically after every
/// successful update/repair so an interrupted install never claims a version it does not have.
/// </summary>
public sealed class ClientState
{
    [JsonPropertyName("format")]
    public string Format { get; set; } = "lc-client-state/1";

    [JsonPropertyName("installedVersion")]
    public string InstalledVersion { get; set; } = "0.0.0";

    [JsonPropertyName("installedSequence")]
    public int InstalledSequence { get; set; }

    [JsonPropertyName("rootHash")]
    public string RootHash { get; set; } = string.Empty;

    [JsonPropertyName("manifestHash")]
    public string ManifestHash { get; set; } = string.Empty;

    [JsonPropertyName("installedUtc")]
    public DateTimeOffset? InstalledUtc { get; set; }

    [JsonPropertyName("lastCheckUtc")]
    public DateTimeOffset? LastCheckUtc { get; set; }

    [JsonPropertyName("lastRepairUtc")]
    public DateTimeOffset? LastRepairUtc { get; set; }

    [JsonPropertyName("totalPlays")]
    public int TotalPlays { get; set; }

    [JsonPropertyName("lastPlayedUtc")]
    public DateTimeOffset? LastPlayedUtc { get; set; }

    /// <summary>False when the launcher has never completed a first install.</summary>
    [JsonPropertyName("initialized")]
    public bool Initialized { get; set; }

    public static string DefaultPath(string launcherDir) => Path.Combine(launcherDir, "data", "client-state.json");

    public static ClientState Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var state = JsonSerializer.Deserialize<ClientState>(File.ReadAllText(path), JsonSerializerOptionsFactory.Compact);
                if (state is not null) return state;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Client state unreadable, starting fresh: {ex.Message}");
        }
        return new ClientState();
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
            Log.Error("Failed to persist client state", ex);
        }
    }
}
