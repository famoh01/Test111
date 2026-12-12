using System.Net;
using System.Net.Sockets;
using LC.Core.Models;
using LC.Core.Util;

namespace LC.Core.Tests;

/// <summary>
/// A real loopback HTTP server for integration tests. Serves files from a directory,
/// supports HEAD, GET, Range (206) so resume logic is genuinely exercised, and can be told
/// to fail or stall to test retry behaviour.
/// </summary>
public sealed class SamplePatchServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly string _root;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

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
        Port = GetFreePort();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        _loop = Task.Run(AcceptLoop);
    }

    private static int GetFreePort()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }

    private async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync();
            }
            catch (Exception)
            {
                return;
            }
            _ = Task.Run(() => Handle(ctx));
        }
    }

    private async Task Handle(HttpListenerContext ctx)
    {
        try
        {
            var requestCount = Interlocked.Increment(ref RequestCount);
            lock (RequestedPaths) RequestedPaths.Add(ctx.Request.RawUrl ?? "/");

            if (requestCount <= FailFirstNRequests)
            {
                ctx.Response.StatusCode = 500;
                ctx.Response.Close();
                return;
            }

            var path = Uri.UnescapeDataString((ctx.Request.Url?.AbsolutePath ?? "/").TrimStart('/'));
            if (path.Length == 0) path = "index.html";
            var full = Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full))
            {
                ctx.Response.StatusCode = 404;
                ctx.Response.Close();
                return;
            }

            var data = await File.ReadAllBytesAsync(full);
            ctx.Response.ContentType = full.EndsWith(".json") ? "application/json" : "application/octet-stream";
            ctx.Response.Headers["Accept-Ranges"] = DisableRangeSupport ? "none" : "bytes";

            var rangeHeader = ctx.Request.Headers["Range"];
            if (!DisableRangeSupport && (ctx.Request.HttpMethod == "GET") && rangeHeader is not null && rangeHeader.StartsWith("bytes="))
            {
                Interlocked.Increment(ref RangeRequestCount);
                var spec = rangeHeader["bytes=".Length..];
                var parts = spec.Split('-');
                var start = long.Parse(parts[0]);
                var end = parts.Length > 1 && parts[1].Length > 0 ? long.Parse(parts[1]) : data.Length - 1;
                end = Math.Min(end, data.Length - 1);
                if (start >= data.Length)
                {
                    ctx.Response.StatusCode = 416;
                    ctx.Response.Close();
                    return;
                }
                var length = (int)(end - start + 1);
                ctx.Response.StatusCode = 206;
                ctx.Response.Headers["Content-Range"] = $"bytes {start}-{end}/{data.Length}";
                ctx.Response.ContentLength64 = length;
                await ctx.Response.OutputStream.WriteAsync(data.AsMemory((int)start, length));
            }
            else
            {
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentLength64 = data.Length;
                if (ctx.Request.HttpMethod != "HEAD")
                {
                    await ctx.Response.OutputStream.WriteAsync(data);
                }
            }
            ctx.Response.Close();
        }
        catch
        {
            try { ctx.Response.Abort(); } catch { }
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
        _ = packRelativeName;
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { _listener.Stop(); _listener.Close(); } catch { }
        if (_loop is not null)
        {
            try { await _loop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
        _cts.Dispose();
    }
}
