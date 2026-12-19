// Zhaid Biblioteca (integrada) - Servidores propios: Komga, Jellyfin y catálogos OPDS (Kavita, Komga, Calibre-Web...).
// Las credenciales se guardan cifradas con DPAPI y NUNCA se devuelven a la interfaz.
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace ZhaidBrowser;

internal sealed class ServerCfg
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public string User { get; set; } = "";
    public string Secret { get; set; } = "";

    public Uri? BaseUri => Uri.TryCreate(BaseUrl.Trim(), UriKind.Absolute, out var u) ? u : null;

    public bool SameOrigin(Uri u)
    {
        var b = BaseUri;
        return b != null && u.Scheme == b.Scheme && u.Host.Equals(b.Host, StringComparison.OrdinalIgnoreCase) && u.Port == b.Port;
    }

    /// <summary>Convierte una ruta ("/api/v1/...") o una dirección absoluta en una URL permitida (solo este servidor, solo lectura).</summary>
    public bool TryResolve(string? target, out Uri uri)
    {
        uri = null!;
        var b = BaseUri;
        if (b == null || string.IsNullOrWhiteSpace(target) || target.Contains("..") || target.Length > 4000) return false;

        if (target.StartsWith("/"))
        {
            string root = b.AbsoluteUri.TrimEnd('/');
            if (Type == "opds" || Type == "komga" || Type == "jellyfin")
            {
                // Los servidores bajo una ruta (proxy inverso) conservan esa ruta; el resto usa solo el origen.
                string prefix = b.AbsolutePath.TrimEnd('/');
                if (prefix.Length > 0 && target.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
                    root = b.GetLeftPart(UriPartial.Authority);
            }
            return Uri.TryCreate(root + target, UriKind.Absolute, out uri) && SameOrigin(uri);
        }

        return Uri.TryCreate(target, UriKind.Absolute, out uri) && SameOrigin(uri);
    }

    public void Apply(HttpRequestMessage req)
    {
        if (Type == "jellyfin")
        {
            if (Secret.Length > 0) req.Headers.TryAddWithoutValidation("X-Emby-Token", Secret);
        }
        else if (User.Length > 0)
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(User + ":" + Secret)));
        }
        else if (Secret.Length > 0)
        {
            req.Headers.TryAddWithoutValidation("X-API-Key", Secret);
        }
    }
}

internal static class LibServers
{
    private static readonly object Gate = new();
    private static List<ServerCfg>? _all;
    private static readonly string[] Types = { "komga", "jellyfin", "opds" };

    private static List<ServerCfg> All()
    {
        lock (Gate)
        {
            if (_all != null) return _all;
            try
            {
                _all = LibStore.Load("servidores.dat") is string json
                    ? JsonSerializer.Deserialize<List<ServerCfg>>(json) ?? new List<ServerCfg>()
                    : new List<ServerCfg>();
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                _all = new List<ServerCfg>();
            }
            return _all;
        }
    }

    private static void Persist() => LibStore.Save("servidores.dat", JsonSerializer.Serialize(All()));

    public static ServerCfg? Get(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        lock (Gate) return All().FirstOrDefault(s => s.Id == id);
    }

    public static JsonArray List()
    {
        var arr = new JsonArray();
        lock (Gate)
        {
            foreach (var s in All())
                arr.Add(new JsonObject
                {
                    ["id"] = s.Id, ["name"] = s.Name, ["type"] = s.Type, ["baseUrl"] = s.BaseUrl,
                    ["user"] = s.User, ["hasSecret"] = s.Secret.Length > 0
                });
        }
        return arr;
    }

    public static string Save(JsonObject a)
    {
        string Str(string k) { try { return a[k]?.GetValue<string>()?.Trim() ?? ""; } catch { return ""; } }

        string id = Str("id"), name = Str("name"), type = Str("type"), url = Str("baseUrl"), user = Str("user"), secret = Str("secret");
        if (name.Length == 0 || name.Length > 40) throw new BridgeError("Pon un nombre (máximo 40 caracteres).");
        if (!Types.Contains(type)) throw new BridgeError("Tipo de servidor no válido.");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
            throw new BridgeError("La dirección debe empezar por http:// o https://");
        if (user.Length > 200 || secret.Length > 500) throw new BridgeError("Usuario o clave demasiado largos.");

        lock (Gate)
        {
            var list = All();
            var cur = id.Length > 0 ? list.FirstOrDefault(s => s.Id == id) : null;
            if (cur == null)
            {
                if (list.Count >= 30) throw new BridgeError("Máximo 30 servidores.");
                cur = new ServerCfg { Id = Guid.NewGuid().ToString("N")[..12] };
                list.Add(cur);
            }
            cur.Name = name;
            cur.Type = type;
            cur.BaseUrl = url;
            cur.User = user;
            if (secret.Length > 0) cur.Secret = secret;
            Persist();
            return cur.Id;
        }
    }

    public static void Delete(string id)
    {
        lock (Gate)
        {
            All().RemoveAll(s => s.Id == id);
            Persist();
        }
    }

    // ───────────── Peticiones ─────────────

    public static async Task<JsonObject> GetText(string id, string target)
    {
        var s = Get(id) ?? throw new BridgeError("Servidor no encontrado.");
        if (!s.TryResolve(target, out var uri)) throw new BridgeError("Ruta no permitida.");

        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        s.Apply(req);
        req.Headers.Accept.ParseAdd("application/json, application/atom+xml, application/xml, */*");
        using var resp = await SendSameOriginAsync(s, req).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        return new JsonObject { ["status"] = (int)resp.StatusCode, ["body"] = body };
    }

    private static async Task<HttpResponseMessage> SendSameOriginAsync(ServerCfg s, HttpRequestMessage first)
    {
        var curUri = first.RequestUri!;
        var resp = await LibNet.SendNoRedirectAsync(first).ConfigureAwait(false);
        int hops = 0;
        while ((int)resp.StatusCode is >= 300 and < 400 && hops++ < 3)
        {
            var loc = resp.Headers.Location;
            if (loc == null) break;
            var next = loc.IsAbsoluteUri ? loc : new Uri(curUri, loc);
            if (!s.SameOrigin(next))
            {
                resp.Dispose();
                throw new BridgeError("Redirección fuera del servidor configurado bloqueada.");
            }
            curUri = next;
            using var nextReq = new HttpRequestMessage(HttpMethod.Get, next);
            s.Apply(nextReq);
            if (first.Headers.Accept.Count > 0)
                foreach (var a in first.Headers.Accept) nextReq.Headers.Accept.Add(a);
            resp.Dispose();
            resp = await LibNet.SendNoRedirectAsync(nextReq).ConfigureAwait(false);
        }
        return resp;
    }

    public static async Task<string> Test(string id)
    {
        var s = Get(id) ?? throw new BridgeError("Servidor no encontrado.");
        string path = s.Type switch
        {
            "komga" => "/api/v1/series?size=1",
            "jellyfin" => "/Items?Limit=1&Recursive=true&IncludeItemTypes=Series",
            _ => s.BaseUri!.AbsoluteUri
        };
        var r = await GetText(id, path);
        int status = r["status"]!.GetValue<int>();
        if (status == 401 || status == 403) return "El servidor responde pero rechaza el usuario o la clave (" + status + ").";
        if (status >= 400) return "El servidor respondió con el error " + status + ".";
        return "Conexión correcta.";
    }

    // ───────────── OPDS ─────────────

    private static string Abs(Uri feed, string? href)
    {
        if (string.IsNullOrWhiteSpace(href)) return "";
        string tmp = href.Replace("{pageNumber}", "__PN__");
        return Uri.TryCreate(feed, tmp, out var u) ? u.AbsoluteUri.Replace("__PN__", "{pageNumber}") : "";
    }

    public static async Task<JsonObject> Opds(string id, string? url)
    {
        var s = Get(id) ?? throw new BridgeError("Servidor no encontrado.");
        Uri feed;
        if (string.IsNullOrEmpty(url)) feed = s.BaseUri ?? throw new BridgeError("Dirección no válida.");
        else if (!s.TryResolve(url, out feed)) throw new BridgeError("Dirección fuera del servidor configurado.");

        using var req = new HttpRequestMessage(HttpMethod.Get, feed);
        s.Apply(req);
        req.Headers.Accept.ParseAdd("application/atom+xml, application/xml, text/xml");
        using var resp = await SendSameOriginAsync(s, req).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new BridgeError("El catálogo respondió con el error " + (int)resp.StatusCode + ".");
        string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

        XDocument doc;
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            doc = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            throw new BridgeError("La dirección no es un catálogo OPDS válido.");
        }

        XNamespace atom = "http://www.w3.org/2005/Atom";
        XNamespace pse = "http://vaemendis.net/opds-pse/ns";
        var root = doc.Root ?? throw new BridgeError("Catálogo vacío.");

        string? next = null, search = null;
        foreach (var l in root.Elements(atom + "link"))
        {
            string rel = (string?)l.Attribute("rel") ?? "";
            string href = Abs(feed, (string?)l.Attribute("href"));
            if (href.Length == 0) continue;
            if (rel == "next") next = href;
            else if (rel == "search" && href.Contains("{searchTerms}")) search = href;
        }

        var entries = new JsonArray();
        foreach (var e in root.Elements(atom + "entry").Take(500))
        {
            string? nav = null, cover = null, acq = null, acqType = null, pseTpl = null;
            int pseCount = 0;
            foreach (var l in e.Elements(atom + "link"))
            {
                string rel = (string?)l.Attribute("rel") ?? "";
                string type = (string?)l.Attribute("type") ?? "";
                string href = Abs(feed, (string?)l.Attribute("href"));
                if (href.Length == 0) continue;

                if (rel.Contains("opds-pse/stream") || rel.Contains("opds-pse/page"))
                {
                    pseTpl = href;
                    int.TryParse((string?)l.Attribute(pse + "count"), out pseCount);
                }
                else if (rel.StartsWith("http://opds-spec.org/acquisition")) { acq ??= href; acqType ??= type; }
                else if (rel.Contains("image") || rel.Contains("thumbnail")) { if (cover == null || rel.Contains("thumbnail")) cover = href; }
                else if (type.Contains("atom+xml") && (rel == "subsection" || rel == "" || rel.StartsWith("http://opds-spec.org/sort") ||
                                                       rel.StartsWith("http://opds-spec.org/crawlable") || rel == "alternate")) nav ??= href;
            }

            var item = new JsonObject
            {
                ["id"] = (string?)e.Element(atom + "id") ?? "",
                ["title"] = (string?)e.Element(atom + "title") ?? "Sin título",
                ["summary"] = ((string?)e.Element(atom + "summary") ?? (string?)e.Element(atom + "content") ?? "").Trim(),
                ["cover"] = cover != null && s.TryResolve(cover, out var cu) ? cu.AbsoluteUri : null,
                ["nav"] = nav != null && s.TryResolve(nav, out var nu) ? nu.AbsoluteUri : null,
                ["acq"] = acq,
                ["acqType"] = acqType
            };
            if (pseTpl != null && pseCount > 0 && s.TryResolve(pseTpl.Replace("{pageNumber}", "0"), out _))
                item["pse"] = new JsonObject { ["tpl"] = pseTpl, ["count"] = pseCount };
            entries.Add(item);
        }

        return new JsonObject
        {
            ["title"] = (string?)root.Element(atom + "title") ?? "",
            ["url"] = feed.AbsoluteUri,
            ["next"] = next,
            ["search"] = search,
            ["entries"] = entries
        };
    }
}
