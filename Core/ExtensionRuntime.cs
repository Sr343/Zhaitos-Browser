// Zhaitos Browser V135 - Capa de compatibilidad de extensiones (Add-ons Compat Layer).
// 1) Todas las páginas de extensión se abren en el MISMO perfil WebView2 donde se instalan ("Principal").
// 2) Mapa persistente ID de extensión -> carpeta instalada (los nombres __MSG_x__ ya no rompen la búsqueda).
// 3) Prueba real en vivo: consulta las APIs chrome.* desde el contexto de la propia extensión.
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ZhaidBrowser;

internal sealed class ExtensionProbe
{
    public bool Chrome { get; set; }
    public string RuntimeId { get; set; } = "";
    public bool Storage { get; set; }
    public bool Tabs { get; set; }
    public int TabCount { get; set; } = -1;
    public bool Proxy { get; set; }
    public string ProxyControl { get; set; } = "";
    public bool WebRequest { get; set; }
    public bool AuthRequired { get; set; }
    public bool DeclarativeNetRequest { get; set; }
    public bool Scripting { get; set; }
    public bool Action { get; set; }
    public bool SidePanel { get; set; }
    public bool Notifications { get; set; }
    public string Worker { get; set; } = "sin probar";
    public int TextLength { get; set; }
    public int Nodes { get; set; }
    public string Page { get; set; } = "";
    public DateTime When { get; set; } = DateTime.Now;
}

internal static class ExtensionRuntime
{
    public const string MainProfile = "Principal";
    private static readonly object Gate = new();
    private static readonly SemaphoreSlim ProfileInitGate = new(1, 1);
    private static Form? _profileHost;
    private static WebView2? _profileWeb;
    private static string MapFile => Path.Combine(Paths.UserExtensions, "extensions-map.json");
    private static string ProbeFile => Path.Combine(Paths.UserExtensions, "runtime-probes.json");

    // ───────────── Perfil correcto ─────────────

    /// <summary>Inicializa un WebView2 en el perfil "Principal" (el mismo de las pestañas normales y de las extensiones).</summary>
    public static async Task AttachToMainProfileAsync(WebView2 web, bool persistentOwner = false)
    {
        var env = await EngineHost.GetAsync();
        if (web.IsDisposed) throw new ObjectDisposedException(nameof(web));
        var options = env.CreateCoreWebView2ControllerOptions();
        options.ProfileName = MainProfile;
        options.IsInPrivateModeEnabled = false;
        await web.EnsureCoreWebView2Async(env, options);
        if (web.IsDisposed || web.CoreWebView2 == null)
            throw new ObjectDisposedException(nameof(web), "El control WebView2 se cerró durante su inicialización.");
        ExtensionManager.AttachProfile(web.CoreWebView2.Profile, persistentOwner);
    }

    /// <summary>
    /// V140: mantiene vivo un WebView2 invisible durante toda la aplicación.
    /// Así el perfil de extensiones no depende de una pestaña o ventana temporal.
    /// </summary>
    public static async Task EnsureProfileAsync(Control host)
    {
        if (ExtensionManager.HasPersistentProfile) return;
        await ProfileInitGate.WaitAsync();
        try
        {
            if (ExtensionManager.HasPersistentProfile) return;

            if (_profileWeb is { IsDisposed: false, CoreWebView2: not null })
            {
                try
                {
                    ExtensionManager.AttachProfile(_profileWeb.CoreWebView2.Profile, persistentOwner: true);
                    if (ExtensionManager.HasPersistentProfile) return;
                }
                catch (Exception ex)
                {
                    Program.Log(ex);
                }
            }

            DisposeProfileHost();
            ExtensionManager.InvalidateProfile();

            _profileHost = new Form
            {
                ShowInTaskbar = false,
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.Manual,
                Location = new Point(-32000, -32000),
                Size = new Size(2, 2),
                Opacity = 0
            };
            _profileWeb = new WebView2
            {
                Dock = DockStyle.Fill,
                Visible = false,
                TabStop = false,
                DefaultBackgroundColor = Color.Black
            };
            _profileHost.Controls.Add(_profileWeb);
            _profileHost.Show();
            _profileHost.Hide();

            await AttachToMainProfileAsync(_profileWeb, persistentOwner: true);
            _profileWeb.CoreWebView2.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited)
                    ExtensionManager.InvalidateProfile();
            };
        }
        catch (Exception ex)
        {
            ExtensionManager.InvalidateProfile();
            DisposeProfileHost();
            Program.Log(ex);
            throw;
        }
        finally
        {
            ProfileInitGate.Release();
        }
    }

    public static void ShutdownProfile()
    {
        ExtensionManager.InvalidateProfile();
        DisposeProfileHost();
    }

    private static void DisposeProfileHost()
    {
        try { _profileWeb?.Dispose(); } catch { }
        try { _profileHost?.Dispose(); } catch { }
        _profileWeb = null;
        _profileHost = null;
    }

    // ───────────── Mapa ID -> carpeta ─────────────

    public static void Remember(string id, string folder)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(folder)) return;
        lock (Gate)
        {
            var map = ReadMap();
            map[id] = Path.GetFullPath(folder);
            WriteJson(MapFile, map);
        }
    }

    public static void Forget(string id)
    {
        lock (Gate)
        {
            var map = ReadMap(); if (map.Remove(id)) WriteJson(MapFile, map);
            var probes = ReadProbes(); if (probes.Remove(id)) WriteJson(ProbeFile, probes);
        }
    }

    public static string? FolderFor(string id)
    {
        lock (Gate)
        {
            var map = ReadMap();
            return map.TryGetValue(id, out var f) && File.Exists(Path.Combine(f, "manifest.json")) ? f : null;
        }
    }

    private static Dictionary<string, string> ReadMap()
    {
        try
        {
            if (File.Exists(MapFile))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(MapFile));
                if (d != null) return new(d, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex) { Program.Log(ex); }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    // ───────────── Nombres localizados (__MSG_appName__) ─────────────

    public static string ResolveName(string folder, string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !raw.StartsWith("__MSG_", StringComparison.Ordinal) || !raw.EndsWith("__", StringComparison.Ordinal)) return raw;
        string key = raw.Substring(6, raw.Length - 8);
        string locales = Path.Combine(folder, "_locales");
        if (!Directory.Exists(locales)) return raw;
        var candidates = new List<string> { "es", "es_419", "en", "en_US" };
        try
        {
            using var m = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
            if (m.RootElement.TryGetProperty("default_locale", out var dl) && dl.ValueKind == JsonValueKind.String) candidates.Add(dl.GetString() ?? "");
        }
        catch { }
        foreach (string loc in candidates.Where(x => x.Length > 0))
        {
            string file = Path.Combine(locales, loc, "messages.json");
            if (!File.Exists(file)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                foreach (var p in doc.RootElement.EnumerateObject())
                    if (string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase) && p.Value.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
                        return msg.GetString() ?? raw;
            }
            catch { }
        }
        return raw;
    }

    // ───────────── Prueba real en vivo ─────────────

    private const string ProbeScript = """
(async () => {
  const c = (typeof chrome !== 'undefined') ? chrome : null;
  const has = p => { try { return p.split('.').reduce((o, k) => (o == null ? undefined : o[k]), c) != null; } catch (e) { return false; } };
  const wait = (p, ms) => Promise.race([p, new Promise((_, j) => setTimeout(() => j(new Error('timeout')), ms))]);
  const r = {
    chrome: !!c, runtimeId: (c && c.runtime && c.runtime.id) || '',
    storage: has('storage.local'), tabs: has('tabs.query'), tabCount: -1,
    proxy: has('proxy.settings'), proxyControl: '',
    webRequest: has('webRequest'), authRequired: has('webRequest.onAuthRequired'),
    declarativeNetRequest: has('declarativeNetRequest'), scripting: has('scripting'),
    action: has('action'), sidePanel: has('sidePanel'), notifications: has('notifications'),
    worker: 'sin probar',
    textLength: ((document.body && document.body.innerText) || '').trim().length,
    nodes: document.body ? document.body.getElementsByTagName('*').length : 0,
    page: location.pathname
  };
  try { if (r.tabs) { const t = await wait(c.tabs.query({}), 1500); r.tabCount = Array.isArray(t) ? t.length : -1; } } catch (e) { }
  try { if (r.proxy) { const v = await wait(new Promise(res => c.proxy.settings.get({}, x => res(x))), 1500); r.proxyControl = (v && v.levelOfControl) || ''; } } catch (e) { r.proxyControl = 'error'; }
  try {
    if (c && c.runtime && c.runtime.sendMessage) {
      r.worker = await new Promise(res => {
        let done = false;
        const finish = v => { if (!done) { done = true; res(v); } };
        try {
          c.runtime.sendMessage({ __zhaitosPing: 1 }, () => {
            const err = c.runtime.lastError ? (c.runtime.lastError.message || '') : '';
            if (/Receiving end does not exist|Could not establish connection/i.test(err)) finish('no responde');
            else finish('activo');
          });
        } catch (e) { finish('error'); }
        setTimeout(() => finish('activo (ocupado)'), 2000);
      });
    }
  } catch (e) { r.worker = 'error'; }
  return r;
})()
""";

    /// <summary>Ejecuta la prueba dentro de la página de extensión ya cargada (espera Promesas vía DevTools Protocol).</summary>
    public static async Task<ExtensionProbe?> ProbeAsync(CoreWebView2 core, string extensionId)
    {
        try
        {
            string args = JsonSerializer.Serialize(new { expression = ProbeScript, awaitPromise = true, returnByValue = true });
            string json = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", args);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var res) || !res.TryGetProperty("value", out var value)) return null;
            var probe = JsonSerializer.Deserialize<ExtensionProbe>(value.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (probe != null)
            {
                probe.When = DateTime.Now;
                lock (Gate) { var all = ReadProbes(); all[extensionId] = probe; WriteJson(ProbeFile, all); }
            }
            return probe;
        }
        catch (Exception ex) { Program.Log(ex); return null; }
    }

    public static ExtensionProbe? LastProbe(string id)
    {
        lock (Gate) { return ReadProbes().TryGetValue(id, out var p) ? p : null; }
    }

    private static Dictionary<string, ExtensionProbe> ReadProbes()
    {
        try
        {
            if (File.Exists(ProbeFile))
            {
                var d = JsonSerializer.Deserialize<Dictionary<string, ExtensionProbe>>(File.ReadAllText(ProbeFile));
                if (d != null) return new(d, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex) { Program.Log(ex); }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Veredicto honesto: compara lo que la extensión pide con lo que el motor expone realmente.</summary>
    public static (ExtensionCompatibility Level, string[] Lines) Verdict(ExtensionHostReport report, ExtensionProbe? p)
    {
        var lines = new List<string>();
        if (p == null) return (report.Compatibility, new[] { "Sin prueba real todavía. Pulsa ABRIR o PROBAR para verificar en vivo." });
        if (!p.Chrome || string.IsNullOrEmpty(p.RuntimeId)) return (ExtensionCompatibility.Incompatible, new[] { "La página no recibió las APIs chrome.* (no se cargó como extensión)." });

        bool fatal = false, partial = false;
        bool Needs(string perm) => report.Permissions.Contains(perm, StringComparer.OrdinalIgnoreCase);

        if (Needs("proxy"))
        {
            if (!p.Proxy) { fatal = true; lines.Add("✗ chrome.proxy NO existe en este motor: la extensión no puede desviar el tráfico (una VPN de extensión no funcionará)."); }
            else if (p.ProxyControl is "not_controllable" or "error") { fatal = true; lines.Add($"✗ chrome.proxy existe pero no es controlable ({p.ProxyControl})."); }
            else lines.Add($"✓ chrome.proxy disponible ({(p.ProxyControl.Length == 0 ? "sin dato" : p.ProxyControl)}).");
        }
        if (Needs("webRequestAuthProvider") || Needs("webRequest"))
        {
            if (!p.AuthRequired && Needs("webRequestAuthProvider")) { fatal = true; lines.Add("✗ webRequest.onAuthRequired no disponible: no puede autenticarse en sus servidores."); }
            else if (!p.WebRequest) { partial = true; lines.Add("△ webRequest no disponible."); }
            else lines.Add("✓ webRequest disponible.");
        }
        if (Needs("storage")) { if (p.Storage) lines.Add("✓ storage disponible."); else { fatal = true; lines.Add("✗ storage no disponible."); } }
        if (Needs("tabs") || Needs("activeTab"))
        {
            if (!p.Tabs) { partial = true; lines.Add("△ chrome.tabs no disponible."); }
            else lines.Add($"✓ chrome.tabs disponible ({(p.TabCount < 0 ? "sin datos" : p.TabCount + " pestaña(s) visibles")}).");
        }
        if (Needs("declarativeNetRequest") || Needs("declarativeNetRequestWithHostAccess"))
        { if (p.DeclarativeNetRequest) lines.Add("✓ declarativeNetRequest disponible."); else { partial = true; lines.Add("△ declarativeNetRequest no disponible."); } }
        if (!string.IsNullOrWhiteSpace(report.ServiceWorker))
        {
            if (p.Worker.StartsWith("activo")) lines.Add("✓ Service worker respondió.");
            else { partial = true; lines.Add($"△ Service worker: {p.Worker}."); }
        }
        if (p.TextLength == 0 && p.Nodes <= 3) { partial = true; lines.Add("△ La interfaz quedó vacía (la página cargó pero no dibujó contenido)."); }
        else lines.Add($"✓ Interfaz dibujada ({p.Nodes} elementos).");

        var level = fatal ? ExtensionCompatibility.Incompatible : partial ? ExtensionCompatibility.Partial : ExtensionCompatibility.Compatible;
        return (level, lines.ToArray());
    }

    public static string BadgeOf(ExtensionCompatibility c) => c switch
    {
        ExtensionCompatibility.Compatible => "FUNCIONA",
        ExtensionCompatibility.Partial => "PARCIAL",
        ExtensionCompatibility.Incompatible => "NO FUNCIONA",
        _ => "SIN PROBAR"
    };

    private static void WriteJson<T>(string file, T value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, file, true);
        }
        catch (Exception ex) { Program.Log(ex); }
    }
}
