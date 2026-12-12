using System.Text.Json;
using LC.Core.Logging;
using LC.Core.Models;
using LC.Core.Networking;
using LC.Core.Util;

namespace LC.Core.Services;

/// <summary>
/// Talks to the release host: fetches release.json, verifies the manifest it points to,
/// and exposes a strongly typed <see cref="ReleaseBundle"/> for the update service.
/// </summary>
public sealed class ReleaseService
{
    private readonly DownloadManager _downloads;
    private readonly LauncherConfig _config;

    public ReleaseService(DownloadManager downloads, LauncherConfig config)
    {
        _downloads = downloads;
        _config = config;
    }

    public sealed record ReleaseBundle(ReleaseInfo Release, Manifest Manifest, string ManifestHash, string ManifestUrl);

    /// <summary>Fetches release.json. Returns null when the host returns 404 (no release published yet).</summary>
    public async Task<ReleaseInfo?> GetReleaseInfoAsync(CancellationToken ct)
    {
        var url = _config.ResolveUpdateUrl(ReleaseInfo.FileName);
        try
        {
            var json = await _downloads.GetStringAsync(url, 2 * 1024 * 1024, ct).ConfigureAwait(false);
            var release = JsonSerializer.Deserialize<ReleaseInfo>(json, JsonSerializerOptionsFactory.Compact);
            if (release is null) throw new DownloadException("release.json is empty.");
            if (!string.Equals(release.Format, ReleaseInfo.CurrentFormat, StringComparison.OrdinalIgnoreCase))
                Log.Warn($"release.json declares format '{release.Format}', expected '{ReleaseInfo.CurrentFormat}'. Continuing.");
            return release;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            Log.Warn($"No release published at {url} (HTTP 404).");
            return null;
        }
    }

    /// <summary>Downloads and hash-verifies the manifest for a release.</summary>
    public async Task<ReleaseBundle?> GetBundleAsync(ReleaseInfo release, CancellationToken ct)
    {
        var manifestUrl = _config.ResolveUpdateUrl(release.ManifestFile);
        var json = await _downloads.GetStringAsync(manifestUrl, 256 * 1024 * 1024, ct).ConfigureAwait(false);
        var manifestHash = HashUtil.Sha256Hex(json);
        if (!string.IsNullOrWhiteSpace(release.ManifestHash) && !HashUtil.HashEquals(manifestHash, release.ManifestHash))
        {
            throw new DownloadException($"Manifest hash mismatch for v{release.Version}. Expected {release.ManifestHash[..12]}…, got {manifestHash[..12]}…. The release server may be out of date or tampered with.");
        }

        var manifest = JsonSerializer.Deserialize<Manifest>(json, JsonSerializerOptionsFactory.Compact)
                       ?? throw new DownloadException("Manifest document is empty.");
        manifest.Recalculate();

        if (!string.IsNullOrWhiteSpace(release.RootHash) && !HashUtil.HashEquals(manifest.RootHash, release.RootHash))
        {
            Log.Warn($"release.json root hash ({release.RootHash[..12]}…) differs from the recomputed manifest root ({manifest.RootHash[..12]}…); trusting the manifest.");
        }
        return new ReleaseBundle(release, manifest, manifestHash, manifestUrl);
    }

    /// <summary>Convenience: fetch + verify in one call.</summary>
    public async Task<ReleaseBundle?> CheckAsync(CancellationToken ct)
    {
        var release = await GetReleaseInfoAsync(ct).ConfigureAwait(false);
        return release is null ? null : await GetBundleAsync(release, ct).ConfigureAwait(false);
    }
}
