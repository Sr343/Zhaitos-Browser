// Zhaid Biblioteca (integrada) - Red: usa el mismo DNS cifrado y el mismo túnel selectivo que el navegador.
using System.Net;
using System.Net.Sockets;

namespace ZhaidBrowser;

internal static class LibNet
{
    private static readonly HttpClient Direct = Build(null);
    private static readonly HttpClient DirectNoRedirect = Build(null, false);
    private static HttpClient? _tunnel;
    private static HttpClient? _tunnelNoRedirect;
    private static string? _tunnelFor;
    private static string? _tunnelNoRedirectFor;
    private static readonly object Gate = new();

    private static HttpClient Build(string? socks, bool redirects = true)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            AllowAutoRedirect = redirects
        };

        if (socks != null)
        {
            handler.Proxy = new WebProxy("socks5://" + socks);
            handler.UseProxy = true;
        }
        else
        {
            handler.UseProxy = false;
            handler.ConnectCallback = ConnectAsync;
        }

        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(40) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ZhaidBrowser-Library/1.0");
        return http;
    }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext ctx, CancellationToken ct)
    {
        var ips = await Net.ResolveAsync(ctx.DnsEndPoint.Host, ct).ConfigureAwait(false);
        Exception? last = null;
        foreach (var ip in ips)
        {
            var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(ip, ctx.DnsEndPoint.Port), ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex)
            {
                socket.Dispose();
                last = ex;
            }
        }
        throw last ?? new HttpRequestException("No se pudo resolver " + ctx.DnsEndPoint.Host);
    }

    /// <summary>Cliente HTTP adecuado: por el túnel si el sitio está en la lista de RED; directo (con DNS cifrado) si no.</summary>
    public static HttpClient For(Uri u)
    {
        if (!Net.IsTunneled(u.Host)) return Direct;
        if (!Tunnel.IsUp)
            throw new HttpRequestException("El túnel de RED está desconectado y este sitio está configurado para usarlo.");

        string? ep = Net.ActiveEndpoint;
        lock (Gate)
        {
            if (_tunnel == null || _tunnelFor != ep)
            {
                _tunnel?.Dispose();
                _tunnel = Build(ep);
                _tunnelFor = ep;
            }
            return _tunnel;
        }
    }

    public static Task<HttpResponseMessage> SendNoRedirectAsync(HttpRequestMessage req)
    {
        if (!Net.IsTunneled(req.RequestUri!.Host)) return DirectNoRedirect.SendAsync(req, HttpCompletionOption.ResponseContentRead);
        if (!Tunnel.IsUp) throw new HttpRequestException("El túnel de RED está desconectado y este sitio está configurado para usarlo.");
        string? ep = Net.ActiveEndpoint;
        lock (Gate)
        {
            if (_tunnelNoRedirect == null || _tunnelNoRedirectFor != ep)
            {
                _tunnelNoRedirect?.Dispose();
                _tunnelNoRedirect = Build(ep, false);
                _tunnelNoRedirectFor = ep;
            }
            return _tunnelNoRedirect.SendAsync(req, HttpCompletionOption.ResponseContentRead);
        }
    }

    public static Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,
        HttpCompletionOption option = HttpCompletionOption.ResponseContentRead) =>
        For(req.RequestUri!).SendAsync(req, option);

    public static async Task<byte[]> GetBytesAsync(string url)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        using var resp = await SendAsync(req).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }
}
