using System.Net;
using System.Net.Http.Headers;
using LC.Core.Models;

namespace LC.Core.Networking;

/// <summary>Creates the shared HttpClient with compression, proxy and timeout policy applied.</summary>
public static class HttpClientFactory
{
    public static HttpClient Create(NetworkOptions options)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 8,
            ConnectTimeout = TimeSpan.FromSeconds(Math.Min(30, options.RequestTimeoutSeconds)),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            UseProxy = options.UseSystemProxy,
            EnableMultipleHttp2Connections = true
        };

        if (!options.UseSystemProxy && !string.IsNullOrWhiteSpace(options.ProxyUrl))
        {
            handler.Proxy = new WebProxy(options.ProxyUrl);
            handler.UseProxy = true;
        }

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(options.UserAgent);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    /// <summary>Validates that a configured URL is usable for patching under current policy.</summary>
    public static bool IsAllowedUri(Uri uri, bool allowInsecureHttp)
    {
        if (uri.Scheme == Uri.UriSchemeHttps) return true;
        if (uri.Scheme == Uri.UriSchemeHttp) return allowInsecureHttp;
        if (uri.Scheme == Uri.UriSchemeFile) return true;
        return false;
    }
}
