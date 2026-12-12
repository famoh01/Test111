using System.Net;
using System.Net.Sockets;
using System.Text;
using LC.SampleServer;

namespace LC.SampleServer;

/// <summary>
/// Development patch host. Serves a published release folder over HTTP with byte-range
/// support so the launcher's resume/retry paths can be exercised exactly as they would be
/// against a production CDN. Also exposes /status.json for server-online checks.
///
/// Usage:
///   LcSampleServer.exe --root dist\2018.11.03.0007\upload [--port 8080] [--online true]
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        var root = ArgValue(args, "--root") ?? Path.Combine(AppContext.BaseDirectory, "www");
        var port = int.TryParse(ArgValue(args, "--port"), out var p) ? p : 8080;
        var online = !string.Equals(ArgValue(args, "--online") ?? "true", "false", StringComparison.OrdinalIgnoreCase);

        root = Path.GetFullPath(root);
        if (!Directory.Exists(root))
        {
            Console.Error.WriteLine($"Root directory not found: {root}");
            return 2;
        }

        var listener = new HttpListener();
        var prefix = $"http://+:{port}/";
        listener.Prefixes.Add(prefix);
        try
        {
            listener.Start();
        }
        catch (HttpListenerException)
        {
            // Fall back to loopback-only binding when not elevated.
            listener = new HttpListener();
            prefix = $"http://127.0.0.1:{port}/";
            listener.Prefixes.Add(prefix);
            listener.Start();
        }

        Console.WriteLine($"LC Sample Patch Server");
        Console.WriteLine($"  root : {root}");
        Console.WriteLine($"  url  : {prefix}  (release.json at {prefix}release.json)");
        Console.WriteLine($"  state: {(online ? "online" : "offline")}");
        Console.WriteLine("Press Ctrl+C to stop.");

        var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
            listener.Stop();
        };

        while (!cts.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = listener.GetContext();
            }
            catch (Exception)
            {
                break;
            }
            _ = Task.Run(() => Handle(context, root, online));
        }
        return 0;
    }

    private static async Task Handle(HttpListenerContext context, string root, bool online)
    {
        var request = context.Request;
        var response = context.Response;
        try
        {
            var path = Uri.UnescapeDataString(request.Url?.AbsolutePath ?? "/").TrimStart('/');
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} {request.HttpMethod} /{path}");

            if (path.Equals("status.json", StringComparison.OrdinalIgnoreCase))
            {
                var json = "{\"online\":" + (online ? "true" : "false") + ",\"name\":\"Iris\",\"players\":" + (online ? new Random().Next(400, 1800) : 0) +
                           ",\"maxPlayers\":2000,\"maintenance\":false}";
                await WriteAsync(response, Encoding.UTF8.GetBytes(json), "application/json", request);
                return;
            }
            if (path.Equals("news.json", StringComparison.OrdinalIgnoreCase))
            {
                var news = File.Exists(Path.Combine(root, "release.json"))
                    ? "{\"notes\":\"Sample server: see release.json for the latest notes.\"}"
                    : "{\"notes\":\"Sample patch server is running.\"}";
                await WriteAsync(response, Encoding.UTF8.GetBytes(news), "application/json", request);
                return;
            }

            if (path.Length == 0) path = "index.html";
            var full = Path.GetFullPath(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            {
                response.StatusCode = 404;
                await WriteAsync(response, Encoding.UTF8.GetBytes("not found"), "text/plain", request);
                return;
            }

            var contentType = Path.GetExtension(full).ToLowerInvariant() switch
            {
                ".json" => "application/json",
                ".txt" => "text/plain",
                ".html" => "text/html",
                _ => "application/octet-stream"
            };
            await using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024, FileOptions.Asynchronous);
            await WriteAsync(response, stream, contentType, request);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("request failed: " + ex.Message);
            try { response.Abort(); } catch { }
        }
    }

    private static async Task WriteAsync(HttpListenerResponse response, byte[] data, string contentType, HttpListenerRequest request)
    {
        await using var ms = new MemoryStream(data);
        await WriteAsync(response, ms, contentType, request);
    }

    private static async Task WriteAsync(HttpListenerResponse response, Stream data, string contentType, HttpListenerRequest request)
    {
        response.ContentType = contentType;
        response.Headers["Accept-Ranges"] = "bytes";
        response.Headers["Cache-Control"] = contentType == "application/json" ? "no-cache" : "public, max-age=3600";

        var total = data.CanSeek ? data.Length : -1;
        var range = request.Headers["Range"];
        long start = 0;
        var partial = false;
        if (total >= 0 && !string.IsNullOrEmpty(range) && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var spec = range[6..];
            var dash = spec.IndexOf('-');
            if (dash > 0 && long.TryParse(spec[..dash], out start) && start < total)
            {
                var end = total - 1;
                if (dash < spec.Length - 1 && long.TryParse(spec[(dash + 1)..], out var parsedEnd)) end = Math.Min(parsedEnd, total - 1);
                response.StatusCode = 206;
                response.Headers["Content-Range"] = $"bytes {start}-{end}/{total}";
                response.ContentLength64 = end - start + 1;
                data.Position = start;
                await CopyRangeAsync(data, response.OutputStream, end - start + 1);
                response.Close();
                return;
            }
            if (start >= total)
            {
                response.StatusCode = 416;
                response.Headers["Content-Range"] = $"bytes */{total}";
                response.Close();
                return;
            }
            partial = true;
        }

        if (request.HttpMethod == "HEAD")
        {
            if (total >= 0) response.ContentLength64 = total;
            response.StatusCode = 200;
            response.Close();
            return;
        }

        response.StatusCode = partial ? 206 : 200;
        if (total >= 0 && !partial) response.ContentLength64 = total;
        await data.CopyToAsync(response.OutputStream, 256 * 1024);
        response.Close();
    }

    private static async Task CopyRangeAsync(Stream source, Stream destination, long count)
    {
        var buffer = new byte[256 * 1024];
        var remaining = count;
        while (remaining > 0)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)));
            if (read <= 0) break;
            await destination.WriteAsync(buffer.AsMemory(0, read));
            remaining -= read;
        }
        await destination.FlushAsync();
    }

    private static string? ArgValue(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        }
        return null;
    }
}
