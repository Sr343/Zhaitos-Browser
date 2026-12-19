// Zhaid Biblioteca (integrada) - Servidor interno de imágenes y vídeo (https://media.zhaid/...),
// lectura de archivos locales (carpetas, CBZ/ZIP, PDF, vídeo) y descargas de capítulos.
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace ZhaidBrowser;

internal sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);

    public int Compare(string? x, string? y) => StrCmpLogicalW(x ?? "", y ?? "");
}

internal sealed class LibMedia : IDisposable
{
    private const string Origin = "https://library.zhaid";

    private static readonly HashSet<string> ImgExt = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".avif", ".bmp" };
    private static readonly HashSet<string> VidExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".m4v", ".webm", ".mkv", ".mov", ".ogv" };

    private readonly CoreWebView2 _c;
    private static readonly HashSet<string> Roots = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object RootsGate = new();
    private readonly object _zipGate = new();
    private readonly Dictionary<string, (ZipArchive Zip, List<ZipArchiveEntry> Pages)> _zips = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _zipOrder = new();
    private readonly ConcurrentDictionary<string, bool> _downloading = new();

    public Action<JsonObject>? Emit { get; set; }

    private static string CacheDir => Path.Combine(LibStore.Dir, "Cache");
    private static string DownloadDir => Path.Combine(LibStore.Dir, "Descargas");

    private static bool _rootsLoaded;

    private static void LoadRoots()
    {
        lock (RootsGate)
        {
            if (_rootsLoaded) return;
            _rootsLoaded = true;
            try
            {
                if (LibStore.Load("rutas.dat") is string json && JsonSerializer.Deserialize<List<string>>(json) is { } list)
                    foreach (var r in list) Roots.Add(r);
            }
            catch (Exception ex)
            {
                Program.Log(ex);
            }
        }
    }

    public LibMedia(CoreWebView2 c)
    {
        _c = c;
        LoadRoots();
        c.AddWebResourceRequestedFilter("https://media.zhaid/*", CoreWebView2WebResourceContext.All);
        c.WebResourceRequested += OnRequest;
    }

    // ═════════════ Rutas permitidas ═════════════

    public void Allow(string path)
    {
        string full = Path.GetFullPath(path).TrimEnd('\\');
        lock (RootsGate)
        {
            if (Roots.Add(full)) LibStore.Save("rutas.dat", JsonSerializer.Serialize(Roots.ToList()));
        }
    }

    public bool IsAllowed(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string full;
        try { full = Path.GetFullPath(path).TrimEnd('\\'); }
        catch { return false; }
        lock (RootsGate)
        {
            return Roots.Any(r => full.Equals(r, StringComparison.OrdinalIgnoreCase) ||
                                  full.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase));
        }
    }

    public static string Token(string path) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(path)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string? FromToken(string? t)
    {
        if (string.IsNullOrEmpty(t)) return null;
        try
        {
            string s = t.Replace('-', '+').Replace('_', '/');
            s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
            return Encoding.UTF8.GetString(Convert.FromBase64String(s));
        }
        catch
        {
            return null;
        }
    }

    // ═════════════ Manga local ═════════════

    private static bool IsImage(string name) => ImgExt.Contains(Path.GetExtension(name));
    private static bool IsZip(string path) => path.EndsWith(".cbz", StringComparison.OrdinalIgnoreCase) ||
                                              path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
    private static bool IsPdf(string path) => path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

    private static List<string> Images(string dir)
    {
        try
        {
            return Directory.GetFiles(dir).Where(f => IsImage(f) && !Path.GetFileName(f).StartsWith('.'))
                .OrderBy(f => Path.GetFileName(f), NaturalComparer.Instance).ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    private static JsonObject Chapter(string path, string title, string type, int pages) => new()
    {
        ["id"] = path, ["t"] = Token(path), ["title"] = title, ["type"] = type, ["pages"] = pages
    };

    public JsonObject ScanComic(string root)
    {
        var chapters = new List<(string Sort, JsonObject Ch)>();
        string title;

        if (File.Exists(root))
        {
            title = Path.GetFileNameWithoutExtension(root);
            if (ComicFile(root) is { } ch) chapters.Add((root, ch));
        }
        else
        {
            title = new DirectoryInfo(root).Name;
            int own = Images(root).Count;
            if (own > 0) chapters.Add(("", Chapter(root, title, "dir", own)));

            foreach (var d in SafeDirs(root))
            {
                int n = Images(d).Count;
                if (n > 0) chapters.Add((Path.GetFileName(d), Chapter(d, Path.GetFileName(d), "dir", n)));
            }

            foreach (var f in SafeFiles(root))
                if (ComicFile(f) is { } ch) chapters.Add((Path.GetFileName(f), ch));
        }

        var arr = new JsonArray();
        foreach (var c in chapters.OrderBy(x => x.Sort, NaturalComparer.Instance)) arr.Add(c.Ch);
        return new JsonObject { ["path"] = root, ["title"] = title, ["chapters"] = arr };
    }

    private JsonObject? ComicFile(string f)
    {
        string name = Path.GetFileNameWithoutExtension(f);
        if (IsPdf(f)) return Chapter(f, name, "pdf", 0);
        if (!IsZip(f)) return null;
        int n = ZipPages(f)?.Count ?? 0;
        return n > 0 ? Chapter(f, name, "zip", n) : null;
    }

    private static IEnumerable<string> SafeDirs(string d)
    {
        try { return Directory.GetDirectories(d); }
        catch { return Array.Empty<string>(); }
    }

    private static IEnumerable<string> SafeFiles(string d)
    {
        try { return Directory.GetFiles(d); }
        catch { return Array.Empty<string>(); }
    }

    private List<ZipArchiveEntry>? ZipPages(string path)
    {
        lock (_zipGate)
        {
            if (_zips.TryGetValue(path, out var z))
            {
                _zipOrder.Remove(path);
                _zipOrder.AddFirst(path);
                return z.Pages;
            }

            try
            {
                var zip = ZipFile.OpenRead(path);
                var pages = zip.Entries
                    .Where(e => e.Length > 0 && IsImage(e.FullName) && !e.FullName.StartsWith("__MACOSX", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => e.FullName, NaturalComparer.Instance).ToList();
                _zips[path] = (zip, pages);
                _zipOrder.AddFirst(path);
                while (_zipOrder.Count > 4)
                {
                    string old = _zipOrder.Last!.Value;
                    _zipOrder.RemoveLast();
                    _zips[old].Zip.Dispose();
                    _zips.Remove(old);
                }
                return pages;
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                return null;
            }
        }
    }

    private byte[]? ZipPage(string path, int n)
    {
        lock (_zipGate)
        {
            var pages = ZipPages(path);
            if (pages == null || n < 0 || n >= pages.Count) return null;
            using var s = pages[n].Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
    }

    // ═════════════ Vídeo local ═════════════

    public JsonObject ScanVideoFolder(string dir)
    {
        var files = SafeFiles(dir).Where(f => VidExt.Contains(Path.GetExtension(f))).ToList();
        foreach (var sub in SafeDirs(dir))
            files.AddRange(SafeFiles(sub).Where(f => VidExt.Contains(Path.GetExtension(f))));
        var obj = VideoFiles(dir, files);
        obj["fixed"] = false;
        return obj;
    }

    public JsonObject VideoFiles(string root, IEnumerable<string> files)
    {
        var eps = new JsonArray();
        foreach (var f in files.OrderBy(x => Path.GetRelativePath(root, x), NaturalComparer.Instance))
        {
            string? sub = FindSubtitle(f);
            eps.Add(new JsonObject
            {
                ["id"] = f,
                ["t"] = Token(f),
                ["title"] = Path.GetFileNameWithoutExtension(f),
                ["sub"] = sub == null ? null : Token(sub)
            });
        }
        return new JsonObject { ["path"] = root, ["title"] = new DirectoryInfo(root).Name, ["episodes"] = eps, ["fixed"] = true };
    }

    private static string? FindSubtitle(string video)
    {
        string dir = Path.GetDirectoryName(video)!;
        string name = Path.GetFileNameWithoutExtension(video);
        var subs = SafeFiles(dir)
            .Where(f => (f.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".srt", StringComparison.OrdinalIgnoreCase)) &&
                        Path.GetFileName(f).StartsWith(name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return subs.FirstOrDefault(f => Regex.IsMatch(Path.GetFileName(f), @"\.(es|spa|esp|es-419|lat)\.", RegexOptions.IgnoreCase))
               ?? subs.FirstOrDefault();
    }

    // ═════════════ Servidor interno ═════════════

    private CoreWebView2WebResourceResponse Resp(Stream? body, int code, string reason, string headers = "") =>
        _c.Environment.CreateWebResourceResponse(body, code, reason,
            "Access-Control-Allow-Origin: " + Origin + (headers.Length > 0 ? "\n" + headers : ""));

    private void OnRequest(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var u) || u.Host != "media.zhaid") return;
        var q = System.Web.HttpUtility.ParseQueryString(u.Query);
        try
        {
            switch (u.AbsolutePath)
            {
                case "/img": ProxyImage(e, q["u"] ?? ""); break;
                case "/page": LocalPage(e, q["t"], q["n"]); break;
                case "/file": RawFile(e, q["t"]); break;
                case "/sub": Subtitle(e, q["t"]); break;
                case "/dl": DownloadedPage(e, q["m"], q["c"], q["n"]); break;
                case "/srv": ServerProxy(e, q["s"], q["u"]); break;
                case "/wimg": ProxyWebImage(e, q["u"] ?? "", q["r"] ?? ""); break;
                default: e.Response = Resp(null, 404, "Not Found"); break;
            }
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            e.Response = Resp(null, 500, "Error");
        }
    }

    private static bool AllowedImageHost(string host) =>
        host.Equals("uploads.mangadex.org", StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith(".mangadex.network", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("s4.anilist.co", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("cdn.myanimelist.net", StringComparison.OrdinalIgnoreCase);

    internal static Func<string, string, Task<(byte[] Data, string Type)?>>? PageFetch;

    private static bool IsPrivateOrLoopbackHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return true;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            return true;
        if (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var ip))
        {
            if (System.Net.IPAddress.IsLoopback(ip)) return true;
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            byte[] b = ip.GetAddressBytes();
            if (b.Length == 4)
                return b[0] == 10 || b[0] == 127 || b[0] == 0 ||
                       (b[0] == 169 && b[1] == 254) ||
                       (b[0] == 172 && b[1] is >= 16 and <= 31) ||
                       (b[0] == 192 && b[1] == 168);
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || (b.Length == 16 && (b[0] & 0xFE) == 0xFC);
        }
        return false;
    }

    /// <summary>Portadas y páginas de las fuentes web: se piden con el Referer del sitio (evita el bloqueo anti-hotlink).</summary>
    private async void ProxyWebImage(CoreWebView2WebResourceRequestedEventArgs e, string url, string referer)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var r) || (r.Scheme != Uri.UriSchemeHttps && r.Scheme != Uri.UriSchemeHttp) ||
            IsPrivateOrLoopbackHost(r.Host) ||
            !Uri.TryCreate(referer, UriKind.Absolute, out var site) || !LibBridge.IsWebHost(site.Host))
        {
            e.Response = Resp(null, 403, "Forbidden");
            return;
        }

        var deferral = e.GetDeferral();
        try
        {
            string cacheFile = Path.Combine(CacheDir, "w" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(r.AbsoluteUri))));
            byte[]? data = null;
            string type = TypeFor(r.AbsolutePath);
            if (File.Exists(cacheFile))
            {
                data = await File.ReadAllBytesAsync(cacheFile);
            }
            else
            {
                int status = 0;
                for (int attempt = 0; attempt < 2 && data == null; attempt++)
                {
                    try
                    {
                        using var req = new HttpRequestMessage(HttpMethod.Get, r);
                        req.Headers.TryAddWithoutValidation("User-Agent", LibBridge.BrowserUA);
                        req.Headers.TryAddWithoutValidation("Accept", "image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
                        req.Headers.TryAddWithoutValidation("Referer", site.Scheme + "://" + site.Host + "/");
                        using var resp = await LibNet.SendAsync(req);
                        status = (int)resp.StatusCode;
                        if (resp.IsSuccessStatusCode)
                        {
                            string ct = resp.Content.Headers.ContentType?.MediaType ?? "";
                            if (ct.Length > 0 && !ct.StartsWith("image/", StringComparison.OrdinalIgnoreCase) && ct != "application/octet-stream") break;
                            data = await resp.Content.ReadAsByteArrayAsync();
                            if (ct.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) type = ct;
                        }
                        else if (status is 404 or 403) break;
                    }
                    catch (Exception netEx)
                    {
                        if (attempt >= 1) Program.Log(netEx);
                    }
                }
                if (data == null && PageFetch != null)
                {
                    // Plan B: pedir la imagen desde una página real del sitio (cookies / anti-bot / DNS del navegador)
                    try
                    {
                        var got = await PageFetch(site.Scheme + "://" + site.Host + "/", r.AbsoluteUri);
                        if (got is { } g && g.Data.Length > 0 && (g.Type.Length == 0 || g.Type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)))
                        {
                            data = g.Data;
                            if (g.Type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) type = g.Type;
                        }
                    }
                    catch (Exception ex2) { Program.Log(ex2); }
                }
                if (data == null)
                {
                    e.Response = Resp(null, status == 0 ? 502 : status, "Error");
                    return;
                }
                try { Directory.CreateDirectory(CacheDir); await File.WriteAllBytesAsync(cacheFile, data); } catch { }
            }
            e.Response = Resp(new MemoryStream(data), 200, "OK", $"Content-Type: {type}\nCache-Control: max-age=86400");
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            e.Response = Resp(null, 502, "Bad Gateway");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void ProxyImage(CoreWebView2WebResourceRequestedEventArgs e, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var r) || r.Scheme != Uri.UriSchemeHttps || !AllowedImageHost(r.Host))
        {
            e.Response = Resp(null, 403, "Forbidden");
            return;
        }

        var deferral = e.GetDeferral();
        try
        {
            bool cacheable = r.AbsolutePath.Contains("/covers/") || r.Host.Equals("s4.anilist.co", StringComparison.OrdinalIgnoreCase) || r.Host.Equals("cdn.myanimelist.net", StringComparison.OrdinalIgnoreCase);
            string? cacheFile = cacheable
                ? Path.Combine(CacheDir, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(r.AbsoluteUri))))
                : null;

            byte[] data;
            string type = TypeFor(r.AbsolutePath);
            if (cacheFile != null && File.Exists(cacheFile))
            {
                data = await File.ReadAllBytesAsync(cacheFile);
            }
            else
            {
                byte[]? got = null;
                int status = 0;
                for (int attempt = 0; attempt < 3 && got == null; attempt++)
                {
                    try
                    {
                        using var plain = new HttpRequestMessage(HttpMethod.Get, r);
                        using var resp = await LibNet.SendAsync(plain);
                        status = (int)resp.StatusCode;
                        if (resp.IsSuccessStatusCode)
                        {
                            got = await resp.Content.ReadAsByteArrayAsync();
                            type = resp.Content.Headers.ContentType?.MediaType ?? type;
                        }
                        else if (status is 404 or 403) break;
                    }
                    catch when (attempt < 2)
                    {
                    }
                    if (got == null && attempt < 2) await Task.Delay(400 * (attempt + 1));
                }

                if (got == null)
                {
                    e.Response = Resp(null, status == 0 ? 502 : status, "Error");
                    return;
                }
                data = got;
                if (cacheFile != null)
                {
                    try
                    {
                        Directory.CreateDirectory(CacheDir);
                        await File.WriteAllBytesAsync(cacheFile, data);
                    }
                    catch
                    {
                    }
                }
            }

            e.Response = Resp(new MemoryStream(data), 200, "OK", $"Content-Type: {type}\nCache-Control: max-age=86400");
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            e.Response = Resp(null, 502, "Bad Gateway");
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>Reenvía (solo lectura) peticiones al servidor propio configurado: portadas, páginas y vídeo con soporte de Range.</summary>
    private async void ServerProxy(CoreWebView2WebResourceRequestedEventArgs e, string? id, string? target)
    {
        var deferral = e.GetDeferral();
        try
        {
            var srv = LibServers.Get(id);
            if (srv == null || !srv.TryResolve(target, out var uri))
            {
                e.Response = Resp(null, 403, "Forbidden");
                return;
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            srv.Apply(req);
            if (e.Request.Headers.Contains("Range"))
                req.Headers.TryAddWithoutValidation("Range", e.Request.Headers.GetHeader("Range"));

            var resp = await LibNet.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            if (!resp.IsSuccessStatusCode)
            {
                int code = (int)resp.StatusCode;
                resp.Dispose();
                e.Response = Resp(null, code, "Error");
                return;
            }

            var hd = resp.Content.Headers;
            var sb = new StringBuilder("Content-Type: " + (hd.ContentType?.ToString() ?? "application/octet-stream"));
            if (hd.ContentLength is long len) sb.Append("\nContent-Length: ").Append(len);
            if (hd.ContentRange != null) sb.Append("\nContent-Range: ").Append(hd.ContentRange.ToString());
            sb.Append("\nAccept-Ranges: bytes\nCache-Control: max-age=3600");

            var body = await resp.Content.ReadAsStreamAsync();
            e.Response = Resp(new OwnedStream(body, resp), (int)resp.StatusCode, resp.ReasonPhrase ?? "OK", sb.ToString());
        }
        catch (Exception ex)
        {
            Program.Log(ex);
            e.Response = Resp(null, 502, "Bad Gateway");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void LocalPage(CoreWebView2WebResourceRequestedEventArgs e, string? t, string? nStr)
    {
        string? path = FromToken(t);
        if (path == null || !IsAllowed(path) || !int.TryParse(nStr, out int n))
        {
            e.Response = Resp(null, 404, "Not Found");
            return;
        }

        if (Directory.Exists(path))
        {
            var imgs = Images(path);
            if (n < 0 || n >= imgs.Count)
            {
                e.Response = Resp(null, 404, "Not Found");
                return;
            }
            var fs = new FileStream(imgs[n], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            e.Response = Resp(fs, 200, "OK", $"Content-Type: {TypeFor(imgs[n])}\nCache-Control: max-age=3600");
        }
        else if (IsZip(path) && File.Exists(path))
        {
            byte[]? data = ZipPage(path, n);
            var name = data == null ? "" : ZipPages(path)![n].FullName;
            e.Response = data == null
                ? Resp(null, 404, "Not Found")
                : Resp(new MemoryStream(data), 200, "OK", $"Content-Type: {TypeFor(name)}\nCache-Control: max-age=3600");
        }
        else
        {
            e.Response = Resp(null, 404, "Not Found");
        }
    }

    private void RawFile(CoreWebView2WebResourceRequestedEventArgs e, string? t)
    {
        string? path = FromToken(t);
        if (path == null || !IsAllowed(path) || !File.Exists(path))
        {
            e.Response = Resp(null, 404, "Not Found");
            return;
        }

        long total = new FileInfo(path).Length;
        string type = TypeFor(path);
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);

        string? range = e.Request.Headers.Contains("Range") ? e.Request.Headers.GetHeader("Range") : null;
        if (range != null && TryRange(range, total, out long start, out long end))
        {
            long len = end - start + 1;
            fs.Position = start;
            e.Response = Resp(new SubStream(fs, len), 206, "Partial Content",
                $"Content-Type: {type}\nAccept-Ranges: bytes\nContent-Range: bytes {start}-{end}/{total}\nContent-Length: {len}");
        }
        else
        {
            e.Response = Resp(fs, 200, "OK", $"Content-Type: {type}\nAccept-Ranges: bytes\nContent-Length: {total}");
        }
    }

    private static bool TryRange(string header, long total, out long start, out long end)
    {
        start = 0;
        end = total - 1;
        var m = Regex.Match(header, @"bytes=(\d*)-(\d*)");
        if (!m.Success || total == 0) return false;

        if (m.Groups[1].Value.Length == 0)
        {
            if (!long.TryParse(m.Groups[2].Value, out long suffix) || suffix <= 0) return false;
            start = Math.Max(0, total - suffix);
        }
        else
        {
            start = long.Parse(m.Groups[1].Value);
            if (m.Groups[2].Value.Length > 0) end = Math.Min(total - 1, long.Parse(m.Groups[2].Value));
        }

        if (start >= total || start > end) return false;
        end = Math.Min(end, start + 32L * 1024 * 1024 - 1);
        return true;
    }

    private void Subtitle(CoreWebView2WebResourceRequestedEventArgs e, string? t)
    {
        string? path = FromToken(t);
        if (path == null || !IsAllowed(path) || !File.Exists(path))
        {
            e.Response = Resp(null, 404, "Not Found");
            return;
        }

        string text = File.ReadAllText(path);
        if (path.EndsWith(".srt", StringComparison.OrdinalIgnoreCase))
            text = "WEBVTT\n\n" + Regex.Replace(text.Replace("\r\n", "\n"), @"(\d{2}:\d{2}:\d{2}),(\d{3})", "$1.$2");
        e.Response = Resp(new MemoryStream(Encoding.UTF8.GetBytes(text)), 200, "OK", "Content-Type: text/vtt; charset=utf-8");
    }

    private static string TypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        ".avif" => "image/avif",
        ".bmp" => "image/bmp",
        ".mp4" or ".m4v" or ".mov" => "video/mp4",
        ".webm" or ".mkv" => "video/webm",
        ".ogv" => "video/ogg",
        ".pdf" => "application/pdf",
        _ => "application/octet-stream"
    };

    // ═════════════ Descargas de capítulos (MangaDex) ═════════════

    private static bool ValidId(string id) => Guid.TryParse(id, out _);

    public void StartDownload(string manga, string chapter, List<string> urls)
    {
        if (!ValidId(manga) || !ValidId(chapter)) throw new BridgeError("Identificador no válido.");
        if (urls.Count == 0 || urls.Count > 2000) throw new BridgeError("Lista de páginas no válida.");
        foreach (var url in urls)
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !AllowedImageHost(u.Host))
                throw new BridgeError("Dirección de página no permitida.");
        if (!_downloading.TryAdd(chapter, true)) return;

        _ = Task.Run(async () =>
        {
            string final = Path.Combine(DownloadDir, manga, chapter);
            string part = final + ".part";
            try
            {
                Directory.CreateDirectory(part);
                for (int i = 0; i < urls.Count; i++)
                {
                    string ext = Path.GetExtension(new Uri(urls[i]).AbsolutePath);
                    if (!IsImage("x" + ext)) ext = ".jpg";
                    string file = Path.Combine(part, $"{i:0000}{ext}");
                    if (!File.Exists(file))
                    {
                        byte[]? data = null;
                        for (int attempt = 0; attempt < 3 && data == null; attempt++)
                        {
                            try { data = await LibNet.GetBytesAsync(urls[i]); }
                            catch when (attempt < 2) { await Task.Delay(800 * (attempt + 1)); }
                        }
                        await File.WriteAllBytesAsync(file, data!);
                    }
                    Emit?.Invoke(new JsonObject { ["ev"] = "dl", ["chapter"] = chapter, ["done"] = i + 1, ["total"] = urls.Count });
                }

                if (Directory.Exists(final)) Directory.Delete(final, true);
                Directory.Move(part, final);
                Emit?.Invoke(new JsonObject { ["ev"] = "dl", ["chapter"] = chapter, ["finished"] = true, ["total"] = urls.Count });
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                Emit?.Invoke(new JsonObject { ["ev"] = "dl", ["chapter"] = chapter, ["error"] = ex.Message });
            }
            finally
            {
                _downloading.TryRemove(chapter, out _);
            }
        });
    }

    private static List<string> DownloadedFiles(string manga, string chapter)
    {
        string dir = Path.Combine(DownloadDir, manga, chapter);
        if (!Directory.Exists(dir)) return new List<string>();
        return Directory.GetFiles(dir).Where(IsImage).OrderBy(f => Path.GetFileName(f), NaturalComparer.Instance).ToList();
    }

    public JsonObject Downloaded(string manga)
    {
        var result = new JsonObject();
        if (!ValidId(manga)) return result;
        string dir = Path.Combine(DownloadDir, manga);
        if (!Directory.Exists(dir)) return result;
        foreach (var d in Directory.GetDirectories(dir))
        {
            string name = Path.GetFileName(d);
            if (!ValidId(name)) continue;
            int n = DownloadedFiles(manga, name).Count;
            if (n > 0) result[name] = n;
        }
        return result;
    }

    public void DeleteDownload(string manga, string chapter)
    {
        if (!ValidId(manga) || !ValidId(chapter)) throw new BridgeError("Identificador no válido.");
        string dir = Path.Combine(DownloadDir, manga, chapter);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    private void DownloadedPage(CoreWebView2WebResourceRequestedEventArgs e, string? m, string? c, string? nStr)
    {
        if (m == null || c == null || !ValidId(m) || !ValidId(c) || !int.TryParse(nStr, out int n))
        {
            e.Response = Resp(null, 404, "Not Found");
            return;
        }
        var files = DownloadedFiles(m, c);
        if (n < 0 || n >= files.Count)
        {
            e.Response = Resp(null, 404, "Not Found");
            return;
        }
        var fs = new FileStream(files[n], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        e.Response = Resp(fs, 200, "OK", $"Content-Type: {TypeFor(files[n])}\nCache-Control: max-age=3600");
    }

    public long ClearCache()
    {
        long freed = 0;
        try
        {
            if (!Directory.Exists(CacheDir)) return 0;
            foreach (var f in Directory.GetFiles(CacheDir))
            {
                try
                {
                    freed += new FileInfo(f).Length;
                    File.Delete(f);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
        return freed;
    }

    public void Dispose()
    {
        lock (_zipGate)
        {
            foreach (var z in _zips.Values) z.Zip.Dispose();
            _zips.Clear();
            _zipOrder.Clear();
        }
    }
}

/// <summary>Expone solo una parte de otro flujo (respuestas de rango para poder adelantar el vídeo).</summary>
internal sealed class SubStream : Stream
{
    private readonly Stream _inner;
    private long _left;

    public SubStream(Stream inner, long length)
    {
        _inner = inner;
        _left = length;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_left <= 0) return 0;
        int n = _inner.Read(buffer, offset, (int)Math.Min(count, _left));
        _left -= n;
        return n;
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Flujo de red que libera la respuesta HTTP al terminar de leerse.</summary>
internal sealed class OwnedStream : Stream
{
    private readonly Stream _inner;
    private readonly IDisposable _owner;

    public OwnedStream(Stream inner, IDisposable owner)
    {
        _inner = inner;
        _owner = owner;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
            _owner.Dispose();
        }
        base.Dispose(disposing);
    }
}
