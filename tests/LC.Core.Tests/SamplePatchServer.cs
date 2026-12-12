using System.Net;
using System.Net.Sockets;
using LC.Core.Models;
using LC.Core.Util;

namespace LC.Core.Tests;

/// <summary>
/// A real loopback HTTP server for integration tests. Serves files from a directory and supports
/// HEAD, GET and Range (206) so resume logic is genuinely exercised.
///
/// Implemented directly on TcpListener on purpose: <see cref="HttpListener"/> wraps http.sys and a
/// mis-behaving response can abort the whole test host process instead of throwing, which is
/// impossible to debug from CI. Speaking HTTP/1.1 on a socket keeps every failure a managed
/// exception we can assert on.
/// </summary>
public sealed class SamplePatchServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly string _root;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}/";
    public int RequestCount;
    public int RangeRequestCount;
    public List<string> RequestedPaths { get; } = new();
    public int FailFirstNRequests { get; set; }
    public bool DisableRangeSupport { get; set; }

    public SamplePatchServer(string root)
    {
        _root = Path.GetFullPath(root);
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(AcceptLoop);
    }

    private async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    using (client)
                    {
                        await HandleAsync(client).ConfigureAwait(false);
                    }
                }
                catch
                {
                    // A dropped connection is normal when the client cancels a download.
                }
            });
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using var stream = client.GetStream();
        // Read the request head byte-by-byte; bodies are never expected from the downloader.
        var head = new System.Text.StringBuilder(512);
        var one = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (head.Length > 16 * 1024) return;
            var n = await stream.ReadAsync(one.AsMemory(), _cts.Token).ConfigureAwait(false);
            if (n == 0) return;
            head.Append((char)one[0]);
        }

        var lines = head.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var parts = lines[0].Split(' ');
        var method = parts[0];
        var rawPath = parts[1];
        string? rangeHeader = null;
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon < 0) continue;
            if (line[..colon].Trim().Equals("Range", StringComparison.OrdinalIgnoreCase))
                rangeHeader = line[(colon + 1)..].Trim();
        }

        var requestCount = Interlocked.Increment(ref RequestCount);
        lock (RequestedPaths) RequestedPaths.Add(rawPath);

        if (requestCount <= FailFirstNRequests)
        {
            await WriteHeadAsync(stream, "500 Internal Server Error", null).ConfigureAwait(false);
            return;
        }

        var path = Uri.UnescapeDataString(rawPath.Split('?')[0]).TrimStart('/');
        if (path.Length == 0) path = "index.html";
        var full = Path.GetFullPath(Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(_root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
        {
            await WriteHeadAsync(stream, "404 Not Found", null).ConfigureAwait(false);
            return;
        }

        var contentType = full.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? "application/json" : "application/octet-stream";
        var length = new FileInfo(full).Length;
        var isHead = method.Equals("HEAD", StringComparison.OrdinalIgnoreCase);

        if (!DisableRangeSupport && rangeHeader is not null && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            Interlocked.Increment(ref RangeRequestCount);
            var spec = rangeHeader["bytes=".Length..];
            var dash = spec.IndexOf('-');
            var start = long.Parse(spec[..dash]);
            var end = dash + 1 < spec.Length && spec[(dash + 1)..].Length > 0 ? long.Parse(spec[(dash + 1)..]) : length - 1;
            end = Math.Min(end, length - 1);
            if (start >= length)
            {
                await WriteHeadAsync(stream, "416 Range Not Satisfiable", null).ConfigureAwait(false);
                return;
            }

            var count = end - start + 1;
            await WriteHeadAsync(stream, "206 Partial Content", new[]
            {
                ("Content-Type", contentType),
                ("Content-Range", $"bytes {start}-{end}/{length}"),
                ("Accept-Ranges", "bytes"),
                ("Content-Length", count.ToString())
            }).ConfigureAwait(false);
            if (!isHead) await CopyRangeAsync(stream, full, start, count).ConfigureAwait(false);
            return;
        }

        await WriteHeadAsync(stream, "200 OK", new[]
        {
            ("Content-Type", contentType),
            ("Accept-Ranges", DisableRangeSupport ? "none" : "bytes"),
            ("Content-Length", length.ToString())
        }).ConfigureAwait(false);
        if (!isHead) await CopyRangeAsync(stream, full, 0, length).ConfigureAwait(false);
    }

    private static async Task WriteHeadAsync(NetworkStream stream, string status, (string Name, string Value)[]? headers)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status).Append("\r\n");
        sb.Append("Connection: close\r\n");
        if (headers is not null)
            foreach (var (name, value) in headers) sb.Append(name).Append(": ").Append(value).Append("\r\n");
        sb.Append("\r\n");
        var bytes = System.Text.Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(bytes).ConfigureAwait(false);
    }

    private static async Task CopyRangeAsync(NetworkStream stream, string file, long start, long count)
    {
        await using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, FileOptions.Asynchronous);
        fs.Position = start;
        var buffer = new byte[64 * 1024];
        var remaining = count;
        while (remaining > 0)
        {
            var want = (int)Math.Min(buffer.Length, remaining);
            var read = await fs.ReadAsync(buffer.AsMemory(0, want)).ConfigureAwait(false);
            if (read <= 0) return;
            await stream.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
            remaining -= read;
        }
    }

    /// <summary>Writes a release directory (release.json + manifest + pack) to the served root.</summary>
    public void PublishRelease(ReleaseInfo release, Manifest manifest, IEnumerable<(string Relative, byte[] Data)> packFiles)
    {
        Directory.CreateDirectory(_root);
        var manifestJson = System.Text.Json.JsonSerializer.Serialize(manifest, JsonSerializerOptionsFactory.Compact);
        var manifestHash = HashUtil.Sha256Hex(manifestJson);
        release.ManifestHash = manifestHash;
        release.RootHash = manifest.RootHash;
        release.FileCount = manifest.FileCount;
        release.TotalBytes = manifest.TotalSize;
        File.WriteAllText(Path.Combine(_root, release.ManifestFile), manifestJson);

        var volumes = new List<PackVolume>();
        foreach (var (rel, data) in packFiles)
        {
            var full = Path.Combine(_root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, data);
            volumes.Add(new PackVolume { Name = rel, Size = data.Length, Sha256 = HashUtil.Sha256Hex(data) });
        }
        if (volumes.Count == 1)
        {
            release.PackFile = volumes[0].Name;
            release.PackSize = volumes[0].Size;
            release.PackSha256 = volumes[0].Sha256;
        }
        else
        {
            release.PackFiles = volumes;
        }

        var json = System.Text.Json.JsonSerializer.Serialize(release, JsonSerializerOptionsFactory.Indented);
        File.WriteAllText(Path.Combine(_root, ReleaseInfo.FileName), json);
    }

    /// <summary>Writes a release.json that deliberately advertises the wrong pack hash.</summary>
    public void CorruptPackHash(string packRelativeName)
    {
        var releasePath = Path.Combine(_root, ReleaseInfo.FileName);
        var release = System.Text.Json.JsonSerializer.Deserialize<ReleaseInfo>(File.ReadAllText(releasePath), JsonSerializerOptionsFactory.Compact)!;
        if (release.PackFiles is { Count: > 0 })
        {
            var v = release.PackFiles.First(p => p.Name == packRelativeName);
            v.Sha256 = new string('0', 64);
        }
        else if (release.PackFile == packRelativeName)
        {
            release.PackSha256 = new string('0', 64);
        }
        File.WriteAllText(releasePath, System.Text.Json.JsonSerializer.Serialize(release, JsonSerializerOptionsFactory.Indented));
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { await _loop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        _cts.Dispose();
    }
}
