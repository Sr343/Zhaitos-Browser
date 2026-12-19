// Zhaid Biblioteca (integrada) - Puente entre la interfaz de la Biblioteca (JavaScript) y el navegador.
// La interfaz no tiene acceso directo a internet ni a tus archivos: todo pasa por aquí con listas permitidas.
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;

namespace ZhaidBrowser;

internal sealed class BridgeError : Exception
{
    public BridgeError(string message) : base(message) { }
}

internal sealed class LibBridge : IDisposable
{
    private static readonly string[] GetHosts = { "api.mangadex.org" };
    // Fuentes web de la Biblioteca (incluye subdominios, p. ej. www.)
    internal static readonly string[] WebHosts = { "leer.lectovela.com", "lectovela.com", "vermanhwa.com", "manhwaweb.com", "zonatmo.net", "zonatmo.com", "olympusxyz.com", "mundomanhwa.com", "mhscans.com", "leercapitulo.co", "tioanime.com", "jkanime.net", "jkanime.org", "jkanime.bz", "cdn.jkdesa.com", "animeflv.or.at", "tiodonghua.lat", "mundodonghua.com", "crunchyroll.com", "myanimelist.net", "jikan.moe" };
    // APIs descubiertas al cargar las páginas de las fuentes permitidas (p. ej. el panel de Visual Ikigai)
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> LearnedHosts = new();
    internal const string BrowserUA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36 Edg/130.0.0.0";

    internal static bool IsWebHost(string host)
    {
        host = host.ToLowerInvariant();
        if (LearnedHosts.ContainsKey(host)) return true;
        foreach (var h in WebHosts)
            if (host == h || host.EndsWith("." + h)) return true;
        return false;
    }
    private static readonly string[] PostHosts = { "graphql.anilist.co" };

    private readonly BrowserForm _owner;
    private readonly CoreWebView2 _c;
    private readonly LibMedia _media;
    private bool _disposed;

    public LibBridge(BrowserForm owner, CoreWebView2 c, LibMedia media)
    {
        _owner = owner;
        LibMedia.PageFetch = async (site, url) =>
        {
            var r = await owner.FetchInPageAsync(site, url, true);
            int st = r["status"]?.GetValue<int>() ?? 0;
            if (st < 200 || st >= 400) return null;
            return (Convert.FromBase64String(r["body"]?.ToString() ?? ""), r["type"]?.ToString() ?? "");
        };
        _c = c;
        _media = media;
        _media.Emit = Emit;
        c.WebMessageReceived += OnMessage;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (LibHost.Bridges) LibHost.Bridges.Remove(this);
        try { _c.WebMessageReceived -= OnMessage; } catch { }
        _media.Dispose();
    }

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_disposed || !e.Source.StartsWith("https://" + LibHost.Host + "/", StringComparison.OrdinalIgnoreCase)) return;

        JsonNode? msg;
        try { msg = JsonNode.Parse(e.WebMessageAsJson); }
        catch { return; }

        int id;
        string method;
        try
        {
            id = msg?["id"]?.GetValue<int>() ?? 0;
            method = msg?["m"]?.GetValue<string>() ?? "";
        }
        catch
        {
            return;
        }
        var args = msg?["a"] as JsonObject ?? new JsonObject();

        var reply = new JsonObject { ["id"] = id };
        try
        {
            reply["r"] = await Handle(method, args);
            reply["ok"] = true;
        }
        catch (Exception ex)
        {
            reply["ok"] = false;
            bool known = ex is BridgeError || ex is HttpRequestException;
            reply["e"] = known ? ex.Message
                : (ex is TaskCanceledException ? "Tiempo de espera agotado" : "Error interno: " + ex.Message);
            if (!known) Program.Log(ex);
        }

        if (_disposed) return;
        try
        {
            if (LibHost.IsLibraryUrl(_c.Source)) _c.PostWebMessageAsJson(reply.ToJsonString());
        }
        catch { }
    }

    public void Emit(JsonObject ev)
    {
        if (_disposed || _owner.IsDisposed || !_owner.IsHandleCreated) return;
        try
        {
            _owner.BeginInvoke(new Action(() =>
            {
                if (_disposed) return;
                try
                {
                    // Si la pestaña está mostrando otro sitio, no se le envía nada de la Biblioteca.
                    if (LibHost.IsLibraryUrl(_c.Source)) _c.PostWebMessageAsJson(ev.ToJsonString());
                }
                catch { }
            }));
        }
        catch
        {
        }
    }

    private static string Str(JsonObject a, string key)
    {
        try { return a[key]?.GetValue<string>() ?? ""; }
        catch { return ""; }
    }

    private async Task<JsonNode?> Handle(string m, JsonObject a)
    {
        switch (m)
        {
            case "app.info":
                return new JsonObject { ["version"] = "integrada", ["data"] = LibStore.Dir };

            case "store.load":
                return LibStore.Load("biblioteca.dat") is string text ? JsonValue.Create(text) : null;

            case "store.save":
            {
                string data = Str(a, "data");
                if (data.Length == 0 || data.Length > 30_000_000) throw new BridgeError("Datos no válidos.");
                LibStore.Save("biblioteca.dat", data);
                return null;
            }

            // AniList OAuth: token cifrado con DPAPI, nunca se guarda en JavaScript.
            case "anilist.token.save":
            {
                string token = Str(a, "token").Trim();
                if (token.Length < 20) throw new BridgeError("Token OAuth de AniList no válido.");
                LibStore.Save("anilist-token.bin", token);
                return await AniListGraphQl("query{Viewer{id name avatar{medium}}}", new JsonObject(), token);
            }
            case "anilist.disconnect":
                LibStore.Delete("anilist-token.bin");
                return null;
            case "anilist.graphql":
            {
                string query = Str(a, "query");
                var variables = a["variables"] as JsonObject ?? new JsonObject();
                return await AniListGraphQl(query, variables, LibStore.Load("anilist-token.bin"));
            }

            case "net.get":
                return await Fetch(HttpMethod.Get, Str(a, "url"), null, GetHosts);

            case "web.get":
                return await FetchWeb(Str(a, "url"));

            case "web.safeGet":
            {
                var sgRes = await FetchSafe(Str(a, "url"), a["origin"]?.ToString());
                bool sgDiag = false; try { sgDiag = a["diag"]?.GetValue<bool>() ?? false; } catch { }
                if (!sgDiag && sgRes is JsonObject sgObj) sgObj.Remove("raw");
                return sgRes;
            }

            case "diag.save":
            {
                // V75 · Guarda texto de diagnóstico (HTML recibido) en la carpeta de datos y la abre.
                string dgName = System.Text.RegularExpressions.Regex.Replace(Str(a, "name"), @"[^A-Za-z0-9._-]", "_");
                if (dgName.Length == 0 || dgName.Length > 80) throw new BridgeError("Nombre no válido.");
                string dgText = Str(a, "text");
                if (dgText.Length > 12_000_000) dgText = dgText[..12_000_000];
                string dgDir = Path.Combine(LibStore.Dir, "Diagnostico");
                Directory.CreateDirectory(dgDir);
                File.WriteAllText(Path.Combine(dgDir, dgName), dgText, new UTF8Encoding(false));
                bool dgOpen = false; try { dgOpen = a["open"]?.GetValue<bool>() ?? false; } catch { }
                if (dgOpen) Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dgDir + "\"") { UseShellExecute = true });
                return JsonValue.Create(dgDir);
            }

            case "web.post":
                return await FetchWeb(Str(a, "url"), Str(a, "body"));

            case "web.fetch":
            {
                string fu = Str(a, "url"), page = a["page"]?.ToString() ?? fu;
                if (!Uri.TryCreate(fu, UriKind.Absolute, out var fr) || fr.Scheme != Uri.UriSchemeHttps || !IsWebHost(fr.Host) ||
                    !Uri.TryCreate(page, UriKind.Absolute, out var pr) || !IsWebHost(pr.Host))
                    throw new BridgeError("Dirección no permitida: " + fu);
                return await _owner.FetchInPageAsync(pr.AbsoluteUri, fr.AbsoluteUri, false, a["body"]?.ToString());
            }

            case "web.render":
            {
                string ru = Str(a, "url");
                if (!Uri.TryCreate(ru, UriKind.Absolute, out var rr) || rr.Scheme != Uri.UriSchemeHttps || !IsWebHost(rr.Host))
                    throw new BridgeError("Dirección no permitida: " + ru);
                int wait = 9000;
                try { wait = a["wait"]?.GetValue<int>() ?? 9000; } catch { }
                var rendered = await _owner.RenderHtmlAsync(rr.AbsoluteUri, wait);
                if (rendered["res"] is JsonArray seenRes)
                    foreach (var n in seenRes)
                        if (LearnedHosts.Count < 100 && Uri.TryCreate(n?.ToString(), UriKind.Absolute, out var au) && au.Scheme == Uri.UriSchemeHttps && SameSite(au.Host, rr.Host) && (au.AbsolutePath.Contains("/api/") || au.AbsolutePath.Contains("series") || au.AbsolutePath.Contains("chapter")))
                            LearnedHosts.TryAdd(au.Host.ToLowerInvariant(), 0);
                return rendered;
            }

            case "net.post":
                return await Fetch(HttpMethod.Post, Str(a, "url"), Str(a, "body"), PostHosts);

            // ───── Servidores propios ─────
            case "srv.list":
                return LibServers.List();

            case "srv.save":
                return LibServers.Save(a);

            case "srv.delete":
                LibServers.Delete(Str(a, "id"));
                return null;

            case "srv.test":
                return await LibServers.Test(Str(a, "id"));

            case "srv.get":
                return await LibServers.GetText(Str(a, "id"), Str(a, "path"));

            case "srv.opds":
                return await LibServers.Opds(Str(a, "id"), Str(a, "url"));

            // ───── Reglas de detección ─────
            case "rules.list":
                return LibHost.RulesJson();

            case "rules.save":
                LibHost.SaveRules(a["rules"] as JsonArray ?? throw new BridgeError("Reglas no válidas."));
                return null;

            case "rules.test":
                return await _owner.TestRuleAsync(LibHost.ParseRule(a));

            case "det.take":
                return LibHost.TakeDetections();

            // ───── Archivos locales ─────
            case "local.addComic":
            {
                string? path = Str(a, "kind") == "folder"
                    ? PickFolder("Elige la carpeta del manga (imágenes, subcarpetas por capítulo o archivos CBZ/ZIP/PDF)")
                    : PickFile("Manga (*.cbz;*.zip;*.pdf)|*.cbz;*.zip;*.pdf", false)?.FirstOrDefault();
                if (path == null) return null;
                _media.Allow(path);
                return _media.ScanComic(path);
            }

            case "local.scanComic":
            {
                string path = Str(a, "path");
                if (!_media.IsAllowed(path)) throw new BridgeError("Ruta no autorizada.");
                if (!File.Exists(path) && !Directory.Exists(path)) throw new BridgeError("La carpeta o el archivo ya no existe.");
                return _media.ScanComic(path);
            }

            case "local.addVideo":
            {
                if (Str(a, "kind") == "folder")
                {
                    string? dir = PickFolder("Elige la carpeta con los episodios");
                    if (dir == null) return null;
                    _media.Allow(dir);
                    return _media.ScanVideoFolder(dir);
                }

                var files = PickFile("Vídeo (*.mp4;*.m4v;*.webm;*.mkv;*.mov)|*.mp4;*.m4v;*.webm;*.mkv;*.mov", true);
                if (files == null || files.Length == 0) return null;
                string parent = Path.GetDirectoryName(files[0])!;
                _media.Allow(parent);
                return _media.VideoFiles(parent, files);
            }

            case "local.scanVideo":
            {
                string path = Str(a, "path");
                if (!_media.IsAllowed(path)) throw new BridgeError("Ruta no autorizada.");
                if (!Directory.Exists(path)) throw new BridgeError("La carpeta ya no existe.");
                return _media.ScanVideoFolder(path);
            }

            case "open.url":
            {
                bool same = a["same"] is JsonValue sv && sv.TryGetValue<bool>(out var sb) && sb;
                _owner.OpenFromLibrary(Str(a, "url"), same ? _c : null);
                return null;
            }

            case "open.file":
            {
                string? path = LibMedia.FromToken(Str(a, "t"));
                if (path == null || !_media.IsAllowed(path) || !File.Exists(path)) throw new BridgeError("Archivo no disponible.");
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                return null;
            }

            case "dl.chapter":
            {
                var urls = (a["urls"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").ToList() ?? new List<string>();
                _media.StartDownload(Str(a, "manga"), Str(a, "chapter"), urls);
                return null;
            }

            case "dl.list":
                return _media.Downloaded(Str(a, "manga"));

            case "dl.delete":
                _media.DeleteDownload(Str(a, "manga"), Str(a, "chapter"));
                return null;

            case "cache.clear":
                return JsonValue.Create(_media.ClearCache());

            default:
                throw new BridgeError("Método desconocido: " + m);
        }
    }

    /// <summary>V64: consulta pasiva para matching. Solo HTML, sin WebView, JS, imágenes, anuncios ni iframes.
    /// No sigue redirecciones a dominios distintos ni acepta contenido ejecutable/binario.</summary>
    private static async Task<JsonNode> FetchSafe(string url, string? origin)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !IsWebHost(u.Host))
            throw new BridgeError("Dirección no permitida: " + url);
        Uri? allowed = null;
        if (origin != null && Uri.TryCreate(origin, UriKind.Absolute, out var o) && IsWebHost(o.Host)) allowed = o;
        if (allowed != null && !SameSite(u.Host, allowed.Host)) throw new BridgeError("Redirección sospechosa bloqueada");

        using var req = new HttpRequestMessage(HttpMethod.Get, u);
        req.Headers.TryAddWithoutValidation("User-Agent", BrowserUA);
        req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml;q=0.9");
        req.Headers.TryAddWithoutValidation("Accept-Language", "es-ES,es;q=0.9,en;q=0.5");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "document");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "navigate");
        HttpResponseMessage resp = await LibNet.SendNoRedirectAsync(req);
        try
        {
            int redirects = 0;
            while ((int)resp.StatusCode is >= 300 and < 400)
            {
                if (++redirects > 3) throw new BridgeError("Demasiadas redirecciones bloqueadas");
                var loc = resp.Headers.Location;
                if (loc == null) break;
                var next = loc.IsAbsoluteUri ? loc : new Uri(u, loc);
                if (next.Scheme != Uri.UriSchemeHttps || !IsWebHost(next.Host) || !SameSite(next.Host, u.Host))
                    throw new BridgeError("Redirección sospechosa bloqueada");
                u = next;
                using var nextReq = new HttpRequestMessage(HttpMethod.Get, u);
                nextReq.Headers.TryAddWithoutValidation("User-Agent", BrowserUA);
                nextReq.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml;q=0.9");
                nextReq.Headers.TryAddWithoutValidation("Accept-Language", "es-ES,es;q=0.9,en;q=0.5");
                resp.Dispose();
                resp = await LibNet.SendNoRedirectAsync(nextReq);
            }
            string ct = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (!ct.Contains("html", StringComparison.OrdinalIgnoreCase) && ct.Length > 0)
                throw new BridgeError("Contenido no HTML bloqueado");
            string body = await resp.Content.ReadAsStringAsync();
            return SanitizeHtml(resp, body, u);
        }
        finally
        {
            resp.Dispose();
        }
    }

    private static readonly HashSet<string> MultiPartTlds = new(StringComparer.OrdinalIgnoreCase)
    {
        "co.uk", "org.uk", "ac.uk", "com.br", "com.mx", "com.ar", "com.es", "com.co", "com.pe", "com.au", "co.jp", "ne.jp", "or.at"
    };

    private static bool SameSite(string a, string b)
    {
        static string Root(string h)
        {
            var p = h.ToLowerInvariant().Split('.');
            if (p.Length >= 3 && MultiPartTlds.Contains(p[^2] + "." + p[^1]))
                return p[^3] + "." + p[^2] + "." + p[^1];
            return p.Length >= 2 ? p[^2] + "." + p[^1] : h.ToLowerInvariant();
        }
        return Root(a) == Root(b);
    }

    private static JsonNode SanitizeHtml(HttpResponseMessage resp, string html, Uri final)
    {
        if (html.Length > 5_000_000) html = html[..5_000_000];
        string raw = html;
        // V75 · El contenido de los scripts en línea se devuelve SOLO como texto de datos (nunca se ejecuta):
        // algunos sitios (JKAnime) entregan el listado de series dentro de un script.
        var scripts = new JsonArray();
        int total = 0;
        foreach (System.Text.RegularExpressions.Match sm in System.Text.RegularExpressions.Regex.Matches(html, @"<script\b(?![^>]*\bsrc\s*=)[^>]*>([\s\S]*?)</script\s*>", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            string code = sm.Groups[1].Value;
            if (code.Length < 40 || total + code.Length > 3_000_000) continue;
            total += code.Length;
            scripts.Add(code);
        }
        // Remove executable / embedded / tracked content before it reaches the UI parser.
        html = System.Text.RegularExpressions.Regex.Replace(html, @"<script\b[^>]*>[\s\S]*?</script\s*>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        html = System.Text.RegularExpressions.Regex.Replace(html, @"<(iframe|object|embed|video|audio|source|link)\b[^>]*>[\s\S]*?</\1\s*>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        html = System.Text.RegularExpressions.Regex.Replace(html, @"<(iframe|object|embed|video|audio|source|link)\b[^>]*/?>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        html = System.Text.RegularExpressions.Regex.Replace(html, "\\son[a-z]+\\s*=\\s*([\'\"]).*?\\1", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        html = System.Text.RegularExpressions.Regex.Replace(html, "(https?:)?//[^\'\"\\s>]*(doubleclick|googlesyndication|adservice|popads|onclicka|histats|analytics|facebook\\.net)[^\'\"\\s<]*", "about:blank", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return new JsonObject { ["status"] = (int)resp.StatusCode, ["body"] = html, ["url"] = final.AbsoluteUri, ["scripts"] = scripts, ["raw"] = raw };
    }

    private static async Task<JsonNode> FetchWeb(string url, string? postBody = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !IsWebHost(u.Host))
            throw new BridgeError("Dirección no permitida: " + url);
        using var req = new HttpRequestMessage(postBody != null ? HttpMethod.Post : HttpMethod.Get, u);
        if (postBody != null)
        {
            req.Content = new StringContent(postBody, Encoding.UTF8, "application/x-www-form-urlencoded");
            req.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
        }
        req.Headers.TryAddWithoutValidation("User-Agent", BrowserUA);
        req.Headers.TryAddWithoutValidation("Accept", "application/json,text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        req.Headers.TryAddWithoutValidation("Accept-Language", "es-ES,es;q=0.9,en;q=0.6");
        req.Headers.TryAddWithoutValidation("Referer", u.Scheme + "://" + u.Host + "/");
        using var resp = await LibNet.SendAsync(req);
        string text = await resp.Content.ReadAsStringAsync();
        string final = resp.RequestMessage?.RequestUri?.AbsoluteUri ?? u.AbsoluteUri;
        return new JsonObject { ["status"] = (int)resp.StatusCode, ["body"] = text, ["url"] = final };
    }

    private static async Task<JsonNode> Fetch(HttpMethod method, string url, string? body, string[] hosts)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps ||
            !hosts.Contains(u.Host, StringComparer.OrdinalIgnoreCase))
            throw new BridgeError("Dirección no permitida: " + url);

        using var req = new HttpRequestMessage(method, u);
        req.Headers.Accept.ParseAdd("application/json");
        if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using var resp = await LibNet.SendAsync(req);
        string text = await resp.Content.ReadAsStringAsync();
        return new JsonObject { ["status"] = (int)resp.StatusCode, ["body"] = text };
    }

    private static async Task<JsonNode> AniListGraphQl(string query, JsonObject variables, string? token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://graphql.anilist.co");
        req.Headers.TryAddWithoutValidation("User-Agent", "ZhaitosBrowser/147");
        if (!string.IsNullOrWhiteSpace(token))
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var payload = new JsonObject { ["query"] = query, ["variables"] = variables.DeepClone() };
        req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await LibNet.SendAsync(req);
        string text = await response.Content.ReadAsStringAsync();
        JsonNode root;
        try { root = JsonNode.Parse(text) ?? new JsonObject(); } catch { throw new BridgeError("AniList devolvió una respuesta no válida."); }
        var errors = root["errors"] as JsonArray;
        if (!response.IsSuccessStatusCode || errors != null)
            throw new BridgeError("AniList: " + (errors?[0]?["message"]?.ToString() ?? ("HTTP " + (int)response.StatusCode)));
        return root["data"]?.DeepClone() ?? new JsonObject();
    }

    private string? PickFolder(string title)
    {
        using var dlg = new FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, ShowNewFolderButton = false };
        return dlg.ShowDialog(_owner) == DialogResult.OK ? dlg.SelectedPath : null;
    }

    private string[]? PickFile(string filter, bool multi)
    {
        using var dlg = new OpenFileDialog { Filter = filter, Multiselect = multi, Title = "Zhaid Biblioteca" };
        return dlg.ShowDialog(_owner) == DialogResult.OK ? dlg.FileNames : null;
    }
}

/// <summary>Biblioteca, progreso y servidores guardados cifrados con DPAPI (cuenta actual de Windows).</summary>
internal static class LibStore
{
    private static readonly byte[] Entropy = SHA256.HashData(Encoding.UTF8.GetBytes("ZhaidBiblioteca.Store.v1"));
    private static readonly object Gate = new();

    public static string Dir => Path.Combine(Paths.Data, "Library");

    public static string? Load(string name)
    {
        string path = Path.Combine(Dir, name);
        lock (Gate)
        {
            foreach (var f in new[] { path, path + ".bak" })
            {
                try
                {
                    if (!File.Exists(f)) continue;
                    byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(f), Entropy, DataProtectionScope.CurrentUser);
                    return Encoding.UTF8.GetString(plain);
                }
                catch (Exception ex)
                {
                    Program.Log(ex);
                }
            }
        }
        return null;
    }

    public static void Delete(string name)
    {
        lock (Gate)
        {
            string path = Path.Combine(Dir, name);
            foreach (var f in new[] { path, path + ".bak", path + ".tmp" }) try { if (File.Exists(f)) File.Delete(f); } catch { }
        }
    }

    public static void Save(string name, string text)
    {
        Directory.CreateDirectory(Dir);
        string path = Path.Combine(Dir, name);
        string tmp = path + ".tmp";
        lock (Gate)
        {
            File.WriteAllBytes(tmp, ProtectedData.Protect(Encoding.UTF8.GetBytes(text), Entropy, DataProtectionScope.CurrentUser));
            if (File.Exists(path)) File.Replace(tmp, path, path + ".bak", true);
            else File.Move(tmp, path);
        }
    }

    /// <summary>Trae los datos de la Zhaid Biblioteca independiente (si existía) a la carpeta del navegador.</summary>
    public static void MigrateOld()
    {
        try
        {
            string old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZhaidBiblioteca");
            if (!Directory.Exists(old)) return;

            Directory.CreateDirectory(Dir);
            foreach (var f in new[] { "biblioteca.dat", "biblioteca.dat.bak", "rutas.dat", "rutas.dat.bak" })
            {
                string from = Path.Combine(old, f), to = Path.Combine(Dir, f);
                if (File.Exists(from) && !File.Exists(to)) File.Copy(from, to);
            }

            string dls = Path.Combine(old, "Descargas"), newDls = Path.Combine(Dir, "Descargas");
            if (Directory.Exists(dls) && !Directory.Exists(newDls)) Directory.Move(dls, newDls);
        }
        catch (Exception ex)
        {
            Program.Log(ex);
        }
    }
}
