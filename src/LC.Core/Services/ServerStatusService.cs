using System.Net.Sockets;
using System.Text.Json;
using LC.Core.Logging;
using LC.Core.Models;
using LC.Core.Networking;

namespace LC.Core.Services;

/// <summary>
/// Determines whether the game server is reachable: prefers the HTTP status endpoint
/// (which can report population/maintenance), falls back to a TCP connect to the game port,
/// and finally to a "server offline" conclusion. Never throws.
/// </summary>
public sealed class ServerStatusService
{
    private readonly LauncherConfig _config;
    private readonly DownloadManager _downloads;

    public ServerStatusService(LauncherConfig config, DownloadManager downloads)
    {
        _config = config;
        _downloads = downloads;
    }

    public async Task<ServerStatus> CheckAsync(CancellationToken ct)
    {
        var status = new ServerStatus
        {
            Name = _config.Server.Name,
            MaxPlayers = _config.Server.MaxPlayers,
            CheckedUtc = DateTimeOffset.UtcNow
        };

        if (!string.IsNullOrWhiteSpace(_config.StatusUrl))
        {
            try
            {
                var json = await _downloads.GetStringAsync(_config.StatusUrl, 512 * 1024, ct).ConfigureAwait(false);
                var parsed = JsonSerializer.Deserialize<ServerStatus>(json, JsonSerializerOptionsFactory.Compact);
                if (parsed is not null)
                {
                    parsed.CheckedUtc = DateTimeOffset.UtcNow;
                    if (parsed.MaxPlayers <= 0) parsed.MaxPlayers = _config.Server.MaxPlayers;
                    if (string.IsNullOrWhiteSpace(parsed.Name)) parsed.Name = _config.Server.Name;
                    return parsed;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Debug($"Status endpoint unavailable: {ex.Message}");
            }
        }

        if (!string.IsNullOrWhiteSpace(_config.Server.TcpHost) && _config.Server.TcpPort is > 0)
        {
            status.Online = await ProbeTcpAsync(_config.Server.TcpHost!, _config.Server.TcpPort!.Value, ct).ConfigureAwait(false);
            if (status.Online && _config.Server.DisplayedPlayers is { } players) status.Players = players;
            return status;
        }

        // No status source: treat as offline but keep the UI honest about it.
        status.Online = false;
        status.MaintenanceMessage = "Status endpoint not configured";
        return status;
    }

    private static async Task<bool> ProbeTcpAsync(string host, int port, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }
}
