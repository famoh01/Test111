using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using LC.Core.Logging;
using LC.Core.Models;
using LC.Core.Util;

namespace LC.Core.Networking;

public sealed class DownloadException : Exception
{
    public DownloadException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed record DownloadResult(string FilePath, string Sha256, bool WasAlreadyPresent);

/// <summary>
/// Resumable, integrity-checked download engine.
///
/// Design notes
///  * Every transfer writes to "name.part" and only becomes "name" after the SHA-256 matches,
///    so a crashed or cancelled update can never leave a half-file that looks installed.
///  * Resume uses HTTP Range from the existing .part length; if the server ignores ranges the
///    transfer restarts cleanly from zero.
///  * Large releases are split into pack volumes by LC Patch Builder, and volumes download in
///    parallel — this gives the throughput benefit of segmented downloads without the
///    complexity/fragility of intra-file segment stitching.
///  * A shared bandwidth limiter keeps the launcher from starving the game's own traffic.
/// </summary>
public sealed class DownloadManager : IDisposable
{
    private readonly HttpClient _client;
    private readonly NetworkOptions _options;
    private readonly BandwidthLimiter _limiter;
    private readonly bool _ownsClient;

    public DownloadManager(HttpClient client, NetworkOptions options, BandwidthLimiter? limiter = null, bool ownsClient = false)
    {
        _client = client;
        _options = options;
        _limiter = limiter ?? new BandwidthLimiter(options.BandwidthLimitKbps);
        _ownsClient = ownsClient;
    }

    public static DownloadManager Create(NetworkOptions options) =>
        new(HttpClientFactory.Create(options), options, new BandwidthLimiter(options.BandwidthLimitKbps), ownsClient: true);

    /// <summary>Downloads a single file with resume + retry + optional hash verification.</summary>
    public async Task<DownloadResult> DownloadFileAsync(
        string url,
        string destinationPath,
        string? expectedSha256,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct,
        string? displayName = null,
        long? knownSize = null)
    {
        var uri = new Uri(url);
        if (!HttpClientFactory.IsAllowedUri(uri, _options.AllowInsecureHttp))
            throw new DownloadException($"Blocked URL scheme '{uri.Scheme}'. Set network.allowInsecureHttp in launcher.config.json to permit HTTP downloads.");

        var name = displayName ?? Path.GetFileName(uri.LocalPath);
        PathUtil.EnsureParentDirectory(destinationPath);

        if (File.Exists(destinationPath) && expectedSha256 is not null)
        {
            var existing = await HashUtil.Sha256FileAsync(destinationPath, ct).ConfigureAwait(false);
            if (HashUtil.HashEquals(existing, expectedSha256))
            {
                progress?.Report(new DownloadProgress(url, 1, 1, 0, TimeSpan.Zero, name, 1, 1));
                return new DownloadResult(destinationPath, existing, true);
            }
            SafeDelete(destinationPath);
        }

        var retry = new RetryPolicy(_options.MaxRetries);
        var meter = new ThroughputMeter();
        var clock = Stopwatch.StartNew();
        var partPath = destinationPath + ".part";

        await retry.ExecuteAsync<object?>(async (attempt, token) =>
        {
            var already = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (already > 0) request.Headers.Range = new RangeHeaderValue(already, null);

            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && already > 0)
            {
                // The part file is larger than the remote object: discard and restart next attempt.
                SafeDelete(partPath);
                throw new IOException("Stale partial file; restarting download from zero.");
            }

            // Map transport-level status codes to the error type the UI understands. Letting a raw
            // HttpRequestException escape would surface "Response status code does not indicate
            // success" to the player and skip the retry/repair paths that look for DownloadException.
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                throw new DownloadException($"{name}: server returned {(int)response.StatusCode} {response.ReasonPhrase} for {url}. The release is incomplete on the patch server.");
            if ((int)response.StatusCode >= 500)
                throw new HttpRequestException($"{name}: server error {(int)response.StatusCode}.", null, response.StatusCode);
            response.EnsureSuccessStatusCode();

            if (response.StatusCode == HttpStatusCode.OK) already = 0; // server ignored Range
            var total = response.Content.Headers.ContentLength is { } len ? len + already : knownSize;

            await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var dest = new FileStream(partPath, already > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous);

            var buffer = new byte[256 * 1024];
            long received = 0;
            while (true)
            {
                var read = await source.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                if (read <= 0) break;
                await dest.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                received += read;
                await _limiter.ConsumeAsync(read, token).ConfigureAwait(false);
                meter.Update(already + received);
                progress?.Report(new DownloadProgress(url, already + received, total, meter.BytesPerSecond, clock.Elapsed, name, 0, 1));
            }

            await dest.FlushAsync(token).ConfigureAwait(false);

            if (total is > 0 && already + received < total)
                throw new IOException($"Transfer ended early: {already + received} of {total} bytes.");

            return null;
        }, (attempt, ex, delay) =>
            Log.Warn($"Download of {name} failed (attempt {attempt}): {ex.Message}. Retrying in {delay.TotalSeconds:0.0}s."),
            ct).ConfigureAwait(false);

        if (expectedSha256 is not null)
        {
            var actual = await HashUtil.Sha256FileAsync(partPath, ct).ConfigureAwait(false);
            if (!HashUtil.HashEquals(actual, expectedSha256))
            {
                SafeDelete(partPath);
                throw new DownloadException($"Hash mismatch for {name}: expected {expectedSha256[..12]}…, got {actual[..12]}…. The file was corrupt in transit and has been discarded.");
            }
        }

        FileOps.AtomicReplace(partPath, destinationPath);
        var finalHash = expectedSha256 ?? await HashUtil.Sha256FileAsync(destinationPath, ct).ConfigureAwait(false);
        Log.Info($"Downloaded {name} ({PathUtil.FormatBytes(new FileInfo(destinationPath).Length)}) in {clock.Elapsed.TotalSeconds:0.0}s at {PathUtil.FormatBytes((long)meter.BytesPerSecond)}/s");
        return new DownloadResult(destinationPath, finalHash, false);
    }

    /// <summary>
    /// Downloads several files with bounded parallelism, aggregating progress over the whole set.
    /// <paramref name="files"/> carries (url, destination, sha256, size, displayName).
    /// </summary>
    public async Task<IReadOnlyList<DownloadResult>> DownloadManyAsync(
        IReadOnlyList<(string Url, string Destination, string? Sha256, long Size, string DisplayName)> files,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct,
        bool verify = true)
    {
        if (files.Count == 0) return Array.Empty<DownloadResult>();

        var totalBytes = files.Sum(f => f.Size);
        var completedBytes = 0L;
        var completedCount = 0;
        var results = new DownloadResult?[files.Count];
        var failures = new List<Exception>();
        var gate = new object();
        var clock = Stopwatch.StartNew();
        var aggregateMeter = new ThroughputMeter();

        // Pre-count files that already exist with the right hash so progress starts truthfully.
        for (var i = 0; i < files.Count; i++)
        {
            var f = files[i];
            if (verify && f.Sha256 is not null && File.Exists(f.Destination))
            {
                var hash = await HashUtil.Sha256FileAsync(f.Destination, ct).ConfigureAwait(false);
                if (HashUtil.HashEquals(hash, f.Sha256))
                {
                    results[i] = new DownloadResult(f.Destination, hash, true);
                    Interlocked.Add(ref completedBytes, f.Size);
                    Interlocked.Increment(ref completedCount);
                }
            }
        }

        var pending = files.Select((f, i) => (File: f, Index: i)).Where(x => results[x.Index] is null).ToList();

        await Parallel.ForEachAsync(
            pending,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(_options.ParallelDownloads, 1, 16), CancellationToken = ct },
            async (item, token) =>
            {
                var innerProgress = new Progress<DownloadProgress>(p =>
                {
                    lock (gate)
                    {
                        aggregateMeter.Update(completedBytes + p.BytesReceived);
                        var done = completedBytes;
                        progress?.Report(new DownloadProgress(
                            p.Url,
                            Math.Min(totalBytes, done + p.BytesReceived),
                            totalBytes,
                            aggregateMeter.BytesPerSecond,
                            clock.Elapsed,
                            item.File.DisplayName,
                            Volatile.Read(ref completedCount),
                            files.Count));
                    }
                });

                try
                {
                    var result = await DownloadFileAsync(item.File.Url, item.File.Destination, verify ? item.File.Sha256 : null, innerProgress, token, item.File.DisplayName, item.File.Size).ConfigureAwait(false);
                    results[item.Index] = result;
                    lock (gate)
                    {
                        completedBytes += item.File.Size;
                        completedCount++;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lock (gate) failures.Add(ex);
                }
            }).ConfigureAwait(false);

        if (failures.Count > 0)
        {
            throw new AggregateException($"Failed to download {failures.Count} of {files.Count} file(s).", failures);
        }

        var final = results.Select(r => r!).ToArray();
        progress?.Report(new DownloadProgress(files[^1].Url, totalBytes, totalBytes, aggregateMeter.BytesPerSecond, clock.Elapsed, files[^1].DisplayName, files.Count, files.Count));
        return final;
    }

    /// <summary>Fetches a small text document (JSON, news) with retries and a hard size cap.</summary>
    public async Task<string> GetStringAsync(string url, int maxBytes = 8 * 1024 * 1024, CancellationToken ct = default)
    {
        var uri = new Uri(url);
        if (!HttpClientFactory.IsAllowedUri(uri, _options.AllowInsecureHttp))
            throw new DownloadException($"Blocked URL scheme '{uri.Scheme}'.");

        var retry = new RetryPolicy(_options.MaxRetries);
        return await retry.ExecuteAsync(async (attempt, token) =>
        {
            using var response = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase} for {url}", null, response.StatusCode);
            }
            if (response.Content.Headers.ContentLength > maxBytes)
            {
                throw new DownloadException($"Response from {url} exceeds the {maxBytes / 1024} KB limit.");
            }
            return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        }, (attempt, ex, delay) => Log.Warn($"GET {url} failed (attempt {attempt}): {ex.Message}"), ct).ConfigureAwait(false);
    }

    /// <summary>Cheap HEAD probe used for server status checks.</summary>
    public async Task<bool> ProbeAsync(string url, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            using var response = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private static void SafeDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public void Dispose()
    {
        if (_ownsClient) _client.Dispose();
    }
}
