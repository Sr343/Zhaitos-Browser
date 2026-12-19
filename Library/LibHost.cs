// Zhaid Biblioteca (integrada) - Alojamiento dentro del navegador, reglas de detección y cola de progreso.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;

namespace ZhaidBrowser;

internal static class LibHost
{
    public const string Host = "library.zhaid";
    public const string Url = "https://library.zhaid/index.html";

    private static readonly object QueueGate = new();
    private static bool _migrated;

    public static readonly List<LibBridge> Bridges = new();

    public static string Folder => Path.Combine(AppContext.BaseDirectory, "Library", "app");

    public static bool IsLibraryUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        u.Host.Equals(Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>Convierte una pestaña en la Biblioteca: carpeta de la interfaz + puente + servidor de imágenes/vídeo.</summary>
    public static void Attach(BrowserForm owner, BrowserTab tab)
    {
        if (tab.Lib != null) return;
        var c = tab.View.CoreWebView2;
        if (c == null) return;

        if (!_migrated)
        {
            _migrated = true;
            LibStore.MigrateOld();
        }

        if (!File.Exists(Path.Combine(Folder, "index.html")))
            throw new FileNotFoundException("Falta la carpeta de la Biblioteca: " + Folder);

        c.SetVirtualHostNameToFolderMapping(Host, Folder, CoreWebView2HostResourceAccessKind.DenyCors);
        var lib = new LibBridge(owner, c, new LibMedia(c));
        tab.Lib = lib;
        lock (Bridges) Bridges.Add(lib);
    }

    public static void NotifyDetections()
    {
        LibBridge[] list;
        lock (Bridges) list = Bridges.ToArray();
        foreach (var b in list) b.Emit(new JsonObject { ["ev"] = "det" });
    }

    // ───────────── Reglas de detección (definidas por el usuario) ─────────────

    private static readonly string[] Kinds = { "anime", "donghua", "manga" };

    public static JsonArray RulesJson()
    {
        var arr = new JsonArray();
        foreach (var r in Shared.Settings.ProviderRules)
            arr.Add(new JsonObject
            {
                ["id"] = r.Id, ["name"] = r.Name, ["domain"] = r.Domain, ["kind"] = r.Kind,
                ["titleSel"] = r.TitleSel, ["numberSel"] = r.NumberSel, ["numberRegex"] = r.NumberRegex,
                ["auto"] = r.Auto, ["enabled"] = r.Enabled
            });
        return arr;
    }

    public static SiteRule ParseRule(JsonObject o)
    {
        string S(string k, int max)
        {
            try
            {
                string v = o[k]?.GetValue<string>()?.Trim() ?? "";
                if (v.Length > max) throw new BridgeError($"El campo «{k}» es demasiado largo.");
                return v;
            }
            catch (InvalidOperationException)
            {
                return "";
            }
        }

        bool B(string k, bool def)
        {
            try { return o[k]?.GetValue<bool>() ?? def; }
            catch (InvalidOperationException) { return def; }
        }

        var r = new SiteRule
        {
            Id = S("id", 40), Name = S("name", 40), Kind = S("kind", 10).ToLowerInvariant(),
            Domain = S("domain", 120).ToLowerInvariant().Replace("https://", "").Replace("http://", "").Replace("www.", "").Trim('/'),
            TitleSel = S("titleSel", 200), NumberSel = S("numberSel", 200), NumberRegex = S("numberRegex", 100),
            Auto = B("auto", false), Enabled = B("enabled", true)
        };

        int slash = r.Domain.IndexOf('/');
        if (slash > 0) r.Domain = r.Domain[..slash];

        if (r.Name.Length == 0) throw new BridgeError("Ponle un nombre a la regla.");
        if (!Regex.IsMatch(r.Domain, @"^[a-z0-9-]+(\.[a-z0-9-]+)+$")) throw new BridgeError("El dominio no es válido (por ejemplo: misitio.com).");
        if (!Kinds.Contains(r.Kind)) throw new BridgeError("Tipo no válido.");
        if (r.TitleSel.Length == 0) throw new BridgeError("Falta el selector CSS del título.");
        if (r.TitleSel.Contains('<') || r.NumberSel.Contains('<')) throw new BridgeError("Selector no válido.");
        if (r.NumberRegex.Length > 0)
        {
            try { _ = new Regex(r.NumberRegex, RegexOptions.None, TimeSpan.FromMilliseconds(200)); }
            catch (ArgumentException) { throw new BridgeError("La expresión del número no es válida."); }
        }
        if (r.Id.Length == 0) r.Id = Guid.NewGuid().ToString("N")[..10];
        return r;
    }

    public static void SaveRules(JsonArray arr)
    {
        if (arr.Count > 60) throw new BridgeError("Máximo 60 reglas.");
        var list = new List<SiteRule>();
        foreach (var n in arr)
            if (n is JsonObject o) list.Add(ParseRule(o));

        Shared.Settings.ProviderRules = list;
        Store.Save("settings.json", Shared.Settings);
        foreach (var w in Shared.Windows.ToList()) _ = w.RefreshDetectors();
    }

    /// <summary>Extrae título y número con los selectores indicados. Solo lee texto de la página abierta.</summary>
    private const string ExtractJs = """
        const zbExtract = (rule) => {
          const read = (sel) => {
            if (!sel) return '';
            try {
              const el = document.querySelector(sel);
              return el ? (el.getAttribute('content') || el.innerText || el.textContent || '').trim() : '';
            } catch (e) { return ''; }
          };
          const title = read(rule.t).replace(/\s+/g, ' ').slice(0, 200);
          let numText = read(rule.n);
          const fromPath = !numText;
          if (fromPath) { try { numText = decodeURIComponent(location.pathname); } catch (e) { numText = location.pathname; } }
          const rx = rule.x || (fromPath ? '(\\d+(?:[.,]\\d+)?)(?!.*\\d)' : '(\\d+(?:[.,]\\d+)?)');
          let number = '';
          try { const m = new RegExp(rx).exec(numText); if (m) number = (m[1] || m[0]).replace(',', '.'); } catch (e) {}
          return { title: title, number: number };
        };
        """;

    private const string DetectorJs = """
        (() => {
          if (window.top !== window) return;
          const RULES = __RULES__;
          const host = location.hostname.toLowerCase();
          const rule = RULES.find(r => host === r.d || host.endsWith('.' + r.d));
          if (!rule) return;
          __EXTRACT__
          let last = '';
          const run = () => {
            const r = zbExtract(rule);
            if (!r.title || !r.number) return;
            const key = r.title + '|' + r.number + '|' + location.pathname;
            if (key === last) return;
            last = key;
            window.chrome.webview.postMessage({ kind: 'zb-detect', rule: rule.i, title: r.title, number: r.number });
          };
          const start = () => { setTimeout(run, 1500); setTimeout(run, 5000); };
          if (document.readyState === 'complete') start(); else window.addEventListener('load', start);
        })();
        """;

    private static object RuleForScript(SiteRule r) => new { i = r.Id, d = r.Domain, t = r.TitleSel, n = r.NumberSel, x = r.NumberRegex };

    /// <summary>Script que se inyecta en las páginas. Devuelve null si no hay reglas activas.</summary>
    public static string? DetectorScript()
    {
        var rules = Shared.Settings.ProviderRules.Where(r => r.Enabled).Select(RuleForScript).ToList();
        if (rules.Count == 0) return null;
        return DetectorJs.Replace("__RULES__", JsonSerializer.Serialize(rules)).Replace("__EXTRACT__", ExtractJs);
    }

    public static string TestScript(SiteRule r) =>
        "(() => {" + ExtractJs + " const r = zbExtract(" + JsonSerializer.Serialize(RuleForScript(r)) +
        "); return { title: r.title, number: r.number, url: location.href, pageTitle: document.title }; })()";

    /// <summary>Procesa un aviso de la página. Solo vale si viene de un dominio que tiene una regla activa.</summary>
    public static bool TryHandleDetect(BrowserForm owner, string json, string source)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o || o["kind"]?.GetValue<string>() != "zb-detect") return false;
            if (!Uri.TryCreate(source, UriKind.Absolute, out var src)) return true;

            string id = o["rule"]?.GetValue<string>() ?? "";
            var rule = Shared.Settings.ProviderRules.FirstOrDefault(r => r.Id == id && r.Enabled);
            string host = src.Host.ToLowerInvariant();
            if (rule == null || !(host == rule.Domain || host.EndsWith("." + rule.Domain))) return true;

            string title = Regex.Replace(o["title"]?.GetValue<string>() ?? "", @"\s+", " ").Trim();
            string number = (o["number"]?.GetValue<string>() ?? "").Trim();
            if (title.Length == 0 || title.Length > 200) return true;
            if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || n <= 0 || n >= 100000) return true;

            owner.OnDetected(rule, title, n.ToString("0.##", CultureInfo.InvariantCulture), src.AbsoluteUri);
        }
        catch
        {
            return false;
        }
        return true;
    }

    // ───────────── Cola de detecciones confirmadas ─────────────

    private static JsonArray ReadQueue()
    {
        try
        {
            if (LibStore.Load("detecciones.dat") is string t && JsonNode.Parse(t) is JsonArray a) return a;
        }
        catch
        {
        }
        return new JsonArray();
    }

    public static void Confirm(SiteRule rule, string title, string number, string url)
    {
        lock (QueueGate)
        {
            var arr = ReadQueue();
            arr.Add(new JsonObject
            {
                ["kind"] = rule.Kind, ["title"] = title, ["number"] = number, ["url"] = url,
                ["site"] = rule.Name, ["at"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            });
            while (arr.Count > 200) arr.RemoveAt(0);
            LibStore.Save("detecciones.dat", arr.ToJsonString());
        }
        NotifyDetections();
    }

    public static JsonArray TakeDetections()
    {
        lock (QueueGate)
        {
            var arr = ReadQueue();
            if (arr.Count > 0) LibStore.Save("detecciones.dat", "[]");
            return arr;
        }
    }
}
